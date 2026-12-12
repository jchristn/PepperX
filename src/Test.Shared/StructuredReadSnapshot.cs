namespace Test.Shared
{
    using System;

    /// <summary>
    /// What a REST read of a structured value returned, for comparing a read by version ID with it.
    /// </summary>
    internal sealed class StructuredReadSnapshot
    {
        #region Internal-Members

        /// <summary>
        /// The envelope body.
        /// </summary>
        internal string Body { get; }

        /// <summary>
        /// The ETag header, or null.
        /// </summary>
        internal string? ETag { get; }

        /// <summary>
        /// The content type, or null.
        /// </summary>
        internal string? ContentType { get; }

        /// <summary>
        /// The x-pepperx-member-count header, or null.
        /// </summary>
        internal string? MemberCount { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="body">Body.</param>
        /// <param name="etag">ETag.</param>
        /// <param name="contentType">Content type.</param>
        /// <param name="memberCount">Member count header.</param>
        internal StructuredReadSnapshot(string body, string? etag, string? contentType, string? memberCount)
        {
            Body = body ?? throw new ArgumentNullException(nameof(body));
            ETag = etag;
            ContentType = contentType;
            MemberCount = memberCount;
        }

        #endregion
    }
}
