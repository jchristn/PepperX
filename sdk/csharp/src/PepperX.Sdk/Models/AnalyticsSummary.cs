namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Totals over the whole window of an analytics series response.
    /// </summary>
    public class AnalyticsSummary
    {
        #region Public-Members

        /// <summary>Requests.</summary>
        public long Count { get; set; } = 0;

        /// <summary>Errors divided by requests.</summary>
        public double ErrorRate { get; set; } = 0;

        /// <summary>Highest requests per second of any bucket.</summary>
        public double PeakRequestsPerSecond { get; set; } = 0;

        /// <summary>Start of the busiest bucket.</summary>
        public DateTime? PeakBucketStartUtc { get; set; } = null;

        /// <summary>Bytes received.</summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>Bytes sent.</summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>Average time to first byte.</summary>
        public double? TtfbAverageMs { get; set; } = null;

        /// <summary>Median time to first byte.</summary>
        public double? TtfbP50Ms { get; set; } = null;

        /// <summary>95th percentile time to first byte.</summary>
        public double? TtfbP95Ms { get; set; } = null;

        /// <summary>99th percentile time to first byte.</summary>
        public double? TtfbP99Ms { get; set; } = null;

        /// <summary>99.9th percentile time to first byte.</summary>
        public double? TtfbP999Ms { get; set; } = null;

        /// <summary>Average total time.</summary>
        public double? TotalAverageMs { get; set; } = null;

        /// <summary>Median total time.</summary>
        public double? TotalP50Ms { get; set; } = null;

        /// <summary>95th percentile total time.</summary>
        public double? TotalP95Ms { get; set; } = null;

        /// <summary>99th percentile total time.</summary>
        public double? TotalP99Ms { get; set; } = null;

        /// <summary>99.9th percentile total time.</summary>
        public double? TotalP999Ms { get; set; } = null;

        /// <summary>Largest total time.</summary>
        public double? TotalMaxMs { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsSummary()
        {
        }

        #endregion
    }
}
