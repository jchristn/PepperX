namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Aggregates container, storage, database, and cluster statistics.
    /// </summary>
    public sealed class StatisticsService
    {
        #region Public-Members

        /// <summary>
        /// The Durable snapshot writer reported in the snapshot section, or null (Memory mode, or no writer).
        /// </summary>
        public StructuredSnapshotWriter? Snapshots { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly IMetadataDatabaseDriver _Db;
        private readonly IExtentStorageDriver _Storage;
        private readonly ClusterSettings _Cluster;
        private readonly ServerModeEnum _Mode;
        private readonly MemoryStore? _MemoryStore;
        private readonly bool _SnapshotsEnabled;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the statistics service.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="settings">Application settings.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public StatisticsService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Cluster = settings.Cluster;
            _Mode = settings.GetMode();
            _SnapshotsEnabled = settings.Snapshots.Enabled;
        }

        /// <summary>
        /// Instantiate for a Memory-mode node, reporting the store's memory section (M6-04).
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="memoryStore">The Memory store, or null in Durable mode.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public StatisticsService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings, MemoryStore? memoryStore)
            : this(db, storage, settings)
        {
            _MemoryStore = memoryStore;
            if (memoryStore != null) _Mode = ServerModeEnum.Memory;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compute aggregate statistics.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The statistics response.</returns>
        public async Task<StatisticsResponse> GetAsync(CancellationToken token = default)
        {
            StatisticsResponse response = new StatisticsResponse();

            IReadOnlyList<ContainerStatistics> containers = await _Db.Containers.ReadAllStatisticsAsync(token).ConfigureAwait(false);
            long objectCount = 0;
            long totalBytes = 0;
            List<ContainerStatistics> list = new List<ContainerStatistics>();
            foreach (ContainerStatistics c in containers)
            {
                objectCount += c.ObjectCount;
                totalBytes += c.TotalBytes;
                list.Add(c);
            }

            response.ContainerCount = containers.Count;
            response.ObjectCount = objectCount;
            response.TotalBytes = totalBytes;
            response.Containers = list;

            StorageCapacity capacity = await _Storage.GetCapacityAsync(token).ConfigureAwait(false);
            response.StorageTotalBytes = capacity.TotalBytes;
            response.StorageFreeBytes = capacity.FreeBytes;
            response.StorageRawTotalBytes = capacity.RawTotalBytes;
            response.StorageRawFreeBytes = capacity.RawFreeBytes;

            response.DatabaseSizeBytes = await _Db.GetDatabaseSizeBytesAsync(token).ConfigureAwait(false);

            response.Nodes = await GetNodesAsync(token).ConfigureAwait(false);
            response.Mode = _Mode.ToString();
            if (_MemoryStore != null)
            {
                response.Memory = MemoryStatisticsResponse.FromStore(_MemoryStore);
                response.KeysByType = new Dictionary<string, long>(response.Memory.KeysByType);
            }
            else
            {
                response.KeysByType = await GetDurableKeysByTypeAsync(token).ConfigureAwait(false);
                await GetDurableSearchIndexCountAsync(token).ConfigureAwait(false);
                response.Snapshots = await GetSnapshotsAsync(token).ConfigureAwait(false);
            }
            if (_Db.Backups != null)
            {
                PepperX.Core.Models.ExtentReferenceSummary summary = await _Db.Backups.ReadSummaryAsync(token).ConfigureAwait(false);
                PepperX.Core.Telemetry.BackupTelemetry.SetSummary(summary);
                response.Backups = BackupStatisticsResponse.FromSummary(summary);
            }
            else
            {
                response.Backups = BackupStatisticsResponse.FromSummary(null);
            }
            response.ContainerSnapshots = ContainerSnapshotStatisticsResponse.FromSummary(_Db.Snapshots != null && _SnapshotsEnabled ? await _Db.Snapshots.ReadSummaryAsync(token).ConfigureAwait(false) : null);
            return response;
        }

        /// <summary>
        /// Live keys by value type name, cluster-wide, in Durable mode; also publishes them to
        /// <c>pepperx.keyspace.keys</c>. Empty when the driver keeps no structured values.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Type name to key count.</returns>
        public async Task<Dictionary<string, long>> GetDurableKeysByTypeAsync(CancellationToken token = default)
        {
            Dictionary<string, long> result = new Dictionary<string, long>();
            if (_Db.StructuredValues == null) return result;
            Dictionary<ValueTypeEnum, long> counts = await _Db.StructuredValues.CountKeysByTypeAsync(token).ConfigureAwait(false);
            Dictionary<string, long> telemetry = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (KeyValuePair<ValueTypeEnum, long> pair in counts)
            {
                result[pair.Key.ToString()] = pair.Value;
                telemetry[MemoryTelemetry.TypeName(pair.Key)] = pair.Value;
            }
            DataTypeTelemetry.SetDurableKeysByType(telemetry);
            return result;
        }

        /// <summary>
        /// Search indexes in every container, cluster-wide, in Durable mode; also publishes the count to
        /// <c>pepperx.search.indexes</c>. Zero when the driver keeps no structured values.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Index count.</returns>
        public async Task<long> GetDurableSearchIndexCountAsync(CancellationToken token = default)
        {
            if (_Db.StructuredValues == null) return 0;
            long count = await _Db.StructuredValues.CountSearchIndexesAsync(token).ConfigureAwait(false);
            SearchTelemetry.SetDurableIndexCount(count);
            return count;
        }

        /// <summary>
        /// List cluster nodes with liveness.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Node responses.</returns>
        public async Task<List<NodeResponse>> GetNodesAsync(CancellationToken token = default)
        {
            IReadOnlyList<NodeRecord> nodes = await _Db.Nodes.ListAsync(token).ConfigureAwait(false);
            DateTime now = DateTime.UtcNow;
            List<NodeResponse> nodeResponses = new List<NodeResponse>();
            foreach (NodeRecord node in nodes) nodeResponses.Add(NodeResponse.FromModel(node, _Cluster.NodeDeadAfterSeconds, now));
            return nodeResponses;
        }

        #endregion

        #region Private-Methods

        private async Task<SnapshotStatisticsResponse> GetSnapshotsAsync(CancellationToken token)
        {
            StructuredSnapshotWriter? writer = Snapshots;
            if (writer == null || _Db.StructuredValues == null) return new SnapshotStatisticsResponse { Applicable = false };
            return new SnapshotStatisticsResponse
            {
                Applicable = true,
                DelaySeconds = (int)writer.Delay.TotalSeconds,
                Dirty = writer.PendingCount,
                LagSeconds = writer.SnapshotLag.TotalSeconds,
                MaxLagSeconds = writer.MaxSnapshotLag.TotalSeconds,
                Stale = await _Db.StructuredValues.CountStaleSnapshotsAsync(token).ConfigureAwait(false),
                Written = writer.SnapshotsWritten,
                Skipped = writer.SnapshotsSkipped,
                Superseded = writer.SnapshotsSuperseded,
                Failed = writer.SnapshotsFailed
            };
        }

        #endregion
    }
}
