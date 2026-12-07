namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// One rollup tier.
    /// </summary>
    public class AnalyticsTierInfo
    {
        #region Public-Members

        /// <summary>Bucket width in minutes.</summary>
        public int BucketMinutes { get; set; } = 0;

        /// <summary>How long buckets are kept, in hours.</summary>
        public int RetentionHours { get; set; } = 0;

        /// <summary>The oldest stored bucket, or null when the tier is empty.</summary>
        public DateTime? OldestBucketUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsTierInfo()
        {
        }

        #endregion
    }
}
