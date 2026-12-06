namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Open connections of one protocol on one node.
    /// </summary>
    public class AnalyticsConnectionCount
    {
        #region Public-Members

        /// <summary>Protocol.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsProtocolEnum>))]
        public AnalyticsProtocolEnum? Protocol { get; set; } = null;

        /// <summary>Node.</summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>Open now.</summary>
        public long Current { get; set; } = 0;

        /// <summary>Most open at once in the last hour.</summary>
        public long PeakLastHour { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsConnectionCount()
        {
        }

        #endregion
    }
}
