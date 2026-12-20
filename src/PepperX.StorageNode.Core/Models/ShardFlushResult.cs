namespace PepperX.StorageNode.Core.Models
{
    using System;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// Outcome of the flush of one shard.
    /// </summary>
    public class ShardFlushResult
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
        /// Outcome.
        /// </summary>
        public ShardFlushOutcomeEnum Outcome { get; set; } = ShardFlushOutcomeEnum.Flushed;

        /// <summary>
        /// What went wrong. Null when nothing did.
        /// </summary>
        public string? Error { get; set; } = null;
    }
}
