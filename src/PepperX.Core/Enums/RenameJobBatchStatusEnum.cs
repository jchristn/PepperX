namespace PepperX.Core.Enums
{
    /// <summary>
    /// Outcome of one batch of a rename job.
    /// </summary>
    public enum RenameJobBatchStatusEnum
    {
        /// <summary>
        /// The batch committed and there is more to do.
        /// </summary>
        More,

        /// <summary>
        /// The job is done.
        /// </summary>
        Done,

        /// <summary>
        /// A folder in the batch was being changed by a namespace operation; nothing was done, try again shortly.
        /// </summary>
        Busy,

        /// <summary>
        /// The job is not this controller's any more (another took it over after the lease lapsed, or it is done).
        /// </summary>
        Lost
    }
}
