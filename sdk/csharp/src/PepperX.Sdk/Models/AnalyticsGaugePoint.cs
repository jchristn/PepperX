namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// One bucket of a sampled gauge. <see cref="SampleCount"/> 0 means no reading (a gap), not a zero.
    /// </summary>
    public class AnalyticsGaugePoint
    {
        #region Public-Members

        /// <summary>Start of the bucket (UTC).</summary>
        public DateTime BucketStartUtc { get; set; } = DateTime.MinValue;

        /// <summary>Last reading in the bucket.</summary>
        public long Last { get; set; } = 0;

        /// <summary>Smallest reading.</summary>
        public long Min { get; set; } = 0;

        /// <summary>Largest reading.</summary>
        public long Max { get; set; } = 0;

        /// <summary>Average reading.</summary>
        public double Average { get; set; } = 0;

        /// <summary>Readings in the bucket; 0 means no data.</summary>
        public int SampleCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsGaugePoint()
        {
        }

        #endregion
    }
}
