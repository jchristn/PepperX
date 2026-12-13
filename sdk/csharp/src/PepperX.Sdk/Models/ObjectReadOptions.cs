namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Options for a REST object read: the version to read and the conditional request headers, evaluated by the server
    /// exactly as S3 <c>GetObject</c> does (see Conditional reads in docs/REST_API.md). A missing key is still null
    /// whatever the conditions. WebSocket reads take no conditions.
    /// </summary>
    public class ObjectReadOptions
    {
        #region Public-Members

        /// <summary>The version ID to read, or null for the current value.</summary>
        public string? VersionId { get; set; } = null;

        /// <summary>
        /// Read only when the object's ETag is this one (quoted or not; a comma-separated list matches any entry; <c>*</c>
        /// matches any object). Otherwise the read throws <see cref="PreconditionFailedException"/> (412). May be null.
        /// </summary>
        public string? IfMatch { get; set; } = null;

        /// <summary>
        /// Read only when the object's ETag is not this one (a comma-separated list, or <c>*</c>). Otherwise the read
        /// returns a result with <see cref="ObjectReadResult.NotModified"/> true and no data (304). May be null.
        /// </summary>
        public string? IfNoneMatch { get; set; } = null;

        /// <summary>
        /// Read only when the object was written after this time (whole seconds; ignored by the server when
        /// <see cref="IfNoneMatch"/> is set). Otherwise the read returns a result with
        /// <see cref="ObjectReadResult.NotModified"/> true (304). Sent as an HTTP date in UTC; a value of kind
        /// <see cref="DateTimeKind.Unspecified"/> is treated as UTC. May be null.
        /// </summary>
        public DateTime? IfModifiedSince { get; set; } = null;

        /// <summary>
        /// Read only when the object was not written after this time (ignored by the server when <see cref="IfMatch"/> is
        /// set). Otherwise the read throws <see cref="PreconditionFailedException"/> (412). Sent as an HTTP date in UTC; a
        /// value of kind <see cref="DateTimeKind.Unspecified"/> is treated as UTC. May be null.
        /// </summary>
        public DateTime? IfUnmodifiedSince { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty read options: the current value, unconditionally.
        /// </summary>
        public ObjectReadOptions()
        {
        }

        #endregion
    }
}
