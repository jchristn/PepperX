namespace PepperX.StorageNode.Core.Models
{
    using System;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// State of one volume.
    /// </summary>
    public class VolumeStatus
    {
        /// <summary>
        /// Volume identifier.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Where the volume is.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// Whether the volume can be used.
        /// </summary>
        public VolumeHealthEnum Health { get; set; } = VolumeHealthEnum.Healthy;

        /// <summary>
        /// Why the volume is not healthy. Null when it is.
        /// </summary>
        public string? HealthReason { get; set; } = null;

        /// <summary>
        /// Number of shards.
        /// </summary>
        public long ShardCount { get; set; } = 0;

        /// <summary>
        /// Size of the file system, or the memory limit.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Bytes that shards take.
        /// </summary>
        public long UsedBytes { get; set; } = 0;

        /// <summary>
        /// Bytes that shards can still take. The reserve is left out.
        /// </summary>
        public long FreeBytes { get; set; } = 0;

        /// <summary>
        /// Bytes that shards never take.
        /// </summary>
        public long ReservedBytes { get; set; } = 0;

        /// <summary>
        /// I/O errors and damaged shards since the storage node started.
        /// </summary>
        public long ErrorCount { get; set; } = 0;

        /// <summary>
        /// Scrub.
        /// </summary>
        public ScrubStatus Scrub { get; set; } = new ScrubStatus();
    }
}
