namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using OpenNFS.Server;
    using OpenNFS.Server.State;

    /// <summary>
    /// Byte-range locks and lock owners, with POSIX range semantics: an owner's ranges are replaced over the requested range,
    /// split where only partly covered, and merged with touching ranges of the same type, exactly as
    /// <see cref="InMemoryNfsStateStore"/> does.
    /// </summary>
    public sealed partial class PostgresqlNfsStateStore
    {
        #region Public-Methods

        /// <inheritdoc />
        public async Task<NfsStateLockResult> TryAcquireLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockRequest);
            string match = FileStateSql.Match(lockRequest.FileKey);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await FileStateSql.LockFileAsync(connection, tx, match, cancellationToken).ConfigureAwait(false);
                List<NfsStateLock> locks = await ReadLocksAsync(connection, tx, match, cancellationToken).ConfigureAwait(false);
                NfsStateLock? conflict = await FindConflictAsync(connection, tx, locks, lockRequest, scope, now, cancellationToken).ConfigureAwait(false);
                if (conflict != null)
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return NfsStateLockResult.Denied(conflict);
                }

                List<NfsStateLock> ownerRanges = new List<NfsStateLock>();
                foreach (NfsStateLock held in locks)
                {
                    if (held.IsSameOwner(lockRequest)) ownerRanges.Add(held);
                }
                Subtract(ownerRanges, lockRequest);
                Merge(ownerRanges, lockRequest);
                if (ownerRanges.Count > _MaximumLockRangesPerOwner)
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return NfsStateLockResult.LimitExceededResult;
                }

                await ReplaceOwnerRangesAsync(connection, tx, lockRequest, match, ownerRanges, cancellationToken).ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return NfsStateLockResult.GrantedResult;
            }
        }

        /// <inheritdoc />
        public async Task<NfsStateLockResult> TestLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockRequest);
            string match = FileStateSql.Match(lockRequest.FileKey);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            {
                List<NfsStateLock> locks = await ReadLocksAsync(connection, null, match, cancellationToken).ConfigureAwait(false);
                NfsStateLock? conflict = await FindConflictAsync(connection, null, locks, lockRequest, scope, now, cancellationToken).ConfigureAwait(false);
                return conflict == null ? NfsStateLockResult.GrantedResult : NfsStateLockResult.Denied(conflict);
            }
        }

        /// <inheritdoc />
        public async Task ReleaseLockAsync(NfsStateLock lockRequest, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockRequest);
            string match = FileStateSql.Match(lockRequest.FileKey);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await FileStateSql.LockFileAsync(connection, tx, match, cancellationToken).ConfigureAwait(false);
                List<NfsStateLock> locks = await ReadLocksAsync(connection, tx, match, cancellationToken).ConfigureAwait(false);
                List<NfsStateLock> ownerRanges = new List<NfsStateLock>();
                foreach (NfsStateLock held in locks)
                {
                    if (held.IsSameOwner(lockRequest)) ownerRanges.Add(held);
                }
                if (ownerRanges.Count > 0)
                {
                    Subtract(ownerRanges, lockRequest);
                    await ReplaceOwnerRangesAsync(connection, tx, lockRequest, match, ownerRanges, cancellationToken).ConfigureAwait(false);
                }
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task UpsertLockOwnerAsync(NfsStateLockOwner lockOwner, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockOwner);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO fs_lock_owners (client_key, owner_key, file_match, file_key, instance_id, node_id) VALUES (@c, @o, @m, @f, @i, @n) " +
                "ON CONFLICT (client_key, owner_key, file_match) DO UPDATE SET file_key = EXCLUDED.file_key, instance_id = EXCLUDED.instance_id, node_id = EXCLUDED.node_id;"))
            {
                FileStateSql.AddText(cmd, "c", lockOwner.ClientKey);
                FileStateSql.AddText(cmd, "o", lockOwner.OwnerKey);
                FileStateSql.AddText(cmd, "m", FileStateSql.Match(lockOwner.FileKey));
                FileStateSql.AddText(cmd, "f", lockOwner.FileKey);
                FileStateSql.AddText(cmd, "i", lockOwner.InstanceId);
                FileStateSql.AddText(cmd, "n", NodeId);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task RemoveLockOwnerAsync(NfsStateLockOwner lockOwner, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockOwner);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM fs_lock_owners WHERE client_key = @c AND owner_key = @o AND file_match = @m;"))
            {
                FileStateSql.AddText(cmd, "c", lockOwner.ClientKey);
                FileStateSql.AddText(cmd, "o", lockOwner.OwnerKey);
                FileStateSql.AddText(cmd, "m", FileStateSql.Match(lockOwner.FileKey));
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<NfsStateLock?> FindConflictAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, List<NfsStateLock> locks, NfsStateLock request, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken token)
        {
            List<NfsStateLock> candidates = new List<NfsStateLock>();
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (NfsStateLock held in locks)
            {
                if (InScope(held.InstanceId, request.InstanceId, scope) && held.ConflictsWith(request))
                {
                    candidates.Add(held);
                    keys.Add(held.ClientKey);
                }
            }
            if (candidates.Count == 0) return null;
            HashSet<string> dead = await ReadDeadClientsAsync(connection, tx, keys, now, token).ConfigureAwait(false);
            foreach (NfsStateLock held in candidates)
            {
                if (!dead.Contains(held.ClientKey)) return held;
            }
            return null;
        }

        private async Task ReplaceOwnerRangesAsync(NpgsqlConnection connection, NpgsqlTransaction tx, NfsStateLock owner, string match, List<NfsStateLock> ranges, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("DELETE FROM fs_locks WHERE protocol = @p AND file_match = @m AND client_key = @c AND owner_key = @o;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "m", match);
                FileStateSql.AddText(cmd, "c", owner.ClientKey);
                FileStateSql.AddText(cmd, "o", owner.OwnerKey);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            if (ranges.Count == 0) return;
            FileStateObjectReference? target = Resolve(owner.FileKey);
            DateTimeOffset now = _Clock.GetUtcNow();
            int ordinal = 0;
            foreach (NfsStateLock range in ranges)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "INSERT INTO fs_locks (protocol, file_key, file_match, container_id, object_id, client_key, owner_key, owner_caller, owner_pid, owner_handle, " +
                    "instance_id, node_id, first_byte, last_byte, range_offset, range_length, exclusive, ordinal, created_utc) " +
                    "VALUES (@p, @f, @m, @cid, @oid, @c, @o, @oc, @opid, @oh, @i, @n, @fb, @lb, @ro, @rl, @x, @ord, @now);", connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    FileStateSql.AddText(cmd, "f", range.FileKey);
                    FileStateSql.AddText(cmd, "m", match);
                    FileStateSql.AddText(cmd, "cid", target?.ContainerId);
                    FileStateSql.AddLong(cmd, "oid", target?.ObjectId);
                    FileStateSql.AddText(cmd, "c", range.ClientKey);
                    FileStateSql.AddText(cmd, "o", range.OwnerKey);
                    FileStateSql.AddText(cmd, "oc", range.Owner.CallerName);
                    cmd.Parameters.AddWithValue("opid", range.Owner.ProcessId);
                    cmd.Parameters.AddWithValue("oh", range.Owner.ToArray());
                    FileStateSql.AddText(cmd, "i", range.InstanceId);
                    FileStateSql.AddText(cmd, "n", NodeId);
                    FileStateSql.AddUnsigned(cmd, "fb", range.FirstByte);
                    FileStateSql.AddUnsigned(cmd, "lb", range.LastByte);
                    FileStateSql.AddUnsigned(cmd, "ro", range.Range.Offset);
                    FileStateSql.AddUnsigned(cmd, "rl", range.Range.Length);
                    cmd.Parameters.AddWithValue("x", range.Exclusive);
                    cmd.Parameters.AddWithValue("ord", ordinal++);
                    FileStateSql.AddTime(cmd, "now", now);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        private static async Task<List<NfsStateLock>> ReadLocksAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, string match, CancellationToken token)
        {
            List<NfsStateLock> result = new List<NfsStateLock>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT " + _LockColumns + " FROM fs_locks l WHERE l.protocol = @p AND l.file_match = @m ORDER BY l.id;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "m", match);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) result.Add(ReadLock(reader));
                }
            }
            return result;
        }

        private static NfsStateLock ReadLock(NpgsqlDataReader reader)
        {
            NfsLockOwner owner = new NfsLockOwner(reader.GetString(3), (byte[])reader.GetValue(4), reader.GetInt32(5));
            NfsLockRange range = new NfsLockRange(FileStateSql.ReadUnsigned(reader, 6), FileStateSql.ReadUnsigned(reader, 7));
            return new NfsStateLock(reader.GetString(0), reader.GetString(1), reader.GetString(2), owner, range, reader.GetBoolean(8));
        }

        private static void Subtract(List<NfsStateLock> locks, NfsStateLock range)
        {
            for (int index = locks.Count - 1; index >= 0; index--)
            {
                NfsStateLock held = locks[index];
                if (!held.IsSameOwner(range) || !held.Overlaps(range)) continue;
                locks.RemoveAt(index);
                if (held.FirstByte < range.FirstByte) locks.Add(held.WithSpan(held.FirstByte, range.FirstByte - 1UL));
                if (held.LastByte > range.LastByte) locks.Add(held.WithSpan(range.LastByte + 1UL, held.LastByte));
            }
        }

        private static void Merge(List<NfsStateLock> ownerRanges, NfsStateLock range)
        {
            // The owner's ranges no longer overlap the request; absorb the touching ranges of the same type, so a run of adjacent
            // locks counts as one range.
            ulong first = range.FirstByte;
            ulong last = range.LastByte;
            bool merged = false;
            for (int index = ownerRanges.Count - 1; index >= 0; index--)
            {
                NfsStateLock held = ownerRanges[index];
                if (held.Exclusive != range.Exclusive) continue;
                bool touchesBelow = held.LastByte != UInt64.MaxValue && held.LastByte + 1UL == first;
                bool touchesAbove = last != UInt64.MaxValue && last + 1UL == held.FirstByte;
                if (!touchesBelow && !touchesAbove) continue;
                first = Math.Min(first, held.FirstByte);
                last = Math.Max(last, held.LastByte);
                ownerRanges.RemoveAt(index);
                merged = true;
            }
            ownerRanges.Add(merged ? range.WithSpan(first, last) : range);
        }

        #endregion
    }
}
