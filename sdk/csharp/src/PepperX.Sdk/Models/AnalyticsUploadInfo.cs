namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A multipart upload in progress.
    /// </summary>
    public class AnalyticsUploadInfo
    {
        #region Public-Members

        /// <summary>Upload identifier.</summary>
        public string UploadId { get; set; } = String.Empty;

        /// <summary>Container.</summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>The key when it is text; null when the key is binary (see <see cref="KeyBase64"/>).</summary>
        public string? Key { get; set; } = null;

        /// <summary>The key bytes in standard base64 when the key is not text; null otherwise.</summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary>When the upload started.</summary>
        public DateTime? InitiatedUtc { get; set; } = null;

        /// <summary>When the upload expires, or null.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>Parts uploaded so far.</summary>
        public int PartCount { get; set; } = 0;

        /// <summary>Bytes staged so far.</summary>
        public long StagedBytes { get; set; } = 0;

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
        public AnalyticsUploadInfo()
        {
        }

        #endregion
    }
}
