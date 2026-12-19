namespace PepperX.Core.Enums
{
    /// <summary>
    /// Supported extent storage drivers.
    /// </summary>
    public enum StorageDriverTypeEnum
    {
        /// <summary>
        /// Files on a file system that every controller mounts. Earlier versions used it. A controller no longer runs with it;
        /// <c>convert-storage</c> reads it.
        /// </summary>
        Disk,

        /// <summary>
        /// Process memory. Used in Memory mode (single node, no persistence) together with
        /// <see cref="DatabaseTypeEnum.Memory"/>.
        /// </summary>
        Memory,

        /// <summary>
        /// Shards on storage nodes, one of them inside the controller when there are no others. Used in Durable mode.
        /// </summary>
        Distributed
    }
}
