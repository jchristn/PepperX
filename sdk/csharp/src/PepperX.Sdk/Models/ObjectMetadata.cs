namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Metadata for a stored object: identity, size, checksum, content type, labels, tags, the freeform
    /// JSON metadata object, the object attributes S3 shares (user metadata, content headers, stored checksum, and part
    /// count), and the file attributes.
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

        /// <summary>
        /// The stored S3 ETag, without quotes, when the server reports it: present for an object uploaded over S3 in parts
        /// (<c>digest-N</c>); otherwise null, and the ETag is the content <see cref="Md5"/>.
        /// </summary>
        public string? Etag { get; set; } = null;

        /// <summary>
        /// User metadata, name to value: the entries S3 calls <c>x-amz-meta-*</c>. Names are lowercase. Strings only;
        /// empty when the object has none. Never null.
        /// </summary>
        public Dictionary<string, string> UserMetadata
        {
            get
            {
                return _UserMetadata;
            }
            set
            {
                _UserMetadata = value ?? new Dictionary<string, string>();
            }
        }

        /// <summary>The stored <c>Content-Disposition</c>, or null.</summary>
        public string? ContentDisposition { get; set; } = null;

        /// <summary>The stored <c>Content-Encoding</c>, or null. It labels the stored bytes; PepperX never decodes them.</summary>
        public string? ContentEncoding { get; set; } = null;

        /// <summary>The stored <c>Content-Language</c>, or null.</summary>
        public string? ContentLanguage { get; set; } = null;

        /// <summary>The stored <c>Cache-Control</c>, or null.</summary>
        public string? CacheControl { get; set; } = null;

        /// <summary>
        /// The stored <c>Expires</c> header text, verbatim, or null. Not the object's expiry, which is
        /// <see cref="ExpiresUtc"/>.
        /// </summary>
        public string? ExpiresHeader { get; set; } = null;

        /// <summary>
        /// The stored checksum's algorithm: <c>Crc32</c>, <c>Crc32c</c>, <c>Crc64Nvme</c>, <c>Sha1</c>, or <c>Sha256</c>
        /// (kept as the server's text, so a later algorithm still reads), or null when the object has none.
        /// </summary>
        public string? ChecksumAlgorithm { get; set; } = null;

        /// <summary>
        /// The stored checksum, base64, or null. A composite checksum (<see cref="ChecksumType"/> <c>Composite</c>) ends
        /// <c>-N</c>, the part count.
        /// </summary>
        public string? ChecksumValue { get; set; } = null;

        /// <summary>The checksum's type, <c>FullObject</c> or <c>Composite</c>, or null when the object has none.</summary>
        public string? ChecksumType { get; set; } = null;

        /// <summary>The number of parts of an object uploaded over S3 in parts; null for any other object.</summary>
        public int? PartCount { get; set; } = null;

        /// <summary>
        /// The object's file attributes (object ID, mode, owner, group, timestamps, change counter, Windows attributes);
        /// null for a structured value, a delete marker, or a server that does not report them.
        /// </summary>
        public FileAttributes? FileAttributes { get; set; } = null;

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
        private Dictionary<string, string> _UserMetadata = new Dictionary<string, string>();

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
