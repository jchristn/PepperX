namespace PepperX.Core.Requests
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Envelope request body for writing an object when the payload and metadata are supplied as JSON
    /// (the raw-write path carries the payload as the HTTP body instead).
    /// </summary>
    public class WriteObjectRequest
    {
        #region Public-Members

        /// <summary>
        /// Content type of the payload. May be null, in which case a default binary type is used.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// Labels to attach. May be null.
        /// </summary>
        public List<string>? Labels { get; set; } = null;

        /// <summary>
        /// Tags to attach. May be null.
        /// </summary>
        public Dictionary<string, string>? Tags { get; set; } = null;

        /// <summary>
        /// Freeform JSON metadata object or array to attach. May be null.
        /// </summary>
        public object? Object { get; set; } = null;

        /// <summary>
        /// Base64-encoded payload bytes. May be null or empty for a zero-length object.
        /// </summary>
        public string? DataBase64 { get; set; } = null;

        /// <summary>
        /// When true, the write fails with a conflict if the key already exists. Default false (overwrite).
        /// </summary>
        public bool NoOverwrite { get; set; } = false;

        /// <summary>
        /// Time-to-live in seconds; the object expires this many seconds after the write. Null to leave unset.
        /// Must be greater than zero. Set at most one of <see cref="TtlSeconds"/>, <see cref="ExpiresUtc"/>,
        /// and <see cref="NoExpiry"/>; with none set, the container default time-to-live applies.
        /// </summary>
        public long? TtlSeconds { get; set; } = null;

        /// <summary>
        /// Absolute UTC expiry. Null to leave unset. Must be in the future.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// When true, the object never expires, even if the container has a default time-to-live. Default false.
        /// </summary>
        public bool NoExpiry { get; set; } = false;

        /// <summary>
        /// For a structured value (D12): its type (<c>Hash</c>, <c>List</c>, <c>Set</c>, <c>SortedSet</c>,
        /// <c>Stream</c>, ...). Optional when <see cref="Value"/> is a whole envelope. Null for a string write.
        /// </summary>
        public string? ValueType { get; set; } = null;

        /// <summary>
        /// For a structured value (D12): either the whole JSON envelope exactly as a read returns it
        /// (<c>{ "Type": "Hash", "Value": { ... } }</c>), or, with <see cref="ValueType"/> set, only the envelope's
        /// <c>Value</c> (<c>{ "name": "Ada" }</c>). When set, <see cref="DataBase64"/> and <see cref="ContentType"/>
        /// are ignored. Null for a string write.
        /// </summary>
        public object? Value { get; set; } = null;

        /// <summary>
        /// User metadata (S3 <c>x-amz-meta-*</c>): name to value. Names are stored lowercase; the <c>pepperx-</c> prefix
        /// is reserved. At most <c>Storage.MaxUserMetadataBytes</c> UTF-8 bytes of names and values together. Strings
        /// only: refused (400) on a structured value. Null for none.
        /// </summary>
        public Dictionary<string, string>? UserMetadata { get; set; } = null;

        /// <summary>
        /// <c>Content-Disposition</c> returned on reads, for example <c>attachment; filename="a.txt"</c>. Strings only.
        /// Null or empty for none.
        /// </summary>
        public string? ContentDisposition { get; set; } = null;

        /// <summary>
        /// <c>Content-Encoding</c> returned on reads, for example <c>gzip</c>. The bytes are stored as sent; PepperX
        /// does not decode them. Strings only. Null or empty for none.
        /// </summary>
        public string? ContentEncoding { get; set; } = null;

        /// <summary>
        /// <c>Content-Language</c> returned on reads. Strings only. Null or empty for none.
        /// </summary>
        public string? ContentLanguage { get; set; } = null;

        /// <summary>
        /// <c>Cache-Control</c> returned on reads. Strings only. Null or empty for none.
        /// </summary>
        public string? CacheControl { get; set; } = null;

        /// <summary>
        /// The <c>Expires</c> header returned on reads, stored verbatim. Unrelated to <see cref="ExpiresUtc"/>, which
        /// expires the object itself. Strings only. Null or empty for none.
        /// </summary>
        public string? ExpiresHeader { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a write object request.
        /// </summary>
        public WriteObjectRequest()
        {
        }

        #endregion
    }
}
