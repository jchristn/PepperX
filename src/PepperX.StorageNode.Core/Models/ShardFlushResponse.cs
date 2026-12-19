namespace PepperX.StorageNode.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// Answer to a flush.
    /// </summary>
    public class ShardFlushResponse
    {
        /// <summary>
        /// One result for each shard, in the order of the request.
        /// </summary>
        public List<ShardFlushResult> Results { get; set; } = new List<ShardFlushResult>();
    }
}
