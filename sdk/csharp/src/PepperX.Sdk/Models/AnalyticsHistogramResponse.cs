namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A latency or size distribution from <c>GET /v1.0/admin/analytics/histogram</c>, at most 120 bins.
    /// </summary>
    public class AnalyticsHistogramResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>The quantity measured.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsHistogramMeasureEnum>))]
        public AnalyticsHistogramMeasureEnum? Measure { get; set; } = null;

        /// <summary><c>ms</c> or <c>bytes</c>.</summary>
        public string Unit { get; set; } = String.Empty;

        /// <summary>Values in the distribution.</summary>
        public long Count { get; set; } = 0;

        /// <summary>Bins, lowest first.</summary>
        public List<AnalyticsHistogramBin> Bins
        {
            get
            {
                return _Bins;
            }
            set
            {
                _Bins = value ?? new List<AnalyticsHistogramBin>();
            }
        }

        #endregion

        #region Private-Members

        private List<AnalyticsHistogramBin> _Bins = new List<AnalyticsHistogramBin>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsHistogramResponse()
        {
        }

        #endregion
    }
}
