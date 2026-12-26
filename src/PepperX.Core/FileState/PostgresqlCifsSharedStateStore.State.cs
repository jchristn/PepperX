namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.Enums;

    /// <summary>
    /// Reading and writing one SMB file's state.
    /// </summary>
    /// <remarks>
    /// <para>
    /// OpenCIFS calls the store several times for each request and compares what it gets back with what it wrote: a LOCK of
    /// several ranges that fails is undone by removing the very lock objects it added from the state it reads back. So the store
    /// remembers the state of each file this controller has open, and hands out the same objects while the stored version has not
    /// changed. When another controller changed the file, the rows read are matched to the remembered locks by value.
    /// </para>
    /// <para>
    /// The remembered state is never used without asking PostgreSQL for the version first; a version comes from one sequence and
    /// names one state of one file. Every read is one round trip, and a replace is three.
    /// </para>
    /// </remarks>
    public sealed partial class PostgresqlCifsSharedStateStore
    {
        #region Private-Members

        private const int _GateCount = 1024;
        private const int _SnapshotReads = 4;

        private const string _OpenColumns =
            "o.open_key, o.instance_id, o.desired_access, s.share_access, o.is_directory, o.client_key, o.is_detached, " +
            "g.oplock_level, g.lease_key, g.lease_state, g.is_breaking, (i.instance_id IS NOT NULL AND i.expires_utc > @now), o.created_utc, o.client_name";

        private const string _SelectVersion = "SELECT version, is_delete_pending, delete_by FROM fs_smb_files WHERE volume_id = @v AND file_id = @f";

        private const string _SelectOpens =
            "SELECT " + _OpenColumns + " FROM fs_opens o LEFT JOIN fs_share_reservations s ON s.open_id = o.id LEFT JOIN fs_caching_grants g ON g.open_id = o.id " +
            "LEFT JOIN fs_state_instances i ON i.protocol = @p AND i.instance_id = o.instance_id WHERE o.protocol = @p AND o.file_match = @m ORDER BY o.ordinal, o.id";

        private const string _SelectLocks =
            "SELECT owner_key, range_offset, range_length, exclusive, created_utc FROM fs_locks WHERE protocol = @p AND file_match = @m ORDER BY ordinal, id";

        // What a rewrite of the rows carries over.
        private const string _SelectHeldOpens = "SELECT open_key, created_utc, client_name FROM fs_opens WHERE protocol = @p AND file_match = @m";

        // Whether NFS clients hold locks on the object, or may reclaim some.
        private const string _SelectForeign =
            "(EXISTS (SELECT 1 FROM fs_locks n WHERE n.protocol = 'Nfs' AND n.container_id = @cid AND n.object_id = @oid) OR " +
            "EXISTS (SELECT 1 FROM fs_grace g JOIN fs_reclaims r ON r.protocol = g.protocol WHERE g.protocol = 'Nfs' AND g.ends_utc > @now AND r.container_id = @cid AND r.object_id = @oid))";

        // The file's version, and whether an instance that has it open let its lease lapse.
        private const string _SelectCurrent =
            "SELECT f.version, EXISTS (SELECT 1 FROM fs_opens o WHERE o.protocol = @p AND o.file_match = @m AND NOT EXISTS " +
            "(SELECT 1 FROM fs_state_instances i WHERE i.protocol = @p AND i.instance_id = o.instance_id AND i.expires_utc > @now)), " + _SelectForeign +
            " FROM fs_smb_files f WHERE f.volume_id = @v AND f.file_id = @f";

        private readonly ConcurrentDictionary<string, OpenCifsSharedFileState> _Known = new ConcurrentDictionary<string, OpenCifsSharedFileState>(StringComparer.Ordinal);
        private readonly SemaphoreSlim[] _Gates = CreateGates();
        private readonly object _DetachedLock = new object();
        private Task _DetachedWrites = Task.CompletedTask;

        #endregion

        #region Private-Methods

        private static SemaphoreSlim[] CreateGates()
        {
            SemaphoreSlim[] gates = new SemaphoreSlim[_GateCount];
            for (int i = 0; i < gates.Length; i++) gates[i] = new SemaphoreSlim(1, 1);
            return gates;
        }

        // Replaces of one file on this controller run one at a time; files that share a gate wait for each other.
        private SemaphoreSlim GateOf(string match)
        {
            return _Gates[(StringComparer.Ordinal.GetHashCode(match) & Int32.MaxValue) % _GateCount];
        }

        // Keep the state of a file an instance of this controller has open; forget any other.
        private void Remember(string match, OpenCifsSharedFileState state)
        {
            foreach (OpenCifsSharedOpen open in state.Opens)
            {
                if (!_Handlers.ContainsKey(open.InstanceId)) continue;
                _Known[match] = state;
                return;
            }
            _Known.TryRemove(match, out _);
        }

        // Null when the state is not the current one; else whether NFS clients hold locks on the file.
        private async Task<bool?> IsCurrentAsync(OpenCifsSharedFileKey key, string match, long version, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(_SelectCurrent))
            {
                AddFile(cmd.Parameters, key);
                AddMatch(cmd.Parameters, match);
                cmd.Parameters.Add(Time("now", _Clock.GetUtcNow()));
                AddObject(cmd.Parameters, Resolve(key));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false) || reader.GetInt64(0) != version || reader.GetBoolean(1)) return null;
                    return reader.GetBoolean(2);
                }
            }
        }

        // The live state, remembered; the caller holds the file's gate.
        private async Task<CifsStateRead> ReadLiveStateAsync(OpenCifsSharedFileKey key, string match, CancellationToken token)
        {
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                CifsStateRead? read = null;
                for (int i = 0; i < _SnapshotReads && read == null; i++) read = await TryReadStateAsync(connection, null, key, match, token).ConfigureAwait(false);
                if (read == null)
                {
                    // Written again and again while it was read: one snapshot settles it.
                    await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token).ConfigureAwait(false))
                    {
                        read = await ReadStateAsync(connection, tx, key, match, token).ConfigureAwait(false);
                        await tx.CommitAsync(token).ConfigureAwait(false);
                    }
                }
                Remember(match, read.State);
                return read;
            }
        }

        // For a caller whose transaction sees one state of the file (it holds the file's lock, or one snapshot).
        private async Task<CifsStateRead> ReadStateAsync(NpgsqlConnection connection, NpgsqlTransaction tx, OpenCifsSharedFileKey key, string match, CancellationToken token)
        {
            return await TryReadStateAsync(connection, tx, key, match, token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The state of SMB file " + match + " changed inside a transaction that locks it.");
        }

        /// <summary>
        /// Read one file's rows in one round trip; null when the file changed between the statements (the version read first and
        /// last differ). In the live state the opens of lapsed instances and their locks are left out, and a delete-pending flag
        /// whose last opens they were is cleared, as <see cref="OpenCifsSharedFileState.WithoutInstance"/> would leave it.
        /// </summary>
        private async Task<CifsStateRead?> TryReadStateAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, OpenCifsSharedFileKey key, string match, CancellationToken token)
        {
            long version = 0;
            bool deletePending = false;
            string? deleteBy = null;
            bool foreign = false;
            List<OpenCifsSharedOpen> opens = new List<OpenCifsSharedOpen>();
            List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>();
            HashSet<string> lapsed = new HashSet<string>(StringComparer.Ordinal);
            CifsHeldRows held = new CifsHeldRows();
            _Known.TryGetValue(match, out OpenCifsSharedFileState? known);
            List<OpenCifsSharedByteRangeLock>? knownLocks = known == null || known.Locks.Count == 0 ? null : new List<OpenCifsSharedByteRangeLock>(known.Locks);

            await using (NpgsqlBatch batch = new NpgsqlBatch(connection, tx))
            {
                AddFile(Add(batch, _SelectVersion), key);
                NpgsqlParameterCollection forOpens = Add(batch, _SelectOpens);
                AddMatch(forOpens, match);
                forOpens.Add(Time("now", _Clock.GetUtcNow()));
                AddMatch(Add(batch, _SelectLocks), match);
                AddFile(Add(batch, _SelectVersion), key);
                NpgsqlParameterCollection forForeign = Add(batch, "SELECT " + _SelectForeign);
                forForeign.Add(Time("now", _Clock.GetUtcNow()));
                AddObject(forForeign, Resolve(key));

                await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        version = reader.GetInt64(0);
                        deletePending = reader.GetBoolean(1);
                        deleteBy = FileStateSql.ReadNullableText(reader, 2);
                    }
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        OpenCifsSharedOpen open = ReadOpen(reader);
                        opens.Add(open);
                        if (!reader.GetBoolean(11)) lapsed.Add(open.OpenId);
                        held.Opens[open.OpenId] = new KeyValuePair<DateTimeOffset, string?>(FileStateSql.ReadTime(reader, 12), FileStateSql.ReadNullableText(reader, 13));
                    }
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        OpenCifsSharedByteRangeLock row = Same(knownLocks, reader.GetString(0), FileStateSql.ReadUnsigned(reader, 1), FileStateSql.ReadUnsigned(reader, 2), reader.GetBoolean(3));
                        locks.Add(row);
                        held.Locks[CifsHeldRows.LockKey(row.OwnerOpenId, row.Offset, row.Length, row.IsExclusive)] = FileStateSql.ReadTime(reader, 4);
                    }
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    long last = await reader.ReadAsync(token).ConfigureAwait(false) ? reader.GetInt64(0) : 0L;
                    if (last != version) return null;
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    foreign = await reader.ReadAsync(token).ConfigureAwait(false) && reader.GetBoolean(0);
                }
            }

            if (version == 0)
            {
                OpenCifsSharedFileState empty = OpenCifsSharedFileState.CreateEmpty(key, 0);
                return new CifsStateRead(empty, empty, null, foreign, held);
            }
            OpenCifsSharedFileState state = new OpenCifsSharedFileState(key, version, opens, locks, deletePending);
            if (lapsed.Count == 0) return new CifsStateRead(state, state, deleteBy, foreign, held);
            opens.RemoveAll(open => lapsed.Contains(open.OpenId));
            locks.RemoveAll(row => lapsed.Contains(row.OwnerOpenId));
            return new CifsStateRead(state, new OpenCifsSharedFileState(key, version, opens, locks, deletePending && opens.Count > 0), deleteBy, foreign, held);
        }

        // The remembered lock object of a row, taken once, or a new one.
        private static OpenCifsSharedByteRangeLock Same(List<OpenCifsSharedByteRangeLock>? known, string owner, ulong offset, ulong length, bool exclusive)
        {
            for (int i = 0; known != null && i < known.Count; i++)
            {
                OpenCifsSharedByteRangeLock held = known[i];
                if (held.Offset != offset || held.Length != length || held.IsExclusive != exclusive || !String.Equals(held.OwnerOpenId, owner, StringComparison.Ordinal)) continue;
                known.RemoveAt(i);
                return held;
            }
            return new OpenCifsSharedByteRangeLock(owner, offset, length, exclusive);
        }

        private static OpenCifsSharedOpen ReadOpen(NpgsqlDataReader reader)
        {
            string openId = reader.GetString(0);
            string instanceId = reader.GetString(1);
            uint desiredAccess = unchecked((uint)reader.GetInt64(2));
            uint shareAccess = reader.IsDBNull(3) ? 0U : (uint)reader.GetInt32(3);
            bool isDirectory = reader.GetBoolean(4);
            Guid clientGuid = reader.IsDBNull(5) ? Guid.Empty : Guid.ParseExact(reader.GetString(5), "N");
            bool isDetached = reader.GetBoolean(6);
            Smb2OplockLevel oplock = reader.IsDBNull(7) ? Smb2OplockLevel.None : (Smb2OplockLevel)(byte)reader.GetInt16(7);
            Guid? leaseKey = reader.IsDBNull(8) ? null : reader.GetGuid(8);
            Smb2LeaseState leaseState = reader.IsDBNull(9) ? Smb2LeaseState.None : (Smb2LeaseState)unchecked((uint)reader.GetInt32(9));
            bool isBreaking = !reader.IsDBNull(10) && reader.GetBoolean(10);
            return new OpenCifsSharedOpen(openId, instanceId, desiredAccess, shareAccess, isDirectory, oplock, clientGuid, leaseKey, leaseState, isBreaking, isDetached);
        }

        // Take the file's lock for the transaction, then read its version and which owners of the opens are live.
        private static async Task<long> LockAndReadVersionAsync(NpgsqlConnection connection, NpgsqlTransaction tx, OpenCifsSharedFileKey key, string lockName, IReadOnlyList<OpenCifsSharedOpen> opens, DateTimeOffset now, HashSet<string> live, CifsHeldRows held, CancellationToken token)
        {
            HashSet<string> owners = new HashSet<string>(StringComparer.Ordinal);
            foreach (OpenCifsSharedOpen open in opens) owners.Add(open.InstanceId);
            string[] ids = new string[owners.Count];
            owners.CopyTo(ids);

            await using (NpgsqlBatch batch = new NpgsqlBatch(connection, tx))
            {
                NpgsqlParameterCollection forLock = Add(batch, "SELECT pg_advisory_xact_lock(@cls, hashtext(@k))");
                forLock.AddWithValue("cls", FileStateSql.FileLockClass);
                forLock.Add(Text("k", lockName));
                AddFile(Add(batch, _SelectVersion), key);
                NpgsqlParameterCollection forLive = Add(batch, "SELECT instance_id FROM fs_state_instances WHERE protocol = @p AND instance_id = ANY(@ids) AND expires_utc > @now");
                forLive.Add(Text("p", FileStateSql.Smb));
                forLive.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = ids });
                forLive.Add(Time("now", now));
                string match = key.ToString();
                AddMatch(Add(batch, _SelectHeldOpens), match);
                AddMatch(Add(batch, _SelectLocks), match);

                await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    long version = await reader.ReadAsync(token).ConfigureAwait(false) ? reader.GetInt64(0) : 0L;
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) live.Add(reader.GetString(0));
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                        held.Opens[reader.GetString(0)] = new KeyValuePair<DateTimeOffset, string?>(FileStateSql.ReadTime(reader, 1), FileStateSql.ReadNullableText(reader, 2));
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                        held.Locks[CifsHeldRows.LockKey(reader.GetString(0), FileStateSql.ReadUnsigned(reader, 1), FileStateSql.ReadUnsigned(reader, 2), reader.GetBoolean(3))] = FileStateSql.ReadTime(reader, 4);
                    return version;
                }
            }
        }

        /// <summary>
        /// A replace that only marks opens of this controller detached (their connection was lost) or attached again. The mark is
        /// for people reading the tables: no controller decides anything by it. So a detach is answered at once, and its row
        /// follows in the background. Waiting for it kept the open out of reach of a client that reconnected in the meantime,
        /// whose durable handle was then refused. An attach still checks that the stored state is the expected one, because an
        /// open that was released must not come back. Null when the replace changes anything else.
        /// </summary>
        private async Task<bool?> TryMarkDetachedAsync(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, string match, CancellationToken token)
        {
            if (expected.IsDeletePending != replacement.IsDeletePending || !ReferenceEquals(expected.Locks, replacement.Locks) || expected.Opens.Count != replacement.Opens.Count) return null;
            List<OpenCifsSharedOpen> marked = new List<OpenCifsSharedOpen>();
            bool attaches = false;
            for (int i = 0; i < replacement.Opens.Count; i++)
            {
                OpenCifsSharedOpen before = expected.Opens[i];
                OpenCifsSharedOpen after = replacement.Opens[i];
                if (ReferenceEquals(before, after)) continue;
                if (before.IsDetached == after.IsDetached || !_Handlers.ContainsKey(after.InstanceId) || !SameButDetached(before, after)) return null;
                attaches |= !after.IsDetached;
                marked.Add(after);
            }
            if (marked.Count == 0) return null;
            if (attaches && await IsCurrentAsync(expected.Key, match, expected.Version, token).ConfigureAwait(false) == null) return false;

            if (_Known.TryGetValue(match, out OpenCifsSharedFileState? known) && known.Version == expected.Version) _Known[match] = FileStateAcrossProtocols.WithoutForeign(replacement);
            lock (_DetachedLock)
            {
                // One after another, so the last mark of an open is the one that stays.
                _DetachedWrites = WriteDetachedAsync(_DetachedWrites, match, marked);
            }
            return true;
        }

        private static bool SameButDetached(OpenCifsSharedOpen a, OpenCifsSharedOpen b)
        {
            return String.Equals(a.OpenId, b.OpenId, StringComparison.Ordinal) && String.Equals(a.InstanceId, b.InstanceId, StringComparison.Ordinal)
                && a.DesiredAccess == b.DesiredAccess && a.ShareAccess == b.ShareAccess && a.IsDirectory == b.IsDirectory && a.OplockLevel == b.OplockLevel
                && a.ClientGuid == b.ClientGuid && a.LeaseKey == b.LeaseKey && a.LeaseState == b.LeaseState && a.IsBreaking == b.IsBreaking;
        }

        private async Task WriteDetachedAsync(Task previous, string match, List<OpenCifsSharedOpen> marked)
        {
            await previous.ConfigureAwait(false);
            foreach (OpenCifsSharedOpen open in marked)
            {
                try
                {
                    await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE fs_opens SET is_detached = @d WHERE protocol = @p AND file_match = @m AND open_key = @k"))
                    {
                        cmd.Parameters.AddWithValue("d", open.IsDetached);
                        AddMatch(cmd.Parameters, match);
                        cmd.Parameters.Add(Text("k", open.OpenId));
                        await cmd.ExecuteNonQueryAsync(_Stop.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is NpgsqlException || ex is OperationCanceledException || ex is ObjectDisposedException || ex is InvalidOperationException || ex is TimeoutException)
                {
                    // Only the mark is lost.
                    _Logging?.Debug(_Header + "could not mark open " + open.OpenId + " detached=" + open.IsDetached + ": " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Replace one file's rows with <paramref name="state"/> under a new version, inside the caller's transaction (which holds
        /// the file's advisory lock), and queue the change notification. One round trip.
        /// </summary>
        /// <returns>The version written; 0 when the state is empty and the file has no rows left.</returns>
        private async Task<long> WriteStateAsync(NpgsqlConnection connection, NpgsqlTransaction tx, OpenCifsSharedFileState state, string match, string? deleteBy, CifsHeldRows held, CancellationToken token)
        {
            OpenCifsSharedFileKey key = state.Key;
            FileStateObjectReference? target = Resolve(key);
            DateTimeOffset now = _Clock.GetUtcNow();
            long version = 0;

            await using (NpgsqlBatch batch = new NpgsqlBatch(connection, tx))
            {
                if (state.IsEmpty)
                {
                    AddFile(Add(batch, "DELETE FROM fs_smb_files WHERE volume_id = @v AND file_id = @f"), key);
                }
                else
                {
                    NpgsqlParameterCollection file = Add(batch,
                        "INSERT INTO fs_smb_files (volume_id, file_id, file_match, container_id, object_id, version, is_delete_pending, delete_by, updated_utc) " +
                        "VALUES (@v, @f, @m, @cid, @oid, nextval('fs_smb_version_seq'), @dp, CASE WHEN @dp THEN @by END, @now) " +
                        "ON CONFLICT (volume_id, file_id) DO UPDATE SET version = nextval('fs_smb_version_seq'), is_delete_pending = EXCLUDED.is_delete_pending, " +
                        "delete_by = CASE WHEN NOT EXCLUDED.is_delete_pending THEN NULL WHEN fs_smb_files.is_delete_pending THEN fs_smb_files.delete_by ELSE EXCLUDED.delete_by END, " +
                        "container_id = EXCLUDED.container_id, object_id = EXCLUDED.object_id, updated_utc = EXCLUDED.updated_utc RETURNING version");
                    AddFile(file, key);
                    AddTarget(file, match, target);
                    file.AddWithValue("dp", state.IsDeletePending);
                    file.Add(Text("by", deleteBy));
                    file.Add(Time("now", now));
                }
                AddMatch(Add(batch, "DELETE FROM fs_opens WHERE protocol = @p AND file_match = @m"), match);
                AddMatch(Add(batch, "DELETE FROM fs_locks WHERE protocol = @p AND file_match = @m"), match);

                Dictionary<string, string> instanceByOpen = new Dictionary<string, string>(StringComparer.Ordinal);
                int ordinal = 0;
                foreach (OpenCifsSharedOpen open in state.Opens)
                {
                    instanceByOpen[open.OpenId] = open.InstanceId;
                    AddOpen(batch, match, target, open, ordinal++, held, now);
                }
                ordinal = 0;
                foreach (OpenCifsSharedByteRangeLock range in state.Locks)
                {
                    string? instanceId;
                    if (!instanceByOpen.TryGetValue(range.OwnerOpenId, out instanceId)) instanceId = String.Empty;
                    DateTimeOffset since = held.Locks.TryGetValue(CifsHeldRows.LockKey(range.OwnerOpenId, range.Offset, range.Length, range.IsExclusive), out DateTimeOffset taken) ? taken : now;
                    AddLock(batch, match, target, range, instanceId, ordinal++, since);
                }

                NpgsqlParameterCollection notify = Add(batch, "SELECT pg_notify(@ch, @payload)");
                notify.Add(Text("ch", FileStateSql.Channel));
                notify.Add(Text("payload", "f|" + match));

                await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!state.IsEmpty && await reader.ReadAsync(token).ConfigureAwait(false)) version = reader.GetInt64(0);
                    while (await reader.NextResultAsync(token).ConfigureAwait(false))
                    {
                        // Run every statement, so an error in any of them surfaces here.
                    }
                }
            }
            return version;
        }

        private void AddOpen(NpgsqlBatch batch, string match, FileStateObjectReference? target, OpenCifsSharedOpen open, int ordinal, CifsHeldRows held, DateTimeOffset now)
        {
            DateTimeOffset since = now;
            string? client;
            if (held.Opens.TryGetValue(open.OpenId, out KeyValuePair<DateTimeOffset, string?> row))
            {
                since = row.Key;
                client = row.Value;
            }
            else if (held.NewNames == null) client = CifsStateFlow.ClientName();
            else client = held.NewNames.TryGetValue(open.OpenId, out string? name) ? name : null;
            bool caches = open.OplockLevel != Smb2OplockLevel.None || open.LeaseKey.HasValue || open.LeaseState != Smb2LeaseState.None;
            // SMB share access names what others may do; the neutral deny bits are its complement.
            string sql =
                "WITH added AS (INSERT INTO fs_opens (protocol, open_key, file_key, file_match, container_id, object_id, client_key, owner_key, instance_id, node_id, desired_access, is_directory, is_detached, ordinal, created_utc, client_name) " +
                "VALUES (@p, @k, @m, @m, @cid, @oid, @c, NULL, @i, @n, @da, @dir, @det, @ord, @since, @who) RETURNING id)" +
                (caches
                    ? ", granted AS (INSERT INTO fs_caching_grants (protocol, grant_key, kind, file_key, file_match, container_id, object_id, open_id, client_key, instance_id, node_id, " +
                      "oplock_level, lease_key, lease_state, is_breaking, granted_utc) SELECT @p, @k, @kind, @m, @m, @cid, @oid, id, @c, @i, @n, @ol, @lk, @ls, @br, @now FROM added)"
                    : String.Empty) +
                " INSERT INTO fs_share_reservations (open_id, protocol, file_match, container_id, object_id, instance_id, node_id, " +
                "access_read, access_write, access_delete, deny_read, deny_write, deny_delete, share_access, share_deny) " +
                "SELECT id, @p, @m, @cid, @oid, @i, @n, @ar, @aw, @ad, @dr, @dw, @dd, @sa, @sd FROM added";
            NpgsqlParameterCollection parameters = Add(batch, sql);
            parameters.Add(Text("p", FileStateSql.Smb));
            parameters.Add(Text("k", open.OpenId));
            AddTarget(parameters, match, target);
            parameters.Add(Text("c", open.ClientGuid.ToString("N")));
            parameters.Add(Text("i", open.InstanceId));
            parameters.Add(Text("n", NodeId));
            parameters.Add(new NpgsqlParameter("da", NpgsqlDbType.Bigint) { Value = (long)open.DesiredAccess });
            parameters.AddWithValue("dir", open.IsDirectory);
            parameters.AddWithValue("det", open.IsDetached);
            parameters.AddWithValue("ord", ordinal);
            parameters.Add(Time("since", since));
            parameters.Add(Text("who", client));
            parameters.AddWithValue("ar", open.HasReadAccess);
            parameters.AddWithValue("aw", open.HasWriteAccess);
            parameters.AddWithValue("ad", open.HasDeleteAccess);
            parameters.AddWithValue("dr", (open.ShareAccess & 1U) == 0U);
            parameters.AddWithValue("dw", (open.ShareAccess & 2U) == 0U);
            parameters.AddWithValue("dd", (open.ShareAccess & 4U) == 0U);
            parameters.AddWithValue("sa", (int)open.ShareAccess);
            parameters.AddWithValue("sd", (int)(~open.ShareAccess & 7U));
            if (!caches) return;
            parameters.Add(Time("now", now));

            FileCachingGrantKindEnum kind = open.OplockLevel == Smb2OplockLevel.Lease || open.LeaseKey.HasValue
                ? (open.IsDirectory ? FileCachingGrantKindEnum.DirectoryLease : FileCachingGrantKindEnum.Lease)
                : FileCachingGrantKindEnum.Oplock;
            parameters.Add(Text("kind", kind.ToString()));
            parameters.AddWithValue("ol", (short)open.OplockLevel);
            parameters.Add(new NpgsqlParameter("lk", NpgsqlDbType.Uuid) { Value = open.LeaseKey.HasValue ? open.LeaseKey.Value : DBNull.Value });
            parameters.AddWithValue("ls", unchecked((int)(uint)open.LeaseState));
            parameters.AddWithValue("br", open.IsBreaking);
        }

        private static void AddLock(NpgsqlBatch batch, string match, FileStateObjectReference? target, OpenCifsSharedByteRangeLock held, string instanceId, int ordinal, DateTimeOffset now)
        {
            // An SMB range of length 0 is empty; keep first and last byte equal so range queries never treat it as the whole file.
            ulong last = held.Length == 0UL ? held.Offset : unchecked(held.Offset + held.Length - 1UL);
            if (held.Length != 0UL && last < held.Offset) last = UInt64.MaxValue;
            NpgsqlParameterCollection parameters = Add(batch,
                "INSERT INTO fs_locks (protocol, file_key, file_match, container_id, object_id, client_key, owner_key, instance_id, node_id, " +
                "first_byte, last_byte, range_offset, range_length, exclusive, ordinal, created_utc) " +
                "VALUES (@p, @m, @m, @cid, @oid, NULL, @o, @i, (SELECT COALESCE((SELECT node_id FROM fs_state_instances WHERE protocol = @p AND instance_id = @i), '')), " +
                "@fb, @lb, @ro, @rl, @x, @ord, @now)");
            parameters.Add(Text("p", FileStateSql.Smb));
            AddTarget(parameters, match, target);
            parameters.Add(Text("o", held.OwnerOpenId));
            parameters.Add(Text("i", instanceId));
            parameters.Add(Unsigned("fb", held.Offset));
            parameters.Add(Unsigned("lb", last));
            parameters.Add(Unsigned("ro", held.Offset));
            parameters.Add(Unsigned("rl", held.Length));
            parameters.AddWithValue("x", held.IsExclusive);
            parameters.AddWithValue("ord", ordinal);
            parameters.Add(Time("now", now));
        }

        private static NpgsqlParameterCollection Add(NpgsqlBatch batch, string sql)
        {
            NpgsqlBatchCommand cmd = new NpgsqlBatchCommand(sql);
            batch.BatchCommands.Add(cmd);
            return cmd.Parameters;
        }

        private static void AddFile(NpgsqlParameterCollection parameters, OpenCifsSharedFileKey key)
        {
            parameters.Add(Text("v", key.VolumeId));
            parameters.Add(new NpgsqlParameter("f", NpgsqlDbType.Bigint) { Value = unchecked((long)key.FileId) });
        }

        private static void AddMatch(NpgsqlParameterCollection parameters, string match)
        {
            parameters.Add(Text("p", FileStateSql.Smb));
            parameters.Add(Text("m", match));
        }

        private static void AddTarget(NpgsqlParameterCollection parameters, string match, FileStateObjectReference? target)
        {
            parameters.Add(Text("m", match));
            AddObject(parameters, target);
        }

        private static void AddObject(NpgsqlParameterCollection parameters, FileStateObjectReference? target)
        {
            parameters.Add(Text("cid", target?.ContainerId));
            parameters.Add(new NpgsqlParameter("oid", NpgsqlDbType.Bigint) { Value = target == null ? DBNull.Value : target.ObjectId });
        }

        private static NpgsqlParameter Text(string name, string? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };
        }

        private static NpgsqlParameter Time(string name, DateTimeOffset value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value.ToUniversalTime() };
        }

        private static NpgsqlParameter Unsigned(string name, ulong value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Numeric) { Value = (decimal)value };
        }

        #endregion
    }
}
