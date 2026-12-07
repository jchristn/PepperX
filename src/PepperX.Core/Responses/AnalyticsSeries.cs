namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// One group of an analytics series response (M25.6): the group fields (null unless grouped by them) and one point per bucket.
    /// </summary>
    public class AnalyticsSeries
    {
        #region Public-Members

        /// <summary>
        /// Display name of the group (<c>All</c> when ungrouped, <c>(other)</c> for groups past <c>top</c>).
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Group value as a string (protocol, operation, container name, node id, status class, status code, client, or error kind).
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
        /// False when total time could not be observed separately from time to first byte (MCP when Voltaic's events cannot be matched).
        /// </summary>
        public bool TotalMeasured { get; set; } = true;

        /// <summary>
        /// False when request and response sizes are not observable (MCP).
        /// </summary>
        public bool BytesMeasured { get; set; } = true;

        /// <summary>
        /// One point per bucket of the window, oldest first.
        /// </summary>
        public List<AnalyticsPoint> Points { get; set; } = new List<AnalyticsPoint>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSeries()
        {
        }

        #endregion
    }
}
