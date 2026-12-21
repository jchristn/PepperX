namespace PepperX.Core.Responses
{
    using System.Collections.Generic;

    /// <summary>
    /// Aggregate statistics across containers, storage, database, and cluster nodes.
    /// </summary>
    public class StatisticsResponse
    {
        #region Public-Members

        /// <summary>
        /// The server mode (D23): <c>Durable</c> or <c>Memory</c>.
        /// </summary>
        public string Mode { get; set; } = "Durable";

        /// <summary>
        /// The memory section on a Memory-mode node; null in Durable mode.
        /// </summary>
        public MemoryStatisticsResponse? Memory { get; set; } = null;

        /// <summary>
        /// Live keys by value type name (String, Hash, List, ...), both modes (M13-03); types without keys are absent.
        /// </summary>
        public Dictionary<string, long> KeysByType
        {
            get
            {
                return _KeysByType;
            }
            set
            {
                _KeysByType = value ?? new Dictionary<string, long>();
            }
        }

        /// <summary>
        /// The snapshot section (D7): snapshot lag of structured values. On a Memory-mode node it reports
        /// <c>Applicable: false</c>.
        /// </summary>
        public SnapshotStatisticsResponse Snapshots
        {
            get
            {
                return _Snapshots;
            }
            set
            {
                _Snapshots = value ?? new SnapshotStatisticsResponse { Applicable = false };
            }
        }

        /// <summary>
        /// The container snapshot section (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN7); <c>Applicable: false</c> where snapshots are
        /// not available. (<see cref="Snapshots"/> is the structured value snapshot writer's section.)
        /// </summary>
        public ContainerSnapshotStatisticsResponse ContainerSnapshots
        {
            get
            {
                return _ContainerSnapshots;
            }
            set
            {
                _ContainerSnapshots = value ?? new ContainerSnapshotStatisticsResponse { Applicable = false };
            }
        }

        /// <summary>
        /// The backup section (D37). On a Memory-mode node it reports <c>Applicable: false</c>.
        /// </summary>
        public BackupStatisticsResponse Backups
        {
            get
            {
                return _Backups;
            }
            set
            {
                _Backups = value ?? new BackupStatisticsResponse { Applicable = false };
            }
        }

        /// <summary>
        /// Total number of containers.
        /// </summary>
        public long ContainerCount { get; set; } = 0;

        /// <summary>
        /// Total number of active objects across all containers.
        /// </summary>
        public long ObjectCount { get; set; } = 0;

        /// <summary>
        /// Total bytes stored across all containers.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Per-container rollups. Never null.
        /// </summary>
        public List<ContainerStatistics> Containers
        {
            get
            {
                return _Containers;
            }
            set
            {
                _Containers = value ?? new List<ContainerStatistics>();
            }
        }

        /// <summary>
        /// Bytes that clients can store in all: the capacity of the volumes divided by the overhead of the default protection policy.
        /// </summary>
        public long StorageTotalBytes { get; set; } = 0;

        /// <summary>
        /// Bytes that clients can still store: the free space of the volumes divided by the overhead of the default protection policy.
        /// </summary>
        public long StorageFreeBytes { get; set; } = 0;

        /// <summary>
        /// Capacity of all volumes in bytes, before copies or parity are paid for. The same as StorageTotalBytes with one copy.
        /// </summary>
        public long StorageRawTotalBytes { get; set; } = 0;

        /// <summary>
        /// Free bytes on all volumes, before copies or parity are paid for.
        /// </summary>
        public long StorageRawFreeBytes { get; set; } = 0;

        /// <summary>
        /// Approximate size of the metadata database in bytes.
        /// </summary>
        public long DatabaseSizeBytes { get; set; } = 0;

        /// <summary>
        /// Cluster nodes and their liveness. Never null.
        /// </summary>
        public List<NodeResponse> Nodes
        {
            get
            {
                return _Nodes;
            }
            set
            {
                _Nodes = value ?? new List<NodeResponse>();
            }
        }

        #endregion

        #region Private-Members

        private BackupStatisticsResponse _Backups = new BackupStatisticsResponse { Applicable = false };
        private ContainerSnapshotStatisticsResponse _ContainerSnapshots = new ContainerSnapshotStatisticsResponse { Applicable = false };
        private SnapshotStatisticsResponse _Snapshots = new SnapshotStatisticsResponse { Applicable = false };
        private Dictionary<string, long> _KeysByType = new Dictionary<string, long>();
        private List<ContainerStatistics> _Containers = new List<ContainerStatistics>();
        private List<NodeResponse> _Nodes = new List<NodeResponse>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty statistics response.
        /// </summary>
        public StatisticsResponse()
        {
        }

        #endregion
    }
}
