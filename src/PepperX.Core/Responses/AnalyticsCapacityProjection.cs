namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Capacity projection (M25.6, extra E8): a least-squares fit of the capacity gauge over the window.
    /// </summary>
    public class AnalyticsCapacityProjection
    {
        #region Public-Members

        /// <summary>
        /// Gauge projected (<c>DiskFreeBytes</c>, <c>MemoryUsedBytes</c>, or <c>DatabaseBytes</c>).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public AnalyticsGaugeEnum? Metric { get; set; } = null;

        /// <summary>
        /// Growth of used bytes per day (negative when shrinking).
        /// </summary>
        public double GrowthBytesPerDay { get; set; } = 0;

        /// <summary>
        /// When the trend reaches capacity; null when flat, shrinking, or unknown.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? ProjectedFullUtc { get; set; } = null;

        /// <summary>
        /// Fit quality, 0 to 1 (coefficient of determination).
        /// </summary>
        public double Confidence { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsCapacityProjection()
        {
        }

        #endregion
    }
}
