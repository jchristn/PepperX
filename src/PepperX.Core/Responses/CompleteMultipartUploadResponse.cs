namespace PepperX.Core.Responses
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// Result of completing a multipart upload: the assembled object's identity and its S3 multipart ETag.
    /// </summary>
    public class CompleteMultipartUploadResponse
    {
        #region Public-Members

        /// <summary>
        /// Owning container name.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Assembled object key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The S3 multipart ETag, of the form <c>hex(md5-of-part-md5s)-N</c> (without surrounding quotes).
        /// </summary>
        public string ETag { get; set; } = String.Empty;

        /// <summary>
        /// Identifier of the extent that now backs the assembled object.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Assembled object size in bytes.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// The version the completion created: a generated ID in a container with versioning enabled, otherwise
        /// <c>null</c> (the string). REST also sends it as <c>x-pepperx-version-id</c>.
        /// </summary>
        public string VersionId { get; set; } = Constants.NullVersionId;

        /// <summary>
        /// Algorithm of the assembled object's stored checksum (S11), or null when it has none. Reported by the S3
        /// <c>CompleteMultipartUploadResult</c>; the REST answer leaves it out (the object's metadata carries it).
        /// </summary>
        [JsonIgnore]
        public ChecksumAlgorithmEnum? ChecksumAlgorithm { get; set; } = null;

        /// <summary>
        /// The assembled object's stored checksum (base64, with <c>-N</c> for a composite one), or null.
        /// </summary>
        [JsonIgnore]
        public string? ChecksumValue { get; set; } = null;

        /// <summary>
        /// Type of the assembled object's stored checksum, or null.
        /// </summary>
        [JsonIgnore]
        public ChecksumTypeEnum? ChecksumType { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a complete-multipart-upload response.
        /// </summary>
        public CompleteMultipartUploadResponse()
        {
        }

        #endregion
    }
}
