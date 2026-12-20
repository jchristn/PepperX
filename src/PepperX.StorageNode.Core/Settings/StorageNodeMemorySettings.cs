namespace PepperX.StorageNode.Core.Settings
{
    /// <summary>
    /// Limits of a storage node that keeps its shards in memory.
    /// </summary>
    public class StorageNodeMemorySettings
    {
        /// <summary>
        /// Most bytes of shards. 0 means 75% of the available memory.
        /// </summary>
        public long MaxMemoryBytes { get; set; } = 0;
    }
}
