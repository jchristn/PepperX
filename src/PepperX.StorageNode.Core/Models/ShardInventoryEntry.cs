namespace PepperX.StorageNode.Core.Models
{
    using System;

    /// <summary>
    /// One shard in a storage node's inventory.
    /// </summary>
    public class ShardInventoryEntry
    {
        /// <summary>
        /// Extent identifier.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Position of the shard in its extent.
        /// </summary>
        public int ShardIndex { get; set; } = 0;

        /// <summary>
        /// Generation of the shard.
        /// </summary>
        public int Generation { get; set; } = 1;

        /// <summary>
        /// Volume the shard is on.
        /// </summary>
        public string VolumeId { get; set; } = String.Empty;

        /// <summary>
        /// Space the shard takes, in bytes, with its metadata.
        /// </summary>
        public long FileSizeBytes { get; set; } = 0;

        /// <summary>
        /// When the shard was written, in UTC.
        /// </summary>
        public DateTime LastWriteUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Identifier of the shard.
        /// </summary>
        /// <returns>Identifier.</returns>
        public ShardId ToId()
        {
            return new ShardId(ExtentId, ShardIndex, Generation);
        }
    }
}
