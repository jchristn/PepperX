namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A least-squares growth estimate over the window for a capacity gauge.
    /// </summary>
    public class AnalyticsCapacityProjection
    {
        #region Public-Members

        /// <summary>Growth in bytes per day.</summary>
        public double GrowthBytesPerDay { get; set; } = 0;

        /// <summary>When the volume or limit is projected to fill; null when flat or shrinking.</summary>
        public DateTime? ProjectedFullUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsCapacityProjection()
        {
        }

        #endregion
    }
}
