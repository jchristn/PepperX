namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using PepperX.Core.Settings;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// The <c>Storage.Distributed</c> block of <c>GET /v1.0/admin/settings</c>, without the cluster key. It describes the controller that answers.
    /// </summary>
    public class DistributedStorageSettingsView
    {
        #region Public-Members

        /// <summary>
        /// Host names of the separate storage nodes; empty when the controller runs a storage node itself. Live between two lists that are not empty.
        /// </summary>
        public List<string> Seeds { get; set; } = new List<string>();

        /// <summary>
        /// Whether a cluster key is set. The key itself is only in the raw settings. Needs a restart.
        /// </summary>
        public bool ClusterKeySet { get; set; } = false;

        /// <summary>
        /// File with certificates trusted in addition to those of the system, or null. Needs a restart.
        /// </summary>
        public string? CaCertificateFile { get; set; } = null;

        /// <summary>
        /// Milliseconds that writing a shard may take without progress. Live.
        /// </summary>
        public int WriteTimeoutMs { get; set; } = 0;

        /// <summary>
        /// Milliseconds before a slow read of a shard is tried on another storage node as well; 0 for never. Live.
        /// </summary>
        public int HedgeAfterMs { get; set; } = 0;

        /// <summary>
        /// Seconds between two checks of every storage node. Live.
        /// </summary>
        public int StorageNodeHealthIntervalSeconds { get; set; } = 0;

        /// <summary>
        /// Seconds without an answer until a storage node is Suspect. Live.
        /// </summary>
        public int StorageNodeSuspectAfterSeconds { get; set; } = 0;

        /// <summary>
        /// Seconds without an answer until a storage node is Down; more than StorageNodeSuspectAfterSeconds. Live.
        /// </summary>
        public int StorageNodeDownAfterSeconds { get; set; } = 0;

        /// <summary>
        /// Seconds a storage node must be Down before its data is rebuilt elsewhere. Live.
        /// </summary>
        public int RepairDelaySeconds { get; set; } = 0;

        /// <summary>
        /// Extents that this controller repairs or moves at once. Live.
        /// </summary>
        public int RepairConcurrency { get; set; } = 0;

        /// <summary>
        /// Bytes per second that this controller reads for repair and moves. Live.
        /// </summary>
        public long RepairBytesPerSecond { get; set; } = 0;

        /// <summary>
        /// Seconds a file without a record must be known before it is reported. Live.
        /// </summary>
        public int OrphanGraceSeconds { get; set; } = 0;

        /// <summary>
        /// Percentage points that the fill of a volume may differ from the mean after a rebalance. Live.
        /// </summary>
        public int RebalanceTolerancePercent { get; set; } = 0;

        /// <summary>
        /// Errors of a volume in an hour before it is drained. Live.
        /// </summary>
        public int VolumeErrorLimit { get; set; } = 0;

        /// <summary>
        /// Whether this controller deletes, repairs, drains, and rebalances. Live.
        /// </summary>
        public bool RunBackgroundJobs { get; set; } = true;

        /// <summary>
        /// Folders of the in-process storage node. Needs a restart.
        /// </summary>
        public List<string> InProcessVolumes { get; set; } = new List<string>();

        /// <summary>
        /// Where the in-process storage node stands. Needs a restart.
        /// </summary>
        public FailureDomain InProcessFailureDomain { get; set; } = new FailureDomain();

        /// <summary>
        /// Hours between two checks of all stored bytes of the in-process storage node. Live.
        /// </summary>
        public int ScrubIntervalHours { get; set; } = 0;

        /// <summary>
        /// Bytes per second that the in-process storage node reads for that check. Live.
        /// </summary>
        public long ScrubBytesPerSecond { get; set; } = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build from distributed storage settings.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <returns>View.</returns>
        public static DistributedStorageSettingsView FromSettings(DistributedStorageSettings settings)
        {
            if (settings == null) return new DistributedStorageSettingsView();
            return new DistributedStorageSettingsView
            {
                Seeds = new List<string>(settings.Seeds),
                ClusterKeySet = !String.IsNullOrEmpty(settings.ClusterKey),
                CaCertificateFile = settings.CaCertificateFile,
                WriteTimeoutMs = settings.WriteTimeoutMs,
                HedgeAfterMs = settings.HedgeAfterMs,
                StorageNodeHealthIntervalSeconds = settings.StorageNodeHealthIntervalSeconds,
                StorageNodeSuspectAfterSeconds = settings.StorageNodeSuspectAfterSeconds,
                StorageNodeDownAfterSeconds = settings.StorageNodeDownAfterSeconds,
                RepairDelaySeconds = settings.RepairDelaySeconds,
                RepairConcurrency = settings.RepairConcurrency,
                RepairBytesPerSecond = settings.RepairBytesPerSecond,
                OrphanGraceSeconds = settings.OrphanGraceSeconds,
                RebalanceTolerancePercent = settings.RebalanceTolerancePercent,
                VolumeErrorLimit = settings.VolumeErrorLimit,
                RunBackgroundJobs = settings.RunBackgroundJobs,
                InProcessVolumes = settings.InProcessStorageNode.Volumes.Select(volume => volume.Path).ToList(),
                InProcessFailureDomain = settings.InProcessStorageNode.FailureDomain,
                ScrubIntervalHours = settings.InProcessStorageNode.Scrub.IntervalHours,
                ScrubBytesPerSecond = settings.InProcessStorageNode.Scrub.BytesPerSecond
            };
        }

        #endregion
    }
}
