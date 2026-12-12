namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// One version or delete marker of an object, as a version listing returns it.
    /// </summary>
    public class ObjectVersion
    {
        #region Public-Members

        /// <summary>The key when its bytes are valid UTF-8 text; null for a binary key, which <see cref="KeyBase64"/>
        /// carries.</summary>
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

        /// <summary>The version ID, or <c>"null"</c> for the null version.</summary>
        public string VersionId { get; set; } = "null";

        /// <summary>True for the newest version of its key (a delete marker can be the latest).</summary>
        public bool IsLatest { get; set; } = false;

        /// <summary>True for a delete marker: no content, <see cref="SizeBytes"/> 0, and null <see cref="Etag"/>,
        /// <see cref="Sha256"/>, and <see cref="ContentType"/>.</summary>
        public bool IsDeleteMarker { get; set; } = false;

        /// <summary>Payload size in bytes.</summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>The payload's MD5, or <c>hex-N</c> for a multipart object; null for a delete marker.</summary>
        public string? Etag { get; set; } = null;

        /// <summary>Lowercase hex SHA-256 of the payload; null for a delete marker.</summary>
        public string? Sha256 { get; set; } = null;

        /// <summary>Content type, or null.</summary>
        public string? ContentType { get; set; } = null;

        /// <summary>Type of the value.</summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>Per-key sequence of the version; newer versions have larger values.</summary>
        public long VersionSequence { get; set; } = 0;

        /// <summary>UTC time the version was written.</summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>UTC time the version stopped being current, or null while it is current.</summary>
        public DateTime? NoncurrentSinceUtc { get; set; } = null;

        /// <summary>The current version's UTC expiry, or null when it has none.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty version entry.
        /// </summary>
        public ObjectVersion()
        {
        }

        #endregion
    }
}
