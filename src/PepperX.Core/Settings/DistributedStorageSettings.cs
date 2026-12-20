namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using PepperX.StorageNode.Core;

    /// <summary>
    /// Where a controller finds its storage nodes, and how it keeps what they hold safe.
    /// </summary>
    public class DistributedStorageSettings
    {
        /// <summary>
        /// Host names, addresses, or URLs of storage nodes. A name that stands for several addresses adds each. Empty: the controller runs
        /// one storage node inside itself.
        /// </summary>
        public List<string> Seeds { get; set; } = new List<string>();

        /// <summary>
        /// Secret that controllers and storage nodes share, 32 to 512 printable ASCII characters without spaces. Needed when Seeds is not
        /// empty.
        /// </summary>
        public string ClusterKey { get; set; } = String.Empty;

        /// <summary>
        /// PEM file with certificates to trust besides those of the system.
        /// </summary>
        public string? CaCertificateFile { get; set; } = null;

        /// <summary>
        /// Milliseconds without progress after which a storage node is given up during a write. 1000 to 600000; default 30000.
        /// </summary>
        public int WriteTimeoutMs
        {
            get
            {
                return _WriteTimeoutMs;
            }
            set
            {
                _WriteTimeoutMs = Math.Clamp(value, 1000, 600000);
            }
        }

        /// <summary>
        /// Milliseconds after which a read also asks another storage node. 0 turns this off. 0 to 10000; default 0.
        /// </summary>
        public int HedgeAfterMs
        {
            get
            {
                return _HedgeAfterMs;
            }
            set
            {
                _HedgeAfterMs = Math.Clamp(value, 0, 10000);
            }
        }

        /// <summary>
        /// Seconds between two looks at each storage node. 1 to 60; default 5.
        /// </summary>
        public int StorageNodeHealthIntervalSeconds
        {
            get
            {
                return _StorageNodeHealthIntervalSeconds;
            }
            set
            {
                _StorageNodeHealthIntervalSeconds = Math.Clamp(value, 1, 60);
            }
        }

        /// <summary>
        /// Seconds without an answer after which a storage node is avoided. 5 to 600; default 15.
        /// </summary>
        public int StorageNodeSuspectAfterSeconds
        {
            get
            {
                return _StorageNodeSuspectAfterSeconds;
            }
            set
            {
                _StorageNodeSuspectAfterSeconds = Math.Clamp(value, 5, 600);
            }
        }

        /// <summary>
        /// Seconds without an answer after which a storage node counts as down. 10 to 3600; default 60.
        /// </summary>
        public int StorageNodeDownAfterSeconds
        {
            get
            {
                return _StorageNodeDownAfterSeconds;
            }
            set
            {
                _StorageNodeDownAfterSeconds = Math.Clamp(value, 10, 3600);
            }
        }

        /// <summary>
        /// Seconds that a storage node may be down before its shards are rebuilt elsewhere. 0 to 86400; default 600.
        /// </summary>
        public int RepairDelaySeconds
        {
            get
            {
                return _RepairDelaySeconds;
            }
            set
            {
                _RepairDelaySeconds = Math.Clamp(value, 0, 86400);
            }
        }

        /// <summary>
        /// Extents that this controller repairs or moves at a time. 1 to 256; default 4.
        /// </summary>
        public int RepairConcurrency
        {
            get
            {
                return _RepairConcurrency;
            }
            set
            {
                _RepairConcurrency = Math.Clamp(value, 1, 256);
            }
        }

        /// <summary>
        /// Bytes that this controller repairs or moves per second. 1048576 to 10737418240; default 104857600.
        /// </summary>
        public long RepairBytesPerSecond
        {
            get
            {
                return _RepairBytesPerSecond;
            }
            set
            {
                _RepairBytesPerSecond = Math.Clamp(value, 1048576, 10737418240);
            }
        }

        /// <summary>
        /// Age in seconds from which a file without a database row is reported. 3600 to 2592000; default 86400.
        /// </summary>
        public int OrphanGraceSeconds
        {
            get
            {
                return _OrphanGraceSeconds;
            }
            set
            {
                _OrphanGraceSeconds = Math.Clamp(value, 3600, 2592000);
            }
        }

        /// <summary>
        /// Percentage points that the fill of a volume may differ from the mean after a rebalance. 1 to 50; default 10.
        /// </summary>
        public int RebalanceTolerancePercent
        {
            get
            {
                return _RebalanceTolerancePercent;
            }
            set
            {
                _RebalanceTolerancePercent = Math.Clamp(value, 1, 50);
            }
        }

        /// <summary>
        /// Damaged shards after which a volume is drained. 1 to 10000; default 10.
        /// </summary>
        public int VolumeErrorLimit
        {
            get
            {
                return _VolumeErrorLimit;
            }
            set
            {
                _VolumeErrorLimit = Math.Clamp(value, 1, 10000);
            }
        }

        /// <summary>
        /// Whether this controller takes part in repair, drain, rebalance, and the other background work.
        /// </summary>
        public bool RunBackgroundJobs { get; set; } = true;

        /// <summary>
        /// The storage node that runs inside the controller when Seeds is empty.
        /// </summary>
        public InProcessStorageNodeSettings InProcessStorageNode { get; set; } = new InProcessStorageNodeSettings();

        /// <summary>
        /// Check the rules that a single property cannot.
        /// </summary>
        /// <param name="error">What is wrong and what to write instead, when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            error = null;
            foreach (string seed in Seeds)
            {
                try
                {
                    StorageSeed.Parse(seed);
                }
                catch (ArgumentException ex)
                {
                    error = ex.Message;
                    return false;
                }
            }
            if (Seeds.Count > 0 && !IsClusterKey(ClusterKey))
            {
                error = "Storage.Distributed.ClusterKey must be " + StorageNodeConstants.MinClusterKeyLength + " to " + StorageNodeConstants.MaxClusterKeyLength
                    + " characters when Seeds is set. Generate one with \"openssl rand -hex 32\" and set the same value on every controller and storage node (PEPPERX_STORAGE_CLUSTER_KEY, PEPPERX_STORAGE_NODE_CLUSTER_KEY).";
                return false;
            }
            if (StorageNodeDownAfterSeconds <= StorageNodeSuspectAfterSeconds)
            {
                error = "Storage.Distributed.StorageNodeDownAfterSeconds (" + StorageNodeDownAfterSeconds + ") must be greater than StorageNodeSuspectAfterSeconds (" + StorageNodeSuspectAfterSeconds + ").";
                return false;
            }
            if (Seeds.Count == 0 && (InProcessStorageNode.Volumes.Count < 1 || InProcessStorageNode.Volumes.Count > 64))
            {
                error = "Storage.Distributed.InProcessStorageNode.Volumes has " + InProcessStorageNode.Volumes.Count + " entries; use 1 to 64.";
                return false;
            }
            return true;
        }

        private static bool IsClusterKey(string? key)
        {
            if (key == null || key.Length < StorageNodeConstants.MinClusterKeyLength || key.Length > StorageNodeConstants.MaxClusterKeyLength) return false;
            foreach (char c in key)
            {
                if (c <= ' ' || c > '~') return false;
            }
            return true;
        }

        private int _WriteTimeoutMs = 30000;
        private int _HedgeAfterMs = 0;
        private int _StorageNodeHealthIntervalSeconds = 5;
        private int _StorageNodeSuspectAfterSeconds = 15;
        private int _StorageNodeDownAfterSeconds = 60;
        private int _RepairDelaySeconds = 600;
        private int _RepairConcurrency = 4;
        private long _RepairBytesPerSecond = 104857600;
        private int _OrphanGraceSeconds = 86400;
        private int _RebalanceTolerancePercent = 10;
        private int _VolumeErrorLimit = 10;
    }
}
