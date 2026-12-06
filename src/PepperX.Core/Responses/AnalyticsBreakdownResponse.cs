namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Response of <c>GET /v1.0/admin/analytics/breakdown</c> (M25.6).
    /// </summary>
    public class AnalyticsBreakdownResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// Grouping.
        /// </summary>
        public AnalyticsGroupByEnum GroupBy { get; set; } = AnalyticsGroupByEnum.Operation;

        /// <summary>
        /// Order.
        /// </summary>
        public AnalyticsOrderByEnum OrderBy { get; set; } = AnalyticsOrderByEnum.Count;

        /// <summary>
        /// Requests in the window across every row (before <c>limit</c>).
        /// </summary>
        public long TotalCount { get; set; } = 0;

        /// <summary>
        /// Rows, at most <c>limit</c>.
        /// </summary>
        public List<AnalyticsBreakdownRow> Rows { get; set; } = new List<AnalyticsBreakdownRow>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsBreakdownResponse()
        {
        }

        #endregion
    }
}
