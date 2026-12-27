namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// The open jobs of one kind across the cluster, and this controller's rate (archive/FILE_PROTOCOLS_PLAN.md F27).
    /// </summary>
    public class JobKindSummary
    {
        /// <summary>
        /// Kind.
        /// </summary>
        public string Kind { get; set; } = String.Empty;

        /// <summary>
        /// Jobs waiting for a controller.
        /// </summary>
        public long Queued { get; set; } = 0;

        /// <summary>
        /// Jobs a controller works on.
        /// </summary>
        public long Running { get; set; } = 0;

        /// <summary>
        /// Jobs that gave up and wait for a retry.
        /// </summary>
        public long Failed { get; set; } = 0;

        /// <summary>
        /// Age of the oldest open job (queued, running, or failed), in seconds; 0 when there is none.
        /// </summary>
        public double LagSeconds { get; set; } = 0;

        /// <summary>
        /// Units of progress per second this controller's workers made recently (a moving average).
        /// </summary>
        public double UnitsPerSecond { get; set; } = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JobKindSummary()
        {
        }
    }
}
