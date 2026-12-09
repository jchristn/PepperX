namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Warden's signed-request scheme (<c>AccessKeySignature</c>, W4.7). The canonical string is, one per line: the
    /// uppercase method, the path as sent, the query sorted by name then value (<c>name=value</c> pairs joined with
    /// <c>&amp;</c>, each part RFC 3986 encoded), the lowercase host, <c>x-date</c>, <c>x-nonce</c>,
    /// <c>x-tenant-guid</c>, and <c>x-content-sha256</c> (lowercase hex SHA-256 of the body, or
    /// <c>UNSIGNED-PAYLOAD</c>). The signature is the lowercase hex HMAC-SHA256 of the canonical string under the
    /// secret key. SDKs implement the same function. Thread-safe.
    /// </summary>
    public static class RequestSigner
    {
        /// <summary>
        /// The body hash value for a streamed, unsigned body.
        /// </summary>
        public const string UnsignedPayload = "UNSIGNED-PAYLOAD";

        /// <summary>
        /// Build the canonical string.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="path">Path.</param>
        /// <param name="query">Query parameters.</param>
        /// <param name="host">Host.</param>
        /// <param name="date">x-date.</param>
        /// <param name="nonce">x-nonce.</param>
        /// <param name="tenantId">x-tenant-guid.</param>
        /// <param name="contentSha256">x-content-sha256.</param>
        /// <returns>The canonical string.</returns>
        public static string Canonical(string method, string path, IDictionary<string, string>? query, string? host, string date, string nonce, string tenantId, string contentSha256)
        {
            List<string> pairs = new List<string>();
            if (query != null)
            {
                foreach (KeyValuePair<string, string> q in query) pairs.Add(Uri.EscapeDataString(q.Key) + "=" + Uri.EscapeDataString(q.Value ?? String.Empty));
            }

            pairs.Sort(StringComparer.Ordinal);
            StringBuilder sb = new StringBuilder();
            sb.Append((method ?? String.Empty).ToUpperInvariant()).Append('\n');
            sb.Append(String.IsNullOrEmpty(path) ? "/" : path).Append('\n');
            sb.Append(String.Join("&", pairs)).Append('\n');
            sb.Append((host ?? String.Empty).ToLowerInvariant()).Append('\n');
            sb.Append(date).Append('\n');
            sb.Append(nonce).Append('\n');
            sb.Append(tenantId).Append('\n');
            sb.Append(contentSha256);
            return sb.ToString();
        }

        /// <summary>
        /// Sign a canonical string.
        /// </summary>
        /// <param name="canonical">Canonical string.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <returns>Lowercase hex signature.</returns>
        public static string Sign(string canonical, string secretKey)
        {
            ArgumentNullException.ThrowIfNull(canonical);
            ArgumentNullException.ThrowIfNull(secretKey);
            byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(canonical));
            return Convert.ToHexString(mac).ToLowerInvariant();
        }

        /// <summary>
        /// Compare a presented signature with the expected one in constant time.
        /// </summary>
        /// <param name="expected">Expected signature.</param>
        /// <param name="presented">Presented signature.</param>
        /// <returns>True when they match (case-insensitive hex).</returns>
        public static bool Matches(string expected, string? presented)
        {
            if (presented == null) return false;
            return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(presented.Trim().ToLowerInvariant()));
        }

        /// <summary>
        /// Parse <c>x-date</c>: ISO 8601 with a UTC offset (for example <c>2026-12-09T15:04:05Z</c>).
        /// </summary>
        /// <param name="value">Header value.</param>
        /// <param name="utc">The time in UTC.</param>
        /// <returns>True when it parses.</returns>
        public static bool TryParseDate(string? value, out DateTime utc)
        {
            utc = default;
            DateTimeOffset parsed;
            if (value == null || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out parsed)) return false;
            if (!value.EndsWith("Z", StringComparison.OrdinalIgnoreCase) && !value.Contains('+') && value.LastIndexOf('-') < 10) return false;
            utc = parsed.UtcDateTime;
            return true;
        }
    }
}
