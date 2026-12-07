namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A time series from <c>GET /v1.0/admin/analytics/series</c>.
    /// </summary>
    public class AnalyticsSeriesResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>The metric requested.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsMetricEnum>))]
        public AnalyticsMetricEnum? Metric { get; set; } = null;

        /// <summary>The latency measure used.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsLatencyMeasureEnum>))]
        public AnalyticsLatencyMeasureEnum? Latency { get; set; } = null;

        /// <summary>Totals over the window.</summary>
        public AnalyticsSummary Totals { get; set; } = new AnalyticsSummary();

        /// <summary>One series per group; groups past <c>top</c> are merged into <c>(other)</c>.</summary>
        public List<AnalyticsSeries> Series
        {
            get
            {
                return _Series;
            }
            set
            {
                _Series = value ?? new List<AnalyticsSeries>();
            }
        }

        #endregion

        #region Private-Members

        private List<AnalyticsSeries> _Series = new List<AnalyticsSeries>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsSeriesResponse()
        {
        }

        #endregion
    }
}
