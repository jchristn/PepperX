namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// A shard file that no database row names.
    /// </summary>
    public class OrphanShard
    {
        /// <summary>
        /// The storage node that has it.
        /// </summary>
        public string StorageNodeId { get; set; } = String.Empty;

        /// <summary>
        /// The volume that it is on.
        /// </summary>
        public string VolumeId { get; set; } = String.Empty;

        /// <summary>
        /// The extent that it says it belongs to.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Index of the shard.
        /// </summary>
        public int ShardIndex { get; set; } = 0;

        /// <summary>
        /// Generation of the shard.
        /// </summary>
        public int Generation { get; set; } = 1;

        /// <summary>
        /// Size of the file.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// When the file was written.
        /// </summary>
        public DateTime LastWriteUtc { get; set; } = DateTime.UtcNow;
    }
}
