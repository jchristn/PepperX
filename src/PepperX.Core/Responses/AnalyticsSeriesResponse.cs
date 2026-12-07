namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Response of <c>GET /v1.0/admin/analytics/series</c> (M25.6).
    /// </summary>
    public class AnalyticsSeriesResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// Metric.
        /// </summary>
        public AnalyticsMetricEnum Metric { get; set; } = AnalyticsMetricEnum.Requests;

        /// <summary>
        /// Latency measured.
        /// </summary>
        public AnalyticsLatencyEnum Latency { get; set; } = AnalyticsLatencyEnum.Total;

        /// <summary>
        /// Grouping.
        /// </summary>
        public AnalyticsGroupByEnum GroupBy { get; set; } = AnalyticsGroupByEnum.None;

        /// <summary>
        /// Totals over the window.
        /// </summary>
        public AnalyticsSummary Totals { get; set; } = new AnalyticsSummary();

        /// <summary>
        /// Groups, largest first, with <c>(other)</c> last.
        /// </summary>
        public List<AnalyticsSeries> Series { get; set; } = new List<AnalyticsSeries>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSeriesResponse()
        {
        }

        #endregion
    }
}
