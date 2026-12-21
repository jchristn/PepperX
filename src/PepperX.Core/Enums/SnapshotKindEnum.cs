namespace PepperX.Core.Enums
{
    /// <summary>
    /// Why a snapshot was taken.
    /// </summary>
    public enum SnapshotKindEnum
    {
        /// <summary>
        /// Taken on request.
        /// </summary>
        Manual,

        /// <summary>
        /// Taken by a snapshot schedule, and deleted by its keep rules.
        /// </summary>
        Scheduled,

        /// <summary>
        /// Taken for a clone of a live container, and deleted when the clone's copy finishes unless the request kept it.
        /// </summary>
        Implicit,

        /// <summary>
        /// Taken just before a rollback, so the rollback can be undone by rolling back to it.
        /// </summary>
        Safety
    }
}
