namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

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
        /// The object's ETag, quoted (the value S3 reports: the content MD5 of a string written whole, the multipart ETag,
        /// the change-counter tag of content written in place, or the MD5 of a structured value's rendered envelope). REST
        /// reads send it as a header; WebSocket reads of a string return it in the result, and the client quotes it.
        /// </summary>
        public string? ETag { get; set; } = null;

        /// <summary>
        /// The time of the object's last write, from REST's <c>Last-Modified</c> (whole seconds, UTC), or null when not
        /// reported (WebSocket reads).
        /// </summary>
        public DateTime? LastModifiedUtc { get; set; } = null;

        /// <summary>
        /// True when a conditional REST read (<see cref="ObjectReadOptions.IfNoneMatch"/> or
        /// <see cref="ObjectReadOptions.IfModifiedSince"/>) answered <c>304 Not Modified</c>: the copy the caller holds is
        /// current. <see cref="Data"/> is then empty, and only <see cref="ETag"/>, <see cref="LastModifiedUtc"/>, and
        /// <see cref="VersionId"/> are filled. False for every other read.
        /// </summary>
        public bool NotModified { get; set; } = false;

        /// <summary>
        /// User metadata, name to value (the entries S3 calls <c>x-amz-meta-*</c>), names lowercase. Empty when the object
        /// has none. Never null. Over REST a value that is not US-ASCII arrives as <c>?</c> (the server sends header values
        /// as stored, and HTTP headers carry ASCII); <c>ReadObjectMetadataAsync</c> and WebSocket reads carry it exactly.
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

        /// <summary>
        /// The stored <c>Content-Encoding</c>, or null. It labels the bytes; <see cref="Data"/> holds them as stored and is
        /// never decoded by the SDK (unless a caller-supplied <c>HttpClient</c> enables automatic decompression).
        /// </summary>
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
        /// The string's file attributes (object ID, mode, owner, group, link count, times, change counter), as a WebSocket
        /// read returns them; null for a structured value and for REST reads, which carry them as headers (read them with
        /// the metadata call).
        /// </summary>
        public FileAttributes? FileAttributes { get; set; } = null;

        #endregion

        #region Private-Members

        private byte[] _Data = Array.Empty<byte>();
        private Dictionary<string, string> _UserMetadata = new Dictionary<string, string>();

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
