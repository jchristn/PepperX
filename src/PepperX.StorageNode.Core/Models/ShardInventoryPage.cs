namespace PepperX.StorageNode.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// A page of the inventory of a storage node, ordered by extent, index, and generation.
    /// </summary>
    public class ShardInventoryPage
    {
        /// <summary>
        /// Whether the request succeeded.
        /// </summary>
        public bool Success { get; set; } = true;

        /// <summary>
        /// Most entries on a page.
        /// </summary>
        public int MaxResults { get; set; } = 1000;

        /// <summary>
        /// Always 0. The inventory is paged by position, because it changes while it is read.
        /// </summary>
        public int Skip { get; set; } = 0;

        /// <summary>
        /// Token for the next page. Null on the last.
        /// </summary>
        public string? ContinuationToken { get; set; } = null;

        /// <summary>
        /// Whether this is the last page.
        /// </summary>
        public bool EndOfResults { get; set; } = true;

        /// <summary>
        /// Number of entries on the storage node that match, when no token was given. Otherwise the number from this page on.
        /// </summary>
        public long TotalRecords { get; set; } = 0;

        /// <summary>
        /// Number of matching entries after this page.
        /// </summary>
        public long RecordsRemaining { get; set; } = 0;

        /// <summary>
        /// Entries.
        /// </summary>
        public List<ShardInventoryEntry> Objects { get; set; } = new List<ShardInventoryEntry>();
    }
}
