namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using OpenNFS.Server.State;

    /// <summary>
    /// The cluster grace period and reclaim records (RFC 7530 9.6.2 and 9.6.3, RFC 8881 8.4.2).
    /// </summary>
    public sealed partial class PostgresqlNfsStateStore
    {
        #region Private-Members

        private const string _KindOpen = "Open";
        private const string _KindLockOwner = "LockOwner";
        private const string _KindLockRange = "LockRange";
        private const uint _ShareDenyRead = 1U;
        private const uint _ShareDenyWrite = 2U;

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<NfsGracePeriod?> GetGracePeriodAsync(CancellationToken cancellationToken)
        {
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            {
                return await ReadGraceAsync(connection, null, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<NfsGracePeriod> BeginGraceAsync(NfsGraceRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await FileStateSql.LockGraceAsync(connection, tx, cancellationToken).ConfigureAwait(false);
                NfsGracePeriod? current = await ReadGraceAsync(connection, tx, cancellationToken).ConfigureAwait(false);
                DateTimeOffset startsUtc = request.StartsUtc;
                DateTimeOffset endsUtc = request.EndsUtc;
                List<string> instanceIds = new List<string>();
                if (current != null && current.IsActive(request.StartsUtc))
                {
                    if (current.StartsUtc < startsUtc) startsUtc = current.StartsUtc;
                    if (current.EndsUtc > endsUtc) endsUtc = current.EndsUtc;
                    instanceIds.AddRange(current.InstanceIds);
                }
                else
                {
                    // A client that did not reclaim in one grace period must not reclaim in the next (RFC 7530 9.6.3.4.2).
                    await ExecAsync(connection, tx, "DELETE FROM fs_reclaims WHERE protocol = @p;", cancellationToken).ConfigureAwait(false);
                }

                HashSet<string> captured = new HashSet<string>(request.InstanceIds, StringComparer.Ordinal);
                // Here and not after it, so that a node that fails in between leaves no client uninformed.
                await CaptureMonitoredAsync(connection, tx, request.InstanceIds, request.StartsUtc, cancellationToken).ConfigureAwait(false);
                await CaptureAsync(connection, tx, captured, request.StartsUtc, cancellationToken).ConfigureAwait(false);
                foreach (string id in captured)
                {
                    if (!instanceIds.Contains(id)) instanceIds.Add(id);
                }

                long generation;
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT nextval('fs_grace_generation_seq');", connection, tx))
                {
                    generation = Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
                }

                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "INSERT INTO fs_grace (protocol, generation, starts_utc, ends_utc, reason, instance_ids) VALUES (@p, @g, @s, @e, @r, @ids) " +
                    "ON CONFLICT (protocol) DO UPDATE SET generation = EXCLUDED.generation, starts_utc = EXCLUDED.starts_utc, ends_utc = EXCLUDED.ends_utc, " +
                    "reason = EXCLUDED.reason, instance_ids = EXCLUDED.instance_ids;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    FileStateSql.AddLong(cmd, "g", generation);
                    FileStateSql.AddTime(cmd, "s", startsUtc);
                    FileStateSql.AddTime(cmd, "e", endsUtc);
                    cmd.Parameters.AddWithValue("r", (int)request.Reason);
                    FileStateSql.AddTextArray(cmd, "ids", instanceIds.ToArray());
                    await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new NfsGracePeriod(generation, startsUtc, endsUtc, request.Reason, instanceIds);
            }
        }

        /// <inheritdoc />
        public async Task<bool> EndGraceAsync(long generation, CancellationToken cancellationToken)
        {
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await FileStateSql.LockGraceAsync(connection, tx, cancellationToken).ConfigureAwait(false);
                int deleted;
                await using (NpgsqlCommand cmd = new NpgsqlCommand("DELETE FROM fs_grace WHERE protocol = @p AND generation = @g;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    FileStateSql.AddLong(cmd, "g", generation);
                    deleted = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                if (deleted == 0)
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return false;
                }
                await ExecAsync(connection, tx, "DELETE FROM fs_reclaims WHERE protocol = @p;", cancellationToken).ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
        }

        /// <inheritdoc />
        public async Task<bool> HasReclaimableOpenAsync(string identity, string ownerKey, string fileKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            RequireText(identity, nameof(identity));
            RequireText(ownerKey, nameof(ownerKey));
            RequireText(fileKey, nameof(fileKey));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT EXISTS (SELECT 1 FROM fs_reclaims WHERE protocol = @p AND kind = @kind AND identity = @id AND owner_key = @o AND file_match = @m AND share_access = @a AND share_deny = @d);"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "kind", _KindOpen);
                FileStateSql.AddText(cmd, "id", identity);
                FileStateSql.AddText(cmd, "o", ownerKey);
                FileStateSql.AddText(cmd, "m", FileStateSql.Match(fileKey));
                cmd.Parameters.AddWithValue("a", (int)shareAccess);
                cmd.Parameters.AddWithValue("d", (int)shareDeny);
                return (bool)(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<bool> HasReclaimableLockAsync(string identity, string ownerKey, string fileKey, CancellationToken cancellationToken)
        {
            RequireText(identity, nameof(identity));
            RequireText(ownerKey, nameof(ownerKey));
            RequireText(fileKey, nameof(fileKey));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT EXISTS (SELECT 1 FROM fs_reclaims WHERE protocol = @p AND kind = @kind AND identity = @id AND owner_key = @o AND file_match = @m);"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "kind", _KindLockOwner);
                FileStateSql.AddText(cmd, "id", identity);
                FileStateSql.AddText(cmd, "o", ownerKey);
                FileStateSql.AddText(cmd, "m", FileStateSql.Match(fileKey));
                return (bool)(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
            }
        }

        /// <summary>
        /// Exactly, from the reclaim records: a share reservation of another client that denies the access, or a byte-range lock
        /// of another client that overlaps the bytes and is exclusive (or any lock, for a write), while the grace period is
        /// active.
        /// </summary>
        /// <param name="fileKey">File key.</param>
        /// <param name="requesterIdentity">Requesting client identity, or null.</param>
        /// <param name="kind">Read or write.</param>
        /// <param name="offset">First byte.</param>
        /// <param name="length">Bytes, or 0 for every byte to the end of the file.</param>
        /// <param name="now">Current time.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>True when the I/O must be refused.</returns>
        public async Task<bool> HasReclaimableConflictAsync(string fileKey, string? requesterIdentity, NfsStateIoKind kind, ulong offset, ulong length, DateTimeOffset now, CancellationToken cancellationToken)
        {
            RequireText(fileKey, nameof(fileKey));
            ulong lastByte = length == 0UL || offset > UInt64.MaxValue - (length - 1UL) ? UInt64.MaxValue : offset + length - 1UL;
            uint deniedBit = kind == NfsStateIoKind.Read ? _ShareDenyRead : _ShareDenyWrite;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT EXISTS (SELECT 1 FROM fs_grace WHERE protocol = @p AND ends_utc > @now) AND (" +
                "EXISTS (SELECT 1 FROM fs_reclaims r WHERE r.protocol = @p AND r.kind = @ko AND r.file_match = @m AND (r.share_deny & @bit) <> 0 AND r.identity IS DISTINCT FROM @req) OR " +
                "EXISTS (SELECT 1 FROM fs_reclaims r WHERE r.protocol = @p AND r.kind = @kr AND r.file_match = @m AND (r.exclusive OR @w) AND r.first_byte <= @last AND @first <= r.last_byte AND r.identity IS DISTINCT FROM @req));"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddTime(cmd, "now", now);
                FileStateSql.AddText(cmd, "ko", _KindOpen);
                FileStateSql.AddText(cmd, "kr", _KindLockRange);
                FileStateSql.AddText(cmd, "m", FileStateSql.Match(fileKey));
                cmd.Parameters.AddWithValue("bit", (int)deniedBit);
                FileStateSql.AddText(cmd, "req", requesterIdentity);
                cmd.Parameters.AddWithValue("w", kind == NfsStateIoKind.Write);
                FileStateSql.AddUnsigned(cmd, "first", offset);
                FileStateSql.AddUnsigned(cmd, "last", lastByte);
                return (bool)(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<int> CompleteReclaimAsync(string identity, CancellationToken cancellationToken)
        {
            RequireText(identity, nameof(identity));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await FileStateSql.LockGraceAsync(connection, tx, cancellationToken).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand("DELETE FROM fs_reclaims WHERE protocol = @p AND identity = @id;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    FileStateSql.AddText(cmd, "id", identity);
                    await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                // NLM clients count too: they have only lock ranges, and nothing tells the server that one has finished, so grace runs
                // its full length for them. OpenNFS ends grace when this reaches 0.
                int remaining;
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT count(DISTINCT identity) FROM fs_reclaims WHERE protocol = @p;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    remaining = Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
                }
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return remaining;
            }
        }

        #endregion

        #region Private-Methods

        private static void RequireText(string? value, string name)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException("The state-store field '" + name + "' must contain a non-empty value.", name);
        }

        private static async Task ExecAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private static async Task<NfsGracePeriod?> ReadGraceAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT generation, starts_utc, ends_utc, reason, instance_ids FROM fs_grace WHERE protocol = @p;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    string[] ids = reader.GetFieldValue<string[]>(4);
                    return new NfsGracePeriod(reader.GetInt64(0), FileStateSql.ReadTime(reader, 1), FileStateSql.ReadTime(reader, 2), (NfsGraceReason)reader.GetInt32(3), ids);
                }
            }
        }

        /// <summary>
        /// Turn the state of the named instances into reclaim records and remove it. A client counts as live for the capture when
        /// its lease had not ended at <paramref name="now"/>, or had not ended when its failed instance's lease lapsed.
        /// </summary>
        private async Task CaptureAsync(NpgsqlConnection connection, NpgsqlTransaction tx, HashSet<string> instanceIds, DateTimeOffset now, CancellationToken token)
        {
            if (instanceIds.Count == 0) return;
            string[] ids = new string[instanceIds.Count];
            instanceIds.CopyTo(ids);

            HashSet<string> capturedClients = new HashSet<string>(StringComparer.Ordinal);
            Dictionary<string, string> identityByClient = new Dictionary<string, string>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT c.client_key, c.identity, (c.expires_utc IS NULL OR c.expires_utc > @now OR " + FileStateSql.HeldByInstance + ") " +
                "FROM fs_clients c LEFT JOIN fs_state_instances i ON i.protocol = @p AND i.instance_id = c.instance_id WHERE c.instance_id = ANY(@ids);", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddTime(cmd, "now", now);
                FileStateSql.AddTextArray(cmd, "ids", ids);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        capturedClients.Add(reader.GetString(0));
                        if (reader.GetBoolean(2)) identityByClient[reader.GetString(0)] = reader.GetString(1);
                    }
                }
            }

            List<NfsStateReclaimOpen> opens = new List<NfsStateReclaimOpen>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT o.client_key, o.owner_key, o.file_key, s.share_access, s.share_deny FROM fs_opens o JOIN fs_share_reservations s ON s.open_id = o.id " +
                "WHERE o.protocol = @p AND o.instance_id = ANY(@ids);", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddTextArray(cmd, "ids", ids);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string? identity;
                        if (identityByClient.TryGetValue(reader.GetString(0), out identity))
                            opens.Add(new NfsStateReclaimOpen(identity, reader.GetString(1), reader.GetString(2), (uint)reader.GetInt32(3), (uint)reader.GetInt32(4)));
                    }
                }
            }

            List<NfsStateLockOwner> owners = new List<NfsStateLockOwner>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT client_key, owner_key, file_key, instance_id FROM fs_lock_owners WHERE instance_id = ANY(@ids);", connection, tx))
            {
                FileStateSql.AddTextArray(cmd, "ids", ids);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                        owners.Add(new NfsStateLockOwner(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
                }
            }

            List<NfsStateLock> locks = new List<NfsStateLock>();
            List<string?> lockIdentities = new List<string?>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + _LockColumns + ", l.identity FROM fs_locks l WHERE l.protocol = @p AND l.instance_id = ANY(@ids);", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddTextArray(cmd, "ids", ids);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        locks.Add(ReadLock(reader));
                        lockIdentities.Add(FileStateSql.ReadNullableText(reader, 9));
                    }
                }
            }

            foreach (NfsStateReclaimOpen open in opens)
                await InsertReclaimAsync(connection, tx, _KindOpen, open.Identity, open.OwnerKey, open.FileKey, open.ShareAccess, open.ShareDeny, 0UL, 0UL, false, token).ConfigureAwait(false);

            foreach (NfsStateLockOwner owner in owners)
            {
                string? identity;
                if (identityByClient.TryGetValue(owner.ClientKey, out identity))
                    await InsertReclaimAsync(connection, tx, _KindLockOwner, identity, owner.OwnerKey, owner.FileKey, 0U, 0U, 0UL, 0UL, false, token).ConfigureAwait(false);
            }

            for (int i = 0; i < locks.Count; i++)
            {
                NfsStateLock held = locks[i];
                string? identity;
                if (!identityByClient.TryGetValue(held.ClientKey, out identity))
                {
                    // A lock of a captured client that was no longer live is not reclaimable; a lock with no client record is NLM.
                    if (capturedClients.Contains(held.ClientKey)) continue;
                    identity = lockIdentities[i] ?? NfsStateClientIdentities.CreateNlm(held.Owner.CallerName);
                }
                await InsertReclaimAsync(connection, tx, _KindLockRange, identity, held.OwnerKey, held.FileKey, 0U, 0U, held.FirstByte, held.LastByte, held.Exclusive, token).ConfigureAwait(false);
            }

            if (capturedClients.Count > 0)
            {
                string[] keys = new string[capturedClients.Count];
                capturedClients.CopyTo(keys);
                await using (NpgsqlCommand cmd = new NpgsqlCommand("DELETE FROM fs_clients WHERE client_key = ANY(@keys);", connection, tx))
                {
                    FileStateSql.AddTextArray(cmd, "keys", keys);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            await DeleteInstanceStateAsync(connection, tx, ids, token).ConfigureAwait(false);

            // A failed instance is gone once its state is captured; an instance that restarted and registered again stays.
            await using (NpgsqlCommand cmd = new NpgsqlCommand("DELETE FROM fs_state_instances WHERE protocol = @p AND instance_id = ANY(@ids) AND expires_utc <= @now;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddTextArray(cmd, "ids", ids);
                FileStateSql.AddTime(cmd, "now", now);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private async Task InsertReclaimAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string kind, string identity, string? ownerKey, string fileKey, uint shareAccess, uint shareDeny, ulong firstByte, ulong lastByte, bool exclusive, CancellationToken token)
        {
            FileStateObjectReference? target = Resolve(fileKey);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "INSERT INTO fs_reclaims (protocol, kind, identity, owner_key, file_key, file_match, container_id, object_id, share_access, share_deny, first_byte, last_byte, exclusive) " +
                "VALUES (@p, @kind, @id, @o, @f, @m, @cid, @oid, @a, @d, @fb, @lb, @x);", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "kind", kind);
                FileStateSql.AddText(cmd, "id", identity);
                FileStateSql.AddText(cmd, "o", ownerKey);
                FileStateSql.AddText(cmd, "f", fileKey);
                FileStateSql.AddText(cmd, "m", FileStateSql.Match(fileKey));
                FileStateSql.AddText(cmd, "cid", target?.ContainerId);
                FileStateSql.AddLong(cmd, "oid", target?.ObjectId);
                cmd.Parameters.AddWithValue("a", (int)shareAccess);
                cmd.Parameters.AddWithValue("d", (int)shareDeny);
                FileStateSql.AddUnsigned(cmd, "fb", firstByte);
                FileStateSql.AddUnsigned(cmd, "lb", lastByte);
                cmd.Parameters.AddWithValue("x", exclusive);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
