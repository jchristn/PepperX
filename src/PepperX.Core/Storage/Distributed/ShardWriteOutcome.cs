namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Models;

    /// <summary>
    /// An extent that was written as shards.
    /// </summary>
    internal sealed class ShardWriteOutcome
    {
        internal string Md5 { get; set; } = String.Empty;

        internal ShardLayout Layout { get; set; } = new ShardLayout();

        internal ShardConfirmation Confirmation { get; set; } = new ShardConfirmation();

        /// <summary>
        /// The row of each shard, by index, with what it is after the write.
        /// </summary>
        internal List<ExtentShard> Rows { get; set; } = new List<ExtentShard>();

        internal StoredExtent ToStored()
        {
            return new StoredExtent(Confirmation.ExtentId, Layout, Confirmation.ExtentSizeBytes, Confirmation.ExtentSha256, Rows);
        }
    }
}
