namespace PepperX.Core.Enums
{
    /// <summary>
    /// State of a row that names a shard.
    /// </summary>
    public enum ShardStateEnum
    {
        /// <summary>
        /// Named, and not confirmed by its storage node yet.
        /// </summary>
        Pending,

        /// <summary>
        /// Confirmed by its storage node.
        /// </summary>
        Durable,

        /// <summary>
        /// It never landed, or its storage node lost it.
        /// </summary>
        Missing,

        /// <summary>
        /// A checksum failed.
        /// </summary>
        Corrupt,

        /// <summary>
        /// Replaced by a newer generation, and kept for readers that still hold the old one.
        /// </summary>
        Superseded,

        /// <summary>
        /// To be removed from its storage node.
        /// </summary>
        Deleting
    }
}
