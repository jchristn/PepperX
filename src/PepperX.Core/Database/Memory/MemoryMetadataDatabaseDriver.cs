namespace PepperX.Core.Database.Memory
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Database.Memory.Implementations;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Memory;

    /// <summary>
    /// Memory-mode metadata driver: an adapter over a <see cref="MemoryStore"/> that implements every method
    /// group with the PostgreSQL driver's semantics, so services run unchanged. Initialization and closing are
    /// no-ops; the database size is the store's accounted bytes.
    /// </summary>
    public sealed class MemoryMetadataDatabaseDriver : IMetadataDatabaseDriver
    {
        #region Public-Members

        /// <summary>
        /// The provider type.
        /// </summary>
        public DatabaseTypeEnum DatabaseType => DatabaseTypeEnum.Memory;

        /// <summary>
        /// Container data access.
        /// </summary>
        public IContainerMethods Containers
        {
            get
            {
                return _Containers;
            }
        }

        /// <summary>
        /// Extent data access.
        /// </summary>
        public IExtentMethods Extents
        {
            get
            {
                return _Extents;
            }
        }

        /// <summary>
        /// Read lease data access (no-ops, D16).
        /// </summary>
        public IReadLeaseMethods ReadLeases
        {
            get
            {
                return _ReadLeases;
            }
        }

        /// <summary>
        /// Node data access (one row).
        /// </summary>
        public INodeMethods Nodes
        {
            get
            {
                return _Nodes;
            }
        }

        /// <summary>
        /// Request history data access (ring buffer, D24).
        /// </summary>
        public IRequestHistoryMethods RequestHistory
        {
            get
            {
                return _RequestHistory;
            }
        }

        /// <summary>
        /// S3 multipart upload data access.
        /// </summary>
        public IMultipartMethods MultipartUploads
        {
            get
            {
                return _Multipart;
            }
        }

        /// <summary>
        /// In-process event channels.
        /// </summary>
        public IEventMethods Events
        {
            get
            {
                return _Events;
            }
        }

        /// <summary>
        /// Container snapshots, held in process memory (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN9).
        /// </summary>
        public ISnapshotMethods? Snapshots => _Snapshots;

        /// <inheritdoc />
        public INamespaceMethods? Namespace => _Namespace;

        /// <inheritdoc />
        public IDeferredDeleteMethods? DeferredDeletes => _DeferredDeletes;

        /// <inheritdoc />
        public IJobMethods? Jobs => _Jobs;

        /// <inheritdoc />
        public INfsExportMethods? NfsExports => _NfsExports;

        /// <inheritdoc />
        public CachingGrantService? CachingGrants
        {
            get
            {
                return Store.CachingGrants;
            }
            set
            {
                Store.CachingGrants = value;
            }
        }

        /// <inheritdoc />
        public ISmbMethods? Smb => _Smb;

        /// <summary>
        /// The store this driver adapts.
        /// </summary>
        public MemoryStore Store
        {
            get
            {
                return _Store;
            }
        }

        #endregion

        #region Private-Members

        private readonly MemoryStore _Store;
        private readonly MemoryNamespaceMethods _Namespace;
        private readonly MemoryDeferredDeleteMethods _DeferredDeletes;
        private readonly MemoryJobMethods _Jobs;
        private readonly bool _OwnsStore;
        private readonly MemoryContainerMethods _Containers;
        private readonly MemoryExtentMethods _Extents;
        private readonly MemoryReadLeaseMethods _ReadLeases;
        private readonly MemoryNodeMethods _Nodes;
        private readonly MemoryRequestHistoryMethods _RequestHistory;
        private readonly MemoryMultipartMethods _Multipart;
        private readonly MemoryEventMethods _Events;
        private readonly MemorySnapshotMethods _Snapshots;
        private readonly MemoryNfsExportMethods _NfsExports;
        private readonly MemorySmbMethods _Smb = new MemorySmbMethods();
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a store.
        /// </summary>
        /// <param name="store">Store, shared with the Memory storage driver.</param>
        /// <param name="ownsStore">Whether disposing the driver disposes the store.</param>
        public MemoryMetadataDatabaseDriver(MemoryStore store, bool ownsStore = false)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _OwnsStore = ownsStore;
            _Containers = new MemoryContainerMethods(store);
            _Extents = new MemoryExtentMethods(store);
            _Namespace = new MemoryNamespaceMethods(store);
            _DeferredDeletes = new MemoryDeferredDeleteMethods(store);
            _Jobs = new MemoryJobMethods(store);
            _ReadLeases = new MemoryReadLeaseMethods(store);
            _Nodes = new MemoryNodeMethods(store);
            _RequestHistory = new MemoryRequestHistoryMethods(store);
            _Multipart = new MemoryMultipartMethods();
            _Events = new MemoryEventMethods();
            _Snapshots = new MemorySnapshotMethods(store);
            _NfsExports = new MemoryNfsExportMethods(store);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Nothing to initialize.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task InitializeAsync(CancellationToken token = default)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// The store's accounted bytes.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Bytes.</returns>
        public Task<long> GetDatabaseSizeBytesAsync(CancellationToken token = default)
        {
            return Task.FromResult(_Store.Accountant.UsedBytes);
        }

        /// <summary>
        /// Nothing to close.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task CloseAsync(CancellationToken token = default)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Dispose the store when the driver owns it.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            if (_OwnsStore) _Store.Dispose();
        }

        /// <summary>
        /// Dispose the store when the driver owns it.
        /// </summary>
        /// <returns>Task.</returns>
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        #endregion
    }
}
