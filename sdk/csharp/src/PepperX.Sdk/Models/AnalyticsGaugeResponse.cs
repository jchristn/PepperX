namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Sampled gauges over time from <c>GET /v1.0/admin/analytics/gauges</c>.
    /// </summary>
    public class AnalyticsGaugeResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>One series per gauge and dimension.</summary>
        public List<AnalyticsGaugeSeries> Series
        {
            get
            {
                return _Series;
            }
            set
            {
                _Series = value ?? new List<AnalyticsGaugeSeries>();
            }
        }

        #endregion

        #region Private-Members

        private List<AnalyticsGaugeSeries> _Series = new List<AnalyticsGaugeSeries>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsGaugeResponse()
        {
        }

        #endregion
    }
}
