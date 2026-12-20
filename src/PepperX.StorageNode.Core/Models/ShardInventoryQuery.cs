namespace PepperX.StorageNode.Core.Models
{
    using System;

    /// <summary>
    /// Which part of the inventory to list.
    /// </summary>
    public class ShardInventoryQuery
    {
        /// <summary>
        /// Most entries to return. 1 to 1000; default 1000.
        /// </summary>
        public int MaxResults
        {
            get
            {
                return _MaxResults;
            }
            set
            {
                _MaxResults = Math.Clamp(value, 1, 1000);
            }
        }

        /// <summary>
        /// Token of the previous page. Null for the first.
        /// </summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// Only shards on this volume. Null for all.
        /// </summary>
        public string? VolumeId { get; set; } = null;

        /// <summary>
        /// Only shards written before this time. Null for all.
        /// </summary>
        public DateTime? CreatedBeforeUtc { get; set; } = null;

        private int _MaxResults = 1000;
    }
}
