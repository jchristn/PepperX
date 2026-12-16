namespace PepperX.Core.Enums
{
    /// <summary>
    /// How a Memory mode write that does not fit under the memory limit is treated.
    /// </summary>
    public enum MemoryReservationModeEnum
    {
        /// <summary>
        /// Evict to make room, or refuse the write.
        /// </summary>
        Normal = 0,

        /// <summary>
        /// Go over the limit and evict nothing. For a script that has written: Redis lets it finish, and there is no undo.
        /// </summary>
        Overcommit = 1
    }
}
