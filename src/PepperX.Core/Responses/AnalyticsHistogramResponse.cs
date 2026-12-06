namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Response of <c>GET /v1.0/admin/analytics/histogram</c> (M25.6): adjacent empty bins coalesced, at most 120 bins.
    /// </summary>
    public class AnalyticsHistogramResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// Measure.
        /// </summary>
        public AnalyticsMeasureEnum Measure { get; set; } = AnalyticsMeasureEnum.Total;

        /// <summary>
        /// <c>ms</c> or <c>bytes</c>.
        /// </summary>
        public string Unit { get; set; } = "ms";

        /// <summary>
        /// Values.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// Bins, lowest first.
        /// </summary>
        public List<AnalyticsHistogramBin> Bins { get; set; } = new List<AnalyticsHistogramBin>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsHistogramResponse()
        {
        }

        #endregion
    }
}
