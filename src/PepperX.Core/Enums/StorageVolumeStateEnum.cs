namespace PepperX.Core.Enums
{
    /// <summary>
    /// What an operator wants of a volume.
    /// </summary>
    public enum StorageVolumeStateEnum
    {
        /// <summary>
        /// It takes new shards.
        /// </summary>
        Active,

        /// <summary>
        /// Its shards are moving to other volumes. It takes no new ones.
        /// </summary>
        Draining,

        /// <summary>
        /// It holds no shards and can be retired.
        /// </summary>
        Drained,

        /// <summary>
        /// It is no longer used.
        /// </summary>
        Retired
    }
}
