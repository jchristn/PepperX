namespace PepperX.Core.Memory
{
    /// <summary>
    /// Whether the store is below its memory limit, after an attempt to evict.
    /// </summary>
    internal enum MemoryRoomEnum
    {
        /// <summary>Used memory is within the limit.</summary>
        Available,

        /// <summary>Used memory is above the limit, and evicting cannot change that.</summary>
        Full,

        /// <summary>Used memory is above the limit, and the keys that could be evicted are in use.</summary>
        Busy
    }
}
