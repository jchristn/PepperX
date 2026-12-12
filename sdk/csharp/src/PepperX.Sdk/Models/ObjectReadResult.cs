namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The result of reading an object into memory: its payload plus the identifying headers the server
    /// returned. Use the streaming read overload for large objects.
    /// </summary>
    public class ObjectReadResult
    {
        #region Public-Members

        /// <summary>Payload bytes. Never null.</summary>
        public byte[] Data
        {
            get
            {
                return _Data;
            }
            set
            {
                _Data = value ?? Array.Empty<byte>();
            }
        }

        /// <summary>Content type reported by the server. May be null.</summary>
        public string? ContentType { get; set; } = null;

        /// <summary>Identifier of the extent that served the read. May be null.</summary>
        public string? ExtentId { get; set; } = null;

        /// <summary>Lowercase hex SHA-256 of the payload. May be null.</summary>
        public string? Sha256 { get; set; } = null;

        /// <summary>Whether the object carries a freeform metadata object.</summary>
        public bool HasMetadataObject { get; set; } = false;

        /// <summary>UTC expiry, or null when the object never expires.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>Type of the value. For a structured value, <see cref="Data"/> holds its JSON envelope;
        /// use <c>ReadValueAsync</c> to get it typed.</summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>The version ID that was read (<c>x-pepperx-version-id</c>), <c>"null"</c> for the null version, or
        /// null when the server does not report it.</summary>
        public string? VersionId { get; set; } = null;

        /// <summary>Version of the value, or zero when the server does not report it.</summary>
        public long Version { get; set; } = 0;

        /// <summary>Member count of a structured value; zero for strings.</summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>
        /// The object's ETag as REST sends it, quoted (the value S3 reports: the content MD5 of a string, or of a structured
        /// value's rendered envelope), or null when not reported (WebSocket reads).
        /// </summary>
        public string? ETag { get; set; } = null;

        /// <summary>
        /// The time of the object's last write, from REST's <c>Last-Modified</c> (whole seconds, UTC), or null when not
        /// reported (WebSocket reads).
        /// </summary>
        public DateTime? LastModifiedUtc { get; set; } = null;

        #endregion

        #region Private-Members

        private byte[] _Data = Array.Empty<byte>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty read result.
        /// </summary>
        public ObjectReadResult()
        {
        }

        #endregion
    }
}
