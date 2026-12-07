namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One series of an analytics time series. A field is set only when the request was grouped by it.
    /// </summary>
    public class AnalyticsSeries
    {
        #region Public-Members

        /// <summary>Display name of the group, for example <c>Resp</c>, <c>GET</c>, or <c>(other)</c>.</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>Protocol, when grouped by protocol.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsProtocolEnum>))]
        public AnalyticsProtocolEnum? Protocol { get; set; } = null;

        /// <summary>Operation, when grouped by operation.</summary>
        public string? Operation { get; set; } = null;

        /// <summary>Container, when grouped by container.</summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>Node, when grouped by node.</summary>
        public string? NodeId { get; set; } = null;

        /// <summary>Status class, when grouped by status class.</summary>
        [JsonConverter(typeof(AnalyticsEnumConverter<AnalyticsStatusClassEnum>))]
        public AnalyticsStatusClassEnum? StatusClass { get; set; } = null;

        /// <summary>One point per bucket, oldest first.</summary>
        public List<AnalyticsPoint> Points
        {
            get
            {
                return _Points;
            }
            set
            {
                _Points = value ?? new List<AnalyticsPoint>();
            }
        }

        #endregion

        #region Private-Members

        private List<AnalyticsPoint> _Points = new List<AnalyticsPoint>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsSeries()
        {
        }

        #endregion
    }
}
