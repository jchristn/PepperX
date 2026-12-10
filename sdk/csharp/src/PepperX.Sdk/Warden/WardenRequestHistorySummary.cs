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
        /// Entries that record a whole connection (RESP and MCP over TCP connections, accepted WebSocket upgrades),
        /// included in <see cref="TotalCount"/>.
        /// </summary>
        public long TotalConnections { get; set; } = 0;

        /// <summary>
        /// Average request latency in milliseconds. Connection entries, whose duration is how long the connection
        /// was open, are left out.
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
