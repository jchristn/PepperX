namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Metadata to attach when writing an object: content type, labels, tags, the metadata object, expiry, the object
    /// attributes S3 shares (user metadata and content headers), and the write conditions.
    /// </summary>
    public class WriteObjectRequest
    {
        #region Public-Members

        /// <summary>Content type of the payload. May be null.</summary>
        public string? ContentType { get; set; } = null;

        /// <summary>Labels to attach. May be null.</summary>
        public List<string>? Labels { get; set; } = null;

        /// <summary>Tags to attach. May be null.</summary>
        public Dictionary<string, string>? Tags { get; set; } = null;

        /// <summary>Freeform JSON metadata object or array to attach. May be null.</summary>
        public object? Object { get; set; } = null;

        /// <summary>When true, the write fails if the key already exists. Default false (overwrite).</summary>
        public bool NoOverwrite { get; set; } = false;

        /// <summary>
        /// Expire the object this many seconds after the write. Set at most one of <see cref="TtlSeconds"/>,
        /// <see cref="ExpiresUtc"/>, and <see cref="NoExpiry"/>. May be null.
        /// </summary>
        public long? TtlSeconds { get; set; } = null;

        /// <summary>
        /// Expire the object at this time, which must be in the future. A value of kind
        /// <see cref="DateTimeKind.Local"/> is converted to UTC; a value of kind
        /// <see cref="DateTimeKind.Unspecified"/> is treated as UTC. May be null.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// When true, the object never expires, overriding the container's default time-to-live.
        /// </summary>
        public bool NoExpiry { get; set; } = false;

        /// <summary>
        /// User metadata to store, name to value: the entries S3 returns as <c>x-amz-meta-*</c>. Names are HTTP token
        /// characters, stored lowercase; names starting <c>pepperx-</c> are reserved. Strings only (a structured value
        /// refuses it). Over REST a value that is not printable US-ASCII makes the SDK send the write as JSON
        /// (<c>POST .../object</c>) so it survives. May be null.
        /// </summary>
        public Dictionary<string, string>? UserMetadata { get; set; } = null;

        /// <summary><c>Content-Disposition</c> to store and return on reads. Strings only. May be null.</summary>
        public string? ContentDisposition { get; set; } = null;

        /// <summary>
        /// <c>Content-Encoding</c> to store and return on reads. It labels the bytes as written (for example a gzip body);
        /// PepperX does not encode or decode them. Strings only. May be null.
        /// </summary>
        public string? ContentEncoding { get; set; } = null;

        /// <summary><c>Content-Language</c> to store and return on reads. Strings only. May be null.</summary>
        public string? ContentLanguage { get; set; } = null;

        /// <summary><c>Cache-Control</c> to store and return on reads. Strings only. May be null.</summary>
        public string? CacheControl { get; set; } = null;

        /// <summary>
        /// The <c>Expires</c> header text to store verbatim and return on reads. It does not expire the object; that is
        /// <see cref="TtlSeconds"/> or <see cref="ExpiresUtc"/>. Strings only. May be null.
        /// </summary>
        public string? ExpiresHeader { get; set; } = null;

        /// <summary>
        /// Compare and swap (REST only): write only when the key's current value has this ETag (as
        /// <see cref="ObjectReadResult.ETag"/> reports it, quoted or not; a comma-separated list matches any entry; <c>*</c>
        /// matches any current value). Otherwise the write throws <see cref="PreconditionFailedException"/> (412), or a
        /// <see cref="PepperXException"/> with <see cref="ApiErrorEnum.NotFound"/> (404) when the key has no current
        /// value; a lost race throws <see cref="ConditionalWriteConflictException"/> (409). Cannot be combined with
        /// <see cref="NoOverwrite"/>. The WebSocket client refuses it with <see cref="NotSupportedException"/>. May be null.
        /// </summary>
        public string? IfMatch { get; set; } = null;

        /// <summary>
        /// Create only (REST only): <c>*</c> writes only when the key has no current value, otherwise the write throws
        /// <see cref="PreconditionFailedException"/> (412); a lost race throws
        /// <see cref="ConditionalWriteConflictException"/> (409). Only <c>*</c> is accepted (the server can never accept an
        /// ETag here, so the SDK refuses one with <see cref="ArgumentException"/> before sending). Cannot be combined with
        /// <see cref="NoOverwrite"/>. The WebSocket client refuses it with <see cref="NotSupportedException"/>. May be null.
        /// </summary>
        public string? IfNoneMatch { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty write request.
        /// </summary>
        public WriteObjectRequest()
        {
        }

        #endregion
    }
}
