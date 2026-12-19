namespace PepperX.Core.Enums
{
    /// <summary>
    /// What a storage job does.
    /// </summary>
    public enum StorageJobKindEnum
    {
        /// <summary>
        /// Rebuilds shards that are missing, damaged, or on a storage node that is down.
        /// </summary>
        Repair,

        /// <summary>
        /// Moves every shard off a storage node or volume.
        /// </summary>
        Drain,

        /// <summary>
        /// Rewrites extents with the protection policy their container has now.
        /// </summary>
        Reprotect,

        /// <summary>
        /// Follows one pass in which storage nodes read all their shards.
        /// </summary>
        Scrub,

        /// <summary>
        /// Moves shards from full volumes to empty ones.
        /// </summary>
        Rebalance,

        /// <summary>
        /// Deletes files that no database row names.
        /// </summary>
        OrphanPurge
    }
}
