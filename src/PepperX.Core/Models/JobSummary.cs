namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The cluster's open jobs by kind (archive/FILE_PROTOCOLS_PLAN.md F27).
    /// </summary>
    public class JobSummary
    {
        /// <summary>
        /// Open jobs of every kind: queued, running, and failed.
        /// </summary>
        public long Pending { get; set; } = 0;

        /// <summary>
        /// Jobs that gave up and wait for a retry, of every kind.
        /// </summary>
        public long Failed { get; set; } = 0;

        /// <summary>
        /// Age of the oldest open job of any kind, in seconds.
        /// </summary>
        public double LagSeconds { get; set; } = 0;

        /// <summary>
        /// Each kind with open jobs or a registered handler, in kind order.
        /// </summary>
        public List<JobKindSummary> Kinds { get; set; } = new List<JobKindSummary>();

        /// <summary>
        /// When the summary was read.
        /// </summary>
        public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public JobSummary()
        {
        }
    }
}
