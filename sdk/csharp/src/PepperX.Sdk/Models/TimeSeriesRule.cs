namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A time series compaction rule. The destination key must exist when the envelope is written.
    /// </summary>
    public class TimeSeriesRule
    {
        #region Public-Members

        /// <summary>The key that receives the compacted samples.</summary>
        public string DestinationKey { get; set; } = String.Empty;

        /// <summary>The aggregation, for example <c>avg</c>, <c>sum</c>, or <c>max</c>.</summary>
        public string Aggregation { get; set; } = String.Empty;

        /// <summary>Bucket duration in milliseconds.</summary>
        public long BucketDuration { get; set; } = 0;

        /// <summary>Bucket alignment timestamp in milliseconds.</summary>
        public long AlignTimestamp { get; set; } = 0;

        /// <summary>Opaque aggregation state (base64) as read; send it back unchanged, or null.</summary>
        public string? State { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty rule.
        /// </summary>
        public TimeSeriesRule()
        {
        }

        #endregion
    }
}
