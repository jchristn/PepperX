namespace PepperX.Server
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Analytics;
    using PepperX.Core.Caching;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Events;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Memory;
    using PepperX.Core.Nfs;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Smb;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Core.Telemetry;
    using PepperX.Server.Analytics;
    using PepperX.Server.Api;
    using PepperX.Server.Api.Mcp;
    using PepperX.Server.Api.Resp;
    using PepperX.Server.Api.Rest;
    using PepperX.Server.Api.S3;
    using PepperX.Server.Api.Websockets;
    using PepperX.Server.Serialization;
    using PepperX.Server.Services;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Server host for PepperX. Owns the database and storage drivers, the service layer, the background
    /// maintenance services, and the protocol listeners (REST in this phase; additional protocol surfaces are
    /// added in later phases). Composition and lifecycle live here; the entry point stays thin.
    /// </summary>
    public sealed class PepperXServer
    {
        #region Public-Members

        /// <summary>
        /// The server mode, derived from settings (D1, D23).
        /// </summary>
        public ServerModeEnum Mode
        {
            get
            {
                return _Mode;
            }
        }

        /// <summary>
        /// The data-type engine for structured values and the string, key, and server command families, or null
        /// before start and on a node whose mode has no engine wired.
        /// </summary>
        public IDataTypeEngine? DataTypes
        {
            get
            {
                return _DataTypes;
            }
        }

        /// <summary>
        /// The shared Memory store in Memory mode; null in Durable mode.
        /// </summary>
        public MemoryStore? MemoryStore
        {
            get
            {
                return _MemoryStore;
            }
        }

        /// <summary>
        /// Whether the Durable expiry sweeper is running (never in Memory mode, where active expiry runs instead).
        /// </summary>
        public bool SweeperRunning
        {
            get
            {
                return _Sweeper != null;
            }
        }

        /// <summary>
        /// Whether the structured-value snapshot writer is running (Durable mode only).
        /// </summary>
        public bool SnapshotWriterRunning
        {
            get
            {
                return _Snapshots != null;
            }
        }

        /// <summary>
        /// Whether Memory-mode active expiry is running.
        /// </summary>
        public bool ActiveExpiryRunning
        {
            get
            {
                return _ActiveExpiry != null && _ActiveExpiry.IsRunning;
            }
        }

        /// <summary>
        /// The startup banner logged by <see cref="StartAsync"/>, naming the mode.
        /// </summary>
        public string StartupBanner
        {
            get
            {
                return _StartupBanner;
            }
        }

        /// <summary>
        /// The line logged by <see cref="StopAsync"/> in Memory mode naming the keys and bytes discarded; empty
        /// before a stop and in Durable mode.
        /// </summary>
        public string ShutdownSummary
        {
            get
            {
                return _ShutdownSummary;
            }
        }

        /// <summary>
        /// The process exit the restart route calls (default <see cref="Environment.Exit"/>); replaceable so an
        /// in-process test can observe a confirmed restart without ending the process.
        /// </summary>
        public Action<int> ExitProcess
        {
            get
            {
                return _ExitProcess;
            }
            set
            {
                _ExitProcess = value ?? Environment.Exit;
            }
        }

        /// <summary>
        /// Warnings logged at start for settings forced in Memory mode (D2).
        /// </summary>
        public IReadOnlyList<string> StartupWarnings
        {
            get
            {
                return _StartupWarnings;
            }
        }
        /// <summary>
        /// The Durable-mode data-type engine (PostgreSQL metadata), created by <see cref="StartAsync"/>, or null before
        /// start and when the metadata driver has no member tables. Later phases dispatch RESP and REST data-type
        /// commands through it.
        /// </summary>
        public PostgresqlDataTypeEngine? DurableEngine { get; private set; }

        /// <summary>
        /// The backup service (D37), available after start. In Memory mode it refuses every operation.
        /// </summary>
        public BackupService? Backups { get; private set; }

        /// <summary>
        /// File protocol state (archive/FILE_PROTOCOLS_PLAN.md FP5): the NFS and SMB state stores, shared by every controller in Durable
        /// mode. Null until started.
        /// </summary>
        public FileStateService? FileState { get; private set; }

        /// <summary>
        /// Open handles by object ID and unlink while open (archive/FILE_PROTOCOLS_PLAN.md F26): the API the NFS and SMB hosts call when
        /// they open and close objects, and the deferred-delete reaper. Null until started.
        /// </summary>
        public FsHandleService? FileHandles { get; private set; }

        /// <summary>
        /// The file data path (archive/FILE_PROTOCOLS_PLAN.md FP2): range reads and writes by object ID, the write-back buffer, and
        /// commits. The NFS and SMB frontends write through it. Null until started.
        /// </summary>
        public FileDataService? FileData
        {
            get
            {
                return _FileData;
            }
        }

        /// <summary>
        /// The background compactor of piece lists (archive/FILE_PROTOCOLS_PLAN.md FP2.5). Null until started.
        /// </summary>
        public FileCompactionService? Compactor
        {
            get
            {
                return _Compactor;
            }
        }

        /// <summary>
        /// Namespace operations by path (archive/FILE_PROTOCOLS_PLAN.md FP3.5 to FP3.8): create, link, remove, rename, setattr, and
        /// readdir over the entry tree, as the file protocols see it. Null until started.
        /// </summary>
        public FsNamespaceService? Namespace { get; private set; }

        /// <summary>
        /// The node filesystem API (archive/FILE_PROTOCOLS_PLAN.md FP6) over the namespace (FP3), the file data path (FP2), and the
        /// protocol state (FP5). Null before start.
        /// </summary>
        public FileSystemApiService? FileSystem { get; private set; }

        /// <summary>
        /// NFS exports (archive/FILE_PROTOCOLS_PLAN.md FP7), managed whether or not this node serves NFS. Null before start.
        /// </summary>
        public NfsExportService? NfsExports { get; private set; }

        /// <summary>
        /// The NFS frontend, when <c>Nfs.Enabled</c> is true. Null otherwise and before start.
        /// </summary>
        public NfsFrontend? Nfs { get; private set; }

        /// <summary>
        /// SMB accounts (archive/FILE_PROTOCOLS_PLAN.md FP8.2, F9): settings accounts and API accounts. Null before start, and when the
        /// metadata driver keeps no SMB records.
        /// </summary>
        public SmbAccountService? SmbAccounts { get; private set; }

        /// <summary>
        /// SMB shares (FP8.2). Managed over the API whether or not SMB is on. Null before start, and when the metadata driver
        /// keeps no SMB records.
        /// </summary>
        public SmbShareService? SmbShares { get; private set; }

        /// <summary>
        /// The SMB listener (FP8.1), or null when <c>Smb.Enabled</c> is false or before start.
        /// </summary>
        public SmbFrontend? Smb { get; private set; }

        /// <summary>
        /// Container snapshots and clones (archive/SNAPSHOTS_AND_CLONES_PLAN.md), available after start. Without a metadata database that
        /// keeps them it refuses every operation.
        /// </summary>
        public SnapshotService? ContainerSnapshots { get; private set; }

        /// <summary>
        /// Storage administration, available after start.
        /// </summary>
        public StorageAdminServices? StorageAdmin { get; private set; } = null;

        /// <summary>
        /// The pub/sub broker (D18), available after start when RESP is enabled: in-process in Memory mode,
        /// cluster-wide through PostgreSQL in Durable mode.
        /// </summary>
        public IPubSubBroker? PubSub { get; private set; }

        /// <summary>
        /// The blocking-command registry (D20), available after start when RESP is enabled.
        /// </summary>
        public BlockingRegistry? Blocking { get; private set; }

        /// <summary>
        /// The keyspace notifier (D19), available after start when RESP is enabled.
        /// </summary>
        public RespKeyspaceNotifier? KeyspaceNotifier { get; private set; }

        /// <summary>
        /// The object event bus, available after start.
        /// </summary>
        public ObjectEventBus? Events
        {
            get
            {
                return _Events;
            }
        }

        /// <summary>
        /// The memory surface (M13-03): memory report, top keys, live limit and policy changes; reports
        /// <c>Applicable: false</c> in Durable mode. Null until started.
        /// </summary>
        public MemoryAdminService? MemoryAdmin { get; private set; }

        /// <summary>
        /// The settings update service behind <c>PUT /v1.0/admin/settings</c> (M13-04). Null until started.
        /// </summary>
        public SettingsUpdateService? SettingsUpdates { get; private set; }

        /// <summary>
        /// Settings with one value for the whole cluster. Null until started, and in Memory mode.
        /// </summary>
        public ClusterSettingsService? ClusterWideSettings { get; private set; }

        /// <summary>
        /// The watcher behind the rate-limited memory log lines and the Durable keyspace gauge (M15-05). Null until
        /// started.
        /// </summary>
        public TelemetryMonitorService? TelemetryMonitor { get; private set; }

        /// <summary>
        /// Analytics host (M25): recorder, rollups, store, sampler, and queries.
        /// </summary>
        public AnalyticsHost? Analytics { get; private set; }

        #endregion

        #region Private-Members

        private readonly string _Header = "[PepperXServer] ";

        /// <summary>
        /// Path Watson serves the generated OpenAPI document from.
        /// </summary>
        private const string OpenApiDocumentPath = "/openapi.json";

        private readonly PepperXSettings _Settings;
        private readonly LoggingModule _Logging;
        private readonly string _NodeId;
        private readonly DateTime _StartUtc = DateTime.UtcNow;

        private IMetadataDatabaseDriver? _Db;
        private IExtentStorageDriver? _Storage;
        private LocalLockRegistry? _LocalLocks;
        private ContainerCacheManager? _Cache;
        private NodeHeartbeatService? _Heartbeat;
        private readonly LivenessRegistry _Liveness = new LivenessRegistry();
        private JanitorService? _Janitor;
        private StorageMaintenance? _Maintenance;
        private StructuredSnapshotWriter? _Snapshots;
        private ExpirySweeperService? _Sweeper;
        private ManifestWriterService? _ManifestWriter;
        private FileDataService? _FileData;
        private FileCompactionService? _Compactor;
        private ObjectEventBus? _Events;
        private FolderTimeService? _FolderTimes;
        private RequestHistoryCaptureService? _Capture;
        private ForwardedClientResolver _RestForwarded = ForwardedClientResolver.None;
        private Webserver? _RestServer;
        private S3ProtocolHandler? _S3Handler;
        private RespProtocolHandler? _RespHandler;
        private WebsocketProtocolHandler? _WsHandler;
        private McpProtocolHandler? _McpHandler;
        private AnalyticsGaugeCollector? _AnalyticsGauges;
        private ServerModeEnum _Mode = ServerModeEnum.Durable;
        private MemoryStore? _MemoryStore;
        private MemoryActiveExpiry? _ActiveExpiry;
        private IDataTypeEngine? _DataTypes;
        private string _StartupBanner = String.Empty;
        private string _ShutdownSummary = String.Empty;
        private readonly List<string> _StartupWarnings = new List<string>();
        private Action<int> _ExitProcess = Environment.Exit;
        private bool _TelemetryRegistered = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the server host.
        /// </summary>
        /// <param name="settings">Application settings.</param>
        /// <param name="logging">Logging module.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public PepperXServer(PepperXSettings settings, LoggingModule logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            _NodeId = String.IsNullOrEmpty(settings.Cluster.NodeId) ? IdGenerator.GenerateNodeId() : settings.Cluster.NodeId;
            _Mode = settings.GetMode();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Initialize dependencies and start the enabled protocol listeners.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task StartAsync(CancellationToken token = default)
        {
            string? modeError;
            if (!_Settings.ValidateMode(out modeError)) throw new InvalidOperationException(modeError);

            if (_Mode == ServerModeEnum.Memory)
            {
                ForceMemoryModeSettings();

                // One store behind both drivers and the engine: objects written over REST, S3, RESP, and MCP are the
                // same entries the data-type engine reads.
                _MemoryStore = new MemoryStore(_Settings.Storage.Memory);
                _MemoryStore.RequestHistoryCapacity = _Settings.RequestHistory.MemoryMaxEntries;
                _Db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(_Settings.Database, _MemoryStore, _Logging, token).ConfigureAwait(false);
                _Storage = ExtentStorageDriverFactory.Create(_Settings.Storage, _MemoryStore);
                await _Storage.InitializeAsync(token).ConfigureAwait(false);
            }
            else
            {
                _Db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(_Settings.Database, _Logging, token).ConfigureAwait(false);
                // Before anything reads the settings, so that also those that only a start can change have the values of the cluster.
                if (_Db.ClusterSettings != null) new SettingsUpdateService(_Settings, _NodeId, _Logging, null).ApplyCluster(await _Db.ClusterSettings.ReadAsync(token).ConfigureAwait(false));
                _Storage = await ExtentStorageDriverFactory.CreateDistributedAsync(_Settings.Storage, _Db, _NodeId, _Logging, token, false, _Liveness).ConfigureAwait(false);
            }

            _LocalLocks = new LocalLockRegistry();

            // D21: in Memory mode the values already live in process memory, so no container cache is built; cache
            // settings are accepted, stored, and reported with Applicable false.
            _Cache = _Mode == ServerModeEnum.Memory ? new ContainerCacheManager(_Logging, true) : new ContainerCacheManager(_Logging);
            _Events = new ObjectEventBus(_Settings.Notifications, _NodeId, _Db, _Logging) { Liveness = _Liveness };
            await _Events.StartAsync(null, token).ConfigureAwait(false);

            // FP3.2: the entry cache follows the live setting, and object events from every controller drop entries early.
            EntryCache? entryCache = _Db.EntryCache;
            if (entryCache != null)
            {
                entryCache.Capacity = () => _Settings.Files.EntryCacheEntries;
                _Events.AddObserver(entryCache.Observe);
            }

            if (_MemoryStore != null) _DataTypes = new MemoryDataTypeEngine(_MemoryStore, _Events) { MaxJsonDocumentBytes = _Settings.Storage.MaxJsonDocumentBytes, RespSettings = _Settings.Resp };

            ObjectDeleteService deletes = new ObjectDeleteService(_Db, _Storage, _Settings, _LocalLocks, _Cache, _Logging, _Events);
            ObjectReadService reads = new ObjectReadService(_Db, _Storage, _Settings, _LocalLocks, _Cache, _NodeId, _Logging);
            ObjectWriteService writes = new ObjectWriteService(_Db, _Storage, _Settings, reads, deletes, _Cache, _Logging, _Events);

            // FP1.5: queued manifest records go to the storage nodes from every controller (Durable mode only).
            // FP1.7: inline and multi-piece content only once every controller and storage node understands them.
            DistributedExtentStorageDriver? featureStorage = _Storage as DistributedExtentStorageDriver;
            ClusterFeatureService features = new ClusterFeatureService(_Db, _Settings, _NodeId, featureStorage != null ? () => featureStorage.Cluster.Topology : null);
            writes.MultiPieceGate = features.RequireContentFormsAsync;
            _ManifestWriter = ManifestWriterService.For(_Db, _Storage, _Settings, _Logging);
            if (_ManifestWriter != null)
            {
                writes.ManifestFlush = _ManifestWriter.FlushObjectAsync;
            }
            // FP2: the file data path, one per controller (the NFS and SMB servers use it).
            _FileData = new FileDataService(_Db, _Storage, writes, _Settings, _Logging, _NodeId) { Liveness = _Liveness };
            _FileData.Start();
            _Compactor = new FileCompactionService(_Db, _Storage, writes, _Settings, _Logging);
            writes.PieceListCommitted = _Compactor.Enqueue;
            // F26: open handles by object ID, and the reaper that frees objects unlinked while open after their last close.
            FileHandles = new FsHandleService(_Db, deletes, _Settings, _NodeId, _FileData, null, _Logging);
            ObjectExpiryService expiry = new ObjectExpiryService(_Db, _Storage, _Events);
            ContainerService containers = new ContainerService(_Db, _Storage, deletes, _Cache) { Files = _Settings.Files };
            SearchService search = new SearchService(_Db);
            StatisticsService statistics = new StatisticsService(_Db, _Storage, _Settings, _MemoryStore);

            // Constructed in both modes so the admin route can answer; in Memory mode the route refuses before
            // calling it (D14).
            RehydrationService rehydration = new RehydrationService(_Db, _Storage, _Logging);
            MultipartUploadService multipart = new MultipartUploadService(_Db, _Storage, writes, reads, _Settings.S3, _Logging);

            _Heartbeat = new NodeHeartbeatService(_Db, _Settings, _NodeId, Environment.MachineName, _Logging, (_Storage as DistributedExtentStorageDriver)?.Cluster.InProcessNode?.StorageNodeId) { Liveness = _Liveness };
            await _Heartbeat.StartAsync(token).ConfigureAwait(false);

            _Janitor = new JanitorService(_Db, _Storage, deletes, _Settings, _Logging);
            FileState = FileStateService.Create(_Db, _Settings, _NodeId, null, _Logging);
            FileState.Liveness = _Liveness;
            FileState.Start();
            FileStateService fileStateForJanitor = FileState;
            _Janitor.FileStateMaintenance = async ct => (await fileStateForJanitor.RunMaintenanceAsync(ct).ConfigureAwait(false)).Total;

            if (_Storage is DistributedExtentStorageDriver distributed)
            {
                // Repair, drains, rebalancing, and deletes of shards. One controller plans, and all of them work.
                _Maintenance = new StorageMaintenance(distributed, _Db, _Settings.Storage, _Settings.Cluster, _Logging);
                _Maintenance.Start();
            }
            StorageAdmin = new StorageAdminServices(_Db, _Storage, _Settings, _NodeId, containers, _Maintenance, _MemoryStore, _Logging, _Liveness);
            // F27: container deletes, sweeps after a flush, and shard deletes.
            containers.UseJobs(StorageAdmin.JobHost);
            (_Storage as DistributedExtentStorageDriver)?.UseJobs(StorageAdmin.JobHost);
            _Compactor.UseJobs(StorageAdmin.JobHost);
            _Compactor.Start(StorageAdmin.Liveness);
            _ManifestWriter?.RegisterJobs(StorageAdmin.JobHost);
            _Janitor.RegisterJobs(StorageAdmin.JobHost);
            _Janitor.Start(StorageAdmin.Liveness);
            // F26: the handle lease loop is a liveness loop; each object unlinked while open is a DeferredDelete job.
            FileHandles.Start(StorageAdmin.Liveness);
            if (FileHandles.Available) StorageAdmin.JobHost.Register(new DeferredDeleteJobHandler(FileHandles, _Settings));

            // Object version retention (V4) runs in both modes.
            new VersionRetentionService(_Db, deletes, _Settings, _Logging).RegisterJobs(StorageAdmin.JobHost);

            if (_MemoryStore != null)
            {
                // Memory mode: keys and hash fields expire by lazy checks plus this sampled loop (D17); the Durable
                // sweeper and snapshot writer have nothing to do.
                _ActiveExpiry = new MemoryActiveExpiry(_MemoryStore) { Liveness = _Liveness };
                _MemoryStore.Evictor.Liveness = _Liveness;
                _ActiveExpiry.Start();
            }
            else
            {
                // Durable mode only: snapshots of structured values (M8-06). A driver without member tables has no
                // StructuredValues and needs no writer.
                if (_Db.StructuredValues != null)
                {
                    _Snapshots = new StructuredSnapshotWriter(_Db, _Storage, _Settings.Storage, _Logging);
                    _Snapshots.Start(StorageAdmin.Liveness);
                    _Snapshots.RegisterJobs(StorageAdmin.JobHost);
                }

                // F27: the sweep runs as ExpirySweep jobs that the expiry-sweep schedule enqueues, once for the cluster.
                _Sweeper = new ExpirySweeperService(_Db, deletes, _Settings, _Events, _Logging, _Snapshots);
                StorageAdmin.JobHost.Register(new ExpirySweepJobHandler(_Sweeper));

                if (_Db is PostgresqlMetadataDatabaseDriver pg && _Db.StructuredValues != null)
                {
                    DurableEngine = new PostgresqlDataTypeEngine(pg, _Storage, _Settings, writes, reads, deletes, _Cache, _Events, _Snapshots, _Logging);
                    _DataTypes = DurableEngine;
                }
            }

            // Backups (D37): constructed in both modes so every surface answers; in Memory mode each operation is
            // refused with NotSupportedInMode.
            Backups = new BackupService(_Db, _Storage, _Settings, containers, deletes, _Cache, _Snapshots, _Events, _NodeId, _Logging, StorageAdmin.JobHost);
            BackupService backupsForJanitor = Backups;
            if (backupsForJanitor.Available) _Janitor.BackupMaintenance = ct => backupsForJanitor.RunMaintenanceAsync(ct);

            // Snapshots and clones reuse the backup service's per-record restore and snapshot-file writer.
            ContainerSnapshots = new SnapshotService(_Db, _Storage, _Settings, containers, Backups, deletes, _Cache, _Events, _NodeId, _Logging, StorageAdmin.JobHost);
            // A snapshot keeps the container's search catalog and a clone recreates it (SN10), in both modes.
            ContainerSnapshots.SearchEngine = _DataTypes;
            if (_MemoryStore != null)
            {
                // Memory mode restores, rolls back, and clones through the ordinary write paths (SN9).
                ContainerSnapshots.MemoryWrites = writes;
                ContainerSnapshots.MemoryEngine = _DataTypes;
            }
            // FP4.8: the namespace operations the file protocols use, over the same services as every object protocol.
            Namespace = new FsNamespaceService(_Db, writes, deletes, _Settings) { KeyEngine = _DataTypes, Events = _Events, Jobs = StorageAdmin.JobHost, Reclaimer = deletes, Logging = _Logging };
            // FP6: the filesystem API over the namespace by reference (FP3) and the file data path (FP2). A Memory-mode rename
            // moves keys through the engine.
            FileSystem = new FileSystemApiService(_Db, Namespace, _FileData, _Settings, FileState, _NodeId) { Reads = reads };
            if (_Db.Snapshots != null) FileSystem.SnapshotTree = new SnapshotTreeService(_Db, ContainerSnapshots, _Settings);
            // FP28: deletes of folders with everything in them are jobs.
            FileSystem.UseJobs(StorageAdmin.JobAdmin);
            // FP12.2: a name the object protocols add to a folder or take away moves the folder's times, which file clients check.
            if (_Db.Namespace != null) _FolderTimes = new FolderTimeService(_Events, _Db.Namespace, _Logging, _Liveness);
            SnapshotService snapshotsForJanitor = ContainerSnapshots;
            if (_Db.Snapshots != null)
            {
                _Janitor.SnapshotMaintenance = ct => snapshotsForJanitor.RunMaintenanceAsync(ct);
                _Janitor.GaugeRefresh = snapshotsForJanitor.RefreshGaugesAsync;
                containers.Deleted = (id, ct) => snapshotsForJanitor.OnContainerDeletedAsync(id, ct);
            }

            _RestForwarded = new ForwardedClientResolver(_Settings.Rest.TrustedProxies);
            _Capture = new RequestHistoryCaptureService(_Db, _Settings.RequestHistory, _Logging, _RestForwarded, _Liveness);

            // M13-03, M13-04, M15: the settings and memory surfaces, and telemetry registration.
            statistics.Snapshots = _Snapshots;
            SettingsUpdates = new SettingsUpdateService(_Settings, _NodeId, _Logging, _MemoryStore) { Snapshots = _Snapshots, Engine = _DataTypes };
            MemoryAdmin = new MemoryAdminService(_MemoryStore, _Db, SettingsUpdates);
            RegisterTelemetry();
            TelemetryMonitor = new TelemetryMonitorService(_MemoryStore, statistics, _Logging) { Liveness = _Liveness, FileState = FileState };
            TelemetryMonitor.Start();

            // M25: analytics, before the listeners so each protocol records from its first request.
            AnalyticsGaugeCollector analyticsGauges;
            Analytics = AnalyticsComposition.Create(_Settings, _Mode, _NodeId, _Db, statistics, multipart, _Cache, _MemoryStore, MemoryAdmin, _Logging, out analyticsGauges);
            _AnalyticsGauges = analyticsGauges;
            _AnalyticsGauges.Janitor = _Janitor;
            AnalyticsHost analyticsHost = Analytics;
            SettingsUpdates.AnalyticsApplied = analyticsHost.ApplySettings;
            _Janitor.AnalyticsMaintenance = analyticsHost.PruneAsync;

            // F27: every job kind is registered and nothing listens yet; run their workers and the scheduler on this controller. A
            // job a stopped controller held is taken over when its lease lapses.
            StorageAdmin.JobHost.Start();

            if (_Db.ClusterSettings != null)
            {
                ClusterWideSettings = new ClusterSettingsService(_Db.ClusterSettings, _Db.Nodes, SettingsUpdates, (_Storage as DistributedExtentStorageDriver)?.Cluster, _Settings.Cluster, _NodeId, _Logging) { Liveness = _Liveness };
                await ClusterWideSettings.StartAsync(token).ConfigureAwait(false);
            }

            // The command interface and structured values on the object protocols (D12, D13) share one service
            // over the mode's engine.
            DataTypeService? dataTypeService = _DataTypes != null ? new DataTypeService(_DataTypes, _Db, containers, writes, _Settings) : null;
            // Restoring a structured version (D10, V25) goes through the engine.
            writes.ValueEngine = _DataTypes;
            FileState.Nfs.FileKeyResolver ??= NfsFrontend.ResolveStateFileKey;
            NfsExports = new NfsExportService(_Db, FileSystem, _Settings) { Delegations = FileState.NfsCaching };
            if (_Settings.Nfs.Enabled)
            {
                NfsRequestRecorder recorder = (operation, status, start, end, bytesIn, bytesOut, container, client) =>
                    analyticsHost.RecordRequest(AnalyticsProtocolEnum.Nfs, operation, status, start, end, end, bytesIn, bytesOut, container, null, client);
                Nfs = await NfsFrontend.StartAsync(_Settings, _Db, FileSystem, _FileData, NfsExports, FileState, _NodeId, recorder, _Logging, FileHandles, token).ConfigureAwait(false);
                IExtentStorageDriver nfsCapacity = _Storage;
                Nfs.FileSystem.CapacitySource = t => nfsCapacity.GetCapacityAsync(t);
                _AnalyticsGauges.Nfs = Nfs;
            }
            if (_Db.Smb != null)
            {
                // FP8.2: accounts and shares are records whether or not SMB listens, so they can be prepared before it is on.
                SmbAccounts = new SmbAccountService(_Db, _Settings, _Logging);
                await SmbAccounts.InitializeAsync(token).ConfigureAwait(false);
                SmbShares = new SmbShareService(_Db, FileSystem, SmbAccounts, _Settings, _Logging);
            }

            if (_Settings.Rest.Enabled) StartRest(containers, writes, reads, deletes, expiry, search, statistics, rehydration, multipart, dataTypeService);

            if (_Settings.S3.Enabled)
            {
                _S3Handler = new S3ProtocolHandler(containers, writes, reads, deletes, search, multipart, _Db, _Settings.S3, _Logging, dataTypeService);
                _S3Handler.MaxPutObjectBytes = _Settings.Storage.MaxObjectBytes;
                _S3Handler.Snapshots = ContainerSnapshots;
                _S3Handler.AttachAnalytics(analyticsHost);
                _S3Handler.Start();
                _Logging.Info(_Header + "S3 listener started on port " + _Settings.S3.Port);
                if (_Settings.S3.UsesDefaultSecret)
                {
                    _Logging.Warn(_Header + "S3 requests must be signed (S3.AllowAnonymous is false), but S3.StaticSecretKey is still the published default. "
                        + "Set S3.StaticSecretKey or PEPPERX_S3_STATIC_SECRET_KEY to a secret of your own.");
                }
            }

            if (_Settings.Resp.Enabled)
            {
                if (_DataTypes == null) throw new InvalidOperationException("RESP needs the data-type engine; the metadata driver provides no structured values.");
                bool cluster = _MemoryStore == null && _Db is PepperX.Core.Database.Postgresql.PostgresqlMetadataDatabaseDriver;
                PubSub = cluster ? new PostgresqlPubSubBroker(_Db, _NodeId, _Logging) { Liveness = _Liveness } : new LocalPubSubBroker();
                await PubSub.StartAsync(token).ConfigureAwait(false);
                Blocking = new BlockingRegistry(_Events, cluster ? _Db.Events : null, _NodeId, _Logging) { Liveness = _Liveness };
                await Blocking.StartAsync(token).ConfigureAwait(false);
                KeyspaceNotifier = new RespKeyspaceNotifier(_Settings.Resp, PubSub, _Events, _Db, _Logging, _Liveness);
                _RespHandler = new RespProtocolHandler(containers, _Db, _Settings, _DataTypes, _MemoryStore, _Logging, _NodeId, PubSub, Blocking, _Storage) { Liveness = _Liveness };
                _RespHandler.AttachAnalytics(analyticsHost);
                _RespHandler.SettingsUpdates = SettingsUpdates;
                _RespHandler.Snapshots = ContainerSnapshots;
                _AnalyticsGauges.Resp = _RespHandler;
                await _RespHandler.LoadFunctionDirectoryAsync(token).ConfigureAwait(false);
                _RespHandler.Start();
                if (dataTypeService != null && _RespHandler.SharedScripts != null) dataTypeService.AttachScripts(_RespHandler.SharedScripts, _RespHandler.MakeRoomForScript);
                _Logging.Info(_Header + "RESP listener started on port " + _Settings.Resp.Port);
                _Logging.Info(_Header + DescribeScripting(_Settings.Resp.Scripting));
            }

            if (_Settings.Websocket.Enabled)
            {
                _WsHandler = new WebsocketProtocolHandler(containers, writes, reads, deletes, expiry, search, statistics, _Events, _Settings.Websocket, _Settings.Notifications, _Logging, dataTypeService);
                _WsHandler.Backups = Backups;
                _WsHandler.Snapshots = ContainerSnapshots;
                _WsHandler.Storage = StorageAdmin;
                _WsHandler.Files = FileSystem;
                _WsHandler.NfsExports = NfsExports;
                _WsHandler.SmbShares = SmbShares;
                _WsHandler.SmbAccounts = SmbAccounts;
                _WsHandler.SmbFrontend = () => Smb;
                _WsHandler.Memory = MemoryAdmin;
                _WsHandler.Mode = _Mode;
                _WsHandler.AttachAnalytics(analyticsHost);
                _AnalyticsGauges.Websocket = _WsHandler;
                _WsHandler.Start();
                _Logging.Info(_Header + "WebSocket listener started on port " + _Settings.Websocket.Port);
            }

            if (_Settings.Mcp.Enabled)
            {
                _McpHandler = new McpProtocolHandler(containers, writes, reads, deletes, expiry, search, statistics, _Settings.Mcp, _Logging, dataTypeService);
                _McpHandler.Backups = Backups;
                _McpHandler.Snapshots = ContainerSnapshots;
                _McpHandler.Storage = StorageAdmin;
                _McpHandler.Files = FileSystem;
                _McpHandler.KeyRenames = _Db.KeyRenames;
                _McpHandler.Memory = MemoryAdmin;
                _McpHandler.AttachAnalytics(analyticsHost);
                _AnalyticsGauges.Mcp = _McpHandler;
                _McpHandler.Start();
                _Logging.Info(_Header + "MCP listeners started on ports " + _Settings.Mcp.HttpPort + " (HTTP) and " + _Settings.Mcp.TcpPort + " (TCP)");
            }

            if (_Settings.Smb.Enabled)
            {
                if (SmbAccounts == null || SmbShares == null) throw new InvalidOperationException("SMB needs a metadata driver that keeps SMB shares and accounts.");
                IExtentStorageDriver capacity = _Storage;
                Smb = new SmbFrontend(_Db, FileSystem, Namespace, _FileData, FileState, SmbShares, SmbAccounts, _Settings, _NodeId, _Logging) { Liveness = _Liveness };
                Smb.Recorder = SmbRecorder(analyticsHost);
                Smb.Events = _Events;
                Smb.CapacitySource = t => capacity.GetCapacityAsync(t);
                await Smb.StartAsync(token).ConfigureAwait(false);
                _AnalyticsGauges.Smb = Smb;
            }

            analyticsHost.Liveness = _Liveness;
            await analyticsHost.StartAsync(token).ConfigureAwait(false);

            _StartupBanner = BuildBanner();
            _Logging.Info(_Header + _StartupBanner);
        }

        /// <summary>
        /// Start the host and block until the token is cancelled, then shut down gracefully.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RunAsync(CancellationToken token)
        {
            await StartAsync(token).ConfigureAwait(false);

            try
            {
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown.
            }

            await StopAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Make another SMB listener over this controller's shares, accounts, and file services, with its own SMB settings
        /// (port, dialects, guest). For tests and tools that need a listener whether or not <c>Smb.Enabled</c> is set; the
        /// caller starts and stops it. The server must be started.
        /// </summary>
        /// <param name="settings">Settings the listener reads; only the <c>Smb</c> section differs from the server's in practice.</param>
        /// <returns>The listener, not started.</returns>
        /// <exception cref="InvalidOperationException">The server is not started, or its metadata driver keeps no SMB records.</exception>
        public SmbFrontend CreateSmbFrontend(PepperXSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (_Db == null || FileSystem == null || Namespace == null || _FileData == null || FileState == null || _Storage == null)
                throw new InvalidOperationException("Start the server before making an SMB listener.");
            if (SmbShares == null || SmbAccounts == null) throw new InvalidOperationException("SMB needs a metadata driver that keeps SMB shares and accounts.");
            IExtentStorageDriver capacity = _Storage;
            SmbFrontend frontend = new SmbFrontend(_Db, FileSystem, Namespace, _FileData, FileState, SmbShares, SmbAccounts, settings, _NodeId, _Logging);
            if (Analytics != null) frontend.Recorder = SmbRecorder(Analytics);
            frontend.CapacitySource = t => capacity.GetCapacityAsync(t);
            return frontend;
        }

        /// <summary>
        /// Stop the listeners and dispose dependencies.
        /// </summary>
        /// <returns>Task.</returns>
        public async Task StopAsync()
        {
            _Logging.Info(_Header + "shutting down");

            try { _RestServer?.Stop(); } catch (Exception) { }
            _RestServer?.Dispose();

            _S3Handler?.Stop();
            _RespHandler?.Stop();
            KeyspaceNotifier?.Dispose();
            KeyspaceNotifier = null;
            Blocking?.Dispose();
            Blocking = null;
            PubSub?.Dispose();
            PubSub = null;
            _WsHandler?.Stop();
            _McpHandler?.Stop();
            if (Nfs != null)
            {
                await Nfs.DisposeAsync().ConfigureAwait(false);
                Nfs = null;
            }
            if (Smb != null)
            {
                try
                {
                    await Smb.StopAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "SMB stop failed: " + ex.Message);
                }
                Smb = null;
            }

            if (Analytics != null)
            {
                try
                {
                    await Analytics.StopAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "analytics stop failed: " + ex.Message);
                }
                Analytics.Dispose();
                Analytics = null;
            }

            // The job host stops first: its workers use the sweep and the handle service.
            if (StorageAdmin != null) await StorageAdmin.JobHost.DisposeAsync().ConfigureAwait(false);
            _Sweeper?.Dispose();
            _Compactor?.Dispose();
            FileHandles?.Dispose();
            FileHandles = null;
            _FileData?.Dispose();
            _ManifestWriter?.Dispose();
            _Janitor?.Dispose();
            if (FileState != null)
            {
                await FileState.DisposeAsync().ConfigureAwait(false);
                FileState = null;
                FileSystem = null;
            }
            if (StorageAdmin != null) await StorageAdmin.DisposeAsync().ConfigureAwait(false);
            if (_Maintenance != null)
            {
                await _Maintenance.DisposeAsync().ConfigureAwait(false);
                _Maintenance = null;
            }
            TelemetryMonitor?.Dispose();
            UnregisterTelemetry();

            if (_ActiveExpiry != null)
            {
                try
                {
                    await _ActiveExpiry.StopAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "active expiry stop failed: " + ex.Message);
                }
                _ActiveExpiry.Dispose();
                _ActiveExpiry = null;
            }

            if (_Snapshots != null)
            {
                try
                {
                    await _Snapshots.StopAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging.Warn(_Header + "snapshot flush on shutdown failed: " + ex.Message);
                }
                _Snapshots.Dispose();
            }
            if (ClusterWideSettings != null) await ClusterWideSettings.DisposeAsync().ConfigureAwait(false);
            _Heartbeat?.Dispose();
            _FolderTimes?.Dispose();
            _Events?.Dispose();
            _Cache?.Dispose();
            _LocalLocks?.Dispose();
            if (_Storage is IAsyncDisposable storage) await storage.DisposeAsync().ConfigureAwait(false);

            if (_MemoryStore != null)
            {
                // D14: nothing persists in Memory mode, so say what this stop discards.
                _ShutdownSummary = "Memory mode: discarding " + _MemoryStore.Keys.Count + " keys and " + _MemoryStore.Accountant.UsedBytes + " bytes";
                _Logging.Warn(_Header + _ShutdownSummary);
            }

            _DataTypes?.Dispose();
            _DataTypes = null;

            if (_Db != null) await _Db.DisposeAsync().ConfigureAwait(false);
            _MemoryStore?.Dispose();
        }

        #endregion

        #region Private-Methods

        private static string DescribeScripting(ScriptingSettings settings)
        {
            if (!settings.Enabled) return "scripts are turned off";
            string also = settings.AllowOnCommandInterface ? (settings.AllowOnMcp ? " for RESP, REST, WebSockets, and MCP" : " for RESP, REST, and WebSockets") : (settings.AllowOnMcp ? " for RESP and MCP" : " for RESP");
            return "scripts are on" + also + ": "
                + (settings.MaxDurationMs > 0 ? settings.MaxDurationMs + " ms" : "no time limit") + ", "
                + settings.MaxMemoryBytes + " bytes each, " + settings.MaxTotalMemoryBytes + " bytes in all, "
                + settings.MaxCommandsPerScript + " commands, "
                + (settings.MaxConcurrent > 0 ? settings.MaxConcurrent : Environment.ProcessorCount) + " at once"
                + (settings.SharedPathEnabled ? ", side by side when they use only their declared keys (Memory mode)" : String.Empty);
        }

        private void ForceMemoryModeSettings()
        {
            // D2: a Memory-mode node is a single node, so cross-node delete coordination and cluster notification
            // fan-out have no peers. Forced off with a warning rather than refusing to start.
            if (_Settings.Cluster.DeleteCoordinationMode != DeleteCoordinationModeEnum.Local)
            {
                _Settings.Cluster.DeleteCoordinationMode = DeleteCoordinationModeEnum.Local;
                Warn("Memory mode: Cluster.DeleteCoordinationMode forced to Local (a Memory-mode node has no peers)");
            }

            if (_Settings.Storage.Distributed.Seeds.Count > 0)
                Warn("Memory mode: Storage.Distributed.Seeds is ignored (a Memory-mode node keeps its data in its own memory)");

            if (_Settings.Notifications.ClusterFanout)
            {
                _Settings.Notifications.ClusterFanout = false;
                Warn("Memory mode: Notifications.ClusterFanout forced to false (a Memory-mode node has no peers)");
            }
        }

        // One SMB operation goes to analytics as every other protocol's does, so it counts for slow requests too.
        private static SmbRequestRecorder SmbRecorder(AnalyticsHost analytics)
        {
            return (operation, status, start, end, bytesIn, bytesOut, container, client) =>
                analytics.RecordRequest(AnalyticsProtocolEnum.Smb, operation, status, start, end, end, bytesIn, bytesOut, container, null, client);
        }

        private void RegisterTelemetry()
        {
            DataTypeTelemetry.ServerStarted(_Mode);
            SearchTelemetry.Initialize();
            _TelemetryRegistered = true;
            if (_MemoryStore != null) MemoryTelemetry.Register(_MemoryStore);
            if (_Snapshots != null) DataTypeTelemetry.RegisterSnapshotWriter(_Snapshots);
        }

        private void UnregisterTelemetry()
        {
            if (_MemoryStore != null) MemoryTelemetry.Unregister(_MemoryStore);
            if (_Snapshots != null) DataTypeTelemetry.UnregisterSnapshotWriter(_Snapshots);
            if (_TelemetryRegistered) DataTypeTelemetry.ServerStopped(_Mode);
            _TelemetryRegistered = false;
        }

        private void Warn(string message)
        {
            _StartupWarnings.Add(message);
            _Logging.Warn(_Header + message);
        }

        private string BuildBanner()
        {
            string banner = Constants.ProductName + " v" + Constants.ProductVersion + " started in " + _Mode + " mode (node " + _NodeId + ")";
            if (_MemoryStore != null)
            {
                banner += ": data is held in memory only and is lost when the process stops; limit "
                    + _MemoryStore.MaxMemoryBytes + " bytes, policy " + EvictionPolicyNames.ToRedisName(_MemoryStore.EvictionPolicy);
            }

            return banner;
        }

        private void StartRest(ContainerService containers, ObjectWriteService writes, ObjectReadService reads, ObjectDeleteService deletes, ObjectExpiryService expiry, SearchService search, StatisticsService statistics, RehydrationService rehydration, MultipartUploadService multipart, DataTypeService? dataTypes)
        {
            WebserverSettings webserverSettings = new WebserverSettings(_Settings.Rest.Hostname, _Settings.Rest.Port, _Settings.Rest.Ssl);

            // Without keep-alive the server closes the TCP connection after every response, forcing clients to
            // reconnect per request. That dominates latency on a data-plane API, so it is enabled here.
            webserverSettings.IO.EnableKeepAlive = true;

            // Watson seeds every response with default headers that are request headers by nature:
            // Accept, Accept-Language, Accept-Charset, Cache-Control, Connection, and Host. They are
            // meaningless coming back from a server, "Connection: close" contradicted the keep-alive
            // enabled above -- strict HTTP parsers (Node's among them) reject such a response
            // outright -- and "Host" leaked the node's internal container hostname to every caller.
            //
            // Cleared wholesale rather than removed by name so a future Watson version cannot
            // reintroduce one. Content-Length, Date, and Connection are emitted by the HTTP stack
            // itself and are unaffected; everything PepperX wants on a response is set explicitly.
            webserverSettings.Headers.DefaultHeaders.Clear();

            _RestServer = new Webserver(webserverSettings, DefaultRouteAsync);
            _RestServer.Serializer = new PepperXWatsonSerializer();

            _RestServer.Routes.Preflight = PreflightAsync;
            _RestServer.Routes.PreRouting = PreRoutingAsync;
            _RestServer.Routes.PostRouting = PostRoutingAsync;

            _RestServer.UseOpenApi(api =>
            {
                api.Info.Title = Constants.ProductName + " REST API";
                api.Info.Version = Constants.ProductVersion;
                api.Info.Description = "High-performance key-value store with rich metadata, immutable extents, and dual persistence. This backend is unauthenticated by design.";
                api.Info.License = new OpenApiLicense { Name = "MIT" };
                api.EnableSwaggerUi = true;
                api.Tags.Add(new OpenApiTag { Name = "Health", Description = "Health and liveness" });
                api.Tags.Add(new OpenApiTag { Name = "Containers", Description = "Container management" });
                api.Tags.Add(new OpenApiTag { Name = "Objects", Description = "Object read, write, metadata, and listing" });
                api.Tags.Add(new OpenApiTag { Name = "Search", Description = "Cross-container search" });
                api.Tags.Add(new OpenApiTag { Name = "Admin", Description = "Statistics, nodes, and rehydration" });
                api.Tags.Add(new OpenApiTag { Name = "Request History", Description = "Captured request observability" });
                DataTypeOpenApi.Register(api);
                AdminOpenApi.Register(api);
                AnalyticsOpenApi.Register(api);
                SnapshotRoutes.RegisterOpenApi(api);
                FileSystemOpenApi.Register(api);
                SmbRoutes.RegisterOpenApi(api);
                api.Tags.Add(new OpenApiTag { Name = "Backups", Description = "Backups and restore (Durable mode)" });
                api.Tags.Add(new OpenApiTag { Name = "File sharing", Description = "NFS exports: the folders NFS clients mount, with client networks, read-only, and squash" });
                api.Tags.Add(new OpenApiTag { Name = "Versioning", Description = "Object versioning: container versioning state and version retention, version listings, version reads, permanent version deletes, and restore" });
            });

            new HealthRoutes(_StartUtc, _Mode).Register(_RestServer);
            new ContainerRoutes(containers, multipart).Register(_RestServer);
            new ObjectRoutes(writes, reads, deletes, expiry, search, dataTypes).Register(_RestServer);
            new CommandRoutes(dataTypes).Register(_RestServer);
            new SearchRoutes(search).Register(_RestServer);
            new IndexRoutes(dataTypes).Register(_RestServer);
            new AdminRoutes(statistics, rehydration, _Settings, _NodeId, _Logging, _MemoryStore, code => _ExitProcess(code)) { Backups = Backups, SettingsUpdates = SettingsUpdates, ClusterWideSettings = ClusterWideSettings, MemoryAdmin = MemoryAdmin, DataTypes = dataTypes }.Register(_RestServer);
            if (Backups != null) new BackupRoutes(Backups).Register(_RestServer);
            if (ContainerSnapshots != null) new SnapshotRoutes(ContainerSnapshots).Register(_RestServer);
            if (StorageAdmin != null) new StorageRoutes(StorageAdmin).Register(_RestServer);
            new RequestHistoryRoutes(_Db!, _Settings.RequestHistory).Register(_RestServer);
            new KeyRenameRoutes(_Db!).Register(_RestServer);
            if (SmbShares != null && SmbAccounts != null) new SmbRoutes(SmbShares, SmbAccounts, () => Smb).Register(_RestServer);
            if (FileSystem != null) new FileSystemRoutes(FileSystem).Register(_RestServer);
            if (FileSystem != null) new FileHoldRoutes(FileSystem).Register(_RestServer);
            if (FileSystem != null) new FileStateInstanceRoutes(FileSystem).Register(_RestServer);
            if (NfsExports != null) new NfsExportRoutes(NfsExports).Register(_RestServer);
            if (Analytics != null) new AnalyticsRoutes(Analytics).Register(_RestServer);

            _RestServer.Start();
        }

        private static async Task PreflightAsync(HttpContextBase context)
        {
            context.Response.StatusCode = 200;
            AddCors(context);
            context.Response.Headers.Add("Access-Control-Max-Age", "86400");
            await context.Response.Send().ConfigureAwait(false);
        }

        private static async Task PreRoutingAsync(HttpContextBase context)
        {
            context.Timestamp.Start = DateTime.UtcNow;
            context.Response.ContentType = Constants.JsonContentType;
            AddCors(context);
            PepperXTelemetry.HttpRequestStarted();
            await Task.CompletedTask.ConfigureAwait(false);
        }

        private async Task PostRoutingAsync(HttpContextBase context)
        {
            context.Timestamp.End = DateTime.UtcNow;

            _Logging.Debug(
                _Header +
                context.Request.Method + " " +
                context.Request.Url.RawWithQuery + " " +
                context.Response.StatusCode + " (" +
                (context.Timestamp.TotalMs.HasValue ? context.Timestamp.TotalMs.Value.ToString("F2") : "?") + "ms)");

            RecordHttpMetrics(context);
            if (context.Request.Method != WatsonWebserver.Core.HttpMethod.OPTIONS) Analytics?.RecordRest(context, _RestForwarded);

            if (_Settings.RequestHistory.Enabled && context.Request.Method != WatsonWebserver.Core.HttpMethod.OPTIONS)
            {
                _Capture?.Capture(context);
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }

        private static void RecordHttpMetrics(HttpContextBase context)
        {
            PepperXTelemetry.HttpRequestEnded();

            double seconds = context.Timestamp.TotalMs.HasValue ? context.Timestamp.TotalMs.Value / 1000.0 : 0.0;
            string method = context.Request.Method.ToString();
            string route = RestRouteNormalizer.Normalize(context.Request.Url.RawWithoutQuery);
            long requestBytes = context.Request.ContentLength >= 0 ? context.Request.ContentLength : -1;
            long responseBytes = context.Response.ContentLength >= 0 ? context.Response.ContentLength : -1;

            PepperXTelemetry.RecordHttp(method, route, context.Response.StatusCode, seconds, requestBytes, responseBytes);
        }

        private static async Task DefaultRouteAsync(HttpContextBase context)
        {
            context.Response.StatusCode = 404;
            context.Response.ContentType = Constants.JsonContentType;
            await context.Response.Send("{\"Error\":\"NotFound\",\"Message\":\"No matching route.\",\"StatusCode\":404}").ConfigureAwait(false);
        }

        private static void AddCors(HttpContextBase context)
        {
            // Watson's OpenAPI document handler emits its own Access-Control-Allow-Origin, and it runs
            // after pre-routing. Adding ours as well produced "Access-Control-Allow-Origin: *, *",
            // which browsers reject as a malformed origin list -- that broke the dashboard's API
            // Explorer, which fetches this document. Its header is already permissive, so we defer.
            if (!IsOpenApiDocument(context))
            {
                context.Response.Headers.Add("Access-Control-Allow-Origin", "*");
            }

            context.Response.Headers.Add("Access-Control-Allow-Methods", "GET, POST, PUT, PATCH, DELETE, OPTIONS, HEAD");
            context.Response.Headers.Add("Access-Control-Allow-Headers", AllowedHeaders(context.Request.Headers.Get("Access-Control-Request-Headers")));
            // Without this, browser code cannot read the PepperX response headers (only the CORS-safelisted
            // ones such as Content-Type are visible to fetch by default).
            context.Response.Headers.Add("Access-Control-Expose-Headers", "Content-Range, Content-Length, ETag, x-pepperx-labels, x-pepperx-tags, x-pepperx-object, "
                + Constants.ExtentIdHeader + ", " + Constants.Sha256Header + ", " + Constants.Md5Header + ", " + Constants.ObjectAvailableHeader + ", " + Constants.ExpiresUtcHeader + ", "
                + Constants.ValueTypeHeader + ", " + Constants.MemberCountHeader + ", " + Constants.VersionHeader + ", "
                + Constants.ObjectIdHeader + ", " + Constants.FileModeHeader + ", " + Constants.FileUidHeader + ", " + Constants.FileGidHeader + ", "
                + Constants.FileMtimeHeader + ", " + Constants.ChangeCounterHeader + ", " + Constants.FileEofHeader + ", " + Constants.WriteVerifierHeader + ", "
                + PepperX.Server.Api.ObjectVersions.VersionIdHeader + ", " + PepperX.Server.Api.ObjectVersions.DeleteMarkerHeader);
        }

        private const string FixedAllowedHeaders = "Content-Type, Authorization, Range, X-Api-Key, x-pepperx-labels, x-pepperx-tags, x-pepperx-object, "
            + Constants.TtlSecondsHeader + ", " + Constants.ExpiresUtcHeader + ", " + Constants.NoExpiryHeader + ", " + Constants.FileClientHeader;

        /// <summary>
        /// The preflight's allowed headers: PepperX's own, plus any header the browser asks for, so a
        /// gateway credential in a custom header (for example a Switchboard API key header) reaches the node.
        /// Only valid header-name tokens are echoed. Allowing a header grants nothing on PepperX, which
        /// has no authentication, and with a wildcard origin browsers send no cookies.
        /// </summary>
        /// <param name="requested">The Access-Control-Request-Headers value, or null.</param>
        /// <returns>The Access-Control-Allow-Headers value.</returns>
        public static string AllowedHeaders(string? requested)
        {
            if (String.IsNullOrWhiteSpace(requested)) return FixedAllowedHeaders;

            HashSet<string> present = new HashSet<string>(FixedAllowedHeaders.Split(',').Select(h => h.Trim()), StringComparer.OrdinalIgnoreCase);
            StringBuilder result = new StringBuilder(FixedAllowedHeaders);
            foreach (string part in requested.Split(','))
            {
                string name = part.Trim();
                if (name.Length == 0 || name.Length > 128 || !IsHeaderToken(name) || !present.Add(name)) continue;
                result.Append(", ").Append(name);
            }
            return result.ToString();
        }

        private static bool IsHeaderToken(string name)
        {
            foreach (char c in name)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || "!#$%&'*+-.^_`|~".IndexOf(c) >= 0;
                if (!ok) return false;
            }
            return true;
        }

        private static bool IsOpenApiDocument(HttpContextBase context)
        {
            string path = context.Request.Url.RawWithoutQuery ?? String.Empty;
            return path.Equals(OpenApiDocumentPath, StringComparison.OrdinalIgnoreCase);
        }

        #endregion
    }
}
