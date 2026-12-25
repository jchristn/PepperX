namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using SyslogLogging;

    /// <summary>
    /// <see cref="IOpenCifsSharedStateStore"/> on PostgreSQL (FILE_PROTOCOLS_PLAN.md F11, FP5.3): one versioned record per SMB
    /// file (<c>fs_smb_files</c>) with its opens (<c>fs_opens</c>), share reservations (<c>fs_share_reservations</c>), oplocks and
    /// leases (<c>fs_caching_grants</c>), and byte-range locks (<c>fs_locks</c>), replaced by compare-and-swap under the file's
    /// advisory lock; instance leases in <c>fs_state_instances</c>; break requests delivered to the owning controller through
    /// <c>fs_break_requests</c> and PostgreSQL notifications.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The opens and locks of an instance whose lease lapsed are not returned by <see cref="GetFileStateAsync"/> from the moment
    /// the lease lapses; <see cref="ExpireInstancesAsync"/> (run by every OpenCIFS instance and by the janitor) removes them.
    /// </para>
    /// <para>
    /// Thread safety: safe for concurrent use from many threads and controllers.
    /// </para>
    /// </remarks>
    public sealed partial class PostgresqlCifsSharedStateStore : IClusterCifsStateStore
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <inheritdoc />
        public string NodeId { get; }

        /// <inheritdoc />
        public Func<OpenCifsSharedFileKey, FileStateObjectReference?>? FileKeyResolver { get; set; } = DefaultResolver;

        /// <summary>
        /// How often a waiter (a blocking lock, a break requester) reads the database again when no notification arrived, in
        /// milliseconds. Notifications normally wake it at once; this bounds the delay when one is lost. 10 to 10000, default 250.
        /// </summary>
        public int PollIntervalMs
        {
            get
            {
                return _PollIntervalMs;
            }
            set
            {
                _PollIntervalMs = Math.Clamp(value, 10, 10000);
            }
        }

        #endregion

        #region Private-Members

        private readonly string _Header = "[PostgresqlCifsSharedStateStore] ";
        private const int _MaxIdentifierLength = 256;
        private static readonly TimeSpan _ListenStartTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan _ListenRetryDelay = TimeSpan.FromSeconds(1);
        private readonly NpgsqlDataSource _DataSource;
        private readonly IEventMethods _Events;
        private readonly TimeProvider _Clock;
        private readonly LoggingModule? _Logging;
        private readonly ConcurrentDictionary<string, IOpenCifsSharedStateBreakHandler> _Handlers = new ConcurrentDictionary<string, IOpenCifsSharedStateBreakHandler>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<long, TaskCompletionSource<bool>> _PendingBreaks = new ConcurrentDictionary<long, TaskCompletionSource<bool>>();
        private readonly Dictionary<string, TaskCompletionSource<bool>> _Waiters = new Dictionary<string, TaskCompletionSource<bool>>(StringComparer.Ordinal);
        private readonly object _WaitersLock = new object();
        private readonly SemaphoreSlim _ListenGate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private Task? _ListenTask;
        private int _PollIntervalMs = 250;
        private int _Disposed;

        private const string _OpenColumns =
            "o.open_key, o.instance_id, o.desired_access, s.share_access, o.is_directory, o.client_key, o.is_detached, " +
            "g.oplock_level, g.lease_key, g.lease_state, g.is_breaking, (i.instance_id IS NOT NULL AND i.expires_utc > @now)";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a PostgreSQL data source whose schema includes the file protocol state tables (migration 23).
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="events">The driver's notification methods, used to wake waiters and deliver breaks between controllers.</param>
        /// <param name="nodeId">The controller this store writes for.</param>
        /// <param name="clock">Clock for instance leases; null for the system clock.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null or empty.</exception>
        public PostgresqlCifsSharedStateStore(NpgsqlDataSource dataSource, IEventMethods events, string nodeId, TimeProvider? clock = null, LoggingModule? logging = null)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _Events = events ?? throw new ArgumentNullException(nameof(events));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            NodeId = nodeId;
            _Clock = clock ?? TimeProvider.System;
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task RegisterInstanceAsync(string instanceId, TimeSpan leaseDuration, IOpenCifsSharedStateBreakHandler breakHandler, CancellationToken cancellationToken)
        {
            ValidateIdentifier(instanceId, nameof(instanceId));
            ArgumentNullException.ThrowIfNull(breakHandler);
            if (leaseDuration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(leaseDuration), "LeaseDuration must be positive.");
            cancellationToken.ThrowIfCancellationRequested();
            await EnsureListeningAsync(cancellationToken).ConfigureAwait(false);

            // A fenced instance comes back with no state: release whatever lapsed leases still hold first.
            await ExpireInstancesAsync(cancellationToken).ConfigureAwait(false);

            DateTimeOffset now = _Clock.GetUtcNow();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO fs_state_instances (protocol, instance_id, node_id, lease_ms, registered_utc, expires_utc) VALUES (@p, @i, @n, @ms, @now, @exp) " +
                "ON CONFLICT (protocol, instance_id) DO UPDATE SET node_id = EXCLUDED.node_id, lease_ms = EXCLUDED.lease_ms, registered_utc = EXCLUDED.registered_utc, expires_utc = EXCLUDED.expires_utc;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "i", instanceId);
                FileStateSql.AddText(cmd, "n", NodeId);
                FileStateSql.AddLong(cmd, "ms", (long)leaseDuration.TotalMilliseconds);
                FileStateSql.AddTime(cmd, "now", now);
                FileStateSql.AddTime(cmd, "exp", now.Add(leaseDuration));
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            _Handlers[instanceId] = breakHandler;
            await SweepBreakRequestsAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> RenewInstanceAsync(string instanceId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(instanceId);
            cancellationToken.ThrowIfCancellationRequested();
            DateTimeOffset now = _Clock.GetUtcNow();
            int renewed;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE fs_state_instances SET expires_utc = @now + make_interval(secs => lease_ms / 1000.0) WHERE protocol = @p AND instance_id = @i AND expires_utc > @now;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "i", instanceId);
                FileStateSql.AddTime(cmd, "now", now);
                renewed = await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (renewed == 0)
            {
                // Unknown or lapsed: the instance was fenced. Release what a lapsed lease still holds.
                await ExpireInstancesAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }

            await SweepBreakRequestsAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<int> RenewNodeAsync(CancellationToken token)
        {
            DateTimeOffset now = _Clock.GetUtcNow();
            int renewed;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE fs_state_instances SET expires_utc = @now + make_interval(secs => lease_ms / 1000.0) WHERE protocol = @p AND node_id = @n AND expires_utc > @now;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "n", NodeId);
                FileStateSql.AddTime(cmd, "now", now);
                renewed = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            await SweepBreakRequestsAsync(token).ConfigureAwait(false);
            return renewed;
        }

        /// <inheritdoc />
        public async Task UnregisterInstanceAsync(string instanceId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(instanceId);
            cancellationToken.ThrowIfCancellationRequested();
            _Handlers.TryRemove(instanceId, out _);
            await ReleaseInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM fs_state_instances WHERE protocol = @p AND instance_id = @i;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "i", instanceId);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> ExpireInstancesAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DateTimeOffset now = _Clock.GetUtcNow();
            List<string> lapsed = new List<string>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT instance_id FROM fs_state_instances WHERE protocol = @p AND expires_utc <= @now ORDER BY instance_id;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddTime(cmd, "now", now);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) lapsed.Add(reader.GetString(0));
                }
            }

            List<string> expired = new List<string>();
            foreach (string instanceId in lapsed)
            {
                await ReleaseInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM fs_state_instances WHERE protocol = @p AND instance_id = @i AND expires_utc <= @now;"))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                    FileStateSql.AddText(cmd, "i", instanceId);
                    FileStateSql.AddTime(cmd, "now", now);
                    // Another controller may have expired it first; only the one that removes the row reports it.
                    if (await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0) expired.Add(instanceId);
                }
                _Handlers.TryRemove(instanceId, out _);
            }
            return expired;
        }

        /// <inheritdoc />
        public async Task<OpenCifsSharedFileState> GetFileStateAsync(OpenCifsSharedFileKey file, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(file);
            cancellationToken.ThrowIfCancellationRequested();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false))
            {
                OpenCifsSharedFileState state = await ReadStateAsync(connection, tx, file, true, cancellationToken).ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return state;
            }
        }

        /// <inheritdoc />
        public async Task<bool> TryReplaceFileStateAsync(OpenCifsSharedFileState expected, OpenCifsSharedFileState replacement, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(expected);
            ArgumentNullException.ThrowIfNull(replacement);
            if (!expected.Key.Equals(replacement.Key)) throw new ArgumentException("The expected and replacement states must describe the same file.", nameof(replacement));
            cancellationToken.ThrowIfCancellationRequested();
            string match = Match(expected.Key);
            DateTimeOffset now = _Clock.GetUtcNow();

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                await FileStateSql.LockFileAsync(connection, tx, match, cancellationToken).ConfigureAwait(false);
                long current = await ReadVersionAsync(connection, tx, expected.Key, cancellationToken).ConfigureAwait(false);
                if (current != expected.Version)
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return false;
                }

                // Opens of an instance that is not live cannot be added: a fenced instance must register again first.
                HashSet<string> live = await ReadLiveInstancesAsync(connection, tx, replacement.Opens, now, cancellationToken).ConfigureAwait(false);
                foreach (OpenCifsSharedOpen open in replacement.Opens)
                {
                    if (!live.Contains(open.InstanceId) && expected.FindOpen(open.OpenId) == null)
                        throw new InvalidOperationException("Instance '" + open.InstanceId + "' is not registered with the shared-state store or its lease expired.");
                }

                await WriteStateAsync(connection, tx, replacement, match, cancellationToken).ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            Wake(match);
            return true;
        }

        /// <inheritdoc />
        public async Task WaitForFileStateChangeAsync(OpenCifsSharedFileKey file, long version, TimeSpan maximumWait, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(file);
            if (maximumWait <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(maximumWait), "MaximumWait must be positive.");
            cancellationToken.ThrowIfCancellationRequested();
            await EnsureListeningAsync(cancellationToken).ConfigureAwait(false);

            string match = Match(file);
            DateTime deadline = DateTime.UtcNow.Add(maximumWait);
            while (true)
            {
                Task changed = Waiter(match);
                long current;
                await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
                {
                    current = await ReadVersionAsync(connection, null, file, cancellationToken).ConfigureAwait(false);
                }
                if (current != version) return;

                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) return;
                TimeSpan slice = TimeSpan.FromMilliseconds(Math.Min(_PollIntervalMs, Math.Max(1, remaining.TotalMilliseconds)));
                try
                {
                    await changed.WaitAsync(slice, cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (TimeoutException)
                {
                    // Read the version again: a notification may have been lost.
                }
            }
        }

        /// <inheritdoc />
        public async Task<int> PurgeBreakRequestsAsync(TimeSpan olderThan, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM fs_break_requests WHERE created_utc < @cutoff;"))
            {
                FileStateSql.AddTime(cmd, "cutoff", _Clock.GetUtcNow().Subtract(olderThan));
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<FileStateStatistics> ReadStatisticsAsync(CancellationToken token)
        {
            FileStateStatistics stats = new FileStateStatistics();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT (SELECT count(*) FROM fs_state_instances WHERE protocol = @p), " +
                "(SELECT count(*) FROM fs_state_instances WHERE protocol = @p AND expires_utc <= @now), " +
                "(SELECT count(*) FROM fs_opens WHERE protocol = @p), " +
                "(SELECT count(*) FROM fs_locks WHERE protocol = @p), " +
                "(SELECT count(*) FROM fs_caching_grants WHERE protocol = @p);"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddTime(cmd, "now", _Clock.GetUtcNow());
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        stats.Instances = reader.GetInt64(0);
                        stats.LapsedInstances = reader.GetInt64(1);
                        stats.Opens = reader.GetInt64(2);
                        stats.Locks = reader.GetInt64(3);
                        stats.CachingGrants = reader.GetInt64(4);
                    }
                }
            }
            return stats;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _Stop.Cancel();
            Task? listen = _ListenTask;
            if (listen != null)
            {
                try
                {
                    await listen.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Normal shutdown.
                }
            }
            foreach (TaskCompletionSource<bool> pending in _PendingBreaks.Values) pending.TrySetCanceled();
            _Stop.Dispose();
            _ListenGate.Dispose();
        }

        #endregion

        #region Private-Methods

        private static FileStateObjectReference? DefaultResolver(OpenCifsSharedFileKey key)
        {
            if (key.FileId > Int64.MaxValue) return null;
            return new FileStateObjectReference(key.VolumeId, (long)key.FileId);
        }

        private static void ValidateIdentifier(string value, string name)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(name, name + " cannot be null or whitespace.");
            if (value.Length > _MaxIdentifierLength) throw new ArgumentOutOfRangeException(name, name + " cannot be longer than " + _MaxIdentifierLength + " characters.");
        }

        private static string Match(OpenCifsSharedFileKey key)
        {
            return key.ToString();
        }

        private FileStateObjectReference? Resolve(OpenCifsSharedFileKey key)
        {
            Func<OpenCifsSharedFileKey, FileStateObjectReference?>? resolver = FileKeyResolver;
            return resolver == null ? null : resolver(key);
        }

        private static async Task<long> ReadVersionAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, OpenCifsSharedFileKey key, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT version FROM fs_smb_files WHERE volume_id = @v AND file_id = @f;", connection, tx))
            {
                FileStateSql.AddText(cmd, "v", key.VolumeId);
                FileStateSql.AddLong(cmd, "f", unchecked((long)key.FileId));
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value == null || value is DBNull ? 0L : Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
        }

        private static async Task<HashSet<string>> ReadLiveInstancesAsync(NpgsqlConnection connection, NpgsqlTransaction tx, IReadOnlyList<OpenCifsSharedOpen> opens, DateTimeOffset now, CancellationToken token)
        {
            HashSet<string> live = new HashSet<string>(StringComparer.Ordinal);
            if (opens.Count == 0) return live;
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (OpenCifsSharedOpen open in opens) ids.Add(open.InstanceId);
            string[] array = new string[ids.Count];
            ids.CopyTo(array);
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT instance_id FROM fs_state_instances WHERE protocol = @p AND instance_id = ANY(@ids) AND expires_utc > @now;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddTextArray(cmd, "ids", array);
                FileStateSql.AddTime(cmd, "now", now);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) live.Add(reader.GetString(0));
                }
            }
            return live;
        }

        /// <summary>
        /// Read one file's state. With <paramref name="liveOnly"/>, the opens of instances that are not live, and the locks those
        /// opens own, are left out, and a delete-pending flag whose last opens they were is cleared, as
        /// <see cref="OpenCifsSharedFileState.WithoutInstance"/> would leave it.
        /// </summary>
        private async Task<OpenCifsSharedFileState> ReadStateAsync(NpgsqlConnection connection, NpgsqlTransaction tx, OpenCifsSharedFileKey key, bool liveOnly, CancellationToken token)
        {
            long version;
            bool deletePending;
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT version, is_delete_pending FROM fs_smb_files WHERE volume_id = @v AND file_id = @f;", connection, tx))
            {
                FileStateSql.AddText(cmd, "v", key.VolumeId);
                FileStateSql.AddLong(cmd, "f", unchecked((long)key.FileId));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return OpenCifsSharedFileState.CreateEmpty(key, 0);
                    version = reader.GetInt64(0);
                    deletePending = reader.GetBoolean(1);
                }
            }

            string match = Match(key);
            List<OpenCifsSharedOpen> opens = new List<OpenCifsSharedOpen>();
            HashSet<string> droppedOpens = new HashSet<string>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT " + _OpenColumns + " FROM fs_opens o LEFT JOIN fs_share_reservations s ON s.open_id = o.id LEFT JOIN fs_caching_grants g ON g.open_id = o.id " +
                "LEFT JOIN fs_state_instances i ON i.protocol = @p AND i.instance_id = o.instance_id WHERE o.protocol = @p AND o.file_match = @m ORDER BY o.ordinal, o.id;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "m", match);
                FileStateSql.AddTime(cmd, "now", _Clock.GetUtcNow());
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        OpenCifsSharedOpen open = ReadOpen(reader);
                        if (liveOnly && !reader.GetBoolean(11)) droppedOpens.Add(open.OpenId);
                        else opens.Add(open);
                    }
                }
            }

            List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT owner_key, range_offset, range_length, exclusive FROM fs_locks WHERE protocol = @p AND file_match = @m ORDER BY ordinal, id;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "m", match);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        string owner = reader.GetString(0);
                        if (droppedOpens.Contains(owner)) continue;
                        locks.Add(new OpenCifsSharedByteRangeLock(owner, FileStateSql.ReadUnsigned(reader, 1), FileStateSql.ReadUnsigned(reader, 2), reader.GetBoolean(3)));
                    }
                }
            }

            if (droppedOpens.Count > 0 && opens.Count == 0) deletePending = false;
            return new OpenCifsSharedFileState(key, version, opens, locks, deletePending);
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

        /// <summary>
        /// Replace one file's rows with <paramref name="state"/> under a new version, inside the caller's transaction (which holds
        /// the file's advisory lock), and queue the change notification.
        /// </summary>
        private async Task WriteStateAsync(NpgsqlConnection connection, NpgsqlTransaction tx, OpenCifsSharedFileState state, string match, CancellationToken token)
        {
            OpenCifsSharedFileKey key = state.Key;
            FileStateObjectReference? target = Resolve(key);
            DateTimeOffset now = _Clock.GetUtcNow();

            await using (NpgsqlCommand cmd = new NpgsqlCommand("DELETE FROM fs_opens WHERE protocol = @p AND file_match = @m; DELETE FROM fs_locks WHERE protocol = @p AND file_match = @m;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "m", match);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            if (state.IsEmpty)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand("DELETE FROM fs_smb_files WHERE volume_id = @v AND file_id = @f;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "v", key.VolumeId);
                    FileStateSql.AddLong(cmd, "f", unchecked((long)key.FileId));
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            else
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "INSERT INTO fs_smb_files (volume_id, file_id, file_match, container_id, object_id, version, is_delete_pending, updated_utc) " +
                    "VALUES (@v, @f, @m, @cid, @oid, nextval('fs_smb_version_seq'), @dp, @now) " +
                    "ON CONFLICT (volume_id, file_id) DO UPDATE SET version = nextval('fs_smb_version_seq'), is_delete_pending = EXCLUDED.is_delete_pending, " +
                    "container_id = EXCLUDED.container_id, object_id = EXCLUDED.object_id, updated_utc = EXCLUDED.updated_utc;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "v", key.VolumeId);
                    FileStateSql.AddLong(cmd, "f", unchecked((long)key.FileId));
                    FileStateSql.AddText(cmd, "m", match);
                    FileStateSql.AddText(cmd, "cid", target?.ContainerId);
                    FileStateSql.AddLong(cmd, "oid", target?.ObjectId);
                    cmd.Parameters.AddWithValue("dp", state.IsDeletePending);
                    FileStateSql.AddTime(cmd, "now", now);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                Dictionary<string, string> instanceByOpen = new Dictionary<string, string>(StringComparer.Ordinal);
                int ordinal = 0;
                foreach (OpenCifsSharedOpen open in state.Opens)
                {
                    instanceByOpen[open.OpenId] = open.InstanceId;
                    await InsertOpenAsync(connection, tx, key, match, target, open, ordinal++, now, token).ConfigureAwait(false);
                }

                ordinal = 0;
                foreach (OpenCifsSharedByteRangeLock held in state.Locks)
                {
                    string? instanceId;
                    if (!instanceByOpen.TryGetValue(held.OwnerOpenId, out instanceId)) instanceId = String.Empty;
                    await InsertLockAsync(connection, tx, key, match, target, held, instanceId, ordinal++, now, token).ConfigureAwait(false);
                }
            }

            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pg_notify(@ch, @payload);", connection, tx))
            {
                FileStateSql.AddText(cmd, "ch", FileStateSql.Channel);
                FileStateSql.AddText(cmd, "payload", "f|" + match);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private async Task InsertOpenAsync(NpgsqlConnection connection, NpgsqlTransaction tx, OpenCifsSharedFileKey key, string match, FileStateObjectReference? target, OpenCifsSharedOpen open, int ordinal, DateTimeOffset now, CancellationToken token)
        {
            long openId;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "INSERT INTO fs_opens (protocol, open_key, file_key, file_match, container_id, object_id, client_key, owner_key, instance_id, node_id, desired_access, is_directory, is_detached, ordinal, created_utc) " +
                "VALUES (@p, @k, @f, @m, @cid, @oid, @c, NULL, @i, @n, @da, @dir, @det, @ord, @now) RETURNING id;", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "k", open.OpenId);
                FileStateSql.AddText(cmd, "f", match);
                FileStateSql.AddText(cmd, "m", match);
                FileStateSql.AddText(cmd, "cid", target?.ContainerId);
                FileStateSql.AddLong(cmd, "oid", target?.ObjectId);
                FileStateSql.AddText(cmd, "c", open.ClientGuid.ToString("N"));
                FileStateSql.AddText(cmd, "i", open.InstanceId);
                FileStateSql.AddText(cmd, "n", NodeId);
                FileStateSql.AddLong(cmd, "da", open.DesiredAccess);
                cmd.Parameters.AddWithValue("dir", open.IsDirectory);
                cmd.Parameters.AddWithValue("det", open.IsDetached);
                cmd.Parameters.AddWithValue("ord", ordinal);
                FileStateSql.AddTime(cmd, "now", now);
                openId = Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            // SMB share access names what others may do; the neutral deny bits are its complement.
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "INSERT INTO fs_share_reservations (open_id, protocol, file_match, container_id, object_id, instance_id, node_id, " +
                "access_read, access_write, access_delete, deny_read, deny_write, deny_delete, share_access, share_deny) " +
                "VALUES (@id, @p, @m, @cid, @oid, @i, @n, @ar, @aw, @ad, @dr, @dw, @dd, @sa, @sd);", connection, tx))
            {
                FileStateSql.AddLong(cmd, "id", openId);
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "m", match);
                FileStateSql.AddText(cmd, "cid", target?.ContainerId);
                FileStateSql.AddLong(cmd, "oid", target?.ObjectId);
                FileStateSql.AddText(cmd, "i", open.InstanceId);
                FileStateSql.AddText(cmd, "n", NodeId);
                cmd.Parameters.AddWithValue("ar", open.HasReadAccess);
                cmd.Parameters.AddWithValue("aw", open.HasWriteAccess);
                cmd.Parameters.AddWithValue("ad", open.HasDeleteAccess);
                cmd.Parameters.AddWithValue("dr", (open.ShareAccess & 1U) == 0U);
                cmd.Parameters.AddWithValue("dw", (open.ShareAccess & 2U) == 0U);
                cmd.Parameters.AddWithValue("dd", (open.ShareAccess & 4U) == 0U);
                cmd.Parameters.AddWithValue("sa", (int)open.ShareAccess);
                cmd.Parameters.AddWithValue("sd", (int)(~open.ShareAccess & 7U));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            if (open.OplockLevel == Smb2OplockLevel.None && !open.LeaseKey.HasValue && open.LeaseState == Smb2LeaseState.None) return;

            FileCachingGrantKindEnum kind = open.OplockLevel == Smb2OplockLevel.Lease || open.LeaseKey.HasValue
                ? (open.IsDirectory ? FileCachingGrantKindEnum.DirectoryLease : FileCachingGrantKindEnum.Lease)
                : FileCachingGrantKindEnum.Oplock;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "INSERT INTO fs_caching_grants (protocol, grant_key, kind, file_key, file_match, container_id, object_id, open_id, client_key, instance_id, node_id, " +
                "oplock_level, lease_key, lease_state, is_breaking, granted_utc) VALUES (@p, @k, @kind, @f, @m, @cid, @oid, @oid2, @c, @i, @n, @ol, @lk, @ls, @br, @now);", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "k", open.OpenId);
                FileStateSql.AddText(cmd, "kind", kind.ToString());
                FileStateSql.AddText(cmd, "f", match);
                FileStateSql.AddText(cmd, "m", match);
                FileStateSql.AddText(cmd, "cid", target?.ContainerId);
                FileStateSql.AddLong(cmd, "oid", target?.ObjectId);
                FileStateSql.AddLong(cmd, "oid2", openId);
                FileStateSql.AddText(cmd, "c", open.ClientGuid.ToString("N"));
                FileStateSql.AddText(cmd, "i", open.InstanceId);
                FileStateSql.AddText(cmd, "n", NodeId);
                cmd.Parameters.AddWithValue("ol", (short)open.OplockLevel);
                cmd.Parameters.Add(new NpgsqlParameter("lk", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = open.LeaseKey.HasValue ? open.LeaseKey.Value : DBNull.Value });
                cmd.Parameters.AddWithValue("ls", unchecked((int)(uint)open.LeaseState));
                cmd.Parameters.AddWithValue("br", open.IsBreaking);
                FileStateSql.AddTime(cmd, "now", now);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private static async Task InsertLockAsync(NpgsqlConnection connection, NpgsqlTransaction tx, OpenCifsSharedFileKey key, string match, FileStateObjectReference? target, OpenCifsSharedByteRangeLock held, string instanceId, int ordinal, DateTimeOffset now, CancellationToken token)
        {
            // An SMB range of length 0 is empty; keep first and last byte equal so range queries never treat it as the whole file.
            ulong last = held.Length == 0UL ? held.Offset : unchecked(held.Offset + held.Length - 1UL);
            if (held.Length != 0UL && last < held.Offset) last = UInt64.MaxValue;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "INSERT INTO fs_locks (protocol, file_key, file_match, container_id, object_id, client_key, owner_key, instance_id, node_id, " +
                "first_byte, last_byte, range_offset, range_length, exclusive, ordinal, created_utc) " +
                "VALUES (@p, @f, @m, @cid, @oid, NULL, @o, @i, (SELECT COALESCE((SELECT node_id FROM fs_state_instances WHERE protocol = @p AND instance_id = @i), '')), " +
                "@fb, @lb, @ro, @rl, @x, @ord, @now);", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "f", match);
                FileStateSql.AddText(cmd, "m", match);
                FileStateSql.AddText(cmd, "cid", target?.ContainerId);
                FileStateSql.AddLong(cmd, "oid", target?.ObjectId);
                FileStateSql.AddText(cmd, "o", held.OwnerOpenId);
                FileStateSql.AddText(cmd, "i", instanceId);
                FileStateSql.AddUnsigned(cmd, "fb", held.Offset);
                FileStateSql.AddUnsigned(cmd, "lb", last);
                FileStateSql.AddUnsigned(cmd, "ro", held.Offset);
                FileStateSql.AddUnsigned(cmd, "rl", held.Length);
                cmd.Parameters.AddWithValue("x", held.IsExclusive);
                cmd.Parameters.AddWithValue("ord", ordinal);
                FileStateSql.AddTime(cmd, "now", now);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Remove one instance's opens and the locks they own from every file it has opens on, each file under its own lock and
        /// with a new version, so blocked waiters wake.
        /// </summary>
        private async Task ReleaseInstanceAsync(string instanceId, CancellationToken token)
        {
            List<OpenCifsSharedFileKey> files = new List<OpenCifsSharedFileKey>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT f.volume_id, f.file_id FROM fs_smb_files f WHERE f.file_match IN (SELECT DISTINCT file_match FROM fs_opens WHERE protocol = @p AND instance_id = @i);"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "i", instanceId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) files.Add(new OpenCifsSharedFileKey(reader.GetString(0), unchecked((ulong)reader.GetInt64(1))));
                }
            }

            foreach (OpenCifsSharedFileKey file in files)
            {
                string match = Match(file);
                await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                {
                    await FileStateSql.LockFileAsync(connection, tx, match, token).ConfigureAwait(false);
                    OpenCifsSharedFileState state = await ReadStateAsync(connection, tx, file, false, token).ConfigureAwait(false);
                    OpenCifsSharedFileState released = state.WithoutInstance(instanceId);
                    await WriteStateAsync(connection, tx, released, match, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
                Wake(match);
            }
        }

        private Task Waiter(string match)
        {
            lock (_WaitersLock)
            {
                TaskCompletionSource<bool>? waiter;
                if (!_Waiters.TryGetValue(match, out waiter))
                {
                    waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _Waiters[match] = waiter;
                }
                return waiter.Task;
            }
        }

        private void Wake(string match)
        {
            TaskCompletionSource<bool>? waiter = null;
            lock (_WaitersLock)
            {
                if (_Waiters.TryGetValue(match, out waiter)) _Waiters.Remove(match);
            }
            waiter?.TrySetResult(true);
        }

        private async Task EnsureListeningAsync(CancellationToken token)
        {
            if (Volatile.Read(ref _ListenTask) != null) return;
            await _ListenGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_ListenTask != null) return;
                TaskCompletionSource<bool> listening = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _ListenTask = Task.Run(() => ListenLoopAsync(listening));
                try
                {
                    await listening.Task.WaitAsync(_ListenStartTimeout, token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    _Logging?.Warn(_Header + "notifications not listening after " + _ListenStartTimeout.TotalSeconds + " s; waiters fall back to polling");
                }
            }
            finally
            {
                _ListenGate.Release();
            }
        }

        private async Task ListenLoopAsync(TaskCompletionSource<bool> listening)
        {
            CancellationToken token = _Stop.Token;
            using LivenessHandle? live = Liveness?.RegisterWaiting("files.state-listener", "Hears of changed SMB opens and break requests on other controllers.");
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await _Events.ListenAsync(FileStateSql.Channel, OnNotification, () =>
                    {
                        live?.Tick();
                        listening.TrySetResult(true);
                    }, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is NpgsqlException || ex is System.IO.IOException || ex is InvalidOperationException || ex is TimeoutException)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "notification listener failed, reconnecting: " + ex.Message);
                }

                try
                {
                    await Task.Delay(_ListenRetryDelay, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private void OnNotification(string payload)
        {
            if (String.IsNullOrEmpty(payload) || payload.Length < 2 || payload[1] != '|') return;
            char kind = payload[0];
            string rest = payload.Substring(2);
            if (kind == 'f')
            {
                Wake(rest);
            }
            else if (kind == 'd')
            {
                long id;
                TaskCompletionSource<bool>? pending;
                if (Int64.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out id) && _PendingBreaks.TryGetValue(id, out pending)) pending.TrySetResult(true);
            }
            else if (kind == 'b')
            {
                int bar = rest.IndexOf('|', StringComparison.Ordinal);
                long id;
                if (bar <= 0 || !Int64.TryParse(rest.Substring(0, bar), NumberStyles.None, CultureInfo.InvariantCulture, out id)) return;
                string target = rest.Substring(bar + 1);
                if (!_Handlers.ContainsKey(target)) return;
                _ = Task.Run(() => HandleBreakRequestSafeAsync(id));
            }
        }

        #endregion
    }
}
