namespace PepperX.Server.Api.S3
{
    using System;
    using PepperX.Core.S3;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Presigned URLs on a node with <c>S3.AllowAnonymous</c> false (S18). S3Server verifies them itself: Signature
    /// Version 4 query signing since 8.2.1 (<c>400 AuthorizationQueryParametersError</c> for malformed parameters,
    /// <c>403 AccessDenied</c> for an expired URL or one dated more than 15 minutes ahead, <c>403 SignatureDoesNotMatch</c>
    /// otherwise) and Signature Version 2 query signing since 8.2.0 (over decoded <c>response-*</c> values). The rules
    /// S3Server (through 8.2.1) does not apply, or answers differently from Amazon S3, are checked here first, with the
    /// answers Amazon S3 gave (S01.4 probes PRE-1 to PRE-6):
    /// <list type="bullet">
    /// <item>a presigned URL (either version) that also carries an <c>Authorization</c> header is
    /// <c>400 InvalidArgument</c> (S3Server would verify the header and ignore the query);</item>
    /// <item>a Signature Version 4 credential scope naming another service, or a date other than <c>X-Amz-Date</c>'s, is
    /// <c>400 AuthorizationQueryParametersError</c> (S3Server signs with the scope as sent, so the signature matched or
    /// was <c>403 SignatureDoesNotMatch</c>);</item>
    /// <item><c>X-Amz-Expires=0</c> is <c>403 AccessDenied</c> "Request has expired" (S3Server: <c>400</c>);</item>
    /// <item>an expired Signature Version 2 URL is <c>403 AccessDenied</c> "Request has expired" (S3Server's message is
    /// "Access denied.").</item>
    /// </list>
    /// Runs from S3Server's pre-request handler. Stateless and thread-safe.
    /// </summary>
    internal static class S3PresignedUrlGate
    {
        #region Internal-Methods

        /// <summary>
        /// Apply the presigned URL rules above.
        /// </summary>
        /// <param name="ctx">Context.</param>
        /// <param name="nowUtc">The current time, UTC.</param>
        /// <exception cref="S3Exception">The request breaks one of the rules.</exception>
        internal static void Check(S3Context ctx, DateTime nowUtc)
        {
            if (ctx?.Http?.Request == null) return;
            string rawQuery = ctx.Http.Request.Query?.Querystring ?? String.Empty;
            bool v4 = SigV4Presign.IsPresigned(rawQuery);
            bool v2 = !v4 && SigV2Presign.IsPresigned(rawQuery);
            if (!v4 && !v2) return;

            if (!String.IsNullOrEmpty(ctx.Http.Request.Headers?["Authorization"]))
            {
                throw Refuse(ErrorCode.InvalidArgument, SigV4Presign.MixedAuthenticationMessage);
            }

            if (v2)
            {
                if (SigV2Presign.IsExpired(rawQuery, nowUtc)) throw Refuse(ErrorCode.AccessDenied, SigV4Presign.ExpiredMessage);
                return;
            }

            SigV4Request request = new SigV4Request();
            request.Method = ctx.Http.Request.Method.ToString();
            request.RawQuery = rawQuery.StartsWith("?", StringComparison.Ordinal) ? rawQuery.Substring(1) : rawQuery;
            SigV4ParseResult parsed = SigV4.Parse(request);

            // A malformed URL is left to S3Server, which answers it with its own AuthorizationQueryParametersError.
            if (!parsed.IsValid || parsed.Signature == null) return;
            string? scope = SigV4Presign.ScopeMessage(parsed.Signature, "s3");
            if (scope != null) throw Refuse(ErrorCode.AuthorizationQueryParametersError, scope);
            if (parsed.Signature.ExpiresSeconds == 0) throw Refuse(ErrorCode.AccessDenied, SigV4Presign.ExpiredMessage);
        }

        #endregion

        #region Private-Methods

        private static S3Exception Refuse(ErrorCode code, string message)
        {
            Error error = new Error(code);
            error.Message = message;
            return new S3Exception(error);
        }

        #endregion
    }
}
