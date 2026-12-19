namespace PepperX.StorageNode.Core.Models
{
    using System;

    /// <summary>
    /// Names one shard.
    /// </summary>
    public class ShardReference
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
    }
}
