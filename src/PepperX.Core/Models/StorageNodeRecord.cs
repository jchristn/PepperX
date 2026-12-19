namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// A storage node as the cluster knows it.
    /// </summary>
    public class StorageNodeRecord
    {
        /// <summary>
        /// Identifier, prefix stn_. The storage node keeps it in the labels of its volumes.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Host name that the storage node reports.
        /// </summary>
        public string Hostname { get; set; } = String.Empty;

        /// <summary>
        /// Where controllers reach it. "in-process" when it runs inside a controller.
        /// </summary>
        public string Address { get; set; } = String.Empty;

        /// <summary>
        /// Whether it runs inside a controller.
        /// </summary>
        public bool IsInProcess { get; set; } = false;

        /// <summary>
        /// Where it keeps shards.
        /// </summary>
        public StorageBackendEnum Backend { get; set; } = StorageBackendEnum.Disk;

        /// <summary>
        /// Version of its software.
        /// </summary>
        public string Version { get; set; } = String.Empty;

        /// <summary>
        /// Version of the protocol that it speaks.
        /// </summary>
        public string ProtocolVersion { get; set; } = String.Empty;

        /// <summary>
        /// Where it is.
        /// </summary>
        public FailureDomain FailureDomain { get; set; } = new FailureDomain();

        /// <summary>
        /// State.
        /// </summary>
        public StorageNodeStateEnum State { get; set; } = StorageNodeStateEnum.Healthy;

        /// <summary>
        /// When the shards of a storage node that is down start to be rebuilt. Null while it is not down.
        /// </summary>
        public DateTime? RepairStartsUtc { get; set; } = null;

        /// <summary>
        /// When they did.
        /// </summary>
        public DateTime? RepairStartedUtc { get; set; } = null;

        /// <summary>
        /// Which of its cluster keys the controllers use.
        /// </summary>
        public ClusterKeyMatchEnum ClusterKeyMatch { get; set; } = ClusterKeyMatchEnum.Current;

        /// <summary>
        /// When a controller last had an answer from it.
        /// </summary>
        public DateTime? LastSeenUtc { get; set; } = null;

        /// <summary>
        /// Why it does not answer, or why it is not used.
        /// </summary>
        public string? LastError { get; set; } = null;

        /// <summary>
        /// The same as a code, the error that a storage node gave or Unavailable.
        /// </summary>
        public string? LastErrorCode { get; set; } = null;

        /// <summary>
        /// The job that empties it.
        /// </summary>
        public string? DrainJobId { get; set; } = null;

        /// <summary>
        /// Volumes that it has.
        /// </summary>
        public int VolumeCount { get; set; } = 0;

        /// <summary>
        /// Shards that it holds.
        /// </summary>
        public long ShardCount { get; set; } = 0;

        /// <summary>
        /// Size of its volumes.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Bytes in use on them.
        /// </summary>
        public long UsedBytes { get; set; } = 0;

        /// <summary>
        /// Bytes that shards can still take.
        /// </summary>
        public long FreeBytes { get; set; } = 0;

        /// <summary>
        /// Damaged and unreadable shards found on it.
        /// </summary>
        public long ErrorCount { get; set; } = 0;

        /// <summary>
        /// When the cluster first saw it.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When this record last changed.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
