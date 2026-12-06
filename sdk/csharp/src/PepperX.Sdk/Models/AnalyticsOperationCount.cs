namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// An operation seen in the catalog window.
    /// </summary>
    public class AnalyticsOperationCount
    {
        #region Public-Members

        /// <summary>Protocol.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsProtocolEnum>))]
        public AnalyticsProtocolEnum? Protocol { get; set; } = null;

        /// <summary>Operation name.</summary>
        public string Operation { get; set; } = String.Empty;

        /// <summary>Requests in the window.</summary>
        public long Count { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsOperationCount()
        {
        }

        #endregion
    }
}
