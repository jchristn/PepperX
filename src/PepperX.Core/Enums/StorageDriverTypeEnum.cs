namespace PepperX.Core.Enums
{
    /// <summary>
    /// Supported extent storage drivers.
    /// </summary>
    public enum StorageDriverTypeEnum
    {
        /// <summary>
        /// Local (or shared-mount) filesystem storage. Used in Durable mode.
        /// </summary>
        Disk,

        /// <summary>
        /// Process memory. Used in Memory mode (single node, no persistence) together with
        /// <see cref="DatabaseTypeEnum.Memory"/>.
        /// </summary>
        Memory
    }
}
