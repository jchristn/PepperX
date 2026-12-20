namespace PepperX.Core.Enums
{
    /// <summary>
    /// State of a storage node. When several apply, the one that says most about the data wins: Retired, Drained, Down, Suspect, Draining,
    /// Healthy.
    /// </summary>
    public enum StorageNodeStateEnum
    {
        /// <summary>
        /// It answers, and takes new shards.
        /// </summary>
        Healthy,

        /// <summary>
        /// It has not answered for a short time. Nothing is written to it, and reads prefer others.
        /// </summary>
        Suspect,

        /// <summary>
        /// It has not answered for longer. Its shards count as unavailable, and are rebuilt elsewhere after a delay.
        /// </summary>
        Down,

        /// <summary>
        /// Its shards are moving to other storage nodes. It takes no new ones.
        /// </summary>
        Draining,

        /// <summary>
        /// It holds no shards and can be retired.
        /// </summary>
        Drained,

        /// <summary>
        /// It left the cluster for good.
        /// </summary>
        Retired
    }
}
