namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// One row of an analytics breakdown (M25.6).
    /// </summary>
    public class AnalyticsBreakdownRow
    {
        #region Public-Members

        /// <summary>
        /// Group value as a string.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Value { get; set; } = null;

        /// <summary>
        /// Protocol when grouped by protocol or operation.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public AnalyticsProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Operation when grouped by operation.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Operation { get; set; } = null;

        /// <summary>
        /// Container id when grouped by container.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// Container name when grouped by container.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// Node id when grouped by node.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? NodeId { get; set; } = null;

        /// <summary>
        /// Status class when grouped by it.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public AnalyticsStatusClassEnum? StatusClass { get; set; } = null;

        /// <summary>
        /// Requests.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// Share of all requests in the window, 0 to 100.
        /// </summary>
        public double SharePercent { get; set; } = 0;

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
        /// Request bytes.
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response bytes.
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// Average request size.
        /// </summary>
        public double RequestBytesAverage { get; set; } = 0;

        /// <summary>
        /// 95th percentile request size (bucket upper bound).
        /// </summary>
        public long RequestBytesP95 { get; set; } = 0;

        /// <summary>
        /// Average response size.
        /// </summary>
        public double ResponseBytesAverage { get; set; } = 0;

        /// <summary>
        /// 95th percentile response size (bucket upper bound).
        /// </summary>
        public long ResponseBytesP95 { get; set; } = 0;

        /// <summary>
        /// Time to first byte; null for dimension rows and container rows.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public AnalyticsLatencyStats? Ttfb { get; set; } = null;

        /// <summary>
        /// Total time; null for dimension rows.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public AnalyticsLatencyStats? Total { get; set; } = null;

        /// <summary>
        /// False when total time was not observed separately.
        /// </summary>
        public bool TotalMeasured { get; set; } = true;

        /// <summary>
        /// False when sizes are not observable.
        /// </summary>
        public bool BytesMeasured { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsBreakdownRow()
        {
        }

        #endregion
    }
}
