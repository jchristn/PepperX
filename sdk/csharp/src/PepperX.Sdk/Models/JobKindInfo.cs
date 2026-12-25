namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// One entry of the job kind registry.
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
        /// What the units of progress of the kind count (for example <c>keys</c>, <c>objects</c>, <c>extents</c>).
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
        /// How many jobs of the kind the controller that answered runs at once (0: none there).
        /// </summary>
        public int Concurrency { get; set; } = 0;

        /// <summary>
        /// Whether the kind is a data protection job of the storage layer, which also has its own routes under
        /// <c>/v1.0/admin/storage/jobs</c>.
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
