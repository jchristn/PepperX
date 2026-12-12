namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Serialization;
    using PepperX.Core.Enums;
    using System.Collections.Generic;

    /// <summary>
    /// A response-facing, merged view of an object's metadata: its identity, size and checksum, content
    /// type, labels, tags, and the freeform JSON metadata object. The <see cref="Object"/> property is the
    /// single intentionally schemaless surface in PepperX.
    /// </summary>
    public class ObjectMetadata : IJsonOnDeserialized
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
        /// Backing extent identifier.
        /// </summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>
        /// Owning container identifier.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Owning container name. May be null when not resolved.
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// Payload size in bytes.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Lowercase hex SHA-256 of the payload.
        /// </summary>
        public string Sha256 { get; set; } = String.Empty;

        /// <summary>
        /// Lowercase hex MD5 of the payload (the content hash used to derive the S3 ETag). Null for
        /// legacy objects written before MD5 was recorded.
        /// </summary>
        public string? Md5 { get; set; } = null;

        /// <summary>
        /// Persisted S3 ETag for multipart-assembled objects, of the form <c>hex(md5-of-part-md5s)-N</c>.
        /// Null for single-part objects, whose S3 ETag is derived from <see cref="Md5"/>. This is an
        /// S3-surface value; the content hash is <see cref="Md5"/>.
        /// </summary>
        public string? Etag { get; set; } = null;

        /// <summary>
        /// Content type of the payload. May be null.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// Labels attached to the object. Never null.
        /// </summary>
        public List<string> Labels
        {
            get
            {
                return _Labels;
            }
            set
            {
                _Labels = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Tags attached to the object. Never null.
        /// </summary>
        public Dictionary<string, string> Tags
        {
            get
            {
                return _Tags;
            }
            set
            {
                _Tags = value ?? new Dictionary<string, string>();
            }
        }

        /// <summary>
        /// Freeform JSON metadata object or array, if present. Null when the object carries no metadata
        /// object, or when this view was produced by a listing that omits it for performance.
        /// </summary>
        public object? Object { get; set; } = null;

        /// <summary>
        /// Whether the backing extent carries a metadata object. This is true even when <see cref="Object"/>
        /// is null because a listing omitted the body.
        /// </summary>
        public bool HasMetadataObject { get; set; } = false;

        /// <summary>
        /// Absolute UTC expiry, or null when the object never expires.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// The value's data type.
        /// </summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>
        /// Change counter for optimistic concurrency; see <see cref="Extent.Version"/>.
        /// </summary>
        public long Version { get; set; } = 0;

        /// <summary>
        /// Number of members of a structured value; zero for a string.
        /// </summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>
        /// Accounted bytes of a structured value's members; zero for a string.
        /// </summary>
        public long MemberBytes { get; set; } = 0;

        /// <summary>
        /// Informational encoding hint (<c>hyperloglog</c> or <c>geo</c>), or null.
        /// </summary>
        public string? EncodingHint { get; set; } = null;

        /// <summary>
        /// The version ID of this version (D6): a generated 32-character ID, or <c>"null"</c>
        /// (<see cref="Constants.NullVersionId"/>, the default) for a version written while its container was
        /// unversioned or suspended. Never null or empty; a null or empty assignment is coerced to <c>"null"</c>.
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
        /// True when this version is a delete marker. Default false.
        /// </summary>
        public bool IsDeleteMarker { get; set; } = false;

        /// <summary>
        /// True when this is the newest version of its key. A read without a version ID always describes the latest
        /// version; version reads and version listings set it per version. Default false.
        /// </summary>
        public bool IsLatest { get; set; } = false;

        /// <summary>
        /// The version's position in its key's total version order (larger is newer); see
        /// <see cref="Extent.VersionSequence"/>. Zero when unknown.
        /// </summary>
        public long VersionSequence { get; set; } = 0;

        /// <summary>
        /// UTC time the version became noncurrent, or null for a current version. Omitted from JSON when null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? NoncurrentSinceUtc { get; set; } = null;

        /// <summary>
        /// UTC creation timestamp.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Private-Members

        private string? _KeyBase64 = null;
        private string _VersionId = Constants.NullVersionId;
        private List<string> _Labels = new List<string>();
        private Dictionary<string, string> _Tags = new Dictionary<string, string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty object metadata view.
        /// </summary>
        public ObjectMetadata()
        {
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
