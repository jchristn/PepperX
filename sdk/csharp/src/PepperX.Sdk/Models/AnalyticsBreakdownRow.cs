namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One row of an analytics breakdown. With <c>groupBy=statusCode</c> or <c>groupBy=client</c> only <see cref="Value"/>
    /// and <see cref="Count"/> are set.
    /// </summary>
    public class AnalyticsBreakdownRow
    {
        #region Public-Members

        /// <summary>The status code, error kind (for example <c>PreconditionFailed</c>), or client name, for <c>statusCode</c>,
        /// <c>errorKind</c>, and <c>client</c> breakdowns.</summary>
        public string? Value { get; set; } = null;

        /// <summary>Container identifier, when grouped by container; otherwise null.</summary>
        public string? ContainerId { get; set; } = null;

        /// <summary>Successful requests (status below 400).</summary>
        public long SuccessCount { get; set; } = 0;

        /// <summary>Protocol, when grouped by protocol or operation.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsProtocolEnum>))]
        public AnalyticsProtocolEnum? Protocol { get; set; } = null;

        /// <summary>Operation, when grouped by operation.</summary>
        public string? Operation { get; set; } = null;

        /// <summary>Container, when grouped by container.</summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>Node, when grouped by node.</summary>
        public string? NodeId { get; set; } = null;

        /// <summary>Status class, when grouped by status class.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsStatusClassEnum>))]
        public AnalyticsStatusClassEnum? StatusClass { get; set; } = null;

        /// <summary>Requests.</summary>
        public long Count { get; set; } = 0;

        /// <summary>Share of all requests in the selection, 0 to 100.</summary>
        public double SharePercent { get; set; } = 0;

        /// <summary>Client errors.</summary>
        public long ClientErrorCount { get; set; } = 0;

        /// <summary>Server errors.</summary>
        public long ServerErrorCount { get; set; } = 0;

        /// <summary>Errors divided by requests.</summary>
        public double ErrorRate { get; set; } = 0;

        /// <summary>Bytes received.</summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>Bytes sent.</summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>Average request size in bytes.</summary>
        public double RequestBytesAverage { get; set; } = 0;

        /// <summary>95th percentile request size in bytes.</summary>
        public long RequestBytesP95 { get; set; } = 0;

        /// <summary>Average response size in bytes.</summary>
        public double ResponseBytesAverage { get; set; } = 0;

        /// <summary>95th percentile response size in bytes.</summary>
        public long ResponseBytesP95 { get; set; } = 0;

        /// <summary>Time to first byte.</summary>
        public AnalyticsLatencyStats? Ttfb { get; set; } = null;

        /// <summary>Total time.</summary>
        public AnalyticsLatencyStats? Total { get; set; } = null;

        /// <summary>False when total time could not be measured separately (MCP without a matching Voltaic event); total then equals time to first byte.</summary>
        public bool TotalMeasured { get; set; } = true;

        /// <summary>False when request and response sizes were not observable (some MCP paths); sizes are then 0.</summary>
        public bool BytesMeasured { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsBreakdownRow()
        {
        }

        #endregion
    }
}
