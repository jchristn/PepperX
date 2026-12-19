namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A row that names one shard of an extent.
    /// </summary>
    public class ExtentShard
    {
        /// <summary>
        /// Extent.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Index of the shard.
        /// </summary>
        public int ShardIndex { get; set; } = 0;

        /// <summary>
        /// Counts up each time that the shard is written again.
        /// </summary>
        public int Generation { get; set; } = 1;

        /// <summary>
        /// State.
        /// </summary>
        public ShardStateEnum State { get; set; } = ShardStateEnum.Pending;

        /// <summary>
        /// Storage node that has it. Null when it never had one.
        /// </summary>
        public string? StorageNodeId { get; set; } = null;

        /// <summary>
        /// Volume that it is on.
        /// </summary>
        public string? VolumeId { get; set; } = null;

        /// <summary>
        /// Layout of the extent.
        /// </summary>
        public ShardLayout Layout { get; set; } = new ShardLayout();

        /// <summary>
        /// Size of the extent.
        /// </summary>
        public long ExtentSizeBytes { get; set; } = 0;

        /// <summary>
        /// SHA-256 of the extent, hexadecimal.
        /// </summary>
        public string? ExtentSha256 { get; set; } = null;

        /// <summary>
        /// Size of the body of the shard.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// SHA-256 of the body of the shard, hexadecimal. Known also when the shard never landed.
        /// </summary>
        public string? BodySha256 { get; set; } = null;

        /// <summary>
        /// Times that its removal was tried.
        /// </summary>
        public int Attempts { get; set; } = 0;
    }
}
