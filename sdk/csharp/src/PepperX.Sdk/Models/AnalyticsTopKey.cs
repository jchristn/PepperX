namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One of the most requested keys. Counts are estimates from a sampled Space-Saving sketch.
    /// </summary>
    public class AnalyticsTopKey
    {
        #region Public-Members

        /// <summary>Container.</summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>The key when it is text; null when the key is binary (see <see cref="KeyBase64"/>).</summary>
        public string? Key { get; set; } = null;

        /// <summary>The key bytes in standard base64 when the key is not text; null otherwise.</summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary>Estimated requests, scaled by the sample rate.</summary>
        public long EstimatedCount { get; set; } = 0;

        /// <summary>Most the estimate can overstate the true count.</summary>
        public long ErrorBound { get; set; } = 0;

        /// <summary>
        /// The key as bytes: decoded from <see cref="KeyBase64"/> when set, otherwise the UTF-8 bytes of <see cref="Key"/>;
        /// null when neither is present (for example while CaptureKeys is off).
        /// </summary>
        [JsonIgnore]
        public byte[]? KeyBytes
        {
            get
            {
                return AnalyticsKeyHelper.ToBytes(Key, KeyBase64);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty instance.
        /// </summary>
        public AnalyticsTopKey()
        {
        }

        #endregion
    }
}
