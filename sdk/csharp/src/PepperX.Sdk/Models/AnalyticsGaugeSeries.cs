namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One gauge series.
    /// </summary>
    public class AnalyticsGaugeSeries
    {
        #region Public-Members

        /// <summary>The gauge.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsGaugeEnum>))]
        public AnalyticsGaugeEnum? Metric { get; set; } = null;

        /// <summary>The protocol, container, or value type the series is for; empty when none.</summary>
        public string Dimension { get; set; } = String.Empty;

        /// <summary>The node, for node-scope gauges.</summary>
        public string? NodeId { get; set; } = null;

        /// <summary>One point per bucket, oldest first.</summary>
        public List<AnalyticsGaugePoint> Points
        {
            get
            {
                return _Points;
            }
            set
            {
                _Points = value ?? new List<AnalyticsGaugePoint>();
            }
        }

        /// <summary>For capacity gauges, the growth projection; null otherwise.</summary>
        public AnalyticsCapacityProjection? Projection { get; set; } = null;

        #endregion

        #region Private-Members

        private List<AnalyticsGaugePoint> _Points = new List<AnalyticsGaugePoint>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsGaugeSeries()
        {
        }

        #endregion
    }
}
