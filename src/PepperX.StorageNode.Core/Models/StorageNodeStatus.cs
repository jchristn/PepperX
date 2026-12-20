namespace PepperX.StorageNode.Core.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// What a storage node says about itself. Controllers poll it.
    /// </summary>
    public class StorageNodeStatus
    {
        /// <summary>
        /// Storage node identifier.
        /// </summary>
        public string StorageNodeId { get; set; } = String.Empty;

        /// <summary>
        /// New each time the storage node starts.
        /// </summary>
        public string BootId { get; set; } = String.Empty;

        /// <summary>
        /// Host name.
        /// </summary>
        public string Hostname { get; set; } = String.Empty;

        /// <summary>
        /// Product version.
        /// </summary>
        public string Version { get; set; } = String.Empty;

        /// <summary>
        /// Protocol version.
        /// </summary>
        public string ProtocolVersion { get; set; } = StorageNodeConstants.ProtocolVersion;

        /// <summary>
        /// Where the shards are.
        /// </summary>
        public StorageBackendEnum Backend { get; set; } = StorageBackendEnum.Disk;

        /// <summary>
        /// Where the storage node is.
        /// </summary>
        public FailureDomain FailureDomain { get; set; } = new FailureDomain();

        /// <summary>
        /// When the storage node started, in UTC.
        /// </summary>
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Which key this request was signed with.
        /// </summary>
        public ClusterKeyMatchEnum ClusterKeyMatch { get; set; } = ClusterKeyMatchEnum.Current;

        /// <summary>
        /// Whether the inventory is complete. False while the volumes are read after a start.
        /// </summary>
        public bool InventoryReady { get; set; } = false;

        /// <summary>
        /// Volumes.
        /// </summary>
        public List<VolumeStatus> Volumes { get; set; } = new List<VolumeStatus>();

        /// <summary>
        /// Oldest findings that no controller has acknowledged, 100 at most.
        /// </summary>
        public List<ShardFinding> Findings { get; set; } = new List<ShardFinding>();

        /// <summary>
        /// Number of findings that are not listed.
        /// </summary>
        public int FindingsRemaining { get; set; } = 0;

        /// <summary>
        /// The settings that a controller can change.
        /// </summary>
        public StorageNodeRuntimeSettings Settings { get; set; } = new StorageNodeRuntimeSettings();
    }
}
