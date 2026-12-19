namespace PepperX.StorageNode.Core.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// Outcome of the check of one shard.
    /// </summary>
    public class ShardVerifyResult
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
        public ShardVerifyOutcomeEnum Outcome { get; set; } = ShardVerifyOutcomeEnum.Valid;

        /// <summary>
        /// Chunks whose checksum does not match, the first 100.
        /// </summary>
        public List<int> BadChunks { get; set; } = new List<int>();

        /// <summary>
        /// SHA-256 of the body as read, lowercase hexadecimal. Null when it could not be read.
        /// </summary>
        public string? BodySha256 { get; set; } = null;

        /// <summary>
        /// What went wrong. Null when nothing did.
        /// </summary>
        public string? Error { get; set; } = null;
    }
}
