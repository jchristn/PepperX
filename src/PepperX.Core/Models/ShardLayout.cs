namespace PepperX.Core.Models
{
    using System;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// How one extent is cut into shards.
    /// </summary>
    public class ShardLayout
    {
        /// <summary>
        /// The protection policy that asked for it.
        /// </summary>
        public string PolicyId { get; set; } = String.Empty;

        /// <summary>
        /// Copies, or data and parity shards.
        /// </summary>
        public ShardSchemeEnum Scheme { get; set; } = ShardSchemeEnum.Replication;

        /// <summary>
        /// Rises when the extent is rewritten with another layout.
        /// </summary>
        public int LayoutVersion { get; set; } = 1;

        /// <summary>
        /// Shards of the extent.
        /// </summary>
        public int ShardCount { get; set; } = 1;

        /// <summary>
        /// Data shards. 0 with replication.
        /// </summary>
        public int DataShards { get; set; } = 0;

        /// <summary>
        /// Parity shards. 0 with replication.
        /// </summary>
        public int ParityShards { get; set; } = 0;

        /// <summary>
        /// Shards that must be safe before the write is acknowledged.
        /// </summary>
        public int MinWriteShards { get; set; } = 1;

        /// <summary>
        /// Bytes with a checksum of their own.
        /// </summary>
        public int ChunkBytes { get; set; } = 1048576;
    }
}
