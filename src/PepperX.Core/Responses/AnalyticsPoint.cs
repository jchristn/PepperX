namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// One bucket of an analytics series (M25.6). Latency fields are null unless the metric is <c>Latency</c> and the bucket has requests.
    /// </summary>
    public class AnalyticsPoint
    {
        #region Public-Members

        /// <summary>
        /// Bucket start, UTC.
        /// </summary>
        public DateTime BucketStartUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Requests.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// Successful requests.
        /// </summary>
        public long SuccessCount { get; set; } = 0;

        /// <summary>
        /// Client errors.
        /// </summary>
        public long ClientErrorCount { get; set; } = 0;

        /// <summary>
        /// Server errors.
        /// </summary>
        public long ServerErrorCount { get; set; } = 0;

        /// <summary>
        /// Errors divided by requests, 0 to 1.
        /// </summary>
        public double ErrorRate { get; set; } = 0;

        /// <summary>
        /// Requests per second over the bucket (the elapsed part for the open bucket).
        /// </summary>
        public double RequestsPerSecond { get; set; } = 0;

        /// <summary>
        /// Request bytes.
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response bytes.
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// Request bytes per second.
        /// </summary>
        public double BytesInPerSecond { get; set; } = 0;

        /// <summary>
        /// Response bytes per second.
        /// </summary>
        public double BytesOutPerSecond { get; set; } = 0;

        /// <summary>
        /// Average latency.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? AverageMs { get; set; } = null;

        /// <summary>
        /// 50th percentile latency.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P50Ms { get; set; } = null;

        /// <summary>
        /// 95th percentile latency.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P95Ms { get; set; } = null;

        /// <summary>
        /// 99th percentile latency.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P99Ms { get; set; } = null;

        /// <summary>
        /// 99.9th percentile latency.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? P999Ms { get; set; } = null;

        /// <summary>
        /// Largest latency.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public double? MaxMs { get; set; } = null;

        /// <summary>
        /// True while the bucket is still filling.
        /// </summary>
        public bool Open { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsPoint()
        {
        }

        #endregion
    }
}
