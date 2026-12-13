namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.Security;

    /// <summary>
    /// CORS for S3 listeners, shared by the node (<c>S3.CorsOrigins</c>, S20.3) and Warden (its S3 data plane and, for the
    /// origin rules, every HTTP surface, from <c>Management.CorsOrigins</c>), so both answer a browser the same way.
    /// <para>
    /// Origins: <c>*</c> allows any origin and answers <c>Access-Control-Allow-Origin: *</c>; otherwise an origin listed
    /// exactly (scheme, host, and port, ignoring case and a trailing <c>/</c>) is echoed back with <c>Vary: Origin</c>, and
    /// any other origin gets no CORS headers, so the browser refuses the response. S3 authenticates with signatures in
    /// headers or the query, never cookies, so credentials mode is not offered.
    /// </para>
    /// Thread-safe; stateless.
    /// </summary>
    public static class S3Cors
    {
        #region Public-Members

        /// <summary>
        /// The flexible checksum headers (S10).
        /// </summary>
        public const string ChecksumHeaders = "x-amz-checksum-crc32, x-amz-checksum-crc32c, x-amz-checksum-crc64nvme, x-amz-checksum-sha1, x-amz-checksum-sha256";

        /// <summary>
        /// The methods an S3 preflight allows.
        /// </summary>
        public const string AllowedMethods = "GET, PUT, POST, DELETE, HEAD";

        /// <summary>
        /// The request headers a preflight allows when it names none: the S3 request headers a browser script sends.
        /// A preflight that names headers is answered with the headers it names (<see cref="IsAllowedRequestHeader"/>).
        /// </summary>
        public const string DefaultAllowedHeaders = "Authorization, Content-Type, Content-MD5, Content-Length, Range, x-amz-date, x-amz-content-sha256, x-amz-security-token, x-amz-copy-source, x-amz-user-agent, x-amz-expected-bucket-owner, x-amz-tagging, x-amz-acl, Cache-Control, Content-Disposition, Content-Encoding, Content-Language, Expires, If-Match, If-None-Match, If-Modified-Since, If-Unmodified-Since, "
            + ChecksumHeaders + ", x-amz-checksum-algorithm, x-amz-checksum-type, x-amz-sdk-checksum-algorithm, x-amz-checksum-mode, x-amz-trailer, x-amz-decoded-content-length, amz-sdk-invocation-id, amz-sdk-request";

        /// <summary>
        /// The S3 response headers a browser script may read. A response that carries user metadata also exposes its
        /// <c>x-amz-meta-*</c> names (<see cref="ExposeUserMetadata"/>): CORS has no wildcard for a header prefix.
        /// </summary>
        public const string ExposedHeaders = "ETag, x-amz-request-id, x-amz-id-2, x-amz-version-id, x-amz-delete-marker, Last-Modified, Content-Length, Content-Range, Accept-Ranges, Cache-Control, Content-Disposition, Content-Encoding, Content-Language, Expires, "
            + ChecksumHeaders + ", x-amz-checksum-type, x-amz-checksum-algorithm, x-amz-mp-parts-count, x-amz-expiration, x-amz-bucket-region, x-amz-server-side-encryption, Location";

        /// <summary>
        /// How long a browser may cache a preflight, in seconds.
        /// </summary>
        public const int MaxAgeSeconds = 600;

        /// <summary>
        /// The Amazon S3 error code of a refused preflight.
        /// </summary>
        public const string ForbiddenCode = "AccessForbidden";

        /// <summary>
        /// The Amazon S3 message of a refused preflight.
        /// </summary>
        public const string ForbiddenMessage = "CORSResponse: This CORS request is not allowed. This is usually because the evalution of Origin, request method / Access-Control-Request-Method or Access-Control-Request-Headers are not whitelisted by the resource's CORS spec.";

        #endregion

        #region Private-Members

        private static readonly HashSet<string> _Methods = new HashSet<string>(StringComparer.Ordinal) { "GET", "PUT", "POST", "DELETE", "HEAD" };

        private static readonly HashSet<string> _AllowedHeaderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "authorization", "range", "cache-control", "expires", "accept", "accept-language", "x-requested-with"
        };

        private static readonly string[] _AllowedHeaderPrefixes = new string[] { "content-", "x-amz-", "if-", "amz-sdk-" };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Report an origin entry that cannot match a browser's <c>Origin</c>: anything other than <c>*</c> or
        /// <c>http://host[:port]</c> / <c>https://host[:port]</c> (no path, query, user, or wildcard; a trailing <c>/</c> is
        /// ignored).
        /// </summary>
        /// <param name="field">Setting name, for the message.</param>
        /// <param name="origins">Configured origins, or null (valid).</param>
        /// <param name="error">Reason when the result is false; null otherwise.</param>
        /// <returns>True when every entry is usable.</returns>
        public static bool Validate(string field, IEnumerable<string>? origins, out string? error)
        {
            error = null;
            if (origins == null) return true;
            foreach (string? raw in origins)
            {
                if (!IsValidOrigin(raw))
                {
                    error = field + " entry '" + raw + "' is not an origin: use * or scheme://host[:port] (for example https://app.example.com), with no path.";
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// The <c>Access-Control-Allow-Origin</c> value for a request origin, or null when the origin is not allowed.
        /// </summary>
        /// <param name="allowed">Configured origins.</param>
        /// <param name="origin">The request's <c>Origin</c> header, or null.</param>
        /// <returns><c>*</c>, the origin itself, or null.</returns>
        public static string? AllowOrigin(IReadOnlyCollection<string>? allowed, string? origin)
        {
            if (allowed == null || allowed.Count == 0) return null;
            foreach (string entry in allowed)
            {
                if (String.Equals(entry?.Trim(), "*", StringComparison.Ordinal)) return "*";
            }

            if (String.IsNullOrWhiteSpace(origin)) return null;
            string candidate = origin.Trim().TrimEnd('/');
            foreach (string entry in allowed)
            {
                if (entry == null) continue;
                if (String.Equals(entry.Trim().TrimEnd('/'), candidate, StringComparison.OrdinalIgnoreCase)) return candidate;
            }

            return null;
        }

        /// <summary>
        /// Add the CORS headers of an ordinary (not preflight) response, exposing the given response headers. An existing
        /// <c>Vary</c> keeps its values; <c>Origin</c> is added to it when the origin is echoed.
        /// </summary>
        /// <param name="headers">Headers to add to.</param>
        /// <param name="allowed">Configured origins.</param>
        /// <param name="origin">The request's <c>Origin</c> header, or null.</param>
        /// <param name="exposedHeaders">The <c>Access-Control-Expose-Headers</c> value.</param>
        /// <returns>True when the origin is allowed and headers were added.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="headers"/> or <paramref name="exposedHeaders"/> is null.</exception>
        public static bool Apply(NameValueCollection headers, IReadOnlyCollection<string>? allowed, string? origin, string exposedHeaders)
        {
            ArgumentNullException.ThrowIfNull(headers);
            ArgumentNullException.ThrowIfNull(exposedHeaders);
            string? value = AllowOrigin(allowed, origin);
            if (value == null) return false;
            headers.Set("Access-Control-Allow-Origin", value);
            if (value != "*") headers.Set("Vary", MergeTokens(headers.Get("Vary"), "Origin"));
            headers.Set("Access-Control-Expose-Headers", exposedHeaders);
            return true;
        }

        /// <summary>
        /// The headers of a preflight answer, or null when the origin is not allowed (answer 403 with no CORS headers).
        /// The requested headers are echoed as sent; with none, <paramref name="defaultHeaders"/> are allowed.
        /// </summary>
        /// <param name="allowed">Configured origins.</param>
        /// <param name="origin">The request's <c>Origin</c> header, or null.</param>
        /// <param name="requestedHeaders">The request's <c>Access-Control-Request-Headers</c>, or null.</param>
        /// <param name="methods">Allowed methods.</param>
        /// <param name="defaultHeaders">Allowed headers when the preflight names none.</param>
        /// <param name="exposedHeaders">The <c>Access-Control-Expose-Headers</c> value.</param>
        /// <returns>The headers, or null.</returns>
        public static NameValueCollection? PreflightHeaders(IReadOnlyCollection<string>? allowed, string? origin, string? requestedHeaders, string methods, string defaultHeaders, string exposedHeaders)
        {
            NameValueCollection headers = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            if (!Apply(headers, allowed, origin, exposedHeaders)) return null;
            headers.Set("Access-Control-Allow-Methods", methods);
            headers.Set("Access-Control-Allow-Headers", String.IsNullOrWhiteSpace(requestedHeaders) ? defaultHeaders : requestedHeaders.Trim());
            headers.Set("Access-Control-Max-Age", MaxAgeSeconds.ToString(CultureInfo.InvariantCulture));
            return headers;
        }

        /// <summary>
        /// Evaluate an S3 preflight as Amazon S3 evaluates one against a CORS rule: the origin must be allowed, the
        /// requested method one of <see cref="AllowedMethods"/>, and every requested header an S3 request header
        /// (<see cref="IsAllowedRequestHeader"/>). Returns the answer's headers, or null when the preflight is refused
        /// (answer <c>403 AccessForbidden</c>, <see cref="ForbiddenMessage"/>, with no CORS headers).
        /// </summary>
        /// <param name="allowed">Configured origins.</param>
        /// <param name="origin">The request's <c>Origin</c> header.</param>
        /// <param name="requestMethod">The request's <c>Access-Control-Request-Method</c>.</param>
        /// <param name="requestedHeaders">The request's <c>Access-Control-Request-Headers</c>, or null.</param>
        /// <param name="exposedHeaders">The <c>Access-Control-Expose-Headers</c> value, or null for <see cref="ExposedHeaders"/>
        /// (Warden adds its own, such as <c>Retry-After</c>, S21.1).</param>
        /// <returns>The headers, or null.</returns>
        public static NameValueCollection? EvaluatePreflight(IReadOnlyCollection<string>? allowed, string? origin, string? requestMethod, string? requestedHeaders, string? exposedHeaders = null)
        {
            exposedHeaders ??= ExposedHeaders;
            if (AllowOrigin(allowed, origin) == null) return null;
            if (String.IsNullOrEmpty(requestMethod) || !_Methods.Contains(requestMethod.Trim())) return null;
            if (!String.IsNullOrWhiteSpace(requestedHeaders))
            {
                foreach (string part in requestedHeaders.Split(','))
                {
                    string name = part.Trim();
                    if (name.Length == 0) continue;
                    if (!IsAllowedRequestHeader(name)) return null;
                }
            }

            NameValueCollection? headers = PreflightHeaders(allowed, origin, requestedHeaders, AllowedMethods, DefaultAllowedHeaders, exposedHeaders);
            if (headers == null) return null;
            headers.Set("Vary", MergeTokens(headers.Get("Vary"), "Origin, Access-Control-Request-Headers, Access-Control-Request-Method"));
            return headers;
        }

        /// <summary>
        /// The body of a refused preflight, as Amazon S3 writes it: <c>AccessForbidden</c>, <see cref="ForbiddenMessage"/>,
        /// the requested method, and the request ID.
        /// </summary>
        /// <param name="requestMethod">The request's <c>Access-Control-Request-Method</c>, or null.</param>
        /// <param name="requestId">The request ID, or null.</param>
        /// <returns>The XML document. Never null.</returns>
        public static string ForbiddenXml(string? requestMethod, string? requestId)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
                + "<Error><Code>" + ForbiddenCode + "</Code><Message>" + SecurityElement.Escape(ForbiddenMessage) + "</Message>"
                + "<Method>" + (SecurityElement.Escape(requestMethod?.Trim() ?? String.Empty) ?? String.Empty) + "</Method>"
                + "<RequestId>" + (SecurityElement.Escape(requestId ?? String.Empty) ?? String.Empty) + "</RequestId></Error>";
        }

        /// <summary>
        /// True for a request header a browser may send to S3: <c>Authorization</c>, <c>Range</c>, <c>Cache-Control</c>,
        /// <c>Expires</c>, the CORS-safelisted <c>Accept</c> and <c>Accept-Language</c>, <c>X-Requested-With</c>, and every
        /// <c>Content-*</c>, <c>x-amz-*</c> (signing, checksums, user metadata, tagging), <c>If-*</c>, and <c>amz-sdk-*</c>
        /// (the AWS SDK for JavaScript's invocation headers) header. Names are compared without regard to case and must
        /// be HTTP tokens.
        /// </summary>
        /// <param name="name">Header name.</param>
        /// <returns>True when allowed.</returns>
        public static bool IsAllowedRequestHeader(string? name)
        {
            if (String.IsNullOrEmpty(name) || name.Length > 256 || !IsToken(name)) return false;
            if (_AllowedHeaderNames.Contains(name)) return true;
            foreach (string prefix in _AllowedHeaderPrefixes)
            {
                if (name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>
        /// The exposed headers of a response, with the names of its <c>x-amz-meta-*</c> headers added (S08), so a browser
        /// script can read an object's user metadata.
        /// </summary>
        /// <param name="exposedHeaders">The surface's exposed headers.</param>
        /// <param name="responseHeaders">The response's headers, or null.</param>
        /// <returns>The exposed headers. Never null.</returns>
        public static string ExposedWithUserMetadata(string exposedHeaders, NameValueCollection? responseHeaders)
        {
            if (responseHeaders == null) return exposedHeaders ?? String.Empty;
            List<string> names = new List<string>();
            foreach (string? key in responseHeaders.AllKeys)
            {
                if (key != null && key.StartsWith("x-amz-meta-", StringComparison.OrdinalIgnoreCase)) names.Add(key);
            }

            if (names.Count == 0) return exposedHeaders ?? String.Empty;
            return MergeTokens(exposedHeaders, String.Join(", ", names));
        }

        /// <summary>
        /// Add the response's <c>x-amz-meta-*</c> names to its <c>Access-Control-Expose-Headers</c>, when it has one (the
        /// node sets it before the response is built; the user metadata comes later).
        /// </summary>
        /// <param name="headers">Response headers, changed in place.</param>
        public static void ExposeUserMetadata(NameValueCollection? headers)
        {
            if (headers == null) return;
            string? exposed = headers.Get("Access-Control-Expose-Headers");
            if (exposed == null) return;
            string merged = ExposedWithUserMetadata(exposed, headers);
            if (!String.Equals(merged, exposed, StringComparison.Ordinal)) headers.Set("Access-Control-Expose-Headers", merged);
        }

        /// <summary>
        /// Merge two comma-separated header token lists, keeping the order of the first, without duplicates (ignoring
        /// case).
        /// </summary>
        /// <param name="first">First list, or null.</param>
        /// <param name="second">Second list, or null.</param>
        /// <returns>The merged list. Never null.</returns>
        public static string MergeTokens(string? first, string? second)
        {
            List<string> tokens = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string? list in new string?[] { first, second })
            {
                if (String.IsNullOrWhiteSpace(list)) continue;
                foreach (string part in list.Split(','))
                {
                    string token = part.Trim();
                    if (token.Length > 0 && seen.Add(token)) tokens.Add(token);
                }
            }

            return String.Join(", ", tokens);
        }

        #endregion

        #region Private-Methods

        private static bool IsValidOrigin(string? raw)
        {
            if (String.IsNullOrWhiteSpace(raw)) return false;
            string value = raw.Trim();
            if (value == "*") return true;
            if (value.EndsWith("/", StringComparison.Ordinal)) value = value.Substring(0, value.Length - 1);
            if (value.Contains('*') || value.Contains('@') || value.Contains('?') || value.Contains('#')) return false;
            if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)) return false;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return false;
            if (String.IsNullOrEmpty(uri.Host)) return false;
            int schemeEnd = value.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd < 0) return false;
            return value.IndexOf('/', schemeEnd + 3) < 0;
        }

        private static bool IsToken(string name)
        {
            foreach (char c in name)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || c == '!' || c == '#' || c == '$' || c == '%' || c == '&' || c == '\'' || c == '*' || c == '+'
                    || c == '-' || c == '.' || c == '^' || c == '_' || c == '`' || c == '|' || c == '~';
                if (!ok) return false;
            }

            return true;
        }

        #endregion
    }
}
