namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A time series compaction rule. The destination key must exist when the envelope is written.
    /// </summary>
    public class TimeSeriesRule
    {
        #region Public-Members

        /// <summary>The key that receives the compacted samples, as text; null when it is not valid UTF-8 and
        /// <see cref="DestinationKeyBase64"/> carries it.</summary>
        public string? DestinationKey { get; set; } = String.Empty;

        /// <summary>Standard base64 of the destination key when it is not valid UTF-8; otherwise null.</summary>
        public string? DestinationKeyBase64 { get; set; } = null;

        /// <summary>The destination key as bytes. Setting fills <see cref="DestinationKey"/> or
        /// <see cref="DestinationKeyBase64"/>.</summary>
        public byte[]? DestinationKeyBytes
        {
            get
            {
                return PepperXKey.FromWire(DestinationKey, DestinationKeyBase64);
            }
            set
            {
                PepperXKey.ToWire(value, out string? key, out string? keyBase64);
                DestinationKey = key;
                DestinationKeyBase64 = keyBase64;
            }
        }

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
