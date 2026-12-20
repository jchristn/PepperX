namespace PepperX.Core.Enums
{
    /// <summary>
    /// Whether the data is safe.
    /// </summary>
    public enum StorageHealthStatusEnum
    {
        /// <summary>
        /// Every extent has all its shards.
        /// </summary>
        Healthy,

        /// <summary>
        /// An extent misses a shard and can still lose one, or a storage node or volume does not work.
        /// </summary>
        Degraded,

        /// <summary>
        /// An extent that should survive a loss no longer can.
        /// </summary>
        AtRisk,

        /// <summary>
        /// An extent cannot be read.
        /// </summary>
        Unavailable
    }
}
