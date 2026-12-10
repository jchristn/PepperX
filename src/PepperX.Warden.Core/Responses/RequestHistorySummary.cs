namespace PepperX.Warden.Core.Responses
{
    using System.Collections.Generic;

    /// <summary>
    /// Time-bucketed request counts for charts (<c>BACKEND_ARCHITECTURE.md</c>, Summary Response Shape). Every bucket
    /// in the range is present, and there are at most <see cref="MaxBuckets"/>.
    /// </summary>
    public class RequestHistorySummary
    {
        /// <summary>
        /// Most buckets one summary may hold: 1000. A range that needs more is rejected.
        /// </summary>
        public const int MaxBuckets = 1000;

        /// <summary>
        /// Entries in the range.
        /// </summary>
        public long TotalCount { get; set; } = 0;

        /// <summary>
        /// Entries with a status below 400.
        /// </summary>
        public long TotalSuccess { get; set; } = 0;

        /// <summary>
        /// Entries with a status of 400 or above.
        /// </summary>
        public long TotalFailure { get; set; } = 0;

        /// <summary>
        /// Entries that record a whole connection (RESP and MCP over TCP connections, accepted WebSocket upgrades),
        /// included in <see cref="TotalCount"/>.
        /// </summary>
        public long TotalConnections { get; set; } = 0;

        /// <summary>
        /// Average request latency in milliseconds, over the entries that are not connections; 0 when there are none.
        /// A connection entry's duration is how long it was open, so it is left out.
        /// </summary>
        public double AverageDurationMs { get; set; } = 0;

        /// <summary>
        /// Buckets in time order, bounded by <see cref="MaxBuckets"/>. Never null.
        /// </summary>
        public List<RequestHistoryBucket> Buckets
        {
            get
            {
                return _Buckets;
            }
            set
            {
                _Buckets = value ?? new List<RequestHistoryBucket>();
            }
        }

        private List<RequestHistoryBucket> _Buckets = new List<RequestHistoryBucket>();
    }
}
