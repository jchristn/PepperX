namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Totals per group from <c>GET /v1.0/admin/analytics/breakdown</c>.
    /// </summary>
    public class AnalyticsBreakdownResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>The rows, in the requested order.</summary>
        public List<AnalyticsBreakdownRow> Rows
        {
            get
            {
                return _Rows;
            }
            set
            {
                _Rows = value ?? new List<AnalyticsBreakdownRow>();
            }
        }

        #endregion

        #region Private-Members

        private List<AnalyticsBreakdownRow> _Rows = new List<AnalyticsBreakdownRow>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsBreakdownResponse()
        {
        }

        #endregion
    }
}
