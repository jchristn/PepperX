namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Runtime.CompilerServices;
    using System.Security.Cryptography;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.S3;
    using S3ServerLibrary;

    /// <summary>
    /// <c>Content-MD5</c> on the S3 listener (S09 in <c>S3_IMPROVEMENTS_PLAN.md</c>). A malformed header is
    /// <c>400 InvalidDigest</c> before any of the body is read. A streamed body (<c>PutObject</c>, <c>UploadPart</c>) is
    /// verified by the write services as it is stored (<see cref="Expected"/>); a small XML body (<c>DeleteObjects</c>,
    /// the tagging and bucket configuration <c>PUT</c>s, <c>CompleteMultipartUpload</c>, <c>CreateBucket</c>) is read
    /// once here, before the operation runs, and a mismatch is <c>400 BadDigest</c> before anything changes. Thread-safe.
    /// </summary>
    public static class S3ContentMd5
    {
        #region Private-Members

        private static readonly ConditionalWeakTable<S3Context, object> _Buffered = new ConditionalWeakTable<S3Context, object>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// The digest a request's <c>Content-MD5</c> header names.
        /// </summary>
        /// <param name="ctx">The request.</param>
        /// <returns>The 16-byte digest, or null when the request has no <c>Content-MD5</c>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="ctx"/> is null.</exception>
        /// <exception cref="PepperX.Core.Exceptions.InvalidContentDigestException">The header is malformed.</exception>
        public static byte[]? Expected(S3Context ctx)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            return ContentMd5.Parse(ctx.Http.Request.Headers[ContentMd5.HeaderName]);
        }

        /// <summary>
        /// Whether an operation's body is a document read whole (so it is verified here, before the operation runs)
        /// rather than a payload streamed to storage.
        /// </summary>
        /// <param name="operation">Operation name, as <see cref="S3Operations.Match"/> returns it, or null.</param>
        /// <returns>True for <c>DeleteObjects</c>, <c>PutObjectTagging</c>, <c>PutBucketTagging</c>,
        /// <c>PutBucketVersioning</c>, <c>PutBucketLifecycleConfiguration</c>, <c>CompleteMultipartUpload</c>,
        /// <c>CreateBucket</c>, <c>PutBucketAcl</c>, <c>PutObjectAcl</c>, and <c>PutBucketOwnershipControls</c>.</returns>
        public static bool IsDocumentBody(string? operation)
        {
            switch (operation)
            {
                case "DeleteObjects":
                case "PutObjectTagging":
                case "PutBucketTagging":
                case "PutBucketVersioning":
                case "PutBucketLifecycleConfiguration":
                case "CompleteMultipartUpload":
                case "CreateBucket":
                case "PutBucketAcl":
                case "PutObjectAcl":
                case "PutBucketOwnershipControls":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Whether an operation's body is an object or part payload streamed to storage, verified as it is written.
        /// </summary>
        /// <param name="operation">Operation name, as <see cref="S3Operations.Match"/> returns it, or null.</param>
        /// <returns>True for <c>PutObject</c> and <c>UploadPart</c>.</returns>
        public static bool IsStreamedBody(string? operation)
        {
            return operation == "PutObject" || operation == "UploadPart";
        }

        /// <summary>
        /// Check a request's <c>Content-MD5</c> before its operation runs: a malformed header on an operation with a body
        /// is refused, and a document body (<see cref="IsDocumentBody"/>) is read and its MD5 compared. A request without
        /// the header, or whose operation carries no body, passes untouched.
        /// </summary>
        /// <param name="ctx">The request.</param>
        /// <param name="operation">Operation name, as <see cref="S3Operations.Match"/> returns it, or null. Null for a
        /// request without a query string is resolved here from the method, the path, and <c>x-amz-copy-source</c>.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="ctx"/> is null.</exception>
        /// <exception cref="PepperX.Core.Exceptions.InvalidContentDigestException">The header is malformed.</exception>
        /// <exception cref="PepperX.Core.Exceptions.ContentDigestMismatchException">The document body's MD5 differs.</exception>
        /// <exception cref="PepperX.Core.Exceptions.AwsChunkedFormatException">An <c>aws-chunked</c> document body is malformed.</exception>
        public static async Task VerifyBeforeOperationAsync(S3Context ctx, string? operation)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            if (operation == null) operation = WithoutQuery(ctx);
            bool document = IsDocumentBody(operation);
            if (!document && !IsStreamedBody(operation)) return;

            byte[]? expected = Expected(ctx);
            if (expected == null || !document) return;

            byte[] body;
            if (!AwsChunkedStream.IsAwsChunked(ctx.Http.Request.Headers["Content-Encoding"], ctx.Http.Request.Headers["x-amz-content-sha256"]))
            {
                // S3Request.DataAsBytes verifies a signed payload hash as it reads (S3Server 8.5.0 and later): a body that
                // does not match its x-amz-content-sha256 is 400 XAmzContentSHA256Mismatch here, before the operation runs.
                body = ctx.Request.DataAsBytes ?? Array.Empty<byte>();
                _Buffered.AddOrUpdate(ctx, body);
            }
            else
            {
                // An aws-chunked body has no payload hash; its frames are kept (HttpRequest.DataAsBytes) for the S19 chunk
                // signature check.
                byte[] raw = await ctx.Http.Request.ReadBodyAsync(ctx.Http.Token).ConfigureAwait(false) ?? Array.Empty<byte>();
                _Buffered.AddOrUpdate(ctx, raw);
                using (MemoryStream framed = new MemoryStream(raw, false))
                using (AwsChunkedStream decoded = new AwsChunkedStream(framed))
                using (MemoryStream plain = new MemoryStream())
                {
                    await decoded.CopyToAsync(plain, ctx.Http.Token).ConfigureAwait(false);
                    body = plain.ToArray();
                }
            }

            ContentMd5.Verify(expected, MD5.HashData(body));
        }

        /// <summary>
        /// The body <see cref="VerifyBeforeOperationAsync"/> read for this request, or null when it read none: the decoded,
        /// verified body (<c>S3Request.DataAsBytes</c>), or for an <c>aws-chunked</c> body its frames as sent. Either way it
        /// is no longer in the request stream.
        /// </summary>
        /// <param name="ctx">The request.</param>
        /// <returns>The bytes read, or null.</returns>
        public static byte[]? BufferedBody(S3Context ctx)
        {
            if (ctx == null) return null;
            object? body;
            return _Buffered.TryGetValue(ctx, out body) ? body as byte[] : null;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// The operation a request names: <paramref name="operation"/> when given, otherwise the one its method, path, and
        /// <c>x-amz-copy-source</c> select when it has no query string (<c>CreateBucket</c>, <c>PutObject</c>, ...).
        /// </summary>
        /// <param name="ctx">The request.</param>
        /// <param name="operation">Operation name, as <see cref="S3Operations.Match"/> returns it, or null.</param>
        /// <returns>The operation, or null.</returns>
        public static string? OperationOf(S3Context ctx, string? operation)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            return operation ?? WithoutQuery(ctx);
        }

        private static string? WithoutQuery(S3Context ctx)
        {
            string? raw = ctx.Http.Request.Url?.RawWithQuery;
            if (raw != null && raw.IndexOf('?') >= 0) return null;

            S3RequestLevelEnum level = String.IsNullOrEmpty(ctx.Request.Bucket)
                ? S3RequestLevelEnum.Service
                : (String.IsNullOrEmpty(ctx.Request.Key) ? S3RequestLevelEnum.Bucket : S3RequestLevelEnum.Object);
            bool copySource = !String.IsNullOrWhiteSpace(ctx.Request.RetrieveHeaderValue("x-amz-copy-source"));
            return S3Operations.Match(ctx.Http.Request.Method.ToString(), level, new Dictionary<string, string>(), copySource).Operation;
        }

        #endregion
    }
}
