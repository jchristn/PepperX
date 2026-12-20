namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// A volume of a storage node as the cluster knows it.
    /// </summary>
    public class StorageVolumeRecord
    {
        /// <summary>
        /// Identifier, prefix vol_.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// The storage node that has it.
        /// </summary>
        public string StorageNodeId { get; set; } = String.Empty;

        /// <summary>
        /// Directory on the storage node.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// What an operator wants of it.
        /// </summary>
        public StorageVolumeStateEnum State { get; set; } = StorageVolumeStateEnum.Active;

        /// <summary>
        /// Whether it was drained because it had too many errors, and not by an operator.
        /// </summary>
        public bool DrainedByErrors { get; set; } = false;

        /// <summary>
        /// What the storage node last said about it.
        /// </summary>
        public VolumeHealthEnum Health { get; set; } = VolumeHealthEnum.Healthy;

        /// <summary>
        /// Why it is not healthy.
        /// </summary>
        public string? LastError { get; set; } = null;

        /// <summary>
        /// The job that empties it.
        /// </summary>
        public string? DrainJobId { get; set; } = null;

        /// <summary>
        /// Shards that it holds.
        /// </summary>
        public long ShardCount { get; set; } = 0;

        /// <summary>
        /// Size.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Bytes in use.
        /// </summary>
        public long UsedBytes { get; set; } = 0;

        /// <summary>
        /// Bytes that shards can still take.
        /// </summary>
        public long FreeBytes { get; set; } = 0;

        /// <summary>
        /// Bytes that shards never take.
        /// </summary>
        public long ReservedBytes { get; set; } = 0;

        /// <summary>
        /// Share of the size that is in use.
        /// </summary>
        public double FillPercent { get; set; } = 0;

        /// <summary>
        /// Damaged and unreadable shards found on it.
        /// </summary>
        public long ErrorCount { get; set; } = 0;

        /// <summary>
        /// Errors that it had when an operator took it back into use. Only later ones drain it again.
        /// </summary>
        [JsonIgnore]
        public long AcceptedErrors { get; set; } = 0;

        /// <summary>
        /// When all its shards were last read.
        /// </summary>
        public DateTime? LastScrubCompletedUtc { get; set; } = null;

        /// <summary>
        /// Bytes read by the scrub in progress or the last one.
        /// </summary>
        public long ScrubBytesVerified { get; set; } = 0;

        /// <summary>
        /// Bytes that the scrub reads in all.
        /// </summary>
        public long ScrubBytesTotal { get; set; } = 0;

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
