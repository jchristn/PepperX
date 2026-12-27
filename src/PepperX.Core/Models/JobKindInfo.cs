namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// One entry of the job kind registry (archive/FILE_PROTOCOLS_PLAN.md F27).
    /// </summary>
    public class JobKindInfo
    {
        /// <summary>
        /// Kind.
        /// </summary>
        public string Kind { get; set; } = String.Empty;

        /// <summary>
        /// What jobs of the kind do.
        /// </summary>
        public string Description { get; set; } = String.Empty;

        /// <summary>
        /// What the kind's units of progress count.
        /// </summary>
        public string Unit { get; set; } = String.Empty;

        /// <summary>
        /// Whether an operator may cancel a job of the kind.
        /// </summary>
        public bool Cancellable { get; set; } = false;

        /// <summary>
        /// Whether a failed job of the kind may be retried.
        /// </summary>
        public bool Retryable { get; set; } = true;

        /// <summary>
        /// How many jobs of the kind this controller runs at once (0: none here; storage kinds report their own workers).
        /// </summary>
        public int Concurrency { get; set; } = 0;

        /// <summary>
        /// Whether the kind's jobs are the data protection jobs of the storage layer (their own routes under
        /// <c>/v1.0/admin/storage/jobs</c> keep working; the jobs API lists, cancels, and retries them too).
        /// </summary>
        public bool Storage { get; set; } = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JobKindInfo()
        {
        }
    }
}
