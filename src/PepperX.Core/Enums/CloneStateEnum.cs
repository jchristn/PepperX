namespace PepperX.Core.Enums
{
    /// <summary>
    /// State of a clone's copy.
    /// </summary>
    public enum CloneStateEnum
    {
        /// <summary>
        /// Objects are being copied from the source snapshot. The clone can be read and written, and holds only what has been
        /// copied; the copy never overwrites a key the clone already has.
        /// </summary>
        Copying,

        /// <summary>
        /// Every object was copied. The clone is an ordinary container, independent of its source.
        /// </summary>
        Ready,

        /// <summary>
        /// The copy failed. The clone holds what was copied before the failure and accepts writes; delete it and clone again.
        /// </summary>
        Failed
    }
}
