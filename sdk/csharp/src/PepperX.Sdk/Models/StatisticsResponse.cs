namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// Aggregate statistics across containers, storage, database, and cluster nodes.
    /// </summary>
    public class StatisticsResponse
    {
        #region Public-Members

        /// <summary>The node's mode.</summary>
        public ServerModeEnum Mode { get; set; } = ServerModeEnum.Durable;

        /// <summary>Memory accounting on a Memory-mode node; null in Durable mode.</summary>
        public MemoryStatistics? Memory { get; set; } = null;

        /// <summary>Backup and extent-reference counters. <see cref="BackupStatistics.Applicable"/> is false in
        /// Memory mode. Null when talking to a server older than v0.2.0.</summary>
        public BackupStatistics? Backups { get; set; } = null;

        /// <summary>Container snapshot and clone counters. <see cref="ContainerSnapshotStatistics.Applicable"/> is false
        /// in Memory mode. Null when talking to a server older than v0.6.0.</summary>
        public ContainerSnapshotStatistics? ContainerSnapshots { get; set; } = null;

        /// <summary>Keys by value type name across the node, for example <c>Hash</c>.</summary>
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

        /// <summary>Structured-value snapshot counters; <see cref="SnapshotStatistics.Applicable"/> is false in Memory mode.
        /// Null when talking to a server older than v0.2.0.</summary>
        public SnapshotStatistics? Snapshots { get; set; } = null;

        /// <summary>Total number of containers.</summary>
        public long ContainerCount { get; set; } = 0;

        /// <summary>Total number of active objects.</summary>
        public long ObjectCount { get; set; } = 0;

        /// <summary>Total bytes stored.</summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>Per-container rollups. Never null.</summary>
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

        /// <summary>Bytes that clients can store in all, after copies or parity.</summary>
        public long StorageTotalBytes { get; set; } = 0;

        /// <summary>Bytes that clients can still store, after copies or parity.</summary>
        public long StorageFreeBytes { get; set; } = 0;

        /// <summary>Capacity of all volumes in bytes, before copies or parity are paid for.</summary>
        public long StorageRawTotalBytes { get; set; } = 0;

        /// <summary>Free bytes on all volumes, before copies or parity are paid for.</summary>
        public long StorageRawFreeBytes { get; set; } = 0;

        /// <summary>Approximate metadata database size in bytes.</summary>
        public long DatabaseSizeBytes { get; set; } = 0;

        /// <summary>Cluster nodes and their liveness. Never null.</summary>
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
