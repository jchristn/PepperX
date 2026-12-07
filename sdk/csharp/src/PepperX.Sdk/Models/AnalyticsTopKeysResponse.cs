namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The most requested keys from <c>GET /v1.0/admin/analytics/top-keys</c>. <see cref="Applicable"/> is false while
    /// <c>Analytics.CaptureKeys</c> is off, and then <see cref="Keys"/> is empty.
    /// </summary>
    public class AnalyticsTopKeysResponse : AnalyticsWindowResponse
    {
        #region Public-Members

        /// <summary>False while key capture is off.</summary>
        public bool Applicable { get; set; } = true;

        /// <summary>One request in this many is sampled for the sketch.</summary>
        public int SampleRate { get; set; } = 0;

        /// <summary>Keys, most requested first.</summary>
        public List<AnalyticsTopKey> Keys
        {
            get
            {
                return _Keys;
            }
            set
            {
                _Keys = value ?? new List<AnalyticsTopKey>();
            }
        }

        #endregion

        #region Private-Members

        private List<AnalyticsTopKey> _Keys = new List<AnalyticsTopKey>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsTopKeysResponse()
        {
        }

        #endregion
    }
}
