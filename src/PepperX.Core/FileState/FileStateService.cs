namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.State;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Memory;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using PepperX.Core.Memory;
    using PepperX.Core.Nfs;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The file protocol state of one controller (archive/FILE_PROTOCOLS_PLAN.md F11, FP5): the NFS state store and the SMB shared state
    /// store the protocol frontends use, a timer that renews this controller's instance leases, and the janitor pass that
    /// expires what failed controllers held.
    /// </summary>
    /// <remarks>
    /// <para>
    /// In Durable mode both stores keep their state in PostgreSQL, so every controller sees every lock, open, share reservation,
    /// client, delegation, oplock, and lease. In Memory mode they keep it in process memory (F6).
    /// </para>
    /// <para>
    /// A controller that stops renewing loses its instance leases after <c>Files.LockLeaseSeconds</c>. Its SMB state is
    /// released then (the OpenCIFS contract). Its NFS state is held, still conflicting, until the next janitor pass turns it into
    /// reclaim records and starts a grace period of <c>Nfs.GracePeriodSeconds</c>, in which only the clients that held it may
    /// reclaim it; when the grace period ends, the janitor ends it and the records go.
    /// </para>
    /// </remarks>
    public sealed partial class FileStateService : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <summary>
        /// Called when a renewal finds that the lease of this controller's NFS instance lapsed while the controller ran, at every
        /// renewal until the instance is registered again. Null when no NFS server runs here.
        /// </summary>
        public Action? NfsInstanceLapsed { get; set; } = null;

        /// <summary>
        /// Tells NFSv3 clients of a controller that failed or restarted that their locks are lost.
        /// </summary>
        public NfsClientNotifier Notifier { get; }

        /// <summary>
        /// The NFS state store.
        /// </summary>
        public IClusterNfsStateStore Nfs { get; }

        /// <summary>
        /// The SMB shared state store.
        /// </summary>
        public IClusterCifsStateStore Smb { get; }

        /// <summary>
        /// Instances of servers outside the cluster, such as Warden's NFS and SMB servers; null when this controller takes none.
        /// </summary>
        public IFileStateOwnerStore? Owners { get; }

        /// <summary>
        /// Oplocks and leases, which changes over other protocols and on other nodes break (FP13).
        /// </summary>
        public SmbCachingGrantHolder SmbCaching { get; }

        /// <summary>
        /// NFSv4 delegations, which changes over other protocols and on other nodes recall (FP13).
        /// </summary>
        public NfsCachingGrantHolder NfsCaching { get; }

        /// <summary>
        /// Takes back what clients cache before a change (FP13). Null for state that belongs to no database.
        /// </summary>
        public CachingGrantService? Caching { get; private set; } = null;

        /// <summary>
        /// This controller's node ID.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// True when the state is in PostgreSQL and shared by every controller.
        /// </summary>
        public bool IsClusterWide { get; }

        /// <summary>
        /// The instance lease length, from <c>Files.LockLeaseSeconds</c>.
        /// </summary>
        public TimeSpan InstanceLease
        {
            get
            {
                return TimeSpan.FromSeconds(_Settings.Files.LockLeaseSeconds);
            }
        }

        /// <summary>
        /// The NFS grace period length, from <c>Nfs.GracePeriodSeconds</c>.
        /// </summary>
        public TimeSpan GracePeriod
        {
            get
            {
                return TimeSpan.FromSeconds(_Settings.Nfs.GracePeriodSeconds);
            }
        }

        #endregion

        #region Private-Members

        private LivenessHandle? _Live = null;
        private readonly string _Header = "[FileStateService] ";
        private readonly PepperXSettings _Settings;
        private readonly TimeProvider _Clock;
        private readonly LoggingModule? _Logging;
        private static readonly TimeSpan _ItemRetention = TimeSpan.FromHours(1);
        private static readonly TimeSpan _InstanceRetention = TimeSpan.FromDays(30);
        private const int _RenewalsPerLease = 3;
        private const int _BreakRequestRetentionLeases = 2;
        private Timer? _RenewalTimer;
        private int _Renewing;
        private volatile bool _NfsRegistered = false;
        // The store whose limit the state counts against, in Memory mode.
        private MemoryStore? _Memory = null;
        private MemoryNfsStateStore? _MemoryNfs = null;
        private MemoryCifsSharedStateStore? _MemorySmb = null;
        private int _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over existing stores.
        /// </summary>
        /// <param name="nfs">NFS state store.</param>
        /// <param name="smb">SMB shared state store.</param>
        /// <param name="settings">Settings; <c>Files.LockLeaseSeconds</c> and <c>Nfs.GracePeriodSeconds</c> are read live.</param>
        /// <param name="isClusterWide">True when the stores are shared by every controller.</param>
        /// <param name="clock">Clock; null for the system clock.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <param name="owners">Instances of servers outside the cluster, or null.</param>
        /// <param name="orders">Orders to release what a client holds; null to keep them in this process.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public FileStateService(IClusterNfsStateStore nfs, IClusterCifsStateStore smb, PepperXSettings settings, bool isClusterWide, TimeProvider? clock = null, LoggingModule? logging = null, IFileStateOwnerStore? owners = null, IFileHoldOrderStore? orders = null)
        {
            Nfs = nfs ?? throw new ArgumentNullException(nameof(nfs));
            Smb = smb ?? throw new ArgumentNullException(nameof(smb));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            NodeId = nfs.NodeId;
            IsClusterWide = isClusterWide;
            Owners = owners;
            SmbCaching = new SmbCachingGrantHolder(smb, logging);
            NfsCaching = new NfsCachingGrantHolder(nfs, () => TimeSpan.FromSeconds(settings.Files.RecallTimeoutSeconds), logging);
            Nfs.Delegations = NfsCaching;
            Smb.Delegations = NfsCaching;
            Orders = orders ?? new MemoryFileHoldOrderStore();
            Nfs.FileKeyResolver ??= NfsFrontend.ResolveStateFileKey;
            _Clock = clock ?? TimeProvider.System;
            _Logging = logging;
            Notifier = new NfsClientNotifier(Nfs, (sending, token) => Nfs.ClaimClientNotificationsAsync(NodeId, sending, false, InstanceLease, _Clock.GetUtcNow(), token), () => _Settings.Nfs.ServerHostnames, logging, _Clock.GetUtcNow);
        }

        /// <summary>
        /// Create the stores for the database's mode: PostgreSQL when the metadata driver is PostgreSQL, process memory otherwise.
        /// </summary>
        /// <param name="db">Initialized metadata database driver.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="nodeId">This controller's node ID.</param>
        /// <param name="clock">Clock; null for the system clock.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <returns>Service, not yet started.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null or empty.</exception>
        public static FileStateService Create(IMetadataDatabaseDriver db, PepperXSettings settings, string nodeId, TimeProvider? clock = null, LoggingModule? logging = null)
        {
            ArgumentNullException.ThrowIfNull(db);
            ArgumentNullException.ThrowIfNull(settings);
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            PostgresqlMetadataDatabaseDriver? postgres = db as PostgresqlMetadataDatabaseDriver;
            if (postgres != null)
            {
                PostgresqlNfsStateStore nfs = new PostgresqlNfsStateStore(postgres.DataSource, nodeId, clock);
                PostgresqlCifsSharedStateStore smb = new PostgresqlCifsSharedStateStore(postgres.DataSource, postgres.Events, nodeId, clock, logging);
                FileStateService shared = new FileStateService(nfs, smb, settings, true, clock, logging, new PostgresqlFileStateOwnerStore(postgres.DataSource, clock), new PostgresqlFileHoldOrderStore(postgres.DataSource, clock));
                shared.Watch(db, new PostgresqlCachingGrantIndex(postgres.DataSource));
                return shared;
            }
            MemoryNfsStateStore memoryNfs = new MemoryNfsStateStore(nodeId, clock);
            MemoryCifsSharedStateStore memorySmb = new MemoryCifsSharedStateStore(nodeId, clock);
            MemoryFileStateOwnerStore owners = new MemoryFileStateOwnerStore(memoryNfs, memorySmb, clock);
            memoryNfs.Join(memorySmb, owners);
            memorySmb.Join(memoryNfs, owners);
            FileStateService service = new FileStateService(memoryNfs, memorySmb, settings, false, clock, logging, owners);
            if (db is MemoryMetadataDatabaseDriver memory)
            {
                memory.Store.ShareModes = new MemoryShareModes(memory.Store, service);
                service._Memory = memory.Store;
                service._MemoryNfs = memoryNfs;
                service._MemorySmb = memorySmb;
                memory.Store.FileUses.Add(service.IsOpenInMemory, memoryNfs.IsLocked);
                service.Watch(db, new MemoryCachingGrantIndex(memorySmb, memoryNfs, memory.Namespace!));
            }
            return service;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start renewing this controller's instance leases every third of <c>Files.LockLeaseSeconds</c>.
        /// </summary>
        public void Start()
        {
            TimeSpan interval = RenewalInterval();
            _Live = Liveness?.Register("files.state-lease", "Renews this controller's leases on NFS and SMB state.", interval);
            if (Smb is PostgresqlCifsSharedStateStore shared) shared.Liveness = Liveness;
            _RenewalTimer = new Timer(_ => RenewTick(), null, interval, interval);
            if (IsClusterWide) _OrderTimer = new Timer(_ => OrderTick(), null, _OrderInterval, _OrderInterval);
        }

        /// <summary>
        /// Register an NFS server instance owned by this controller with the configured lease.
        /// </summary>
        /// <param name="instanceId">Instance ID, normally the node ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RegisterNfsInstanceAsync(string instanceId, CancellationToken token = default)
        {
            await Nfs.RegisterInstanceAsync(instanceId, InstanceLease, token).ConfigureAwait(false);
            _NfsRegistered = true;
            if (Smb is PostgresqlCifsSharedStateStore shared) await shared.ListenAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// An open of a file by another client, over any protocol, whose share mode does not allow an access (FP6.7).
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="fileKey">The file's NFS state key.</param>
        /// <param name="access">What is wanted.</param>
        /// <param name="clientId">The client that asks, whose own opens do not count; empty for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The open that refuses, or null.</returns>
        public async Task<FileShareHolder?> FindShareHolderAsync(string containerId, long objectId, string fileKey, FileShareAccessEnum access, string clientId, CancellationToken token = default)
        {
            return await Nfs.FindShareHolderAsync(containerId, objectId, fileKey, access, clientId, _Clock.GetUtcNow(), token).ConfigureAwait(false)
                ?? await Smb.FindShareHolderAsync(containerId, objectId, access, clientId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Whether any file is open, in Memory mode.
        /// </summary>
        internal bool HasMemoryOpens
        {
            get
            {
                return (Nfs as MemoryNfsStateStore)?.HasOpens == true || (Smb as MemoryCifsSharedStateStore)?.MayHaveOpens == true;
            }
        }

        /// <summary>
        /// <see cref="FindShareHolderAsync"/> in Memory mode, where nothing has to be waited for.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="access">What is wanted.</param>
        /// <param name="clientId">The client that asks, whose own opens do not count; empty for none.</param>
        /// <returns>The open that refuses, or null.</returns>
        internal FileShareHolder? FindMemoryShareHolder(string containerId, long objectId, FileShareAccessEnum access, string clientId)
        {
            return (Nfs as MemoryNfsStateStore)?.FindShareHolder(FileSystemApiService.StateFileKey(containerId, objectId), access, clientId, _Clock.GetUtcNow())
                ?? (Smb as MemoryCifsSharedStateStore)?.FindShareHolder(containerId, objectId, access, clientId);
        }

        /// <summary>
        /// Renew every instance lease this controller owns, once.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Instance leases renewed.</returns>
        public async Task<int> RenewAsync(CancellationToken token = default)
        {
            int nfs = await Nfs.RenewNodeAsync(token).ConfigureAwait(false);
            if (nfs == 0 && _NfsRegistered) NfsInstanceLapsed?.Invoke();
            int smb = await Smb.RenewNodeAsync(token).ConfigureAwait(false);
            return nfs + smb;
        }

        /// <summary>
        /// Start a grace period for NFS instances whose lease lapsed, capturing their state as reclaim records. Every controller
        /// does this at each lease renewal as well as in the janitor pass, so the grace period begins within a third of the lease
        /// after the lapse, and clients that move to another controller find it active.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Instances that lapsed.</returns>
        public async Task<int> FailLapsedNfsInstancesAsync(CancellationToken token = default)
        {
            DateTimeOffset now = _Clock.GetUtcNow();
            IReadOnlyList<string> lapsed = await Nfs.ListLapsedInstancesAsync(now, token).ConfigureAwait(false);
            if (lapsed.Count == 0) return 0;
            NfsGracePeriod grace = await Nfs.BeginGraceAsync(new NfsGraceRequest(NfsGraceReason.InstanceFailed, lapsed, now, GracePeriod), token).ConfigureAwait(false);
            FileStateTelemetry.RecordGracePeriod();
            _Logging?.Warn(_Header + "NFS instance lease lapsed for " + String.Join(", ", lapsed) + "; state held for reclaim until " + grace.EndsUtc.UtcDateTime.ToString("o"));
            return lapsed.Count;
        }

        /// <summary>
        /// The janitor pass: start a grace period for NFS instances whose lease lapsed (capturing their state as reclaim
        /// records), end a grace period that is over, remove NFS clients whose lease ended, release SMB instances whose lease
        /// lapsed, and purge break requests nobody answered.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What the pass did.</returns>
        public async Task<FileStateMaintenanceResult> RunMaintenanceAsync(CancellationToken token = default)
        {
            FileStateMaintenanceResult result = new FileStateMaintenanceResult();
            DateTimeOffset now = _Clock.GetUtcNow();

            result.NfsInstancesFailed = await FailLapsedNfsInstancesAsync(token).ConfigureAwait(false);
            if (result.NfsInstancesFailed == 0)
            {
                NfsGracePeriod? grace = await Nfs.GetGracePeriodAsync(token).ConfigureAwait(false);
                if (grace != null && !grace.IsActive(now))
                {
                    result.GraceEnded = await Nfs.EndGraceAsync(grace.Generation, token).ConfigureAwait(false);
                    if (result.GraceEnded) _Logging?.Info(_Header + "NFS grace period " + grace.Generation + " ended");
                }
            }

            IReadOnlyList<NfsStateClient> expired = await Nfs.RemoveExpiredClientsAsync(now, token).ConfigureAwait(false);
            result.NfsClientsExpired = expired.Count;

            IReadOnlyList<string> smbExpired = await Smb.ExpireInstancesAsync(token).ConfigureAwait(false);
            result.SmbInstancesExpired = smbExpired.Count;
            if (smbExpired.Count > 0) _Logging?.Warn(_Header + "SMB instance lease lapsed for " + String.Join(", ", smbExpired) + "; its opens, locks, oplocks, and leases were released");

            if (Owners != null) await Owners.PurgeAsync(now.Subtract(_ItemRetention), now.Subtract(_InstanceRetention), token).ConfigureAwait(false);
            await Orders.PurgeAsync(now.Subtract(_ItemRetention), token).ConfigureAwait(false);
            result.BreakRequestsPurged = await Smb.PurgeBreakRequestsAsync(TimeSpan.FromSeconds(_Settings.Files.LockLeaseSeconds * _BreakRequestRetentionLeases), token).ConfigureAwait(false);
            return result;
        }

        /// <summary>
        /// Read the counts of both stores and publish them for the gauges of <see cref="FileStateTelemetry"/>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task PublishStatisticsAsync(CancellationToken token = default)
        {
            FileStateStatistics nfs = await Nfs.ReadStatisticsAsync(_Clock.GetUtcNow(), token).ConfigureAwait(false);
            FileStateStatistics smb = await Smb.ReadStatisticsAsync(token).ConfigureAwait(false);
            FileStateTelemetry.SetStatistics(nfs, smb);
            _Memory?.FileUses.CountState(nfs.Clients + nfs.Opens + nfs.Locks + nfs.CachingGrants + smb.Opens + smb.Locks + smb.CachingGrants + _Memory.Unlinked.HandleCount);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            _RenewalTimer?.Dispose();
            _OrderTimer?.Dispose();
            _Live?.Dispose();
            _RenewalTimer = null;
            await Notifier.DisposeAsync().ConfigureAwait(false);
            if (_Memory != null)
            {
                _Memory.FileUses.Remove(IsOpenInMemory);
                _Memory.FileUses.Remove(_MemoryNfs!.IsLocked);
                _Memory.FileUses.CountState(0);
            }
            await Nfs.DisposeAsync().ConfigureAwait(false);
            await Smb.DisposeAsync().ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        // Every service that changes objects of this database asks from now on.
        private void Watch(IMetadataDatabaseDriver db, ICachingGrantIndex index)
        {
            Caching = new CachingGrantService(index, db.Namespace, _Settings);
            Caching.Add(SmbCaching);
            Caching.Add(NfsCaching);
            NfsCaching.Index = index;
            if (Smb is PostgresqlCifsSharedStateStore shared) shared.RecallRequested = NfsCaching.Requested;
            db.CachingGrants = Caching;
        }

        private bool IsOpenInMemory(string containerId, long objectId)
        {
            return _MemoryNfs!.IsOpen(containerId, objectId) || _MemorySmb!.IsOpen(containerId, objectId);
        }

        private TimeSpan RenewalInterval()
        {
            return TimeSpan.FromSeconds((double)_Settings.Files.LockLeaseSeconds / _RenewalsPerLease);
        }

        private void RenewTick()
        {
            if (Volatile.Read(ref _Disposed) != 0) return;
            if (Interlocked.Exchange(ref _Renewing, 1) != 0) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await RenewAsync(CancellationToken.None).ConfigureAwait(false);
                    await FailLapsedNfsInstancesAsync(CancellationToken.None).ConfigureAwait(false);
                    await Notifier.RunAsync(CancellationToken.None).ConfigureAwait(false);
                    if (_Memory != null) await PublishStatisticsAsync(CancellationToken.None).ConfigureAwait(false);
                    _Live?.Tick();
                    if (_Live != null) _Live.ExpectedInterval = RenewalInterval();
                    _RenewalTimer?.Change(RenewalInterval(), RenewalInterval());
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _Live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "instance lease renewal failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _Renewing, 0);
                }
            });
        }

        #endregion
    }
}
