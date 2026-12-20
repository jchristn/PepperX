namespace PepperX.Sdk.Models
{
    /// <summary>
    /// State of a storage job.
    /// </summary>
    public enum StorageJobStateEnum
    {
        /// <summary>
        /// It waits for a controller.
        /// </summary>
        Queued,

        /// <summary>
        /// A controller works on it.
        /// </summary>
        Running,

        /// <summary>
        /// It is done.
        /// </summary>
        Completed,

        /// <summary>
        /// It gave up. It can be retried.
        /// </summary>
        Failed,

        /// <summary>
        /// An operator stopped it.
        /// </summary>
        Cancelled
    }
}
