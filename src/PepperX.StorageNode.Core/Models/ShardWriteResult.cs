namespace PepperX.StorageNode.Core.Models
{
    using System;

    /// <summary>
    /// What a storage node answers when it has stored a shard.
    /// </summary>
    public class ShardWriteResult
    {
        /// <summary>
        /// Extent.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Shard index.
        /// </summary>
        public int ShardIndex { get; set; } = 0;

        /// <summary>
        /// Shard generation.
        /// </summary>
        public int Generation { get; set; } = 1;

        /// <summary>
        /// Volume that holds the shard.
        /// </summary>
        public string VolumeId { get; set; } = String.Empty;

        /// <summary>
        /// Size of the body, in bytes.
        /// </summary>
        public long BodySizeBytes { get; set; } = 0;

        /// <summary>
        /// SHA-256 of the body, lowercase hexadecimal.
        /// </summary>
        public string BodySha256 { get; set; } = String.Empty;

        /// <summary>
        /// Number of chunks.
        /// </summary>
        public int ChunkCount { get; set; } = 0;

        /// <summary>
        /// Whether the shard is on disk. False when the flush was deferred.
        /// </summary>
        public bool Flushed { get; set; } = true;
    }
}
