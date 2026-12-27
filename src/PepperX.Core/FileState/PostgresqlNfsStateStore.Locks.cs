namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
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
        public Task<NfsStateLockResult> TryAcquireLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return AcquireAsync(lockRequest, null, null, scope, now, null, cancellationToken);
        }

        /// <inheritdoc />
        public Task<NfsStateLockResult> TryAcquireLockAsync(NfsStateLock lockRequest, string? identity, string? reclaimKey, DateTimeOffset now, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            return AcquireAsync(lockRequest, identity, reclaimKey, NfsStateConflictScope.AllInstances, now, guard, token);
        }

        /// <inheritdoc />
        public async Task<bool> SetLocksAsync(NfsStateLock owner, string? identity, IReadOnlyList<NfsStateLock> ranges, string? reclaimKey, DateTimeOffset now, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(owner);
            ArgumentNullException.ThrowIfNull(ranges);
            ArgumentNullException.ThrowIfNull(guard);
            string match = FileStateSql.Match(owner.FileKey);
            FileStateObjectReference? target = Resolve(owner.FileKey);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await PostgresqlFileStateOwnerStore.EnterAsync(connection, tx, FileStateSql.Nfs, FileStateSql.LockName(target, match), guard, now, token).ConfigureAwait(false);
                List<NfsStateLock> kept = new List<NfsStateLock>(ranges);
                if (kept.Count > 0)
                {
                    List<NfsStateLock> locks = await ReadLocksAsync(connection, tx, match, token).ConfigureAwait(false);
                    foreach (NfsStateLock range in ranges)
                    {
                        if (await FindConflictAsync(connection, tx, locks, range, NfsStateConflictScope.AllInstances, now, token).ConfigureAwait(false) == null
                            && (target == null || await FileStateAcrossProtocols.FindSmbLockAsync(connection, tx, target, range, now, token).ConfigureAwait(false) == null))
                        {
                            continue;
                        }
                        // The owner lost these bytes to another; it keeps none.
                        kept.Clear();
                        break;
                    }
                }
                await ReplaceOwnerRangesAsync(connection, tx, owner, match, target, kept, identity, reclaimKey, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return kept.Count == ranges.Count;
            }
        }

        /// <inheritdoc />
        public async Task<NfsStateLockResult> TestLockAsync(NfsStateLock lockRequest, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockRequest);
            string match = FileStateSql.Match(lockRequest.FileKey);
            FileStateObjectReference? target = Resolve(lockRequest.FileKey);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            {
                List<NfsStateLock> locks = await ReadLocksAsync(connection, null, match, cancellationToken).ConfigureAwait(false);
                NfsStateLock? conflict = await FindConflictAsync(connection, null, locks, lockRequest, scope, now, cancellationToken).ConfigureAwait(false);
                if (conflict == null && target != null) conflict = await FileStateAcrossProtocols.FindSmbLockAsync(connection, null, target, lockRequest, now, cancellationToken).ConfigureAwait(false);
                return conflict == null ? NfsStateLockResult.GrantedResult : NfsStateLockResult.Denied(conflict);
            }
        }

        /// <inheritdoc />
        public async Task ReleaseLockAsync(NfsStateLock lockRequest, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(lockRequest);
            string match = FileStateSql.Match(lockRequest.FileKey);
            FileStateObjectReference? target = Resolve(lockRequest.FileKey);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await FileStateSql.LockFileAsync(connection, tx, FileStateSql.LockName(target, match), cancellationToken).ConfigureAwait(false);
                List<NfsStateLock> ownerRanges = RangesOf(await ReadLocksAsync(connection, tx, match, cancellationToken).ConfigureAwait(false), lockRequest);
                if (ownerRanges.Count > 0)
                    await ReplaceOwnerRangesAsync(connection, tx, lockRequest, match, target, NfsLockRanges.Without(ownerRanges, lockRequest), null, null, cancellationToken).ConfigureAwait(false);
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

        private async Task<NfsStateLockResult> AcquireAsync(NfsStateLock wanted, string? identity, string? reclaimKey, NfsStateConflictScope scope, DateTimeOffset now, FileStateGuard? guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(wanted);
            FileStateObjectReference? target = Resolve(wanted.FileKey);
            // An NFS client with a delegation gives out read locks itself, so it has to return it before another has an exclusive one.
            bool recalls = wanted.Exclusive && Delegations != null && await Delegations.MayHoldAsync(target, token).ConfigureAwait(false);
            while (true)
            {
                NfsStateLockResult? result = await TryAcquireAsync(wanted, target, recalls, identity, reclaimKey, scope, now, guard, token).ConfigureAwait(false);
                if (result != null) return result;
                await Delegations!.RecallForStateAsync(target!, wanted.ClientKey, token).ConfigureAwait(false);
                now = _Clock.GetUtcNow();
            }
        }

        // Null when a delegation has to be taken back first; nothing is recorded then.
        private async Task<NfsStateLockResult?> TryAcquireAsync(NfsStateLock wanted, FileStateObjectReference? target, bool recalls, string? identity, string? reclaimKey, NfsStateConflictScope scope, DateTimeOffset now, FileStateGuard? guard, CancellationToken token)
        {
            string match = FileStateSql.Match(wanted.FileKey);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await PostgresqlFileStateOwnerStore.EnterAsync(connection, tx, FileStateSql.Nfs, FileStateSql.LockName(target, match), guard, now, token).ConfigureAwait(false);
                List<NfsStateLock> locks = await ReadLocksAsync(connection, tx, match, token).ConfigureAwait(false);
                NfsStateLock? conflict = await FindConflictAsync(connection, tx, locks, wanted, scope, now, token).ConfigureAwait(false);
                if (conflict == null && target != null) conflict = await FileStateAcrossProtocols.FindSmbLockAsync(connection, tx, target, wanted, now, token).ConfigureAwait(false);
                List<NfsStateLock> ownerRanges = conflict != null ? new List<NfsStateLock>() : NfsLockRanges.With(RangesOf(locks, wanted), wanted);
                if (conflict != null || ownerRanges.Count > _MaximumLockRangesPerOwner)
                {
                    // A guarded change keeps its place in the order even when it is refused.
                    if (guard != null) await tx.CommitAsync(token).ConfigureAwait(false);
                    else await tx.RollbackAsync(token).ConfigureAwait(false);
                    return conflict != null ? NfsStateLockResult.Denied(conflict) : NfsStateLockResult.LimitExceededResult;
                }

                if (recalls && await FileStateAcrossProtocols.IsDelegatedAsync(connection, tx, target!, wanted.ClientKey, token).ConfigureAwait(false))
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    return null;
                }

                await ReplaceOwnerRangesAsync(connection, tx, wanted, match, target, ownerRanges, identity, reclaimKey, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return NfsStateLockResult.GrantedResult;
            }
        }

        private static List<NfsStateLock> RangesOf(List<NfsStateLock> locks, NfsStateLock owner)
        {
            List<NfsStateLock> ranges = new List<NfsStateLock>();
            foreach (NfsStateLock held in locks)
            {
                if (held.IsSameOwner(owner)) ranges.Add(held);
            }
            return ranges;
        }

        private async Task ReplaceOwnerRangesAsync(NpgsqlConnection connection, NpgsqlTransaction tx, NfsStateLock owner, string match, FileStateObjectReference? target, List<NfsStateLock> ranges, string? identity, string? reclaimKey, CancellationToken token)
        {
            DateTimeOffset now = _Clock.GetUtcNow();
            await using (NpgsqlBatch batch = new NpgsqlBatch(connection, tx))
            {
                NpgsqlParameterCollection gone = AddTo(batch, "DELETE FROM fs_locks WHERE protocol = @p AND file_match = @m AND client_key = @c AND owner_key = @o");
                AddOwnerOf(gone, owner, match);
                gone.AddWithValue("p", FileStateSql.Nfs);

                int ordinal = 0;
                foreach (NfsStateLock range in ranges)
                {
                    NpgsqlParameterCollection row = AddTo(batch,
                        "INSERT INTO fs_locks (protocol, file_key, file_match, container_id, object_id, client_key, owner_key, owner_caller, owner_pid, owner_handle, " +
                        "instance_id, node_id, first_byte, last_byte, range_offset, range_length, exclusive, ordinal, created_utc, identity) " +
                        "VALUES (@p, @f, @m, @cid, @oid, @c, @o, @oc, @opid, @oh, @i, @n, @fb, @lb, @ro, @rl, @x, @ord, @now, @who)");
                    AddOwnerOf(row, owner, match);
                    row.AddWithValue("p", FileStateSql.Nfs);
                    row.Add(TextOf("f", range.FileKey));
                    row.Add(TextOf("cid", target?.ContainerId));
                    row.Add(new NpgsqlParameter("oid", NpgsqlDbType.Bigint) { Value = target == null ? DBNull.Value : target.ObjectId });
                    row.Add(TextOf("oc", range.Owner.CallerName));
                    row.AddWithValue("opid", range.Owner.ProcessId);
                    row.AddWithValue("oh", range.Owner.ToArray());
                    row.Add(TextOf("i", range.InstanceId));
                    row.Add(TextOf("n", NodeId));
                    row.Add(new NpgsqlParameter("fb", NpgsqlDbType.Numeric) { Value = (decimal)range.FirstByte });
                    row.Add(new NpgsqlParameter("lb", NpgsqlDbType.Numeric) { Value = (decimal)range.LastByte });
                    row.Add(new NpgsqlParameter("ro", NpgsqlDbType.Numeric) { Value = (decimal)range.Range.Offset });
                    row.Add(new NpgsqlParameter("rl", NpgsqlDbType.Numeric) { Value = (decimal)range.Range.Length });
                    row.AddWithValue("x", range.Exclusive);
                    row.AddWithValue("ord", ordinal++);
                    row.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now.ToUniversalTime() });
                    row.Add(TextOf("who", identity));
                }

                if (reclaimKey != null)
                {
                    // An owner outside the cluster is recorded with its locks, so it can reclaim them, and forgotten with the last one.
                    NpgsqlParameterCollection record = AddTo(batch, ranges.Count > 0
                        ? "INSERT INTO fs_lock_owners (client_key, owner_key, file_match, file_key, instance_id, node_id) VALUES (@c, @o, @m, @f, @i, @n) ON CONFLICT (client_key, owner_key, file_match) DO NOTHING"
                        : "DELETE FROM fs_lock_owners WHERE client_key = @c AND owner_key = @o AND file_match = @m");
                    AddOwnerOf(record, owner, match, reclaimKey);
                    if (ranges.Count > 0)
                    {
                        record.Add(TextOf("f", owner.FileKey));
                        record.Add(TextOf("i", owner.InstanceId));
                        record.Add(TextOf("n", NodeId));
                    }
                }

                if (target != null)
                {
                    // An SMB client may wait for these bytes.
                    NpgsqlParameterCollection wake = AddTo(batch, "SELECT pg_notify(@ch, 'f|' || file_match) FROM fs_smb_files WHERE volume_id = @cid AND file_id = @oid");
                    wake.Add(TextOf("ch", FileStateSql.Channel));
                    wake.Add(TextOf("cid", target.ContainerId));
                    wake.AddWithValue("oid", target.ObjectId);
                }
                await batch.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private static NpgsqlParameterCollection AddTo(NpgsqlBatch batch, string sql)
        {
            NpgsqlBatchCommand cmd = new NpgsqlBatchCommand(sql);
            batch.BatchCommands.Add(cmd);
            return cmd.Parameters;
        }

        private static void AddOwnerOf(NpgsqlParameterCollection parameters, NfsStateLock owner, string match, string? ownerKey = null)
        {
            parameters.Add(TextOf("m", match));
            parameters.Add(TextOf("c", owner.ClientKey));
            parameters.Add(TextOf("o", ownerKey ?? owner.OwnerKey));
        }

        private static NpgsqlParameter TextOf(string name, string? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };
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

        #endregion
    }
}
