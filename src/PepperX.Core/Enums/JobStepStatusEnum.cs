namespace PepperX.Core.Enums
{
    /// <summary>
    /// What one step of a job handler came to (archive/FILE_PROTOCOLS_PLAN.md F27).
    /// </summary>
    public enum JobStepStatusEnum
    {
        /// <summary>
        /// A batch committed and more is left: the host saves the cursor and progress and runs the next step.
        /// </summary>
        More,

        /// <summary>
        /// The job is done.
        /// </summary>
        Done,

        /// <summary>
        /// Nothing can be done yet (for example, a file client still holds the object open): the job goes back to the queue until
        /// <c>Delay</c> passes, without counting an attempt.
        /// </summary>
        Wait,

        /// <summary>
        /// Something the step needs is held by another operation for a moment: the host keeps the lease and tries again after
        /// <c>Delay</c>.
        /// </summary>
        Busy,

        /// <summary>
        /// This controller no longer holds the job (its lease lapsed and another took it, or it was finished elsewhere): the host
        /// stops working on it.
        /// </summary>
        Lost,

        /// <summary>
        /// The job failed for good: it is not tried again until someone retries it.
        /// </summary>
        Failed
    }
}
