namespace PepperX.Core.Responses
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A REST-facing summary of a single staged multipart part. Excludes internal fields such as the
    /// storage location.
    /// </summary>
    public class MultipartPartInfo
    {
        #region Public-Members

        /// <summary>
        /// Part number.
        /// </summary>
        public int PartNumber { get; set; } = 0;

        /// <summary>
        /// Part ETag (the part's MD5).
        /// </summary>
        public string ETag { get; set; } = String.Empty;

        /// <summary>
        /// Lowercase hex MD5 of the part (same value as <see cref="ETag"/>, without quotes).
        /// </summary>
        public string Md5 { get; set; } = String.Empty;

        /// <summary>
        /// Lowercase hex SHA-256 of the part.
        /// </summary>
        public string Sha256 { get; set; } = String.Empty;

        /// <summary>
        /// Staged part size in bytes.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// UTC time the part was staged.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// The part's flexible checksum (base64, in the upload's <see cref="MultipartUploadInfo.ChecksumAlgorithm"/>), or
        /// null when the part was uploaded without one. Omitted from JSON when null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Checksum { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a part summary.
        /// </summary>
        public MultipartPartInfo()
        {
        }

        #endregion
    }
}
