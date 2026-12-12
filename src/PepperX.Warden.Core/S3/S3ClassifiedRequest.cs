namespace PepperX.Warden.Core.S3
{
    using System;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// An S3 request as <see cref="S3RequestClassifier"/> classified it: the operation, its scope in the operation scope
    /// map, and the bucket and key from a path-style URL. Not thread-safe.
    /// </summary>
    public class S3ClassifiedRequest
    {
        /// <summary>
        /// Operation name (<c>GetObject</c>, <c>ListObjectsV2</c>), or null when the request is not one Warden supports
        /// (then <see cref="Scope"/> is unmapped and the request is denied, D6).
        /// </summary>
        public string? Operation { get; set; } = null;

        /// <summary>
        /// The operation's scope. Never null; <see cref="OperationScopeMap.Unmapped"/> when unsupported.
        /// </summary>
        public OperationScope Scope { get; set; } = OperationScopeMap.Unmapped;

        /// <summary>
        /// Frontend bucket name from the first path segment, decoded, or null for service-level requests.
        /// </summary>
        public string? Bucket { get; set; } = null;

        /// <summary>
        /// The path after the bucket, as sent (still encoded), starting with <c>/</c>, or empty.
        /// </summary>
        public string RawRemainder { get; set; } = String.Empty;

        /// <summary>
        /// Whether the request names an object (a key after the bucket).
        /// </summary>
        public bool HasKey { get; set; } = false;

        /// <summary>
        /// The parsed <c>x-amz-copy-source</c> of <c>CopyObject</c> and <c>UploadPartCopy</c>, or null.
        /// </summary>
        public S3CopySource? CopySource { get; set; } = null;

        /// <summary>
        /// Whether the response carries bucket names or the owner in a body that must be rewritten: lists, multipart
        /// results, ACLs.
        /// </summary>
        public bool RewritesBody { get; set; } = false;

        /// <summary>
        /// Whether the request is an S3 operation PepperX itself does not implement (a subresource such as <c>acl</c>,
        /// <c>versioning</c>, or <c>lifecycle</c>, or a method no operation uses). PepperX answers those
        /// <c>501 NotImplemented</c>, so Warden does too, without forwarding (UT-13). False for an operation PepperX has
        /// that Warden refuses, such as a copy whose <c>x-amz-copy-source</c> does not parse; those stay
        /// <c>403 AccessDenied</c>.
        /// </summary>
        public bool Unsupported { get; set; } = false;

        /// <summary>
        /// The <c>versionId</c> query parameter (matched without regard to case), or null when absent. An empty value is
        /// the empty string. A <c>DeleteObject</c> with one is classified as <c>ObjectVersionDelete</c>
        /// (<c>ObjectVersion:Delete</c>).
        /// </summary>
        public string? VersionId { get; set; } = null;
    }
}
