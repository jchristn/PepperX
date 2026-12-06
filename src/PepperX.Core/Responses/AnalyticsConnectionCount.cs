namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Connections of one protocol on one node (M25.6).
    /// </summary>
    public class AnalyticsConnectionCount
    {
        #region Public-Members

        /// <summary>
        /// Protocol.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; set; } = AnalyticsProtocolEnum.Rest;

        /// <summary>
        /// Node.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// Open connections now (this node) or at the latest sample (other nodes).
        /// </summary>
        public long Current { get; set; } = 0;

        /// <summary>
        /// Peak over the last hour.
        /// </summary>
        public long PeakLastHour { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsConnectionCount()
        {
        }

        #endregion
    }
}
