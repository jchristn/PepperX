namespace Test.Shared
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Caching;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Memory;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;

    /// <summary>
    /// A fully wired set of PepperX services over a given database and a storage root, used by service-layer
    /// tests. Multiple stacks can share one database and one storage root to simulate a cluster.
    /// </summary>
    public sealed class ServiceStack : IDisposable
    {
        #region Public-Members

        /// <summary>This node's identifier.</summary>
        public string NodeId { get; }

        /// <summary>Metadata database driver.</summary>
        public IMetadataDatabaseDriver Db { get; }

        /// <summary>Storage driver.</summary>
        public IExtentStorageDriver Storage { get; }

        /// <summary>Container service.</summary>
        public ContainerService Containers { get; }

        /// <summary>Object write service.</summary>
        public ObjectWriteService Writes { get; }

        /// <summary>Object read service.</summary>
        public ObjectReadService Reads { get; }

        /// <summary>Object delete service.</summary>
        public ObjectDeleteService Deletes { get; }

        /// <summary>Search service.</summary>
        public SearchService Search { get; }

        /// <summary>Statistics service.</summary>
        public StatisticsService Statistics { get; }

        /// <summary>Rehydration service.</summary>
        public RehydrationService Rehydration { get; }

        /// <summary>Janitor service.</summary>
        public JanitorService Janitor { get; }

        /// <summary>Multipart upload service.</summary>
        public MultipartUploadService Multipart { get; }

        /// <summary>S3 settings (the same instance the multipart service reads; tests may tune limits).</summary>
        public S3Settings S3 { get; }

        /// <summary>The local lock registry.</summary>
        public LocalLockRegistry LocalLocks { get; }

        /// <summary>The per-container cache manager.</summary>
        public ContainerCacheManager Cache { get; }

        /// <summary>The settings this stack was built with.</summary>
        public PepperXSettings Settings { get; }

        /// <summary>Object event bus (local-only unless the stack was built with cluster fan-out).</summary>
        public ObjectEventBus Events { get; }

        /// <summary>Object expiry service.</summary>
        public ObjectExpiryService Expiry { get; }

        /// <summary>Expiry sweeper (not started; tests call <see cref="ExpirySweeperService.RunOnceAsync"/>).</summary>
        public ExpirySweeperService Sweeper { get; }

        /// <summary>
        /// The file data path (archive/FILE_PROTOCOLS_PLAN.md FP2) of this node.
        /// </summary>
        public FileDataService FileData { get; private set; }

        /// <summary>
        /// Namespace operations by path (archive/FILE_PROTOCOLS_PLAN.md FP3.5 to FP3.8).
        /// </summary>
        public FsNamespaceService Namespace { get; private set; }

        /// <summary>
        /// The filesystem API's service, without file protocol state (opens and locks).
        /// </summary>
        public FileSystemApiService Files { get; private set; }

        /// <summary>
        /// This stack's job host (F27), with the Rename (Durable), DeferredDelete, and ExpirySweep (Durable) kinds registered. Not
        /// started: a test runs jobs with <see cref="JobHostService.RunPendingAsync"/> or <see cref="JobHostService.RunOneStepAsync"/>,
        /// so until then every reader sees a rename mid-job.
        /// </summary>
        public JobHostService Jobs { get; private set; }

        /// <summary>
        /// Jobs of every kind and their schedules, as the admin API sees them (F27).
        /// </summary>
        public JobService JobAdmin { get; private set; }

        /// <summary>
        /// The in-process liveness registry of this stack's loops.
        /// </summary>
        public LivenessRegistry Liveness { get; private set; } = new LivenessRegistry();

        /// <summary>
        /// Open handles by object ID and unlink while open (F26), on this stack's node, with the system clock.
        /// </summary>
        public FsHandleService Handles { get; private set; }

        /// <summary>
        /// The compactor (FP2.5). Not started: tests compact explicitly.
        /// </summary>
        public FileCompactionService Compactor { get; private set; }

        /// <summary>
        /// Manifest writer (Durable mode), or null. Not started: cases run its passes themselves.
        /// </summary>
        public ManifestWriterService? ManifestWriter { get; private set; } = null;

        /// <summary>
        /// Mixed-version gate for inline and multi-piece content (FP1.7).
        /// </summary>
        public ClusterFeatureService Features { get; private set; }

        /// <summary>
        /// The target this stack runs on.
        /// </summary>
        public TestTargetEnum Target { get; private set; } = TestTargetEnum.Durable;

        /// <summary>
        /// The shared store on the Memory target; null on Durable.
        /// </summary>
        public MemoryStore? MemoryStore { get; private set; } = null;

        /// <summary>
        /// The Memory data-type engine over <see cref="MemoryStore"/> on the Memory target; null on Durable.
        /// </summary>
        public IDataTypeEngine? DataTypes { get; private set; } = null;

        #endregion

        #region Private-Members

        private ServiceStack(string nodeId, IMetadataDatabaseDriver db, IExtentStorageDriver storage, LocalLockRegistry locks, ContainerCacheManager cache,
            ContainerService containers, ObjectWriteService writes, ObjectReadService reads, ObjectDeleteService deletes,
            SearchService search, StatisticsService statistics, RehydrationService rehydration, JanitorService janitor, MultipartUploadService multipart, S3Settings s3,
            PepperXSettings settings, ObjectEventBus events, ObjectExpiryService expiry, ExpirySweeperService sweeper)
        {
            Settings = settings;
            Events = events;
            Expiry = expiry;
            Sweeper = sweeper;
            NodeId = nodeId;
            S3 = s3;
            Db = db;
            Storage = storage;
            LocalLocks = locks;
            Cache = cache;
            Containers = containers;
            Writes = writes;
            Reads = reads;
            Deletes = deletes;
            Search = search;
            Statistics = statistics;
            Rehydration = rehydration;
            Janitor = janitor;
            Multipart = multipart;
            Features = new ClusterFeatureService(db, settings, nodeId, storage is PepperX.Core.Storage.Distributed.DistributedExtentStorageDriver distributed ? () => distributed.Cluster.Topology : null);
            writes.MultiPieceGate = Features.RequireContentFormsAsync;
            ManifestWriter = ManifestWriterService.For(db, storage, settings);
            if (ManifestWriter != null) writes.ManifestFlush = ManifestWriter.FlushObjectAsync;
            FileData = new FileDataService(db, storage, writes, settings, null, nodeId);
            Jobs = new JobHostService(db, settings, nodeId, Liveness);
            containers.UseJobs(Jobs);
            (storage as PepperX.Core.Storage.Distributed.DistributedExtentStorageDriver)?.UseJobs(Jobs);
            Namespace = new FsNamespaceService(db, writes, deletes, settings) { Events = events, Jobs = Jobs, Reclaimer = deletes };
            Handles = new FsHandleService(db, deletes, settings, nodeId, FileData);
            if (db.RenameJobs != null) Jobs.Register(new RenameJobHandler(db, settings));
            if (Handles.Available) Jobs.Register(new DeferredDeleteJobHandler(Handles, settings));
            if (db.RenameJobs != null) Jobs.Register(new ExpirySweepJobHandler(sweeper));
            JobAdmin = new JobService(db, settings, Jobs, null, Liveness);
            Files = new FileSystemApiService(db, Namespace, FileData, settings, null, nodeId) { Reads = reads };
            Files.UseJobs(JobAdmin);
            Compactor = new FileCompactionService(db, storage, writes, settings);
            Compactor.UseJobs(Jobs);
            janitor.RegisterJobs(Jobs);
            ManifestWriter?.RegisterJobs(Jobs);
            new VersionRetentionService(db, deletes, settings).RegisterJobs(Jobs);
            writes.PieceListCommitted = Compactor.Enqueue;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build a service stack over a database and storage root.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storageRoot">Storage root directory.</param>
        /// <param name="mode">Delete coordination mode.</param>
        /// <param name="nodeId">Optional node identifier; generated when null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="notifications">Optional notification settings; when null the event bus is local-only (no
        /// Postgres LISTEN/NOTIFY). With <see cref="NotificationSettings.ClusterFanout"/> set, the bus is started
        /// and listening before this returns.</param>
        /// <param name="legacy">The old Disk driver, for data as PepperX had it before storage nodes. Null: a storage node.</param>
        /// <returns>A wired service stack.</returns>
        public static async Task<ServiceStack> CreateAsync(IMetadataDatabaseDriver db, string storageRoot, DeleteCoordinationModeEnum mode, string? nodeId = null, CancellationToken token = default,
            NotificationSettings? notifications = null, IExtentStorageDriver? legacy = null)
        {
            string resolvedNode = nodeId ?? IdGenerator.GenerateNodeId();

            PepperXSettings settings = new PepperXSettings();
            settings.Storage.Disk.RootDirectory = storageRoot;
            settings.Cluster.NodeId = resolvedNode;
            settings.Cluster.DeleteCoordinationMode = mode;
            settings.Cluster.DeleteDrainPollMs = 20;
            settings.Expiry.SweeperEnabled = false;
            if (notifications != null) settings.Notifications = notifications;
            else settings.Notifications.ClusterFanout = false;

            IExtentStorageDriver storage = legacy ?? await TestStorage.StartDriverAsync(db, storageRoot, resolvedNode, settings.Storage.Distributed, token).ConfigureAwait(false);

            LocalLockRegistry locks = new LocalLockRegistry();
            ContainerCacheManager cache = new ContainerCacheManager();
            ObjectEventBus events = new ObjectEventBus(settings.Notifications, resolvedNode, db);
            if (events.ClusterFanout) await events.StartAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            ObjectDeleteService deletes = new ObjectDeleteService(db, storage, settings, locks, cache, null, events);
            ObjectReadService reads = new ObjectReadService(db, storage, settings, locks, cache, resolvedNode);
            ObjectWriteService writes = new ObjectWriteService(db, storage, settings, reads, deletes, cache, null, events);
            ObjectExpiryService expiry = new ObjectExpiryService(db, storage, events);
            ExpirySweeperService sweeper = new ExpirySweeperService(db, deletes, settings, events);
            ContainerService containers = new ContainerService(db, storage, deletes, cache) { Files = settings.Files };
            SearchService search = new SearchService(db);
            StatisticsService statistics = new StatisticsService(db, storage, settings);
            RehydrationService rehydration = new RehydrationService(db, storage);
            JanitorService janitor = new JanitorService(db, storage, deletes, settings);
            MultipartUploadService multipart = new MultipartUploadService(db, storage, writes, reads, settings.S3);

            return new ServiceStack(resolvedNode, db, storage, locks, cache, containers, writes, reads, deletes, search, statistics, rehydration, janitor, multipart, settings.S3,
                settings, events, expiry, sweeper);
        }

        /// <summary>
        /// A Durable data-type engine over this stack's driver, storage, and services (PostgreSQL only).
        /// </summary>
        /// <param name="snapshots">Snapshot writer, or null.</param>
        /// <returns>Engine.</returns>
        public PostgresqlDataTypeEngine CreateEngine(StructuredSnapshotWriter? snapshots = null)
        {
            return new PostgresqlDataTypeEngine((PostgresqlMetadataDatabaseDriver)Db, Storage, Settings, Writes, Reads, Deletes, Cache, Events, snapshots);
        }

        /// <summary>
        /// Stop the sweeper and the event bus.
        /// </summary>
        /// <summary>
        /// Build a stack on the target the current test case runs on (<see cref="TestTarget.Current"/>): the given
        /// Durable database and disk root, or a fresh Memory store behind both drivers.
        /// </summary>
        /// <param name="db">Durable database (ignored on the Memory target).</param>
        /// <param name="storageRoot">Disk root (ignored on the Memory target).</param>
        /// <param name="mode">Delete coordination mode (forced to Local on the Memory target, D2).</param>
        /// <param name="nodeId">Node identifier, or null to generate one.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Stack.</returns>
        public static async Task<ServiceStack> CreateForCurrentAsync(IMetadataDatabaseDriver db, string storageRoot, DeleteCoordinationModeEnum mode, string? nodeId = null, CancellationToken token = default)
        {
            if (TestTarget.Current == TestTargetEnum.Memory) return await CreateMemoryAsync(null, nodeId, token).ConfigureAwait(false);
            return await CreateAsync(db, storageRoot, mode, nodeId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Build a Memory-target stack: one store behind the metadata and storage drivers and the data-type engine,
        /// with an inert container cache (D21) and Local delete coordination (D2).
        /// </summary>
        /// <param name="store">Store, or null for a fresh 256 MiB noeviction store.</param>
        /// <param name="nodeId">Node identifier, or null to generate one.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Stack.</returns>
        public static async Task<ServiceStack> CreateMemoryAsync(MemoryStore? store = null, string? nodeId = null, CancellationToken token = default)
        {
            string resolvedNode = nodeId ?? IdGenerator.GenerateNodeId();
            MemoryStore resolvedStore = store ?? TestTarget.NewStore();

            PepperXSettings settings = new PepperXSettings();
            settings.SetMode(ServerModeEnum.Memory);
            settings.Cluster.NodeId = resolvedNode;
            settings.Cluster.DeleteCoordinationMode = DeleteCoordinationModeEnum.Local;
            settings.Cluster.DeleteDrainPollMs = 20;
            settings.Expiry.SweeperEnabled = false;
            settings.Notifications.ClusterFanout = false;

            IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(settings.Database, resolvedStore, null, token).ConfigureAwait(false);
            IExtentStorageDriver storage = ExtentStorageDriverFactory.Create(settings.Storage, resolvedStore);
            await storage.InitializeAsync(token).ConfigureAwait(false);

            LocalLockRegistry locks = new LocalLockRegistry();
            ContainerCacheManager cache = new ContainerCacheManager(null, true);
            ObjectEventBus events = new ObjectEventBus(settings.Notifications, resolvedNode, db);
            ObjectDeleteService deletes = new ObjectDeleteService(db, storage, settings, locks, cache, null, events);
            ObjectReadService reads = new ObjectReadService(db, storage, settings, locks, cache, resolvedNode);
            ObjectWriteService writes = new ObjectWriteService(db, storage, settings, reads, deletes, cache, null, events);
            ObjectExpiryService expiry = new ObjectExpiryService(db, storage, events);
            ExpirySweeperService sweeper = new ExpirySweeperService(db, deletes, settings, events);
            ContainerService containers = new ContainerService(db, storage, deletes, cache) { Files = settings.Files };
            SearchService search = new SearchService(db);
            StatisticsService statistics = new StatisticsService(db, storage, settings, resolvedStore);
            RehydrationService rehydration = new RehydrationService(db, storage);
            JanitorService janitor = new JanitorService(db, storage, deletes, settings);
            MultipartUploadService multipart = new MultipartUploadService(db, storage, writes, reads, settings.S3);

            ServiceStack stack = new ServiceStack(resolvedNode, db, storage, locks, cache, containers, writes, reads, deletes, search, statistics, rehydration, janitor, multipart, settings.S3,
                settings, events, expiry, sweeper);
            stack.Target = TestTargetEnum.Memory;
            stack.MemoryStore = resolvedStore;
            stack.DataTypes = new MemoryDataTypeEngine(resolvedStore, events) { MaxJsonDocumentBytes = settings.Storage.MaxJsonDocumentBytes, RespSettings = settings.Resp };
            stack.Namespace.KeyEngine = stack.DataTypes;
            return stack;
        }

        public void Dispose()
        {
            Jobs.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Compactor.Dispose();
            Handles.Dispose();
            FileData.Dispose();
            Sweeper.Dispose();
            Events.Dispose();
            if (Storage is IAsyncDisposable storage) storage.DisposeAsync().AsTask().GetAwaiter().GetResult();
            if (Target == TestTargetEnum.Memory)
            {
                DataTypes?.Dispose();
                Cache.Dispose();
                Db.DisposeAsync().AsTask().GetAwaiter().GetResult();
                MemoryStore?.Dispose();
            }
        }

        #endregion
    }
}
