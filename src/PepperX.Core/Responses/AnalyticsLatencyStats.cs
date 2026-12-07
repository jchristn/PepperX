namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Latency statistics in milliseconds (M25.6); every field is null when there were no requests.
    /// </summary>
    public class AnalyticsLatencyStats
    {
        #region Public-Members

        /// <summary>
        /// Average.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? AverageMs { get; set; } = null;

        /// <summary>
        /// 50th percentile.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P50Ms { get; set; } = null;

        /// <summary>
        /// 95th percentile.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P95Ms { get; set; } = null;

        /// <summary>
        /// 99th percentile.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P99Ms { get; set; } = null;

        /// <summary>
        /// 99.9th percentile.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P999Ms { get; set; } = null;

        /// <summary>
        /// Largest.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? MaxMs { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsLatencyStats()
        {
        }

        #endregion
    }
}
