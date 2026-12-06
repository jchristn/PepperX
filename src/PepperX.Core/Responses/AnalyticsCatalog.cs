namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Response of <c>GET /v1.0/admin/analytics/catalog</c> (M25.6): what the filters can offer.
    /// </summary>
    public class AnalyticsCatalog : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// <c>Analytics.Enabled</c>.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// <c>Analytics.CaptureKeys</c>.
        /// </summary>
        public bool CaptureKeys { get; set; } = true;

        /// <summary>
        /// Protocols, PascalCase.
        /// </summary>
        public List<string> Protocols { get; set; } = new List<string>();

        /// <summary>
        /// Operations seen in the window.
        /// </summary>
        public List<AnalyticsOperationCount> Operations { get; set; } = new List<AnalyticsOperationCount>();

        /// <summary>
        /// Containers.
        /// </summary>
        public List<AnalyticsContainerRef> Containers { get; set; } = new List<AnalyticsContainerRef>();

        /// <summary>
        /// Tiers.
        /// </summary>
        public List<AnalyticsTierInfo> Tiers { get; set; } = new List<AnalyticsTierInfo>();

        /// <summary>
        /// Bytes stored.
        /// </summary>
        public long StoredBytes { get; set; } = 0;

        /// <summary>
        /// <c>Analytics.MemoryMaxBytes</c> in Memory mode; null in Durable mode.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public long? MaxBytes { get; set; } = null;

        /// <summary>
        /// Series registered by this node's recorder.
        /// </summary>
        public int SeriesCount { get; set; } = 0;

        /// <summary>
        /// Same as <see cref="SeriesCount"/> (earlier name).
        /// </summary>
        public int Series { get; set; } = 0;

        /// <summary>
        /// Requests sent to <c>(other)</c> past <c>MaxSeries</c>.
        /// </summary>
        public long OverflowedSeries { get; set; } = 0;

        /// <summary>
        /// Analytics settings.
        /// </summary>
        public AnalyticsSettingsView Settings { get; set; } = new AnalyticsSettingsView();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsCatalog()
        {
        }

        #endregion
    }
}
