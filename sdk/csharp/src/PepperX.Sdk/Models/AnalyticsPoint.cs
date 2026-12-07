namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// One bucket of an analytics time series. Every bucket in the window is present; an empty bucket has zero counts
    /// and null latency.
    /// </summary>
    public class AnalyticsPoint
    {
        #region Public-Members

        /// <summary>Start of the bucket (UTC).</summary>
        public DateTime BucketStartUtc { get; set; } = DateTime.MinValue;

        /// <summary>Requests.</summary>
        public long Count { get; set; } = 0;

        /// <summary>Successful requests.</summary>
        public long SuccessCount { get; set; } = 0;

        /// <summary>Client errors.</summary>
        public long ClientErrorCount { get; set; } = 0;

        /// <summary>Server errors.</summary>
        public long ServerErrorCount { get; set; } = 0;

        /// <summary>Errors divided by requests.</summary>
        public double ErrorRate { get; set; } = 0;

        /// <summary>Requests per second over the bucket.</summary>
        public double RequestsPerSecond { get; set; } = 0;

        /// <summary>Bytes received.</summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>Bytes sent.</summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>Bytes received per second.</summary>
        public double BytesInPerSecond { get; set; } = 0;

        /// <summary>Bytes sent per second.</summary>
        public double BytesOutPerSecond { get; set; } = 0;

        /// <summary>Average in milliseconds; null when there were no requests.</summary>
        public double? AverageMs { get; set; } = null;

        /// <summary>Median in milliseconds.</summary>
        public double? P50Ms { get; set; } = null;

        /// <summary>95th percentile in milliseconds.</summary>
        public double? P95Ms { get; set; } = null;

        /// <summary>99th percentile in milliseconds.</summary>
        public double? P99Ms { get; set; } = null;

        /// <summary>99.9th percentile in milliseconds.</summary>
        public double? P999Ms { get; set; } = null;

        /// <summary>Largest value in milliseconds (exact).</summary>
        public double? MaxMs { get; set; } = null;

        /// <summary>True for the last bucket while it is still filling.</summary>
        public bool Open { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsPoint()
        {
        }

        #endregion
    }
}
