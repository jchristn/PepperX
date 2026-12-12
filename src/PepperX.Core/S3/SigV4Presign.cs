namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// Verifies AWS Signature Version 4 presigned URLs (the signature in the <c>X-Amz-*</c> query parameters) with the
    /// rules Warden applies: the credential scope must name the service and <c>aws4_request</c> on the signing date, the
    /// URL is valid from <c>X-Amz-Date</c> (less the clock skew) until <c>X-Amz-Expires</c> seconds later, at most
    /// <see cref="MaxExpirySeconds"/>, and the signature must match. Stateless and thread-safe.
    /// </summary>
    public static class SigV4Presign
    {
        #region Public-Members

        /// <summary>
        /// Allowed difference between the signing time and the server's clock, in seconds: 900 (15 minutes, as AWS).
        /// </summary>
        public const int DefaultClockSkewSeconds = 900;

        /// <summary>
        /// Longest <c>X-Amz-Expires</c> a presigned URL may carry, in seconds: 604800 (7 days, as AWS).
        /// </summary>
        public const int MaxExpirySeconds = 604800;

        /// <summary>
        /// The query parameters a presigned URL adds, which name no operation.
        /// </summary>
        public static readonly IReadOnlyList<string> QueryParameters = new string[]
        {
            "X-Amz-Algorithm",
            "X-Amz-Credential",
            "X-Amz-Date",
            "X-Amz-Expires",
            "X-Amz-SignedHeaders",
            "X-Amz-Signature",
            "X-Amz-Security-Token"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a query string carries Signature Version 4 presign parameters (<c>X-Amz-Algorithm</c>,
        /// <c>X-Amz-Signature</c>, or <c>X-Amz-Credential</c>), the test <see cref="SigV4.Parse"/> applies.
        /// </summary>
        /// <param name="rawQuery">Query string as received, with or without the leading <c>?</c>; null is empty.</param>
        /// <returns>True when the request is presigned.</returns>
        public static bool IsPresigned(string? rawQuery)
        {
            if (String.IsNullOrEmpty(rawQuery)) return false;
            Dictionary<string, string> query = SigV4.QueryValues(rawQuery.StartsWith("?", StringComparison.Ordinal) ? rawQuery.Substring(1) : rawQuery);
            return query.ContainsKey("X-Amz-Algorithm") || query.ContainsKey("X-Amz-Signature") || query.ContainsKey("X-Amz-Credential");
        }

        /// <summary>
        /// Verify a presigned request. The result is valid (<see cref="SigV4ParseResult.IsValid"/>) only when every
        /// check passes; otherwise it carries the S3 error to return:
        /// 400 <c>InvalidRequest</c> for a request that also has an <c>Authorization</c> header,
        /// 400 <c>AuthorizationQueryParametersError</c> for malformed parameters, a credential scope for another service
        /// or date, or an <c>X-Amz-Expires</c> over <see cref="MaxExpirySeconds"/>,
        /// 403 <c>AccessDenied</c> for a URL not yet valid ("Request is not valid yet."), an expired one ("Request has
        /// expired."), or an unknown access key, and
        /// 403 <c>SignatureDoesNotMatch</c> for a signature that does not match.
        /// The region in the credential scope is not restricted; it is covered by the signature.
        /// </summary>
        /// <param name="request">The request as received.</param>
        /// <param name="secretFor">Returns the secret key for an access key, or null when the access key is unknown.</param>
        /// <param name="nowUtc">The current time, UTC.</param>
        /// <param name="clockSkewSeconds">Allowed clock skew, in seconds. Minimum 0. Use <see cref="DefaultClockSkewSeconds"/>.</param>
        /// <param name="service">Service the credential scope must name. Default <c>s3</c>.</param>
        /// <returns>The result. Never null. <see cref="SigV4ParseResult.Presented"/> is false when the request is not
        /// presigned and has no <c>Authorization</c> header.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> or <paramref name="secretFor"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="clockSkewSeconds"/> is negative.</exception>
        public static SigV4ParseResult Verify(SigV4Request request, Func<string, string?> secretFor, DateTime nowUtc, int clockSkewSeconds = DefaultClockSkewSeconds, string service = "s3")
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(secretFor);
            if (clockSkewSeconds < 0) throw new ArgumentOutOfRangeException(nameof(clockSkewSeconds), "clockSkewSeconds must not be negative.");

            SigV4ParseResult result = SigV4.Parse(request);
            if (!result.Presented || !result.IsValid) return result;
            SigV4Signature sig = result.Signature!;
            if (!sig.IsPresigned) return Fail(result, 400, S3ErrorCodes.InvalidRequest, "The request is not presigned.");

            const string malformed = S3ErrorCodes.AuthorizationQueryParametersError;
            if (!String.Equals(sig.Service, service, StringComparison.Ordinal) || !String.Equals(sig.Terminator, SigV4.Terminator, StringComparison.Ordinal))
            {
                return Fail(result, 400, malformed, "The credential scope must end with '" + service + "/" + SigV4.Terminator + "'.");
            }

            if (!String.Equals(sig.ScopeDate, sig.SignedUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                return Fail(result, 400, malformed, "Invalid credential date. Date is not the same as X-Amz-Date.");
            }

            int expires = sig.ExpiresSeconds ?? 0;
            if (expires > MaxExpirySeconds)
            {
                return Fail(result, 400, malformed, "X-Amz-Expires must be less than a week (in seconds) that is; the given X-Amz-Expires must be less than " + MaxExpirySeconds.ToString(CultureInfo.InvariantCulture) + " seconds.");
            }

            DateTime now = nowUtc.Kind == DateTimeKind.Utc ? nowUtc : nowUtc.ToUniversalTime();
            if ((sig.SignedUtc - now).TotalSeconds > clockSkewSeconds) return Fail(result, 403, S3ErrorCodes.AccessDenied, "Request is not valid yet.");
            if (now > sig.SignedUtc.AddSeconds(expires)) return Fail(result, 403, S3ErrorCodes.AccessDenied, "Request has expired.");

            string? secret = secretFor(sig.AccessKey);
            if (String.IsNullOrEmpty(secret)) return Fail(result, 403, S3ErrorCodes.AccessDenied, "Access Denied.");
            if (!SigV4.Matches(SigV4.Compute(request, sig, secret), sig.Signature))
            {
                return Fail(result, 403, S3ErrorCodes.SignatureDoesNotMatch, "The request signature we calculated does not match the signature you provided. Check your key and signing method.");
            }

            return result;
        }

        #endregion

        #region Private-Methods

        private static SigV4ParseResult Fail(SigV4ParseResult result, int status, string code, string message)
        {
            result.Signature = null;
            result.StatusCode = status;
            result.ErrorCode = code;
            result.Message = message;
            return result;
        }

        #endregion
    }
}
