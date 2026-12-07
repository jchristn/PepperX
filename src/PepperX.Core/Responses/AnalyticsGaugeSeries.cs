namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// One gauge series (M25.6): a metric and its dimension.
    /// </summary>
    public class AnalyticsGaugeSeries
    {
        #region Public-Members

        /// <summary>
        /// Gauge.
        /// </summary>
        public AnalyticsGaugeEnum Metric { get; set; } = AnalyticsGaugeEnum.Connections;

        /// <summary>
        /// Dimension: protocol, container name, value type, or empty.
        /// </summary>
        public string Dimension { get; set; } = String.Empty;

        /// <summary>
        /// Container id for container dimensions.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// Container name for container dimensions.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// Node for node-scope gauges.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? NodeId { get; set; } = null;

        /// <summary>
        /// The response-level projection, repeated on the capacity series it was fitted to; null on other series.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public AnalyticsCapacityProjection? Projection { get; set; } = null;

        /// <summary>
        /// One point per bucket, oldest first.
        /// </summary>
        public List<AnalyticsGaugePoint> Points { get; set; } = new List<AnalyticsGaugePoint>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsGaugeSeries()
        {
        }

        #endregion
    }
}
