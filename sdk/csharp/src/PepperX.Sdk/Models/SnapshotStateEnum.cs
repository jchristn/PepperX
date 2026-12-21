namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The state of a <see cref="Snapshot"/>.
    /// </summary>
    public enum SnapshotStateEnum
    {
        /// <summary>The snapshot is being captured.</summary>
        Capturing,

        /// <summary>The snapshot can be read, rolled back to, restored, and cloned.</summary>
        Ready,

        /// <summary>The capture failed; see <see cref="Snapshot.Error"/>.</summary>
        Failed,

        /// <summary>The snapshot is being deleted.</summary>
        Deleting
    }
}
