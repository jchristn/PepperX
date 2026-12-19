namespace PepperX.Core.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// What a look through the storage nodes for extents that the database does not know has found.
    /// </summary>
    public class StorageRebuildResult
    {
        /// <summary>
        /// Most problems and extents that are listed one by one. The counts go on.
        /// </summary>
        public const int MaxListed = 1000;

        /// <summary>
        /// Extents that the database did not know, or knew with older shards only, and that can be read.
        /// </summary>
        public long Extents { get; set; } = 0;

        /// <summary>
        /// Shards of those extents.
        /// </summary>
        public long Shards { get; set; } = 0;

        /// <summary>
        /// Extents with too few shards to be restored. Their files are kept.
        /// </summary>
        public long Incomplete { get; set; } = 0;

        /// <summary>
        /// Extents of clients that were found, when nothing was to be changed.
        /// </summary>
        public List<StorageRebuildExtent> Found { get; set; } = new List<StorageRebuildExtent>();

        /// <summary>
        /// What kept something from being restored.
        /// </summary>
        public List<string> Problems { get; set; } = new List<string>();
    }
}
