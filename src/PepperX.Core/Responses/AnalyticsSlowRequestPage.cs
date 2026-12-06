namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Response of <c>GET /v1.0/admin/analytics/slow-requests</c> (M25.6), newest first.
    /// </summary>
    public class AnalyticsSlowRequestPage : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// <c>Analytics.SlowRequestThresholdMs</c>.
        /// </summary>
        public int ThresholdMs { get; set; } = 0;

        /// <summary>
        /// Entries, at most <c>limit</c>.
        /// </summary>
        public List<AnalyticsSlowRequestEntry> Entries { get; set; } = new List<AnalyticsSlowRequestEntry>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSlowRequestPage()
        {
        }

        #endregion
    }
}
