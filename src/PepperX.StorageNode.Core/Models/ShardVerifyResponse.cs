namespace PepperX.StorageNode.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// Answer to a verification.
    /// </summary>
    public class ShardVerifyResponse
    {
        /// <summary>
        /// One result for each shard, in the order of the request.
        /// </summary>
        public List<ShardVerifyResult> Results { get; set; } = new List<ShardVerifyResult>();
    }
}
