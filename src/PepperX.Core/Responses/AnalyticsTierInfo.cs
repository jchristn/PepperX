namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// A rollup tier in the analytics catalog (M25.6).
    /// </summary>
    public class AnalyticsTierInfo
    {
        #region Public-Members

        /// <summary>
        /// Bucket width in minutes.
        /// </summary>
        public int BucketMinutes { get; set; } = 1;

        /// <summary>
        /// Bucket width in seconds.
        /// </summary>
        public int BucketSeconds { get; set; } = 60;

        /// <summary>
        /// Resolution.
        /// </summary>
        public AnalyticsResolutionEnum Resolution { get; set; } = AnalyticsResolutionEnum.Minute;

        /// <summary>
        /// Retention in hours.
        /// </summary>
        public int RetentionHours { get; set; } = 0;

        /// <summary>
        /// Oldest bucket held.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public DateTime? OldestBucketUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsTierInfo()
        {
        }

        #endregion
    }
}
