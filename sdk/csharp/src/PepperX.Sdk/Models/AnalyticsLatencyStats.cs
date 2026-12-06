namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Latency statistics for one group. Percentiles come from mergeable histograms and are within 3.2% of the exact
    /// value; the average and maximum are exact.
    /// </summary>
    public class AnalyticsLatencyStats
    {
        #region Public-Members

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

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsLatencyStats()
        {
        }

        #endregion
    }
}
