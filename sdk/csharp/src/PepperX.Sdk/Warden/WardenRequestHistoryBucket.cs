namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// One time bucket of a request history summary.
    /// </summary>
    public class WardenRequestHistoryBucket
    {
        #region Public-Members

        /// <summary>
        /// Bucket start, UTC.
        /// </summary>
        public DateTime? BucketStartUtc { get; set; } = null;

        /// <summary>
        /// Bucket end, UTC.
        /// </summary>
        public DateTime? BucketEndUtc { get; set; } = null;

        /// <summary>
        /// Successful requests.
        /// </summary>
        public long SuccessCount { get; set; } = 0;

        /// <summary>
        /// Failed requests.
        /// </summary>
        public long FailureCount { get; set; } = 0;

        /// <summary>
        /// Entries that record a whole connection, included in the success and failure counts.
        /// </summary>
        public long ConnectionCount { get; set; } = 0;

        /// <summary>
        /// Average request latency in milliseconds, connection entries left out.
        /// </summary>
        public double AverageDurationMs { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenRequestHistoryBucket()
        {
        }

        #endregion
    }
}
