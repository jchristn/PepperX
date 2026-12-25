namespace PepperX.Sdk.Models
{
    /// <summary>
    /// State of a job.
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
        /// It gave up after its attempts and waits for a retry or a cancel. A failed job is still open.
        /// </summary>
        Failed,

        /// <summary>
        /// An operator stopped it.
        /// </summary>
        Cancelled
    }
}
