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
        /// Amazon S3's message for a request authenticated more than one way, a presigned URL (either signature version)
        /// that also carries an <c>Authorization</c> header (<c>400 InvalidArgument</c>, probes PRE-4 and PRE-5).
        /// </summary>
        public const string MixedAuthenticationMessage = "Only one auth mechanism allowed; only the X-Amz-Algorithm query parameter, Signature query string parameter or the Authorization header should be specified";

        /// <summary>
        /// Amazon S3's message for an expired presigned URL of either signature version, and for <c>X-Amz-Expires=0</c>
        /// (<c>403 AccessDenied</c>, probes PRE-3, PRE-6, PRE-7).
        /// </summary>
        public const string ExpiredMessage = "Request has expired";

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
        /// 400 <c>InvalidArgument</c> for a request that also has an <c>Authorization</c> header,
        /// 400 <c>AuthorizationQueryParametersError</c> for malformed parameters, a credential scope for another service
        /// or date (<see cref="ScopeMessage"/>), or an <c>X-Amz-Expires</c> over <see cref="MaxExpirySeconds"/>,
        /// 403 <c>AccessDenied</c> for a URL not yet valid ("Request is not valid yet."), an expired one or one with
        /// <c>X-Amz-Expires=0</c> (<see cref="ExpiredMessage"/>), or an unknown access key, and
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
            string? scopeMessage = ScopeMessage(sig, service);
            if (scopeMessage != null) return Fail(result, 400, malformed, scopeMessage);

            int expires = sig.ExpiresSeconds ?? 0;
            if (expires > MaxExpirySeconds)
            {
                return Fail(result, 400, malformed, "X-Amz-Expires must be less than a week (in seconds) that is; the given X-Amz-Expires must be less than " + MaxExpirySeconds.ToString(CultureInfo.InvariantCulture) + " seconds.");
            }

            DateTime now = nowUtc.Kind == DateTimeKind.Utc ? nowUtc : nowUtc.ToUniversalTime();
            if ((sig.SignedUtc - now).TotalSeconds > clockSkewSeconds) return Fail(result, 403, S3ErrorCodes.AccessDenied, "Request is not valid yet.");
            if (IsExpired(sig, now)) return Fail(result, 403, S3ErrorCodes.AccessDenied, ExpiredMessage);

            string? secret = secretFor(sig.AccessKey);
            if (String.IsNullOrEmpty(secret)) return Fail(result, 403, S3ErrorCodes.AccessDenied, "Access Denied.");
            if (!SigV4.Matches(SigV4.Compute(request, sig, secret), sig.Signature))
            {
                return Fail(result, 403, S3ErrorCodes.SignatureDoesNotMatch, "The request signature we calculated does not match the signature you provided. Check your key and signing method.");
            }

            return result;
        }

        /// <summary>
        /// Amazon S3's <c>400 AuthorizationQueryParametersError</c> message for a presigned URL whose credential scope
        /// names another service (probe PRE-1) or terminator, or a date other than <c>X-Amz-Date</c>'s (probe PRE-2), or
        /// null when the scope is acceptable. The region is not checked here.
        /// </summary>
        /// <param name="sig">A parsed presigned signature.</param>
        /// <param name="service">The service the scope must name, <c>s3</c>.</param>
        /// <returns>The message, or null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="sig"/> or <paramref name="service"/> is null.</exception>
        public static string? ScopeMessage(SigV4Signature sig, string service)
        {
            ArgumentNullException.ThrowIfNull(sig);
            ArgumentNullException.ThrowIfNull(service);
            if (!String.Equals(sig.Service, service, StringComparison.Ordinal))
            {
                return "Error parsing the X-Amz-Credential parameter; incorrect service \"" + sig.Service + "\". This endpoint belongs to \"" + service + "\".";
            }

            if (!String.Equals(sig.Terminator, SigV4.Terminator, StringComparison.Ordinal))
            {
                // Not probed against Amazon S3; PepperX's own wording.
                return "The credential scope must end with '" + service + "/" + SigV4.Terminator + "'.";
            }

            string signedDay = sig.SignedUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            if (!String.Equals(sig.ScopeDate, signedDay, StringComparison.Ordinal))
            {
                return "Invalid credential date \"" + sig.ScopeDate + "\". This date is not the same as X-Amz-Date: \"" + signedDay + "\".";
            }

            return null;
        }

        /// <summary>
        /// Whether a presigned URL has expired: <c>X-Amz-Expires</c> seconds after <c>X-Amz-Date</c> have passed, and
        /// always for <c>X-Amz-Expires=0</c> (Amazon S3 answers that <c>403 AccessDenied</c> "Request has expired", probe
        /// PRE-3).
        /// </summary>
        /// <param name="sig">A parsed presigned signature.</param>
        /// <param name="nowUtc">The current time, UTC.</param>
        /// <returns>True when expired.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="sig"/> is null.</exception>
        public static bool IsExpired(SigV4Signature sig, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(sig);
            int expires = sig.ExpiresSeconds ?? 0;
            DateTime now = nowUtc.Kind == DateTimeKind.Utc ? nowUtc : nowUtc.ToUniversalTime();
            return expires <= 0 || now > sig.SignedUtc.AddSeconds(expires);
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
