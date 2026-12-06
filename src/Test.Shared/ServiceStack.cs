namespace Test.Shared
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Caching;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Helpers;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage.Disk;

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
        public DiskExtentStorageDriver Storage { get; }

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

        #endregion

        #region Private-Members

        private ServiceStack(string nodeId, IMetadataDatabaseDriver db, DiskExtentStorageDriver storage, LocalLockRegistry locks, ContainerCacheManager cache,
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
        /// <returns>A wired service stack.</returns>
        public static async Task<ServiceStack> CreateAsync(IMetadataDatabaseDriver db, string storageRoot, DeleteCoordinationModeEnum mode, string? nodeId = null, CancellationToken token = default,
            NotificationSettings? notifications = null)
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

            DiskExtentStorageDriver storage = new DiskExtentStorageDriver(settings.Storage.Disk);
            await storage.InitializeAsync(token).ConfigureAwait(false);

            LocalLockRegistry locks = new LocalLockRegistry();
            ContainerCacheManager cache = new ContainerCacheManager();
            ObjectEventBus events = new ObjectEventBus(settings.Notifications, resolvedNode, db);
            if (events.ClusterFanout) await events.StartAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            ObjectDeleteService deletes = new ObjectDeleteService(db, storage, settings, locks, cache, null, events);
            ObjectReadService reads = new ObjectReadService(db, storage, settings, locks, cache, resolvedNode);
            ObjectWriteService writes = new ObjectWriteService(db, storage, settings, reads, deletes, cache, null, events);
            ObjectExpiryService expiry = new ObjectExpiryService(db, storage, events);
            ExpirySweeperService sweeper = new ExpirySweeperService(db, deletes, settings, events);
            ContainerService containers = new ContainerService(db, storage, deletes, cache);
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
        public void Dispose()
        {
            Sweeper.Dispose();
            Events.Dispose();
        }

        #endregion
    }
}
