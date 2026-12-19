namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// The <c>Distributed</c> block of the settings: how the controller that answered stores data on storage nodes.
    /// </summary>
    public class DistributedStorageSettings
    {
        /// <summary>Host names of the separate storage nodes; empty when the controller runs a storage node itself. Never null.</summary>
        public List<string> Seeds
        {
            get
            {
                return _Seeds;
            }
            set
            {
                _Seeds = value ?? new List<string>();
            }
        }

        /// <summary>Whether a cluster key is set. The key itself is not shown.</summary>
        public bool ClusterKeySet { get; set; } = false;

        /// <summary>File with certificates trusted in addition to those of the system, or null.</summary>
        public string? CaCertificateFile { get; set; } = null;

        /// <summary>Milliseconds that writing a shard may take without progress.</summary>
        public int WriteTimeoutMs { get; set; } = 0;

        /// <summary>Milliseconds before a slow read of a shard is tried on another storage node as well; 0 for never.</summary>
        public int HedgeAfterMs { get; set; } = 0;

        /// <summary>Seconds between two checks of every storage node.</summary>
        public int StorageNodeHealthIntervalSeconds { get; set; } = 0;

        /// <summary>Seconds without an answer until a storage node is Suspect.</summary>
        public int StorageNodeSuspectAfterSeconds { get; set; } = 0;

        /// <summary>Seconds without an answer until a storage node is Down; more than StorageNodeSuspectAfterSeconds.</summary>
        public int StorageNodeDownAfterSeconds { get; set; } = 0;

        /// <summary>Seconds a storage node must be Down before its data is rebuilt elsewhere.</summary>
        public int RepairDelaySeconds { get; set; } = 0;

        /// <summary>Extents that this controller repairs or moves at once.</summary>
        public int RepairConcurrency { get; set; } = 0;

        /// <summary>Bytes per second that this controller reads for repair and moves.</summary>
        public long RepairBytesPerSecond { get; set; } = 0;

        /// <summary>Seconds a file without a record must be known before it is reported.</summary>
        public int OrphanGraceSeconds { get; set; } = 0;

        /// <summary>Percentage points that the fill of a volume may differ from the mean after a rebalance.</summary>
        public int RebalanceTolerancePercent { get; set; } = 0;

        /// <summary>Errors of a volume in an hour before it is drained.</summary>
        public int VolumeErrorLimit { get; set; } = 0;

        /// <summary>Whether this controller deletes, repairs, drains, and rebalances.</summary>
        public bool RunBackgroundJobs { get; set; } = false;

        /// <summary>Hours between two checks of all stored bytes of the in-process storage node.</summary>
        public int ScrubIntervalHours { get; set; } = 0;

        /// <summary>Bytes per second that the in-process storage node reads for that check.</summary>
        public long ScrubBytesPerSecond { get; set; } = 0;

        /// <summary>Folders of the in-process storage node. Never null.</summary>
        public List<string> InProcessVolumes
        {
            get
            {
                return _InProcessVolumes;
            }
            set
            {
                _InProcessVolumes = value ?? new List<string>();
            }
        }

        /// <summary>Where the in-process storage node stands. Never null.</summary>
        public FailureDomain InProcessFailureDomain
        {
            get
            {
                return _InProcessFailureDomain;
            }
            set
            {
                _InProcessFailureDomain = value ?? new FailureDomain();
            }
        }

        private List<string> _Seeds = new List<string>();
        private List<string> _InProcessVolumes = new List<string>();
        private FailureDomain _InProcessFailureDomain = new FailureDomain();
    }
}
