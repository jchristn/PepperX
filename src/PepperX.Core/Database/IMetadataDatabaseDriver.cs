namespace PepperX.Core.Database
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;

    /// <summary>
    /// Provider-neutral metadata database driver. Exposes domain-specific method groups rather than a generic
    /// repository. PepperX ships with a PostgreSQL implementation.
    /// </summary>
    public interface IMetadataDatabaseDriver : IDisposable, IAsyncDisposable
    {
        /// <summary>
        /// The provider type.
        /// </summary>
        DatabaseTypeEnum DatabaseType { get; }

        /// <summary>
        /// Container data access.
        /// </summary>
        IContainerMethods Containers { get; }

        /// <summary>
        /// Extent data access.
        /// </summary>
        IExtentMethods Extents { get; }

        /// <summary>
        /// Read lease data access.
        /// </summary>
        IReadLeaseMethods ReadLeases { get; }

        /// <summary>
        /// Node data access.
        /// </summary>
        INodeMethods Nodes { get; }

        /// <summary>
        /// Request history data access.
        /// </summary>
        IRequestHistoryMethods RequestHistory { get; }

        /// <summary>
        /// S3 multipart upload data access.
        /// </summary>
        IMultipartMethods MultipartUploads { get; }

        /// <summary>
        /// Event broadcast channel used for cross-node object notifications.
        /// </summary>
        IEventMethods Events { get; }

        /// <summary>
        /// Whole-value access to structured values for snapshots, rehydration, and the janitor, or null when
        /// the driver does not persist structured values (Memory mode). Added in v0.2.0 with a default
        /// implementation so existing drivers keep their shape.
        /// </summary>
        IStructuredValueMethods? StructuredValues => null;

        /// <summary>
        /// Scripts shared by all nodes, or null in Memory mode, where each process keeps its own.
        /// </summary>
        IScriptMethods? Scripts => null;

        /// <summary>
        /// Function libraries shared by all nodes, or null in Memory mode, where each process keeps its own.
        /// </summary>
        IFunctionMethods? Functions => null;

        /// <summary>
        /// Backups and extent references (D37), or null when the driver keeps no extent files (Memory mode, where
        /// backups are refused). Added in v0.2.0 with a default implementation so existing drivers keep their shape.
        /// </summary>
        IBackupMethods? Backups => null;

        /// <summary>
        /// Container snapshots, schedules, and clone lineage, or null when the database keeps none (Memory mode keeps them in the
        /// snapshot service itself).
        /// </summary>
        ISnapshotMethods? Snapshots => null;

        /// <summary>
        /// Rows that name shards, or null when extents are not kept on storage nodes.
        /// </summary>
        IExtentShardMethods? Shards => null;

        /// <summary>
        /// The object manifest queue and segments (FP1.5), or null when nothing rebuilds from storage (Memory mode).
        /// </summary>
        IManifestMethods? Manifests => null;

        /// <summary>
        /// Storage nodes, volumes, and protection policies, or null when extents are not kept on storage nodes.
        /// </summary>
        IStorageClusterMethods? StorageCluster => null;

        /// <summary>
        /// Settings that apply to every controller. Null in Memory mode.
        /// </summary>
        IClusterSettingsMethods? ClusterSettings => null;

        /// <summary>
        /// Background work on stored data. Null in Memory mode.
        /// </summary>
        IStorageJobMethods? StorageJobs => null;

        /// <summary>
        /// Background jobs of every kind and the schedules that enqueue recurring ones (archive/FILE_PROTOCOLS_PLAN.md F27). Both modes
        /// have it; null only in drivers that run no jobs.
        /// </summary>
        IJobMethods? Jobs => null;

        /// <summary>
        /// The database side of the <c>Rename</c> job kind (archive/FILE_PROTOCOLS_PLAN.md F25). Null in Memory mode, where a rename is
        /// synchronous.
        /// </summary>
        IRenameJobMethods? RenameJobs => null;

        /// <summary>
        /// Rebalance plans. Null in Memory mode.
        /// </summary>
        IRebalanceMethods? Rebalance => null;

        /// <summary>
        /// Comparison of storage nodes with the rows, and protection summary. Null in Memory mode.
        /// </summary>
        IStorageAuditMethods? StorageAudit => null;

        /// <summary>
        /// What the conversion from the old Disk driver needs, or null where there is nothing to convert.
        /// </summary>
        IStorageConversionMethods? StorageConversion => null;

        /// <summary>
        /// The keys the 0.7.0 migration renamed (F20). Null in Memory mode, which has nothing to migrate.
        /// </summary>
        IKeyRenameMethods? KeyRenames => null;

        /// <summary>
        /// Stored NFS exports and the NFS filehandle secret (FP7.2).
        /// </summary>
        INfsExportMethods? NfsExports => null;

        /// <summary>
        /// SMB shares and API accounts (FP8.2): PostgreSQL in Durable mode, process memory in Memory mode.
        /// </summary>
        ISmbMethods? Smb => null;

        /// <summary>
        /// Takes back what file protocol clients cache of an object before it changes (archive/FILE_PROTOCOLS_PLAN.md FP13). Null until the node
        /// has file protocol state, and then every change of an object asks it.
        /// </summary>
        CachingGrantService? CachingGrants { get; set; }

        /// <summary>
        /// The per-controller entry cache (FP3.2), or null where paths are not resolved through an entry tree.
        /// </summary>
        EntryCache? EntryCache => null;

        /// <summary>
        /// Namespace methods (FP3): names, links, and folders.
        /// </summary>
        INamespaceMethods? Namespace => null;

        /// <summary>
        /// Unlink while open (archive/FILE_PROTOCOLS_PLAN.md F26): open handles by object ID and deferred deletes, or null where file
        /// protocol hosts cannot hold objects open.
        /// </summary>
        IDeferredDeleteMethods? DeferredDeletes => null;

        /// <summary>
        /// Initialize the driver: open the connection pool and apply pending migrations.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task InitializeAsync(CancellationToken token = default);

        /// <summary>
        /// Report the approximate size of the database in bytes.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Database size in bytes.</returns>
        Task<long> GetDatabaseSizeBytesAsync(CancellationToken token = default);

        /// <summary>
        /// Close the driver and release its connection pool.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task CloseAsync(CancellationToken token = default);
    }
}
