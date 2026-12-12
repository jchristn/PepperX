namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A value read for an object protocol (REST, S3, WebSockets, MCP) through the data-type engine: for a
    /// structured value, its rendered JSON envelope (D12) and the facts the protocols put in headers.
    /// </summary>
    public sealed class StructuredValueRead
    {
        #region Public-Members

        /// <summary>
        /// Whether the key exists.
        /// </summary>
        public bool Exists { get; set; } = false;

        /// <summary>
        /// The value type. A <see cref="ValueTypeEnum.String"/> has no <see cref="Body"/>; the protocols stream it
        /// as bytes.
        /// </summary>
        public ValueTypeEnum ValueType { get; set; } = ValueTypeEnum.String;

        /// <summary>
        /// The key's version (<c>x-pepperx-version</c>; a transaction's <c>Watch</c> compares it).
        /// </summary>
        public long Version { get; set; } = 0;

        /// <summary>
        /// Extent identifier.
        /// </summary>
        public string? ExtentId { get; set; } = null;

        /// <summary>
        /// Absolute UTC expiry, or null.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// <c>hyperloglog</c>, <c>geo</c>, or null.
        /// </summary>
        public string? EncodingHint { get; set; } = null;

        /// <summary>
        /// Total member count, even when <see cref="Body"/> is paged or truncated.
        /// </summary>
        public long MemberCount { get; set; } = 0;

        /// <summary>
        /// Whether <see cref="Body"/> stops at <c>Storage.MaxRenderMembers</c>.
        /// </summary>
        public bool Truncated { get; set; } = false;

        /// <summary>
        /// The JSON envelope (<c>application/vnd.pepperx.value+json</c>), or null for a string.
        /// </summary>
        public byte[]? Body { get; set; } = null;

        /// <summary>
        /// MD5 of <see cref="Body"/> as lowercase hex (the ETag of the envelope), or null for a string.
        /// </summary>
        public string? Md5 { get; set; } = null;

        /// <summary>
        /// Version ID of the version read (<c>null</c> for the null version), or null when the read did not name one.
        /// </summary>
        public string? VersionId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public StructuredValueRead()
        {
        }

        #endregion
    }
}
