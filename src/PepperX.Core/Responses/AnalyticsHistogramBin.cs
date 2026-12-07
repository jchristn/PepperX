namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// One bin of an analytics histogram (M25.6).
    /// </summary>
    public class AnalyticsHistogramBin
    {
        #region Public-Members

        /// <summary>
        /// Lower bound, inclusive (milliseconds or bytes).
        /// </summary>
        public double LowerBound { get; set; } = 0;

        /// <summary>
        /// Upper bound, exclusive.
        /// </summary>
        public double UpperBound { get; set; } = 0;

        /// <summary>
        /// Values in the bin.
        /// </summary>
        public long Count { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsHistogramBin()
        {
        }

        #endregion
    }
}
