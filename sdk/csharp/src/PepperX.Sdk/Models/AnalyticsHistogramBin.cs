namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// One bin of a distribution. Adjacent empty bins are coalesced.
    /// </summary>
    public class AnalyticsHistogramBin
    {
        #region Public-Members

        /// <summary>Lower bound, in the response's unit.</summary>
        public double LowerBound { get; set; } = 0;

        /// <summary>Upper bound, in the response's unit.</summary>
        public double UpperBound { get; set; } = 0;

        /// <summary>Values in the bin.</summary>
        public long Count { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsHistogramBin()
        {
        }

        #endregion
    }
}
