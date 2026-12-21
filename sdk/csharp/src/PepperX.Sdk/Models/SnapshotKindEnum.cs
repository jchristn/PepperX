namespace PepperX.Sdk.Models
{
    /// <summary>
    /// How a <see cref="Snapshot"/> was taken.
    /// </summary>
    public enum SnapshotKindEnum
    {
        /// <summary>Taken on request.</summary>
        Manual,

        /// <summary>Taken by a schedule.</summary>
        Scheduled,

        /// <summary>Taken to fix the instant of a clone of a live container.</summary>
        Implicit,

        /// <summary>Taken before a rollback, so the rollback can be undone.</summary>
        Safety
    }
}
