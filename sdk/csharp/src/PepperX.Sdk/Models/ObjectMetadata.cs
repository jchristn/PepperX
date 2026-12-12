namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Metadata for a stored object: identity, size, checksum, content type, labels, tags, and the freeform
    /// JSON metadata object.
    /// </summary>
    public class ObjectMetadata
    {
        #region Public-Members

        /// <summary>The key when its bytes are valid UTF-8 text (<c>""</c> is the empty key); null for a binary key, which
        /// <see cref="KeyBase64"/> carries.</summary>
        public string? Key { get; set; } = String.Empty;

        /// <summary>Standard base64 of the key bytes when the key is not valid UTF-8; otherwise null.</summary>
        public string? KeyBase64 { get; set; } = null;

        /// <summary>The key bytes, from <see cref="KeyBase64"/> when present and otherwise from <see cref="Key"/>;
        /// null when neither is set.</summary>
        [JsonIgnore]
        public byte[]? KeyBytes
        {
            get
            {
                return PepperXKey.FromWire(Key, KeyBase64);
            }
        }

        /// <summary>Backing extent identifier.</summary>
        public string ExtentId { get; set; } = String.Empty;

        /// <summary>Owning container identifier.</summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>Owning container name. May be null.</summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>Payload size in bytes.</summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>Lowercase hex SHA-256 of the payload.</summary>
        public string Sha256 { get; set; } = String.Empty;

        /// <summary>Content type of the payload. May be null.</summary>
        public string? ContentType { get; set; } = null;

        /// <summary>Labels attached to the object. Never null.</summary>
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

        /// <summary>Tags attached to the object. Never null.</summary>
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
        /// Freeform JSON metadata object or array, when present. Listings omit this for performance; read an
        /// object's metadata directly to retrieve it.
        /// </summary>
        public object? Object { get; set; } = null;

        /// <summary>Whether the object carries a metadata object.</summary>
        public bool HasMetadataObject { get; set; } = false;

        /// <summary>UTC expiry, or null when the object never expires.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>Lowercase hex MD5 of the payload, when the server reports it.</summary>
        public string? Md5 { get; set; } = null;

        /// <summary>Entity tag, when the server reports it.</summary>
        public string? Etag { get; set; } = null;

        /// <summary>Type of the value the key holds.</summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>
        /// Version of the value. It changes on every write or command that changes the value; pass it as a
        /// transaction <see cref="TransactionWatch.Version"/> to run commands only if the value is unchanged.
        /// </summary>
        public long Version { get; set; } = 0;

        /// <summary>Member count of a structured value (fields, elements, members, or entries); zero for strings.</summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>Total bytes of a structured value's members; for strings, the payload size.</summary>
        public long MemberBytes { get; set; } = 0;

        /// <summary>Encoding hint: <c>geo</c> for a geospatial sorted set, <c>hyperloglog</c> for a HyperLogLog string,
        /// otherwise null.</summary>
        public string? EncodingHint { get; set; } = null;

        /// <summary>The version ID, or <c>"null"</c> for the null version (every object in an unversioned container).</summary>
        public string VersionId { get; set; } = "null";

        /// <summary>True when this is a delete marker (only when read by version ID).</summary>
        public bool IsDeleteMarker { get; set; } = false;

        /// <summary>True when this is the newest version of its key.</summary>
        public bool IsLatest { get; set; } = false;

        /// <summary>Per-key sequence of the version; newer versions have larger values.</summary>
        public long VersionSequence { get; set; } = 0;

        /// <summary>UTC time the version stopped being current, or null while it is current.</summary>
        public DateTime? NoncurrentSinceUtc { get; set; } = null;

        /// <summary>UTC creation timestamp.</summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Private-Members

        private List<string> _Labels = new List<string>();
        private Dictionary<string, string> _Tags = new Dictionary<string, string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty object metadata.
        /// </summary>
        public ObjectMetadata()
        {
        }

        #endregion
    }
}
