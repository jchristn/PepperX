namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Response of <c>GET /v1.0/admin/analytics/gauges</c> (M25.6).
    /// </summary>
    public class AnalyticsGaugeResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// Series.
        /// </summary>
        public List<AnalyticsGaugeSeries> Series { get; set; } = new List<AnalyticsGaugeSeries>();

        /// <summary>
        /// Capacity projection when a capacity gauge was asked for; null otherwise.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public AnalyticsCapacityProjection? Projection { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsGaugeResponse()
        {
        }

        #endregion
    }
}
