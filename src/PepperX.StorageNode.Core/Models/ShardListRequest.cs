namespace PepperX.StorageNode.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// A request about several shards, 1 to 1000.
    /// </summary>
    public class ShardListRequest
    {
        /// <summary>
        /// Shards.
        /// </summary>
        public List<ShardReference> Shards { get; set; } = new List<ShardReference>();
    }
}
