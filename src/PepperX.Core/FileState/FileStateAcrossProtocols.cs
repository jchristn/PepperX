namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using OpenNFS.Server;
    using OpenNFS.Server.State;

    /// <summary>
    /// What NFS state means to SMB and the other way round, for one object: byte-range locks conflict across the protocols, and so
    /// do share modes. The caller of a check that decides a grant holds the object's lock (<see cref="FileStateSql.LockName"/>).
    /// </summary>
    internal static class FileStateAcrossProtocols
    {
        #region Private-Members

        private const int _ReleaseAttempts = 32;

        #endregion

        #region Internal-Members

        /// <summary>
        /// Prefix of the owner of an SMB lock that stands for a lock of another protocol. SMB open IDs are the server's own and never
        /// start with it.
        /// </summary>
        internal const string ForeignPrefix = "nfs:";

        #endregion

        #region Private-Members

        private const string _SmbHolder = "smb";

        // An NFS client whose lease ended holds nothing, unless its instance failed first: then its state is held for reclaim.
        internal const string LiveNfsClient =
            "NOT EXISTS (SELECT 1 FROM fs_clients c LEFT JOIN fs_state_instances i ON i.protocol = 'Nfs' AND i.instance_id = c.instance_id " +
            "WHERE c.client_key = {0}.client_key AND c.expires_utc IS NOT NULL AND c.expires_utc <= @now " +
            "AND NOT " + FileStateSql.HeldByInstance + ")";

        private const string _LiveSmbInstance =
            "EXISTS (SELECT 1 FROM fs_state_instances i WHERE i.protocol = 'Smb' AND i.instance_id = {0}.instance_id AND i.expires_utc > @now)";

        // What keeps a file from being delegated: SMB clients that write it or lock its bytes, or cache writes, and for a write delegation
        // any that has it open; a delegation that is being taken back; and a grace period, in which a client may reclaim a delegation of
        // a file that has changed since.
        private static readonly string _AgainstDelegation = String.Format(System.Globalization.CultureInfo.InvariantCulture,
            "SELECT EXISTS (SELECT 1 FROM fs_share_reservations s JOIN fs_opens o ON o.id = s.open_id WHERE s.protocol = 'Smb' AND s.container_id = @cid AND s.object_id = @oid " +
            "AND (s.access_write OR s.deny_read OR (@w AND s.access_read)) AND " + _LiveSmbInstance.Replace("{0}", "o", StringComparison.Ordinal) + ") " +
            "OR EXISTS (SELECT 1 FROM fs_locks l WHERE l.protocol = 'Smb' AND l.container_id = @cid AND l.object_id = @oid AND l.exclusive AND " + _LiveSmbInstance.Replace("{0}", "l", StringComparison.Ordinal) + ") " +
            "OR EXISTS (SELECT 1 FROM fs_caching_grants g WHERE g.container_id = @cid AND g.object_id = @oid AND ((g.protocol = 'Nfs' AND g.recall_requested_utc IS NOT NULL) " +
            "OR (g.protocol = 'Smb' AND ((g.lease_state & {0}) <> 0 OR g.oplock_level IN ({1}, {2})) AND " + _LiveSmbInstance.Replace("{0}", "g", StringComparison.Ordinal) + "))) " +
            "OR EXISTS (SELECT 1 FROM fs_grace p WHERE p.protocol = 'Nfs' AND p.ends_utc > @now);",
            (int)Smb2LeaseState.WriteCaching, (int)Smb2OplockLevel.Exclusive, (int)Smb2OplockLevel.Batch);

        private static readonly string _NfsLocks =
            "SELECT l.id, l.range_offset, l.first_byte, l.last_byte, l.exclusive FROM fs_locks l WHERE l.protocol = 'Nfs' AND l.container_id = @cid AND l.object_id = @oid AND " +
            String.Format(System.Globalization.CultureInfo.InvariantCulture, LiveNfsClient, "l") +
            " UNION ALL SELECT -r.id, r.first_byte, r.first_byte, r.last_byte, r.exclusive FROM fs_reclaims r WHERE r.protocol = 'Nfs' AND r.kind = 'LockRange' " +
            "AND r.container_id = @cid AND r.object_id = @oid AND EXISTS (SELECT 1 FROM fs_grace g WHERE g.protocol = 'Nfs' AND g.ends_utc > @now)";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether a lock stands for one of another protocol.
        /// </summary>
        /// <param name="held">Lock.</param>
        /// <returns>True when it does.</returns>
        internal static bool IsForeign(OpenCifsSharedByteRangeLock held)
        {
            return held.OwnerOpenId.StartsWith(ForeignPrefix, StringComparison.Ordinal);
        }

        /// <summary>
        /// A state without the locks that stand for those of another protocol.
        /// </summary>
        /// <param name="state">State.</param>
        /// <returns>The same object when it has none.</returns>
        internal static OpenCifsSharedFileState WithoutForeign(OpenCifsSharedFileState state)
        {
            bool any = false;
            foreach (OpenCifsSharedByteRangeLock held in state.Locks) any |= IsForeign(held);
            if (!any) return state;
            List<OpenCifsSharedByteRangeLock> own = new List<OpenCifsSharedByteRangeLock>();
            foreach (OpenCifsSharedByteRangeLock held in state.Locks)
            {
                if (!IsForeign(held)) own.Add(held);
            }
            return state.WithLocks(own);
        }

        /// <summary>
        /// A state with locks of another protocol added.
        /// </summary>
        /// <param name="state">State.</param>
        /// <param name="foreign">Locks of the other protocol.</param>
        /// <returns>The same object when there are none.</returns>
        internal static OpenCifsSharedFileState WithForeign(OpenCifsSharedFileState state, List<OpenCifsSharedByteRangeLock> foreign)
        {
            if (foreign.Count == 0) return state;
            List<OpenCifsSharedByteRangeLock> all = new List<OpenCifsSharedByteRangeLock>(state.Locks);
            all.AddRange(foreign);
            return state.WithLocks(all);
        }

        /// <summary>
        /// An SMB lock that stands for NFS bytes.
        /// </summary>
        /// <param name="id">Identity of the lock.</param>
        /// <param name="first">First byte.</param>
        /// <param name="last">Last byte.</param>
        /// <param name="exclusive">Exclusive.</param>
        /// <returns>Lock.</returns>
        internal static OpenCifsSharedByteRangeLock Foreign(string id, ulong first, ulong last, bool exclusive)
        {
            // The whole range of 64-bit offsets has no length in 64 bits; one byte less covers every offset a file can have.
            ulong length = last - first == UInt64.MaxValue ? UInt64.MaxValue : last - first + 1UL;
            return new OpenCifsSharedByteRangeLock(ForeignPrefix + id, first, length, exclusive);
        }

        /// <summary>
        /// An NFS lock that stands for an SMB one, as the holder a refused client is told of.
        /// </summary>
        /// <param name="fileKey">NFS key of the file.</param>
        /// <param name="openId">SMB open.</param>
        /// <param name="instanceId">SMB instance.</param>
        /// <param name="first">First byte.</param>
        /// <param name="last">Last byte.</param>
        /// <param name="exclusive">Exclusive.</param>
        /// <returns>Lock.</returns>
        internal static NfsStateLock SmbHolder(string fileKey, string openId, string instanceId, ulong first, ulong last, bool exclusive)
        {
            NfsLockOwner owner = new NfsLockOwner(_SmbHolder, Encoding.UTF8.GetBytes(_SmbHolder), 0);
            ulong length = last == UInt64.MaxValue ? 0UL : last - first + 1UL;
            return new NfsStateLock(fileKey, _SmbHolder + ":" + openId, String.IsNullOrEmpty(instanceId) ? _SmbHolder : instanceId, owner, new NfsLockRange(first, length), exclusive);
        }

        /// <summary>
        /// The SMB lock that conflicts with an NFS one.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="tx">Transaction, or null.</param>
        /// <param name="target">The object.</param>
        /// <param name="wanted">The NFS lock.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The holder, or null.</returns>
        internal static async Task<NfsStateLock?> FindSmbLockAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, FileStateObjectReference target, NfsStateLock wanted, DateTimeOffset now, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT l.owner_key, l.instance_id, l.first_byte, l.last_byte, l.exclusive FROM fs_locks l WHERE l.protocol = 'Smb' AND l.container_id = @cid AND l.object_id = @oid " +
                "AND l.range_length > 0 AND (l.exclusive OR @x) AND l.first_byte <= @last AND l.last_byte >= @first AND " +
                String.Format(System.Globalization.CultureInfo.InvariantCulture, _LiveSmbInstance, "l") + " LIMIT 1;", connection, tx))
            {
                AddTarget(cmd, target, now);
                cmd.Parameters.AddWithValue("x", wanted.Exclusive);
                FileStateSql.AddUnsigned(cmd, "first", wanted.FirstByte);
                FileStateSql.AddUnsigned(cmd, "last", wanted.LastByte);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return SmbHolder(wanted.FileKey, reader.GetString(0), reader.GetString(1), FileStateSql.ReadUnsigned(reader, 2), FileStateSql.ReadUnsigned(reader, 3), reader.GetBoolean(4));
                }
            }
        }

        /// <summary>
        /// The NFS locks on an object, as SMB sees them; in a grace period also those that may be reclaimed.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="tx">Transaction, or null.</param>
        /// <param name="target">The object.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Locks.</returns>
        internal static async Task<List<OpenCifsSharedByteRangeLock>> ReadNfsLocksAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, FileStateObjectReference target, DateTimeOffset now, CancellationToken token)
        {
            List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(_NfsLocks + ";", connection, tx))
            {
                AddTarget(cmd, target, now);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        locks.Add(Foreign(reader.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                            FileStateSql.ReadUnsigned(reader, 2), FileStateSql.ReadUnsigned(reader, 3), reader.GetBoolean(4)));
                    }
                }
            }
            return locks;
        }

        /// <summary>
        /// The open of the other protocol whose share modes do not allow a new open, or that uses the file in a way the new open does
        /// not share. Opens for attributes only take no part.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="tx">Transaction, or null.</param>
        /// <param name="target">The object.</param>
        /// <param name="other">The other protocol: Nfs or Smb.</param>
        /// <param name="access">What the new open does: 1 read, 2 write, 4 delete.</param>
        /// <param name="deny">What the new open does not let others do, in the same bits.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The holder, or null.</returns>
        internal static async Task<FileShareHolder?> FindShareAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, FileStateObjectReference target, string other, uint access, uint deny, DateTimeOffset now, CancellationToken token)
        {
            if (access == 0U) return null;
            bool nfs = String.Equals(other, FileStateSql.Nfs, StringComparison.Ordinal);
            string live = String.Format(System.Globalization.CultureInfo.InvariantCulture, nfs ? LiveNfsClient : _LiveSmbInstance, "o");
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT COALESCE(o.client_key, '') FROM fs_share_reservations s JOIN fs_opens o ON o.id = s.open_id WHERE s.protocol = @p AND s.container_id = @cid AND s.object_id = @oid " +
                "AND (s.access_read OR s.access_write OR s.access_delete) AND " +
                "((@ar AND s.deny_read) OR (@aw AND s.deny_write) OR (@ad AND s.deny_delete) OR (@dr AND s.access_read) OR (@dw AND s.access_write) OR (@dd AND s.access_delete)) AND " + live + " LIMIT 1;", connection, tx))
            {
                AddTarget(cmd, target, now);
                FileStateSql.AddText(cmd, "p", other);
                cmd.Parameters.AddWithValue("ar", (access & 1U) != 0U);
                cmd.Parameters.AddWithValue("aw", (access & 2U) != 0U);
                cmd.Parameters.AddWithValue("ad", (access & 4U) != 0U);
                cmd.Parameters.AddWithValue("dr", (deny & 1U) != 0U);
                cmd.Parameters.AddWithValue("dw", (deny & 2U) != 0U);
                cmd.Parameters.AddWithValue("dd", (deny & 4U) != 0U);
                object? holder = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return holder == null ? null : new FileShareHolder(other, (string)holder);
            }
        }

        /// <summary>
        /// Whether something other than an NFS open, lock, or delegation keeps a file from being delegated.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="tx">Transaction that holds the file's lock.</param>
        /// <param name="target">File.</param>
        /// <param name="write">A write delegation.</param>
        /// <param name="now">The time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if so.</returns>
        internal static async Task<bool> ForbidsDelegationAsync(NpgsqlConnection connection, NpgsqlTransaction tx, FileStateObjectReference target, bool write, DateTimeOffset now, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(_AgainstDelegation, connection, tx))
            {
                AddTarget(cmd, target, now);
                cmd.Parameters.AddWithValue("w", write);
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <summary>
        /// Whether a client has a delegation of a file that it can be asked to return.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="tx">Transaction that holds the file's lock.</param>
        /// <param name="target">File.</param>
        /// <param name="client">Client whose delegations do not count, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if so.</returns>
        internal static async Task<bool> IsDelegatedAsync(NpgsqlConnection connection, NpgsqlTransaction tx, FileStateObjectReference target, string? client, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM fs_caching_grants g WHERE g.protocol = 'Nfs' AND g.container_id = @cid AND g.object_id = @oid AND g.client_key IS DISTINCT FROM @c AND g.instance_id NOT LIKE '%" + NfsCachingGrantHolder.NotRecalledSuffix + "');", connection, tx))
            {
                FileStateSql.AddText(cmd, "cid", target.ContainerId);
                FileStateSql.AddLong(cmd, "oid", target.ObjectId);
                FileStateSql.AddText(cmd, "c", client);
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <summary>
        /// Whether a change of a file's SMB state adds something a delegation is in the way of: an open that writes or lets nobody else
        /// read, write caching, or an exclusive lock. An NFS client with a delegation would not hear of them.
        /// </summary>
        /// <param name="expected">State before.</param>
        /// <param name="replacement">State after.</param>
        /// <returns>True if so.</returns>
        internal static bool AddsWriter(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement)
        {
            foreach (OpenCifsSharedOpen open in replacement.Opens)
            {
                if (open.IsDirectory) continue;
                OpenCifsSharedOpen? before = expected.FindOpen(open.OpenId);
                if (before == null && (open.HasWriteAccess || DeniesRead(open))) return true;
                if ((open.EffectiveCaching & Smb2LeaseState.WriteCaching) != 0 && (before == null || (before.EffectiveCaching & Smb2LeaseState.WriteCaching) == 0)) return true;
            }
            List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>();
            Added(expected, replacement, locks, new List<OpenCifsSharedOpen>());
            return locks.Exists(held => held.IsExclusive);
        }

        /// <summary>
        /// Whether the SMB state of a file keeps it from being delegated, as in <see cref="ForbidsDelegationAsync"/>.
        /// </summary>
        /// <param name="state">State of live instances.</param>
        /// <param name="write">A write delegation.</param>
        /// <returns>True if so.</returns>
        internal static bool ForbidsDelegation(OpenCifsSharedFileState state, bool write)
        {
            foreach (OpenCifsSharedOpen open in state.Opens)
            {
                if (open.HasWriteAccess || DeniesRead(open) || (write && open.HasReadAccess) || (open.EffectiveCaching & Smb2LeaseState.WriteCaching) != 0) return true;
            }
            foreach (OpenCifsSharedByteRangeLock held in state.Locks)
            {
                if (held.IsExclusive && !IsForeign(held)) return true;
            }
            return false;
        }

        /// <summary>
        /// What an SMB open does, as access bits: 1 read, 2 write, 4 delete.
        /// </summary>
        /// <param name="open">Open.</param>
        /// <returns>Bits.</returns>
        internal static uint AccessOf(OpenCifsSharedOpen open)
        {
            return (open.HasReadAccess ? 1U : 0U) | (open.HasWriteAccess ? 2U : 0U) | (open.HasDeleteAccess ? 4U : 0U);
        }

        /// <summary>
        /// The locks and opens a replacement adds.
        /// </summary>
        /// <param name="expected">State before.</param>
        /// <param name="replacement">State after.</param>
        /// <param name="locks">Added locks.</param>
        /// <param name="opens">Added opens.</param>
        internal static void Added(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, List<OpenCifsSharedByteRangeLock> locks, List<OpenCifsSharedOpen> opens)
        {
            if (!ReferenceEquals(expected.Locks, replacement.Locks))
            {
                foreach (OpenCifsSharedByteRangeLock held in replacement.Locks)
                {
                    bool before = false;
                    foreach (OpenCifsSharedByteRangeLock known in expected.Locks) before |= ReferenceEquals(known, held);
                    if (!before && !IsForeign(held)) locks.Add(held);
                }
            }
            foreach (OpenCifsSharedOpen open in replacement.Opens)
            {
                if (!open.IsDirectory && expected.FindOpen(open.OpenId) == null) opens.Add(open);
            }
        }

        /// <summary>
        /// Whether any added lock conflicts with one of the other protocol.
        /// </summary>
        /// <param name="added">Added locks.</param>
        /// <param name="foreign">Locks of the other protocol.</param>
        /// <returns>True when one does.</returns>
        internal static bool Conflicts(List<OpenCifsSharedByteRangeLock> added, List<OpenCifsSharedByteRangeLock> foreign)
        {
            foreach (OpenCifsSharedByteRangeLock held in added)
            {
                if (OpenCifsSharedByteRangeLock.Conflicts(foreign, held.Offset, held.Length, held.IsExclusive, lockIntent: true, held.OwnerOpenId)) return true;
            }
            return false;
        }

        #endregion

        #region Private-Methods

        private static void AddTarget(NpgsqlCommand cmd, FileStateObjectReference target, DateTimeOffset now)
        {
            FileStateSql.AddText(cmd, "cid", target.ContainerId);
            FileStateSql.AddLong(cmd, "oid", target.ObjectId);
            FileStateSql.AddTime(cmd, "now", now);
        }

        /// <summary>
        /// Remove the locks taken through an SMB open from a store's state of the file.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="file">File.</param>
        /// <param name="openId">Open.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when other changes of the file kept coming first.</returns>
        internal static async Task<bool> ReleaseSmbLocksAsync(IOpenCifsSharedStateStore store, OpenCifsSharedFileKey file, string openId, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentException.ThrowIfNullOrEmpty(openId);
            for (int attempt = 0; attempt < _ReleaseAttempts; attempt++)
            {
                OpenCifsSharedFileState state = await store.GetFileStateAsync(file, token).ConfigureAwait(false);
                List<OpenCifsSharedByteRangeLock> kept = new List<OpenCifsSharedByteRangeLock>();
                foreach (OpenCifsSharedByteRangeLock held in state.Locks)
                {
                    if (!String.Equals(held.OwnerOpenId, openId, StringComparison.Ordinal)) kept.Add(held);
                }
                if (kept.Count == state.Locks.Count) return true;
                if (await store.TryReplaceFileStateAsync(state, new OpenCifsSharedFileState(state.Key, state.Version, state.Opens, kept, state.IsDeletePending), token).ConfigureAwait(false)) return true;
            }
            return false;
        }

        // An open that only reads or changes attributes shares everything.
        private static bool DeniesRead(OpenCifsSharedOpen open)
        {
            return AccessOf(open) != 0U && (open.ShareAccess & 1U) == 0U;
        }

        #endregion
    }
}
