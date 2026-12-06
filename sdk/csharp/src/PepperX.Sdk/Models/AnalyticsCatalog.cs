namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// What analytics holds, from <c>GET /v1.0/admin/analytics/catalog</c>; the dashboard fills its filters from it.
    /// </summary>
    public class AnalyticsCatalog : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>Whether recording is on. Routes still answer from stored data while it is off.</summary>
        public bool Enabled { get; set; } = false;

        /// <summary>Protocols with data in the window.</summary>
        public List<string> Protocols
        {
            get
            {
                return _Protocols;
            }
            set
            {
                _Protocols = value ?? new List<string>();
            }
        }

        /// <summary>Operations seen in the window.</summary>
        public List<AnalyticsOperationCount> Operations
        {
            get
            {
                return _Operations;
            }
            set
            {
                _Operations = value ?? new List<AnalyticsOperationCount>();
            }
        }

        /// <summary>Container names with data in the window.</summary>
        [JsonConverter(typeof(AnalyticsNameListConverter))]
        public List<string> Containers
        {
            get
            {
                return _Containers;
            }
            set
            {
                _Containers = value ?? new List<string>();
            }
        }

        /// <summary>The rollup tiers.</summary>
        public List<AnalyticsTierInfo> Tiers
        {
            get
            {
                return _Tiers;
            }
            set
            {
                _Tiers = value ?? new List<AnalyticsTierInfo>();
            }
        }

        /// <summary>Bytes analytics holds.</summary>
        public long StoredBytes { get; set; } = 0;

        /// <summary>The Memory-mode bound (<c>Analytics.MemoryMaxBytes</c>); null in Durable mode.</summary>
        public long? MaxBytes { get; set; } = null;

        /// <summary>Series recorded.</summary>
        public int Series { get; set; } = 0;

        /// <summary>Series that went to <c>(other)</c> because <c>MaxSeries</c> was reached.</summary>
        public int OverflowedSeries { get; set; } = 0;

        /// <summary>The analytics settings.</summary>
        public AnalyticsSettings Settings { get; set; } = new AnalyticsSettings();

        #endregion

        #region Private-Members

        private List<string> _Protocols = new List<string>();
        private List<AnalyticsOperationCount> _Operations = new List<AnalyticsOperationCount>();
        private List<string> _Containers = new List<string>();
        private List<AnalyticsTierInfo> _Tiers = new List<AnalyticsTierInfo>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsCatalog()
        {
        }

        #endregion
    }
}
