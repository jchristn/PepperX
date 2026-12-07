namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// One bucket of a gauge (M25.6). <c>SampleCount</c> 0 means no reading (a gap, not a zero).
    /// </summary>
    public class AnalyticsGaugePoint
    {
        #region Public-Members

        /// <summary>
        /// Bucket start, UTC.
        /// </summary>
        public DateTime BucketStartUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Last reading.
        /// </summary>
        public long Last { get; set; } = 0;

        /// <summary>
        /// Smallest reading.
        /// </summary>
        public long Min { get; set; } = 0;

        /// <summary>
        /// Largest reading.
        /// </summary>
        public long Max { get; set; } = 0;

        /// <summary>
        /// Average reading.
        /// </summary>
        public double Average { get; set; } = 0;

        /// <summary>
        /// Sum of readings (counter gauges: the count in the bucket).
        /// </summary>
        public long Sum { get; set; } = 0;

        /// <summary>
        /// Readings in the bucket.
        /// </summary>
        public int SampleCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsGaugePoint()
        {
        }

        #endregion
    }
}
