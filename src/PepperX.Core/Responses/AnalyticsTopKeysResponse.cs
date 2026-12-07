namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Response of <c>GET /v1.0/admin/analytics/top-keys</c> (M25.6).
    /// </summary>
    public class AnalyticsTopKeysResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>
        /// False while <c>Analytics.CaptureKeys</c> is off.
        /// </summary>
        public bool Applicable { get; set; } = true;

        /// <summary>
        /// One access in this many is sampled.
        /// </summary>
        public int SampleRate { get; set; } = 100;

        /// <summary>
        /// Keys, most accessed first.
        /// </summary>
        public List<AnalyticsTopKey> Keys { get; set; } = new List<AnalyticsTopKey>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsTopKeysResponse()
        {
        }

        #endregion
    }
}
