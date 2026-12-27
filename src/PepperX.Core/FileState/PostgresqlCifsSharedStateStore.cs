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
    /// <see cref="IOpenCifsSharedStateStore"/> on PostgreSQL (archive/FILE_PROTOCOLS_PLAN.md F11, FP5.3): one versioned record per SMB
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

        /// <inheritdoc />
        public NfsCachingGrantHolder? Delegations { get; set; } = null;

        #endregion

        #region Internal-Members

        // Told the NFS instance whose delegations another controller, or an open on this one, asked back.
        internal Action<string>? RecallRequested { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly string _Header = "[PostgresqlCifsSharedStateStore] ";
        private const int _MaxIdentifierLength = 256;
        private static readonly TimeSpan _AbandonedDelete = TimeSpan.FromMinutes(1);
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

            // A server that died between the last close of a file and its deletion would leave it unopenable for ever.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "DELETE FROM fs_smb_files f WHERE f.is_delete_pending AND f.updated_utc < @old AND NOT EXISTS (SELECT 1 FROM fs_opens o WHERE o.protocol = @p AND o.file_match = f.file_match);"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddTime(cmd, "old", now.Subtract(_AbandonedDelete));
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            return expired;
        }

        /// <inheritdoc />
        public Task<OpenCifsSharedFileState> GetFileStateAsync(OpenCifsSharedFileKey file, CancellationToken cancellationToken)
        {
            // Not asynchronous itself: the mark of the flow must stay with the caller.
            ArgumentNullException.ThrowIfNull(file);
            OpenCifsSharedFileState? refused = CifsStateFlow.Read(file);
            return refused != null ? Task.FromResult(refused) : ReadCompositeAsync(file, cancellationToken);
        }

        /// <inheritdoc />
        public async Task<CifsFileView> ReadAsync(OpenCifsSharedFileKey file, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(file);
            string match = Match(file);
            SemaphoreSlim gate = GateOf(match);
            CifsStateRead read;
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                read = await ReadLiveStateAsync(file, match, token).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
            return new CifsFileView(await WithForeignAsync(file, read.Live, read.HasForeign, token).ConfigureAwait(false), read.DeleteBy);
        }

        /// <inheritdoc />
        public async Task<CifsReplaceOutcomeEnum> ReplaceOwnAsync(OpenCifsSharedFileKey file, CifsOwnState own, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(file);
            ArgumentNullException.ThrowIfNull(own);
            ArgumentNullException.ThrowIfNull(guard);
            FileStateObjectReference? target = Resolve(file);
            bool recalls = Delegations != null && await Delegations.MayHoldAsync(target, token).ConfigureAwait(false);
            while (true)
            {
                CifsReplaceOutcomeEnum? outcome = await TryReplaceOwnAsync(file, own, guard, recalls ? target : null, token).ConfigureAwait(false);
                if (outcome.HasValue) return outcome.Value;
                await Delegations!.RecallForStateAsync(target!, null, token).ConfigureAwait(false);
            }
        }

        // Null when a delegation has to be taken back first; nothing is recorded then.
        private async Task<CifsReplaceOutcomeEnum?> TryReplaceOwnAsync(OpenCifsSharedFileKey file, CifsOwnState own, FileStateGuard guard, FileStateObjectReference? delegable, CancellationToken token)
        {
            string match = Match(file);
            DateTimeOffset now = _Clock.GetUtcNow();
            SemaphoreSlim gate = GateOf(match);
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                OpenCifsSharedFileState next;
                long version;
                await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                {
                    await PostgresqlFileStateOwnerStore.EnterAsync(connection, tx, FileStateSql.Smb, FileStateSql.LockName(Resolve(file), match), guard, now, token).ConfigureAwait(false);
                    CifsStateRead read = await ReadStateAsync(connection, tx, file, match, token).ConfigureAwait(false);
                    next = read.State.Version == own.Version ? own.Over(read.Live, guard.InstanceId) : read.Live;
                    CifsReplaceOutcomeEnum allowed = read.State.Version != own.Version || CifsOwnState.Overreaches(read.Live, next)
                        ? CifsReplaceOutcomeEnum.Changed
                        : await CheckForeignAsync(connection, tx, file, read.Live, next, now, token).ConfigureAwait(false);
                    if (allowed == CifsReplaceOutcomeEnum.Replaced && delegable != null && FileStateAcrossProtocols.AddsWriter(read.Live, next)
                        && await FileStateAcrossProtocols.IsDelegatedAsync(connection, tx, delegable, null, token).ConfigureAwait(false))
                    {
                        await tx.RollbackAsync(token).ConfigureAwait(false);
                        return null;
                    }
                    if (allowed != CifsReplaceOutcomeEnum.Replaced)
                    {
                        // The change keeps its place in the order, so an earlier one that is still on its way is not applied.
                        await tx.CommitAsync(token).ConfigureAwait(false);
                        return allowed;
                    }
                    read.Held.NewNames = own.ClientNames;
                    version = await WriteStateAsync(connection, tx, next, match, own.DeleteBy, read.Held, token).ConfigureAwait(false);
                    await tx.CommitAsync(token).ConfigureAwait(false);
                }
                Remember(match, next.WithVersion(version));
            }
            finally
            {
                gate.Release();
            }
            Wake(match);
            return CifsReplaceOutcomeEnum.Replaced;
        }

        /// <inheritdoc />
        public async Task ReleaseAsync(string instanceId, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(instanceId);
            await ReleaseInstanceAsync(instanceId, token).ConfigureAwait(false);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM fs_state_instances WHERE protocol = @p AND instance_id = @i;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Smb);
                FileStateSql.AddText(cmd, "i", instanceId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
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
            FileStateObjectReference? delegated = null;
            SemaphoreSlim gate = GateOf(match);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                bool? marked = await TryMarkDetachedAsync(expected, replacement, match, cancellationToken).ConfigureAwait(false);
                if (marked.HasValue) return marked.Value;

                DateTimeOffset now = _Clock.GetUtcNow();
                long version;
                OpenCifsSharedFileState next = FileStateAcrossProtocols.WithoutForeign(replacement);
                FileStateObjectReference? target = Resolve(expected.Key);
                bool recalls = Delegations != null && FileStateAcrossProtocols.AddsWriter(expected, next) && await Delegations.MayHoldAsync(target, cancellationToken).ConfigureAwait(false);
                await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
                await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
                {
                    HashSet<string> live = new HashSet<string>(StringComparer.Ordinal);
                    CifsHeldRows held = new CifsHeldRows();
                    long current = await LockAndReadVersionAsync(connection, tx, expected.Key, FileStateSql.LockName(Resolve(expected.Key), match), next.Opens, now, live, held, cancellationToken).ConfigureAwait(false);
                    if (current != expected.Version)
                    {
                        await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                        return false;
                    }

                    // Opens of an instance that is not live cannot be added: a fenced instance must register again first.
                    foreach (OpenCifsSharedOpen open in next.Opens)
                    {
                        if (!live.Contains(open.InstanceId) && expected.FindOpen(open.OpenId) == null)
                            throw new InvalidOperationException("Instance '" + open.InstanceId + "' is not registered with the shared-state store or its lease expired.");
                    }

                    CifsReplaceOutcomeEnum allowed = await CheckForeignAsync(connection, tx, expected.Key, expected, next, now, cancellationToken).ConfigureAwait(false);
                    if (allowed != CifsReplaceOutcomeEnum.Replaced)
                    {
                        await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                        if (allowed == CifsReplaceOutcomeEnum.ShareConflict) CifsStateFlow.Refuse(expected.Key);
                        return false;
                    }

                    if (recalls && await FileStateAcrossProtocols.IsDelegatedAsync(connection, tx, target!, null, cancellationToken).ConfigureAwait(false))
                    {
                        await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                        delegated = target;
                    }
                    else
                    {
                        version = await WriteStateAsync(connection, tx, next, match, null, held, cancellationToken).ConfigureAwait(false);
                        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                        Remember(match, next.WithVersion(version));
                    }
                }
            }
            finally
            {
                gate.Release();
            }
            if (delegated != null)
            {
                // The server reads the state again and tries once more.
                await Delegations!.RecallForStateAsync(delegated, null, cancellationToken).ConfigureAwait(false);
                return false;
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
        public Task<FileShareHolder?> FindShareHolderAsync(string containerId, long objectId, FileShareAccessEnum access, string clientId, CancellationToken token)
        {
            // Opens of both protocols are in one table; the NFS store reads them together.
            return Task.FromResult<FileShareHolder?>(null);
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

        private async Task<OpenCifsSharedFileState> ReadCompositeAsync(OpenCifsSharedFileKey file, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string match = Match(file);
            OpenCifsSharedFileState? known;
            if (_Known.TryGetValue(match, out known))
            {
                bool? foreign = await IsCurrentAsync(file, match, known.Version, token).ConfigureAwait(false);
                if (foreign.HasValue) return await WithForeignAsync(file, known, foreign.Value, token).ConfigureAwait(false);
            }

            // The gate keeps this read apart from a replace of the same file on this controller, whose lock objects the state
            // returned here must carry.
            SemaphoreSlim gate = GateOf(match);
            CifsStateRead read;
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                read = await ReadLiveStateAsync(file, match, token).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }
            return await WithForeignAsync(file, read.Live, read.HasForeign, token).ConfigureAwait(false);
        }

        private async Task<OpenCifsSharedFileState> WithForeignAsync(OpenCifsSharedFileKey file, OpenCifsSharedFileState state, bool hasForeign, CancellationToken token)
        {
            FileStateObjectReference? target = hasForeign ? Resolve(file) : null;
            if (target == null) return state;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                return FileStateAcrossProtocols.WithForeign(state, await FileStateAcrossProtocols.ReadNfsLocksAsync(connection, null, target, _Clock.GetUtcNow(), token).ConfigureAwait(false));
            }
        }

        // The caller holds the file's lock, so no NFS state of the file changes meanwhile.
        private async Task<CifsReplaceOutcomeEnum> CheckForeignAsync(NpgsqlConnection connection, NpgsqlTransaction tx, OpenCifsSharedFileKey file, OpenCifsSharedFileState before, OpenCifsSharedFileState after, DateTimeOffset now, CancellationToken token)
        {
            FileStateObjectReference? target = Resolve(file);
            if (target == null) return CifsReplaceOutcomeEnum.Replaced;
            List<OpenCifsSharedByteRangeLock> locks = new List<OpenCifsSharedByteRangeLock>();
            List<OpenCifsSharedOpen> opens = new List<OpenCifsSharedOpen>();
            FileStateAcrossProtocols.Added(before, after, locks, opens);
            foreach (OpenCifsSharedOpen open in opens)
            {
                if (await FileStateAcrossProtocols.FindShareAsync(connection, tx, target, FileStateSql.Nfs, FileStateAcrossProtocols.AccessOf(open), ~open.ShareAccess & 7U, now, token).ConfigureAwait(false) != null)
                    return CifsReplaceOutcomeEnum.ShareConflict;
            }
            if (locks.Count > 0 && FileStateAcrossProtocols.Conflicts(locks, await FileStateAcrossProtocols.ReadNfsLocksAsync(connection, tx, target, now, token).ConfigureAwait(false)))
                return CifsReplaceOutcomeEnum.Changed;
            return CifsReplaceOutcomeEnum.Replaced;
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
                SemaphoreSlim gate = GateOf(match);
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
                    await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                    {
                        await FileStateSql.LockFileAsync(connection, tx, FileStateSql.LockName(Resolve(file), match), token).ConfigureAwait(false);
                        CifsStateRead read = await ReadStateAsync(connection, tx, file, match, token).ConfigureAwait(false);
                        OpenCifsSharedFileState released = read.State.WithoutInstance(instanceId);
                        long version = await WriteStateAsync(connection, tx, released, match, null, read.Held, token).ConfigureAwait(false);
                        await tx.CommitAsync(token).ConfigureAwait(false);
                        Remember(match, released.WithVersion(version));
                    }
                }
                finally
                {
                    gate.Release();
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

        /// <summary>
        /// Listen from now on: a controller that serves NFS has to hear of recalls, also without an SMB server.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal Task ListenAsync(CancellationToken token)
        {
            return EnsureListeningAsync(token);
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
            using LivenessHandle? live = Liveness?.RegisterWaiting("files.state-listener", "Hears of changed SMB opens, and of break and recall requests, on other controllers.");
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
            else if (kind == 'r')
            {
                RecallRequested?.Invoke(rest);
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
