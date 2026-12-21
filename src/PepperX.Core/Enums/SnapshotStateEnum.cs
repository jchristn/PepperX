namespace PepperX.Core.Enums
{
    /// <summary>
    /// Lifecycle state of a container snapshot.
    /// </summary>
    public enum SnapshotStateEnum
    {
        /// <summary>
        /// The snapshot is being taken. It cannot be read yet.
        /// </summary>
        Capturing,

        /// <summary>
        /// The snapshot is complete: it can be read, cloned, restored from, and rolled back to.
        /// </summary>
        Ready,

        /// <summary>
        /// The capture failed and holds nothing. The record is kept so the failure can be read; delete it when done.
        /// </summary>
        Failed,

        /// <summary>
        /// The snapshot is being deleted.
        /// </summary>
        Deleting
    }
}
