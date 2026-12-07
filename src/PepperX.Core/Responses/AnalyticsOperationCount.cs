namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// An operation seen in the window (M25.6).
    /// </summary>
    public class AnalyticsOperationCount
    {
        #region Public-Members

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; set; } = AnalyticsProtocolEnum.Rest;

        /// <summary>
        /// Operation.
        /// </summary>
        public string Operation { get; set; } = String.Empty;

        /// <summary>
        /// Requests.
        /// </summary>
        public long Count { get; set; } = 0;

        /// <summary>
        /// True for a blocking RESP command (left out of latency percentiles by default).
        /// </summary>
        public bool Blocking { get; set; } = false;

        /// <summary>
        /// RESP command family (data-type ACL category).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? CommandFamily { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsOperationCount()
        {
        }

        #endregion
    }
}
