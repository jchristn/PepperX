namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// Recognizes AWS Signature Version 2 query-string authentication (presigned URLs carrying <c>AWSAccessKeyId</c>,
    /// <c>Expires</c>, and <c>Signature</c>), what boto3 makes by default for a custom endpoint. S3Server verifies these
    /// URLs itself (since 8.2.0 over the decoded <c>response-*</c> values, as Amazon S3 signs them, and since 8.3.0 with
    /// Amazon S3's answers for an expired URL and for one that also carries an <c>Authorization</c> header). The shared
    /// <see cref="SigV4.Parse"/>, which Warden uses, refuses such a URL with an <c>Authorization</c> header with
    /// <see cref="MixedAuthenticationMessage"/>. Stateless and
    /// thread-safe.
    /// </summary>
    public static class SigV2Presign
    {
        #region Public-Members

        /// <summary>
        /// Amazon S3's message for a request authenticated more than one way (<c>400 InvalidArgument</c>); the same text
        /// as <see cref="SigV4Presign.MixedAuthenticationMessage"/>.
        /// </summary>
        public const string MixedAuthenticationMessage = SigV4Presign.MixedAuthenticationMessage;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a query string carries Signature Version 2 query authentication: <c>AWSAccessKeyId</c> and
        /// <c>Signature</c>, and no Signature Version 4 parameters.
        /// </summary>
        /// <param name="rawQuery">Query string as received, with or without the leading <c>?</c>; null is empty.</param>
        /// <returns>True when the request is presigned with Signature Version 2.</returns>
        public static bool IsPresigned(string? rawQuery)
        {
            if (String.IsNullOrEmpty(rawQuery)) return false;
            if (SigV4Presign.IsPresigned(rawQuery)) return false;
            Dictionary<string, string> query = SigV4.QueryValues(rawQuery);
            return query.ContainsKey("AWSAccessKeyId") && query.ContainsKey("Signature");
        }

        /// <summary>
        /// Whether a Signature Version 2 presigned URL has expired: its <c>Expires</c> (Unix seconds) is before
        /// <paramref name="nowUtc"/>. Amazon S3 answers that <c>403 AccessDenied</c> "Request has expired" (probe PRE-6).
        /// False when the query is not SigV2-presigned or <c>Expires</c> is missing or not a number (the signature check
        /// answers those).
        /// </summary>
        /// <param name="rawQuery">Query string as received, with or without the leading <c>?</c>; null is empty.</param>
        /// <param name="nowUtc">The current time, UTC.</param>
        /// <returns>True when expired.</returns>
        public static bool IsExpired(string? rawQuery, DateTime nowUtc)
        {
            if (rawQuery == null || !IsPresigned(rawQuery)) return false;
            Dictionary<string, string> query = SigV4.QueryValues(rawQuery.StartsWith("?", StringComparison.Ordinal) ? rawQuery.Substring(1) : rawQuery);
            string? expires;
            long epoch;
            if (!query.TryGetValue("Expires", out expires) || !Int64.TryParse(expires, NumberStyles.None, CultureInfo.InvariantCulture, out epoch)) return false;
            DateTime now = nowUtc.Kind == DateTimeKind.Utc ? nowUtc : nowUtc.ToUniversalTime();
            return new DateTimeOffset(now, TimeSpan.Zero).ToUnixTimeSeconds() > epoch;
        }

        #endregion
    }
}
