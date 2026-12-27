namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using OpenNFS.Server.Delegations;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;

    /// <summary>
    /// Opens, share reservations, and delegations.
    /// </summary>
    public sealed partial class PostgresqlNfsStateStore
    {
        #region Public-Methods

        /// <inheritdoc />
        public Task<NfsStateOpenResult> TryAddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            return AddOpenAsync(open, scope, now, null, cancellationToken);
        }

        /// <inheritdoc />
        public Task<NfsStateOpenResult> TryAddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            return AddOpenAsync(open, scope, now, guard, token);
        }

        /// <inheritdoc />
        public async Task<NfsStateOpenResult> CheckOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(open);
            string match = FileStateSql.Match(open.FileKey);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            {
                // OpenNFS asks this before an NFS 4.0 open, and refuses the open itself: the recall has to be asked for here.
                return await CheckOpenCoreAsync(connection, null, open, match, scope, now, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public Task UpdateOpenAsync(string openKey, uint shareAccess, uint shareDeny, CancellationToken cancellationToken)
        {
            return ChangeOpenAsync(openKey, shareAccess, shareDeny, null, cancellationToken);
        }

        /// <inheritdoc />
        public Task UpdateOpenAsync(string openKey, uint shareAccess, uint shareDeny, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            return ChangeOpenAsync(openKey, shareAccess, shareDeny, guard, token);
        }

        /// <inheritdoc />
        public Task RemoveOpenAsync(string openKey, CancellationToken cancellationToken)
        {
            return DropOpenAsync(openKey, null, cancellationToken);
        }

        /// <inheritdoc />
        public Task RemoveOpenAsync(string openKey, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            return DropOpenAsync(openKey, guard, token);
        }

        /// <inheritdoc />
        public async Task<bool> TryAddDelegationAsync(NfsStateDelegation delegation, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(delegation);
            string match = FileStateSql.Match(delegation.FileKey);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await FileStateSql.LockFileAsync(connection, tx, FileStateSql.LockName(Resolve(delegation.FileKey), match), cancellationToken).ConfigureAwait(false);
                List<NfsStateOpen> opens = await ReadOpensAsync(connection, tx, match, cancellationToken).ConfigureAwait(false);
                List<NfsStateLock> locks = await ReadLocksAsync(connection, tx, match, cancellationToken).ConfigureAwait(false);
                List<NfsStateDelegation> delegations = await ReadDelegationsAsync(connection, tx, match, cancellationToken).ConfigureAwait(false);
                HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (NfsStateOpen o in opens) keys.Add(o.ClientKey);
                foreach (NfsStateLock l in locks) keys.Add(l.ClientKey);
                foreach (NfsStateDelegation d in delegations) keys.Add(d.ClientKey);
                HashSet<string> dead = await ReadDeadClientsAsync(connection, tx, keys, now, cancellationToken).ConfigureAwait(false);

                bool write = delegation.Kind == NfsDelegationKind.Write;
                bool conflict = false;
                foreach (NfsStateOpen o in opens)
                {
                    if (IsForeign(o.ClientKey, delegation, dead) && (write || (o.ShareAccess & 2U) != 0U || (o.ShareDeny & 1U) != 0U)) conflict = true;
                }
                foreach (NfsStateLock l in locks)
                {
                    if (IsForeign(l.ClientKey, delegation, dead) && (write || l.Exclusive)) conflict = true;
                }
                foreach (NfsStateDelegation d in delegations)
                {
                    if (IsForeign(d.ClientKey, delegation, dead) && (write || d.Kind == NfsDelegationKind.Write)) conflict = true;
                }
                FileStateObjectReference? target = Resolve(delegation.FileKey);
                if (!conflict && target != null) conflict = await FileStateAcrossProtocols.ForbidsDelegationAsync(connection, tx, target, write, now, cancellationToken).ConfigureAwait(false);
                if (conflict)
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return false;
                }

                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "INSERT INTO fs_caching_grants (protocol, grant_key, kind, file_key, file_match, container_id, object_id, client_key, instance_id, node_id, granted_utc) " +
                    "VALUES (@p, @k, @kind, @f, @m, @cid, @oid, @c, @i, @n, @now) " +
                    "ON CONFLICT (protocol, grant_key) WHERE open_id IS NULL DO UPDATE SET kind = EXCLUDED.kind, file_key = EXCLUDED.file_key, file_match = EXCLUDED.file_match, " +
                    "container_id = EXCLUDED.container_id, object_id = EXCLUDED.object_id, client_key = EXCLUDED.client_key, instance_id = EXCLUDED.instance_id, " +
                    "node_id = EXCLUDED.node_id, granted_utc = EXCLUDED.granted_utc, recall_requested_utc = NULL;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    FileStateSql.AddText(cmd, "k", delegation.DelegationKey);
                    FileStateSql.AddText(cmd, "kind", (write ? FileCachingGrantKindEnum.WriteDelegation : FileCachingGrantKindEnum.ReadDelegation).ToString());
                    FileStateSql.AddText(cmd, "f", delegation.FileKey);
                    FileStateSql.AddText(cmd, "m", match);
                    FileStateSql.AddText(cmd, "cid", target?.ContainerId);
                    FileStateSql.AddLong(cmd, "oid", target?.ObjectId);
                    FileStateSql.AddText(cmd, "c", delegation.ClientKey);
                    FileStateSql.AddText(cmd, "i", delegation.InstanceId);
                    FileStateSql.AddText(cmd, "n", NodeId);
                    FileStateSql.AddTime(cmd, "now", now);
                    await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                if (target != null && NfsCachingGrantHolder.IsRecalled(delegation.InstanceId)) _Here.Add(delegation.DelegationKey, target.ObjectId);
                return true;
            }
        }

        /// <inheritdoc />
        public async Task RemoveDelegationAsync(string delegationKey, CancellationToken cancellationToken)
        {
            if (String.IsNullOrWhiteSpace(delegationKey)) throw new ArgumentException("The delegation key must contain a non-empty value.", nameof(delegationKey));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM fs_caching_grants WHERE protocol = @p AND open_id IS NULL AND grant_key = @k;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "k", delegationKey);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            _Here.Remove(delegationKey);
        }

        /// <inheritdoc />
        public bool HasDelegationHere(long objectId)
        {
            return _Here.Holds(objectId);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateDelegation>> RecallDelegationsAsync(string containerId, long objectId, string? sparedInstance, string? sparedClient, CancellationToken token)
        {
            DateTimeOffset now = _Clock.GetUtcNow();
            string[] known = _Here.KeysOf(objectId);
            List<NfsStateDelegation> stored = new List<NfsStateDelegation>();
            List<NfsStateDelegation> held = new List<NfsStateDelegation>();
            List<string> gone = new List<string>();
            List<string> ask = new List<string>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(_SelectForRecall))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "cid", containerId);
                FileStateSql.AddLong(cmd, "oid", objectId);
                FileStateSql.AddTime(cmd, "now", now);
                FileStateSql.AddTime(cmd, "stale", StaleBefore(now));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        NfsStateDelegation delegation = ReadDelegation(reader);
                        stored.Add(delegation);
                        if (!NfsCachingGrantHolder.IsRecalled(delegation.InstanceId)) continue;
                        if (String.Equals(delegation.InstanceId, sparedInstance, StringComparison.Ordinal) || String.Equals(delegation.ClientKey, sparedClient, StringComparison.Ordinal)) continue;
                        if (reader.GetBoolean(6))
                        {
                            gone.Add(delegation.DelegationKey);
                            continue;
                        }
                        held.Add(delegation);
                        if (!reader.GetBoolean(5)) ask.Add(delegation.DelegationKey);
                    }
                }
            }
            _Here.Reconcile(known, stored);
            foreach (string key in gone) await RemoveDelegationAsync(key, token).ConfigureAwait(false);
            if (ask.Count == 0) return held;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH asked AS (UPDATE fs_caching_grants SET recall_requested_utc = @now WHERE protocol = @p AND open_id IS NULL AND grant_key = ANY(@ks) AND recall_requested_utc IS NULL RETURNING instance_id) " +
                "SELECT pg_notify(@ch, 'r|' || instance_id) FROM asked GROUP BY instance_id;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddTextArray(cmd, "ks", ask.ToArray());
                FileStateSql.AddText(cmd, "ch", FileStateSql.Channel);
                FileStateSql.AddTime(cmd, "now", now);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return held;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateDelegation>> GetRecallRequestsAsync(string instanceId, CancellationToken cancellationToken)
        {
            if (String.IsNullOrWhiteSpace(instanceId)) throw new ArgumentException("The instance ID must contain a non-empty value.", nameof(instanceId));
            List<NfsStateDelegation> result = new List<NfsStateDelegation>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT " + _DelegationColumns + " FROM fs_caching_grants g WHERE g.protocol = @p AND g.open_id IS NULL AND g.instance_id = @i AND g.recall_requested_utc IS NOT NULL ORDER BY g.id;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "i", instanceId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadDelegation(reader));
                }
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateDelegation>> RequestDelegationRecallAsync(string fileKey, string instanceId, NfsStateIoKind kind, DateTimeOffset now, CancellationToken token)
        {
            if (String.IsNullOrWhiteSpace(fileKey)) throw new ArgumentException("The file key must contain a non-empty value.", nameof(fileKey));
            if (String.IsNullOrWhiteSpace(instanceId)) throw new ArgumentException("The instance ID must contain a non-empty value.", nameof(instanceId));
            string match = FileStateSql.Match(fileKey);
            List<NfsStateDelegation> conflicting = new List<NfsStateDelegation>();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await FileStateSql.LockFileAsync(connection, tx, FileStateSql.LockName(Resolve(fileKey), match), token).ConfigureAwait(false);
                List<NfsStateDelegation> delegations = await ReadDelegationsAsync(connection, tx, match, token).ConfigureAwait(false);
                HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (NfsStateDelegation d in delegations) keys.Add(d.ClientKey);
                HashSet<string> dead = await ReadDeadClientsAsync(connection, tx, keys, now, token).ConfigureAwait(false);
                foreach (NfsStateDelegation d in delegations)
                {
                    if (String.Equals(d.InstanceId, instanceId, StringComparison.Ordinal) || dead.Contains(d.ClientKey)) continue;
                    if (kind == NfsStateIoKind.Read && d.Kind != NfsDelegationKind.Write) continue;
                    conflicting.Add(d);
                }
                foreach (NfsStateDelegation d in conflicting) await MarkRecallAsync(connection, tx, d, now, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
            return conflicting;
        }

        #endregion

        #region Private-Methods

        // An open of the filesystem API or of a server outside the cluster waits here for a delegation to come back. A client of an NFS
        // server of the cluster is told to try again (NFS4ERR_DELAY).
        private bool WaitsForRecall(NfsStateOpen open, FileStateGuard? guard, NfsStateOpenResult result)
        {
            return Delegations != null && (guard != null || !NfsCachingGrantHolder.IsRecalled(open.InstanceId)) && Resolve(open.FileKey) != null
                && result.ConflictingDelegation != null && NfsCachingGrantHolder.IsRecalled(result.ConflictingDelegation.InstanceId);
        }

        // Delegations whose recall was asked for before this no longer count.
        private DateTimeOffset StaleBefore(DateTimeOffset now)
        {
            return Delegations == null ? DateTimeOffset.UnixEpoch : now.Subtract(Delegations.RevokeAfter);
        }

        private async Task<NfsStateOpenResult> AddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, FileStateGuard? guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(open);
            while (true)
            {
                NfsStateOpenResult? result = await TryOpenAsync(open, scope, now, guard, token).ConfigureAwait(false);
                if (result != null) return result;
                await Delegations!.RecallForStateAsync(Resolve(open.FileKey)!, open.ClientKey, token).ConfigureAwait(false);
                now = _Clock.GetUtcNow();
            }
        }

        // Null when a delegation has to be taken back first; nothing is recorded then.
        private async Task<NfsStateOpenResult?> TryOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, FileStateGuard? guard, CancellationToken token)
        {
            string match = FileStateSql.Match(open.FileKey);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await PostgresqlFileStateOwnerStore.EnterAsync(connection, tx, FileStateSql.Nfs, FileStateSql.LockName(Resolve(open.FileKey), match), guard, now, token).ConfigureAwait(false);
                NfsStateOpenResult result = await CheckOpenCoreAsync(connection, tx, open, match, scope, now, token).ConfigureAwait(false);
                if (WaitsForRecall(open, guard, result))
                {
                    await tx.RollbackAsync(token).ConfigureAwait(false);
                    return null;
                }
                if (result.Succeeded) await WriteOpenAsync(connection, tx, open, match, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return result;
            }
        }

        private async Task ChangeOpenAsync(string openKey, uint shareAccess, uint shareDeny, FileStateGuard? guard, CancellationToken token)
        {
            if (String.IsNullOrWhiteSpace(openKey)) throw new ArgumentException("The open key must contain a non-empty value.", nameof(openKey));
            if (shareAccess < 1U || shareAccess > 3U) throw new ArgumentOutOfRangeException(nameof(shareAccess), shareAccess, "The share access must be 1 (read), 2 (write), or 3 (both).");
            if (shareDeny > 3U) throw new ArgumentOutOfRangeException(nameof(shareDeny), shareDeny, "The share deny must be between 0 (none) and 3 (both).");
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await PostgresqlFileStateOwnerStore.EnterAsync(connection, tx, FileStateSql.Nfs, null, guard, _Clock.GetUtcNow(), token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "UPDATE fs_share_reservations s SET share_access = @a, share_deny = @d, access_read = @ar, access_write = @aw, deny_read = @dr, deny_write = @dw " +
                    "FROM fs_opens o WHERE s.open_id = o.id AND o.protocol = @p AND o.open_key = @k;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    FileStateSql.AddText(cmd, "k", openKey);
                    AddShareBits(cmd, shareAccess, shareDeny);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
        }

        private async Task DropOpenAsync(string openKey, FileStateGuard? guard, CancellationToken token)
        {
            if (String.IsNullOrWhiteSpace(openKey)) throw new ArgumentException("The open key must contain a non-empty value.", nameof(openKey));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await PostgresqlFileStateOwnerStore.EnterAsync(connection, tx, FileStateSql.Nfs, null, guard, _Clock.GetUtcNow(), token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand("DELETE FROM fs_opens WHERE protocol = @p AND open_key = @k;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    FileStateSql.AddText(cmd, "k", openKey);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
        }

        private async Task<NfsStateOpenResult> CheckOpenCoreAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, NfsStateOpen open, string match, NfsStateConflictScope scope, DateTimeOffset now, CancellationToken token)
        {
            List<NfsStateDelegation> delegations = await ReadDelegationsAsync(connection, tx, match, token).ConfigureAwait(false);
            List<NfsStateOpen> opens = await ReadOpensAsync(connection, tx, match, token).ConfigureAwait(false);
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (NfsStateDelegation d in delegations) keys.Add(d.ClientKey);
            foreach (NfsStateOpen o in opens) keys.Add(o.ClientKey);
            HashSet<string> dead = await ReadDeadClientsAsync(connection, tx, keys, now, token).ConfigureAwait(false);

            foreach (NfsStateDelegation delegation in delegations)
            {
                if (String.Equals(delegation.ClientKey, open.ClientKey, StringComparison.Ordinal)
                    || !InScope(delegation.InstanceId, open.InstanceId, scope)
                    || dead.Contains(delegation.ClientKey)
                    || !delegation.ConflictsWithOpen(open.ShareAccess, open.ShareDeny))
                {
                    continue;
                }

                await MarkRecallAsync(connection, tx, delegation, now, token).ConfigureAwait(false);
                return NfsStateOpenResult.DelegationConflict(delegation);
            }

            foreach (NfsStateOpen existing in opens)
            {
                if ((String.Equals(existing.ClientKey, open.ClientKey, StringComparison.Ordinal) && String.Equals(existing.OwnerKey, open.OwnerKey, StringComparison.Ordinal))
                    || !InScope(existing.InstanceId, open.InstanceId, scope)
                    || dead.Contains(existing.ClientKey))
                {
                    continue;
                }

                if (existing.ConflictsWith(open.ShareAccess, open.ShareDeny)) return NfsStateOpenResult.ShareConflict(existing);
            }

            FileStateObjectReference? target = Resolve(open.FileKey);
            FileShareHolder? smb = target == null ? null
                : await FileStateAcrossProtocols.FindShareAsync(connection, tx, target, FileStateSql.Smb, open.ShareAccess, open.ShareDeny, now, token).ConfigureAwait(false);
            if (smb != null) return NfsStateOpenResult.ShareConflict(SmbOpen(open.FileKey, smb));

            return NfsStateOpenResult.Allowed;
        }

        private async Task WriteOpenAsync(NpgsqlConnection connection, NpgsqlTransaction tx, NfsStateOpen open, string match, CancellationToken token)
        {
            FileStateObjectReference? target = Resolve(open.FileKey);
            long openId;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "INSERT INTO fs_opens (protocol, open_key, file_key, file_match, container_id, object_id, client_key, owner_key, instance_id, node_id, created_utc) " +
                "VALUES (@p, @k, @f, @m, @cid, @oid, @c, @o, @i, @n, @now) " +
                "ON CONFLICT (open_key) WHERE protocol = 'Nfs' DO UPDATE SET file_key = EXCLUDED.file_key, file_match = EXCLUDED.file_match, container_id = EXCLUDED.container_id, " +
                "object_id = EXCLUDED.object_id, client_key = EXCLUDED.client_key, owner_key = EXCLUDED.owner_key, instance_id = EXCLUDED.instance_id, node_id = EXCLUDED.node_id " +
                "RETURNING id;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "k", open.OpenKey);
                FileStateSql.AddText(cmd, "f", open.FileKey);
                FileStateSql.AddText(cmd, "m", match);
                FileStateSql.AddText(cmd, "cid", target?.ContainerId);
                FileStateSql.AddLong(cmd, "oid", target?.ObjectId);
                FileStateSql.AddText(cmd, "c", open.ClientKey);
                FileStateSql.AddText(cmd, "o", open.OwnerKey);
                FileStateSql.AddText(cmd, "i", open.InstanceId);
                FileStateSql.AddText(cmd, "n", NodeId);
                FileStateSql.AddTime(cmd, "now", _Clock.GetUtcNow());
                openId = Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
            }

            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "INSERT INTO fs_share_reservations (open_id, protocol, file_match, container_id, object_id, instance_id, node_id, " +
                "access_read, access_write, access_delete, deny_read, deny_write, deny_delete, share_access, share_deny) " +
                "VALUES (@id, @p, @m, @cid, @oid, @i, @n, @ar, @aw, false, @dr, @dw, false, @a, @d) " +
                "ON CONFLICT (open_id) DO UPDATE SET file_match = EXCLUDED.file_match, container_id = EXCLUDED.container_id, object_id = EXCLUDED.object_id, " +
                "instance_id = EXCLUDED.instance_id, node_id = EXCLUDED.node_id, access_read = EXCLUDED.access_read, access_write = EXCLUDED.access_write, " +
                "deny_read = EXCLUDED.deny_read, deny_write = EXCLUDED.deny_write, share_access = EXCLUDED.share_access, share_deny = EXCLUDED.share_deny;", connection, tx))
            {
                FileStateSql.AddLong(cmd, "id", openId);
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "m", match);
                FileStateSql.AddText(cmd, "cid", target?.ContainerId);
                FileStateSql.AddLong(cmd, "oid", target?.ObjectId);
                FileStateSql.AddText(cmd, "i", open.InstanceId);
                FileStateSql.AddText(cmd, "n", NodeId);
                AddShareBits(cmd, open.ShareAccess, open.ShareDeny);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        // The SMB open a refused NFS client is told of.
        internal static NfsStateOpen SmbOpen(string fileKey, FileShareHolder holder)
        {
            string client = "smb:" + (holder.ClientId.Length > 0 ? holder.ClientId : "client");
            return new NfsStateOpen(client, fileKey, client, client, FileStateSql.Smb, 1U, 3U);
        }

        private static void AddShareBits(NpgsqlCommand cmd, uint shareAccess, uint shareDeny)
        {
            cmd.Parameters.AddWithValue("a", (int)shareAccess);
            cmd.Parameters.AddWithValue("d", (int)shareDeny);
            cmd.Parameters.AddWithValue("ar", (shareAccess & 1U) != 0U);
            cmd.Parameters.AddWithValue("aw", (shareAccess & 2U) != 0U);
            cmd.Parameters.AddWithValue("dr", (shareDeny & 1U) != 0U);
            cmd.Parameters.AddWithValue("dw", (shareDeny & 2U) != 0U);
        }

        private static async Task MarkRecallAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, NfsStateDelegation delegation, DateTimeOffset now, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "WITH asked AS (UPDATE fs_caching_grants SET recall_requested_utc = @now WHERE protocol = @p AND open_id IS NULL AND grant_key = @k AND recall_requested_utc IS NULL RETURNING instance_id) " +
                "SELECT pg_notify(@ch, 'r|' || instance_id) FROM asked;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "k", delegation.DelegationKey);
                FileStateSql.AddText(cmd, "ch", FileStateSql.Channel);
                FileStateSql.AddTime(cmd, "now", now);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private static bool IsForeign(string clientKey, NfsStateDelegation delegation, HashSet<string> dead)
        {
            return !String.Equals(clientKey, delegation.ClientKey, StringComparison.Ordinal)
                && !dead.Contains(clientKey);
        }

        private static async Task<List<NfsStateOpen>> ReadOpensAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, string match, CancellationToken token)
        {
            List<NfsStateOpen> result = new List<NfsStateOpen>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT " + _OpenColumns + " FROM fs_opens o JOIN fs_share_reservations s ON s.open_id = o.id WHERE o.protocol = @p AND o.file_match = @m ORDER BY o.id;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "m", match);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        result.Add(new NfsStateOpen(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), (uint)reader.GetInt32(5), (uint)reader.GetInt32(6)));
                    }
                }
            }
            return result;
        }

        private async Task<List<NfsStateDelegation>> ReadDelegationsAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, string match, CancellationToken token)
        {
            List<NfsStateDelegation> result = new List<NfsStateDelegation>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT " + _DelegationColumns + " FROM fs_caching_grants g WHERE g.protocol = @p AND g.open_id IS NULL AND g.file_match = @m " +
                "AND (g.recall_requested_utc IS NULL OR g.recall_requested_utc > @stale OR g.instance_id LIKE '%" + NfsCachingGrantHolder.NotRecalledSuffix + "') ORDER BY g.id;", connection, tx))
            {
                FileStateSql.AddTime(cmd, "stale", StaleBefore(_Clock.GetUtcNow()));
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "m", match);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) result.Add(ReadDelegation(reader));
                }
            }
            return result;
        }

        private static NfsStateDelegation ReadDelegation(NpgsqlDataReader reader)
        {
            NfsDelegationKind kind = String.Equals(reader.GetString(4), FileCachingGrantKindEnum.WriteDelegation.ToString(), StringComparison.Ordinal) ? NfsDelegationKind.Write : NfsDelegationKind.Read;
            return new NfsStateDelegation(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), kind);
        }

        #endregion
    }
}
