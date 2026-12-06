namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Totals over the whole window of an analytics series response (M25.6).
    /// </summary>
    public class AnalyticsSummary
    {
        #region Public-Members

        /// <summary>
        /// Requests.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// Errors divided by requests, 0 to 1.
        /// </summary>
        public double ErrorRate { get; set; } = 0;

        /// <summary>
        /// Highest requests per second of any bucket.
        /// </summary>
        public double PeakRequestsPerSecond { get; set; } = 0;

        /// <summary>
        /// Start of that bucket.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? PeakBucketStartUtc { get; set; } = null;

        /// <summary>
        /// Request bytes.
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response bytes.
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// Average time to first byte.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TtfbAverageMs { get; set; } = null;

        /// <summary>
        /// 50th percentile time to first byte.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TtfbP50Ms { get; set; } = null;

        /// <summary>
        /// 95th percentile time to first byte.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TtfbP95Ms { get; set; } = null;

        /// <summary>
        /// 99th percentile time to first byte.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TtfbP99Ms { get; set; } = null;

        /// <summary>
        /// 99.9th percentile time to first byte.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TtfbP999Ms { get; set; } = null;

        /// <summary>
        /// Average total time.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TotalAverageMs { get; set; } = null;

        /// <summary>
        /// 50th percentile total time.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TotalP50Ms { get; set; } = null;

        /// <summary>
        /// 95th percentile total time.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TotalP95Ms { get; set; } = null;

        /// <summary>
        /// 99th percentile total time.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TotalP99Ms { get; set; } = null;

        /// <summary>
        /// 99.9th percentile total time.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TotalP999Ms { get; set; } = null;

        /// <summary>
        /// Largest total time.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? TotalMaxMs { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSummary()
        {
        }

        #endregion
    }
}
