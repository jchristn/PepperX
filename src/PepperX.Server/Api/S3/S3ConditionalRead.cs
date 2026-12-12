namespace PepperX.Server.Api.S3
{
    using System;
    using System.Globalization;
    using PepperX.Core.S3;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Conditional reads (S3_IMPROVEMENTS_PLAN.md S12): <c>GetObject</c> (whole and ranged, current or a named version)
    /// and <c>HeadObject</c> evaluate <c>If-Match</c>, <c>If-Unmodified-Since</c>, <c>If-None-Match</c>, and
    /// <c>If-Modified-Since</c> with <see cref="S3Preconditions"/>, before any body is read and before a <c>Range</c> is
    /// checked. A failed <c>If-None-Match</c> or <c>If-Modified-Since</c> is <c>304 Not Modified</c> with <c>ETag</c> and
    /// <c>Last-Modified</c> and no body; a failed <c>If-Match</c> or <c>If-Unmodified-Since</c> is
    /// <c>412 PreconditionFailed</c> with the XML error naming the condition (no body for <c>HEAD</c>).
    /// </summary>
    internal static class S3ConditionalRead
    {
        #region Internal-Methods

        /// <summary>
        /// The request's conditional headers, as S3Server parsed them.
        /// </summary>
        /// <param name="ctx">Context.</param>
        /// <returns>Conditions; empty when none was sent.</returns>
        internal static S3Preconditions FromRequest(S3Context ctx)
        {
            S3Request request = ctx.Request;
            return new S3Preconditions(request.IfMatch, request.IfNoneMatch, request.IfModifiedSince, request.IfUnmodifiedSince);
        }

        /// <summary>
        /// The request's <c>x-amz-copy-source-if-*</c> conditions, as S3Server parsed them.
        /// </summary>
        /// <param name="ctx">Context.</param>
        /// <returns>Conditions; empty when none was sent.</returns>
        internal static S3Preconditions CopySource(S3Context ctx)
        {
            S3Request request = ctx.Request;
            return new S3Preconditions(request.CopySourceIfMatch, request.CopySourceIfNoneMatch, request.CopySourceIfModifiedSince, request.CopySourceIfUnmodifiedSince);
        }

        /// <summary>
        /// Evaluate the request's conditions against the object read and throw the S3 answer when one fails.
        /// </summary>
        /// <param name="ctx">Context.</param>
        /// <param name="conditions">The request's conditions.</param>
        /// <param name="etag">The ETag the read reports, unquoted (for a structured value, that of its envelope).</param>
        /// <param name="lastModifiedUtc">The Last-Modified the read reports.</param>
        /// <exception cref="S3Exception"><c>304 NotModified</c> or <c>412 PreconditionFailed</c>.</exception>
        internal static void Require(S3Context ctx, S3Preconditions conditions, string etag, DateTime lastModifiedUtc)
        {
            if (!conditions.Any) return;
            S3PreconditionResult result = conditions.Evaluate(etag, lastModifiedUtc);
            if (result.Passes) return;

            if (result.Outcome == S3PreconditionOutcomeEnum.NotModified)
            {
                // A 304 carries the validators a 200 would (RFC 9110 section 15.4.5), so a cache can refresh its entry.
                SetHeader(ctx, "ETag", "\"" + etag + "\"");
                SetHeader(ctx, "Last-Modified", DateTime.SpecifyKind(lastModifiedUtc, DateTimeKind.Utc).ToString("r", CultureInfo.InvariantCulture));
                throw new S3Exception(new Error(ErrorCode.NotModified));
            }

            Error error = new Error(ErrorCode.PreconditionFailed);
            error.Condition = result.Condition;
            throw new S3Exception(error);
        }

        #endregion

        #region Private-Methods

        private static void SetHeader(S3Context ctx, string name, string value)
        {
            try
            {
                ctx.Response.Headers.Set(name, value);
            }
            catch (Exception)
            {
                // The header collection refused the value; the status still tells the client.
            }
        }

        #endregion
    }
}
