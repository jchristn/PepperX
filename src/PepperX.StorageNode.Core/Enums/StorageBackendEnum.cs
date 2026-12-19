namespace PepperX.StorageNode.Core.Enums
{
    /// <summary>
    /// Where a storage node keeps its shards.
    /// </summary>
    public enum StorageBackendEnum
    {
        /// <summary>
        /// Files on the node's volumes, flushed before a write is confirmed.
        /// </summary>
        Disk,

        /// <summary>
        /// Process memory. Everything is lost when the process ends.
        /// </summary>
        Memory
    }
}
