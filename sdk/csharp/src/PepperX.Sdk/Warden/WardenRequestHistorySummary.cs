namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// Time-bucketed request history counts.
    /// </summary>
    public class WardenRequestHistorySummary
    {
        #region Public-Members

        /// <summary>
        /// Requests in the range.
        /// </summary>
        public long TotalCount { get; set; } = 0;

        /// <summary>
        /// Successful requests.
        /// </summary>
        public long TotalSuccess { get; set; } = 0;

        /// <summary>
        /// Failed requests.
        /// </summary>
        public long TotalFailure { get; set; } = 0;

        /// <summary>
        /// Average duration in milliseconds.
        /// </summary>
        public double AverageDurationMs { get; set; } = 0;

        /// <summary>
        /// Buckets, oldest first. Never null.
        /// </summary>
        public List<WardenRequestHistoryBucket> Buckets
        {
            get
            {
                return _Buckets;
            }
            set
            {
                _Buckets = value ?? new List<WardenRequestHistoryBucket>();
            }
        }

        #endregion

        #region Private-Members

        private List<WardenRequestHistoryBucket> _Buckets = new List<WardenRequestHistoryBucket>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenRequestHistorySummary()
        {
        }

        #endregion
    }
}
