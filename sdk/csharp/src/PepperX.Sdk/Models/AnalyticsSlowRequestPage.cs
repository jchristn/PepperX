namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Recent slow requests from <c>GET /v1.0/admin/analytics/slow-requests</c>, newest first.
    /// </summary>
    public class AnalyticsSlowRequestPage : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>The entries.</summary>
        public List<AnalyticsSlowRequest> Entries
        {
            get
            {
                return _Entries;
            }
            set
            {
                _Entries = value ?? new List<AnalyticsSlowRequest>();
            }
        }

        #endregion

        #region Private-Members

        private List<AnalyticsSlowRequest> _Entries = new List<AnalyticsSlowRequest>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsSlowRequestPage()
        {
        }

        #endregion
    }
}
