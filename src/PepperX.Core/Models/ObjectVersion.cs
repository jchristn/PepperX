namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Serialization;

    /// <summary>
    /// One version of a key in a version listing (<c>ListObjectVersions</c>): an object version or a delete marker.
    /// Delete markers have no payload, so their size is zero and their hashes and content type are empty.
    /// </summary>
    public class ObjectVersion : IJsonOnDeserialized
    {
        #region Public-Members

        /// <summary>
        /// Object key; <c>""</c> is the empty key (D40). Written as JSON null for a key that is not valid UTF-8, whose
        /// bytes are then in <see cref="KeyBase64"/> (M24.6).
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The key's bytes in standard base64 when the key is not valid UTF-8; absent for a text key (M24.6).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64
        {
            get
            {
                return _KeyBase64 ?? RedisKeyJsonConverter.GetKeyBase64(Key);
            }
            set
            {
                _KeyBase64 = value;
            }
        }

        /// <summary>
        /// The version ID: a generated 32-character ID, or <c>"null"</c> (<see cref="Constants.NullVersionId"/>, the
        /// default). Never null or empty; a null or empty assignment is coerced to <c>"null"</c>.
        /// </summary>
        public string VersionId
        {
            get
            {
                return _VersionId;
            }
            set
            {
                _VersionId = String.IsNullOrEmpty(value) ? Constants.NullVersionId : value;
            }
        }

        /// <summary>
        /// True when this is the newest version of its key. Default false.
        /// </summary>
        public bool IsLatest { get; set; } = false;

        /// <summary>
        /// True when this version is a delete marker. Default false.
        /// </summary>
        public bool IsDeleteMarker { get; set; } = false;

        /// <summary>
        /// Owning container identifier.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Backing extent identifier (the row of this version).
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// The object this is a version of (archive/FILE_PROTOCOLS_PLAN.md, "Identity"): every version and delete marker of one
        /// object shares it. Zero when not known.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Payload size in bytes; zero for a delete marker.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Lowercase hex SHA-256 of the payload; empty for a delete marker.
        /// </summary>
        public string Sha256 { get; set; } = String.Empty;

        /// <summary>
        /// Lowercase hex MD5 of the payload, or null.
        /// </summary>
        public string? Md5 { get; set; } = null;

        /// <summary>
        /// Persisted S3 ETag of a multipart-assembled version (<c>hex-N</c>), or null (the ETag then derives from
        /// <see cref="Md5"/>).
        /// </summary>
        public string? Etag { get; set; } = null;

        /// <summary>
        /// Content type, or null.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// The value's data type.
        /// </summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>
        /// The version's position in its key's total version order (larger is newer).
        /// </summary>
        public long VersionSequence { get; set; } = 0;

        /// <summary>
        /// UTC time the version was written (S3 <c>LastModified</c>).
        /// </summary>
        public DateTime LastModifiedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC time the version became noncurrent, or null for a current version or a delete marker. Omitted from
        /// JSON when null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? NoncurrentSinceUtc { get; set; } = null;

        /// <summary>
        /// Absolute UTC expiry of a current version, or null. Omitted from JSON when null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? ExpiresUtc { get; set; } = null;

        #endregion

        #region Private-Members

        private string? _KeyBase64 = null;
        private string _VersionId = Constants.NullVersionId;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty object version.
        /// </summary>
        public ObjectVersion()
        {
        }

        /// <summary>
        /// Build a version view from an extent row.
        /// </summary>
        /// <param name="extent">The version's row.</param>
        /// <param name="isLatest">Whether it is the newest version of its key.</param>
        /// <returns>The version.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="extent"/> is null.</exception>
        public static ObjectVersion FromExtent(Extent extent, bool isLatest)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            bool marker = extent.IsDeleteMarker || extent.State == ExtentStateEnum.DeleteMarker;
            return new ObjectVersion
            {
                Key = extent.Key,
                VersionId = extent.VersionId,
                IsLatest = isLatest,
                IsDeleteMarker = marker,
                ContainerId = extent.ContainerId,
                ExtentId = extent.Id,
                SizeBytes = marker ? 0 : extent.SizeBytes,
                Sha256 = marker ? String.Empty : extent.Sha256,
                Md5 = marker ? null : extent.Md5,
                Etag = marker ? null : extent.Etag,
                ContentType = marker ? null : extent.ContentType,
                ValueType = extent.ValueType,
                VersionSequence = extent.VersionSequence,
                LastModifiedUtc = extent.CreatedUtc,
                NoncurrentSinceUtc = extent.NoncurrentSinceUtc,
                ObjectId = extent.ObjectId,
                ExpiresUtc = extent.State == ExtentStateEnum.Active ? extent.ExpiresUtc : null
            };
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Apply <see cref="KeyBase64"/> in preference to <see cref="Key"/> once the object is read (M24.6).
        /// </summary>
        void IJsonOnDeserialized.OnDeserialized()
        {
            Key = RedisKeyJsonConverter.ResolveKey(Key, _KeyBase64) ?? String.Empty;
            _KeyBase64 = null;
        }

        #endregion
    }
}
