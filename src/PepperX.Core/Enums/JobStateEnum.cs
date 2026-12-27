namespace PepperX.Core.Enums
{
    /// <summary>
    /// State of a job (archive/FILE_PROTOCOLS_PLAN.md F27).
    /// </summary>
    public enum JobStateEnum
    {
        /// <summary>
        /// It waits for a controller (or for its next attempt).
        /// </summary>
        Queued,

        /// <summary>
        /// A controller holds its lease and works on it.
        /// </summary>
        Running,

        /// <summary>
        /// It is done.
        /// </summary>
        Completed,

        /// <summary>
        /// It gave up after its attempts and waits for a retry or a cancel. A failed job is still open: a second request for the
        /// same purpose gets it back.
        /// </summary>
        Failed,

        /// <summary>
        /// An operator stopped it.
        /// </summary>
        Cancelled
    }
}
