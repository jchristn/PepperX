namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// PepperX.Warden's signed-request scheme, byte for byte. The canonical string is, one per line: the uppercase
    /// method, the path exactly as sent, the query, the lowercase host without the port, <c>x-date</c>, <c>x-nonce</c>,
    /// <c>x-tenant-guid</c>, and <c>x-content-sha256</c> (lowercase hex SHA-256 of the body, or
    /// <c>UNSIGNED-PAYLOAD</c>). The query is built from the query string as sent: parameters are split on <c>&amp;</c>
    /// and the first <c>=</c> without decoding, names that differ only in case are merged and their values joined with
    /// commas, a parameter without <c>=</c> is left out, each name and value is RFC 3986 encoded (so an already encoded
    /// value is encoded again), and the <c>name=value</c> pairs are sorted ordinally and joined with <c>&amp;</c>. The
    /// signature is the lowercase hex HMAC-SHA256 of the canonical string under the UTF-8 secret key. Thread-safe.
    /// </summary>
    public static class PepperXRequestSigner
    {
        #region Public-Members

        /// <summary>
        /// The <c>x-content-sha256</c> value for a body that is not hashed.
        /// </summary>
        public const string UnsignedPayload = "UNSIGNED-PAYLOAD";

        /// <summary>
        /// SHA-256 of an empty body, lowercase hex.
        /// </summary>
        public const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the canonical string from Warden's view of a request (the same function as Warden's
        /// <c>RequestSigner.Canonical</c>).
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="path">Path as sent, without the query.</param>
        /// <param name="query">Query parameters as Warden sees them (see <see cref="ParseQuery"/>).</param>
        /// <param name="host">Host without the port.</param>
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
        /// Build the canonical string for a request as sent on the wire.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="pathAndQuery">Path and query exactly as sent (percent-encoded).</param>
        /// <param name="host">The <c>Host</c> header, with or without the port.</param>
        /// <param name="date">x-date.</param>
        /// <param name="nonce">x-nonce.</param>
        /// <param name="tenantId">x-tenant-guid.</param>
        /// <param name="contentSha256">x-content-sha256.</param>
        /// <returns>The canonical string.</returns>
        public static string CanonicalForUrl(string method, string pathAndQuery, string? host, string date, string nonce, string tenantId, string contentSha256)
        {
            string target = pathAndQuery ?? String.Empty;
            int q = target.IndexOf('?');
            string path = q < 0 ? target : target.Substring(0, q);
            string? rawQuery = q < 0 ? null : target.Substring(q + 1);
            return Canonical(method, path, ParseQuery(rawQuery), HostWithoutPort(host), date, nonce, tenantId, contentSha256);
        }

        /// <summary>
        /// Parse a query string (without the leading <c>?</c>) the way Warden's data plane does: no decoding, names
        /// merged without regard to case (the first spelling wins) with values joined by commas, and a lone name without
        /// <c>=</c> left out.
        /// </summary>
        /// <param name="rawQuery">Query string as sent, or null.</param>
        /// <returns>Parameters, in first-seen order.</returns>
        public static Dictionary<string, string> ParseQuery(string? rawQuery)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (String.IsNullOrEmpty(rawQuery)) return result;

            List<string> names = new List<string>();
            Dictionary<string, List<string?>> values = new Dictionary<string, List<string?>>(StringComparer.InvariantCultureIgnoreCase);
            Dictionary<string, string> spelling = new Dictionary<string, string>(StringComparer.InvariantCultureIgnoreCase);
            foreach (string part in rawQuery.Split('&'))
            {
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                string name = eq < 0 ? part : part.Substring(0, eq);
                string? value = eq < 0 ? null : part.Substring(eq + 1);
                List<string?>? list;
                if (!values.TryGetValue(name, out list))
                {
                    list = new List<string?>();
                    values[name] = list;
                    spelling[name] = name;
                    names.Add(name);
                }

                list.Add(value);
            }

            foreach (string name in names)
            {
                List<string?> list = values[name];
                if (list.Count == 1 && list[0] == null) continue;
                List<string> parts = new List<string>();
                foreach (string? v in list) parts.Add(v ?? String.Empty);
                result[spelling[name]] = String.Join(",", parts);
            }

            return result;
        }

        /// <summary>
        /// Sign a canonical string.
        /// </summary>
        /// <param name="canonical">Canonical string.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <returns>Lowercase hex HMAC-SHA256.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static string Sign(string canonical, string secretKey)
        {
            if (canonical == null) throw new ArgumentNullException(nameof(canonical));
            if (secretKey == null) throw new ArgumentNullException(nameof(secretKey));
            byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(canonical));
            return Convert.ToHexString(mac).ToLowerInvariant();
        }

        /// <summary>
        /// Lowercase hex SHA-256 of a body.
        /// </summary>
        /// <param name="body">Body bytes; null is an empty body.</param>
        /// <returns>Hex digest.</returns>
        public static string Sha256Hex(byte[]? body)
        {
            if (body == null || body.Length == 0) return EmptySha256;
            return Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
        }

        /// <summary>
        /// Format an <c>x-date</c> value: ISO 8601 UTC to the second, for example <c>2026-12-09T15:04:05Z</c>.
        /// </summary>
        /// <param name="utc">Time.</param>
        /// <returns>Formatted time.</returns>
        public static string FormatDate(DateTime utc)
        {
            DateTime value = utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : utc;
            return value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// A new random <c>x-nonce</c>: 32 lowercase hex characters (Warden accepts 16 to 128).
        /// </summary>
        /// <returns>Nonce.</returns>
        public static string NewNonce()
        {
            return Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        }

        /// <summary>
        /// The host Warden signs: the <c>Host</c> header without the port, and an IPv6 address without brackets.
        /// </summary>
        /// <param name="host">Host header value.</param>
        /// <returns>Host, or null.</returns>
        public static string? HostWithoutPort(string? host)
        {
            if (String.IsNullOrWhiteSpace(host)) return null;
            string h = host.Trim();
            if (h.StartsWith("[", StringComparison.Ordinal))
            {
                int end = h.IndexOf(']');
                return end > 0 ? h.Substring(1, end - 1) : h;
            }

            int first = h.IndexOf(':');
            if (first < 0) return h;
            if (first == h.LastIndexOf(':')) return h.Substring(0, first);
            return h;
        }

        /// <summary>
        /// Compute the headers that sign one request.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="pathAndQuery">Path and query exactly as sent.</param>
        /// <param name="host">Host (port optional).</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="tenantId">Tenant GUID.</param>
        /// <param name="contentSha256">Body hash or <see cref="UnsignedPayload"/>.</param>
        /// <param name="utcNow">Signing time; null uses the current time.</param>
        /// <param name="nonce">Nonce; null makes a new one.</param>
        /// <returns>Header names and values: <c>x-access-key</c>, <c>x-signature</c>, <c>x-date</c>, <c>x-nonce</c>,
        /// <c>x-tenant-guid</c>, and <c>x-content-sha256</c>.</returns>
        /// <exception cref="ArgumentNullException">A key or the tenant is null or empty.</exception>
        public static Dictionary<string, string> SignatureHeaders(string method, string pathAndQuery, string? host, string accessKey, string secretKey, string tenantId, string contentSha256, DateTime? utcNow = null, string? nonce = null)
        {
            if (String.IsNullOrEmpty(accessKey)) throw new ArgumentNullException(nameof(accessKey));
            if (secretKey == null) throw new ArgumentNullException(nameof(secretKey));
            if (String.IsNullOrEmpty(tenantId)) throw new ArgumentNullException(nameof(tenantId));
            string date = FormatDate(utcNow ?? DateTime.UtcNow);
            string n = nonce ?? NewNonce();
            string canonical = CanonicalForUrl(method, pathAndQuery, host, date, n, tenantId, contentSha256);
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["x-access-key"] = accessKey;
            headers["x-signature"] = Sign(canonical, secretKey);
            headers["x-date"] = date;
            headers["x-nonce"] = n;
            headers["x-tenant-guid"] = tenantId;
            headers["x-content-sha256"] = contentSha256;
            return headers;
        }

        #endregion
    }
}
