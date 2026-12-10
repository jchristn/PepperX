namespace PepperX.Warden.Core.Responses
{
    using System;

    /// <summary>
    /// One time bucket of a <see cref="RequestHistorySummary"/>. Empty buckets are present with zero counts.
    /// </summary>
    public class RequestHistoryBucket
    {
        /// <summary>
        /// Bucket start (UTC, inclusive).
        /// </summary>
        public DateTime BucketStartUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Bucket end (UTC, exclusive). The last bucket ends at the range end.
        /// </summary>
        public DateTime BucketEndUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Entries with a status below 400.
        /// </summary>
        public long SuccessCount { get; set; } = 0;

        /// <summary>
        /// Entries with a status of 400 or above.
        /// </summary>
        public long FailureCount { get; set; } = 0;

        /// <summary>
        /// Entries that record a whole connection, included in <see cref="SuccessCount"/> and
        /// <see cref="FailureCount"/>.
        /// </summary>
        public long ConnectionCount { get; set; } = 0;

        /// <summary>
        /// Average request latency in milliseconds, over the entries that are not connections; 0 when there are none.
        /// </summary>
        public double AverageDurationMs { get; set; } = 0;
    }
}
