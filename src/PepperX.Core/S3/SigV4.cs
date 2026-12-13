namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// AWS Signature Version 4 (<c>AWS4-HMAC-SHA256</c>) as Amazon S3 applies it, shared by the node and Warden: parsing
    /// of the <c>Authorization</c> header and of presigned query parameters, the canonical request (the path is decoded
    /// and encoded once, never normalized, as S3 does), the string to sign, the derived signing key, and a constant-time
    /// comparison. Streaming uploads (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c>) are covered by the seed signature only;
    /// chunk signatures are not verified. Holds no state; thread-safe.
    /// </summary>
    public static class SigV4
    {
        /// <summary>
        /// The only algorithm accepted.
        /// </summary>
        public const string Algorithm = "AWS4-HMAC-SHA256";

        /// <summary>
        /// The credential scope terminator.
        /// </summary>
        public const string Terminator = "aws4_request";

        /// <summary>
        /// Payload hash of a request whose body is not signed (always so for presigned URLs).
        /// </summary>
        public const string UnsignedPayload = "UNSIGNED-PAYLOAD";

        /// <summary>
        /// Payload hash of a streaming upload whose chunks carry signatures (the seed signature is verified; chunks are
        /// not).
        /// </summary>
        public const string StreamingPayload = "STREAMING-AWS4-HMAC-SHA256-PAYLOAD";

        /// <summary>
        /// Payload hash of a signed streaming upload with trailing checksums.
        /// </summary>
        public const string StreamingPayloadTrailer = "STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER";

        /// <summary>
        /// Payload hash of an unsigned streaming upload with trailing checksums.
        /// </summary>
        public const string StreamingUnsignedPayloadTrailer = "STREAMING-UNSIGNED-PAYLOAD-TRAILER";

        /// <summary>
        /// ISO 8601 basic format of <c>x-amz-date</c> and <c>X-Amz-Date</c>.
        /// </summary>
        public const string DateFormat = "yyyyMMdd'T'HHmmss'Z'";

        /// <summary>
        /// Parse the signature a request presents, from the <c>Authorization</c> header or the presign query
        /// parameters. Checks syntax only: the credential scope's region and service, the clock, and the signature itself
        /// are checked by the caller.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The result. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        public static SigV4ParseResult Parse(SigV4Request request)
        {
            ArgumentNullException.ThrowIfNull(request);
            SigV4ParseResult result = new SigV4ParseResult();
            Dictionary<string, string> query = QueryValues(request.RawQuery);
            string? authorization = request.Header("Authorization");
            bool presigned = query.ContainsKey("X-Amz-Algorithm") || query.ContainsKey("X-Amz-Signature") || query.ContainsKey("X-Amz-Credential");
            if (authorization == null && !presigned) return result;
            result.Presented = true;
            if (authorization != null && (presigned || SigV2Presign.IsPresigned(request.RawQuery)))
            {
                // Amazon S3 (probes PRE-4, PRE-5): a presigned URL of either version with an Authorization header.
                return Fail(result, 400, S3ErrorCodes.InvalidArgument, SigV4Presign.MixedAuthenticationMessage);
            }

            return authorization != null ? ParseHeader(request, authorization.Trim(), result) : ParseQuery(request, query, result);
        }

        /// <summary>
        /// Build the canonical request.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="signature">Parsed signature (signed headers, payload hash, form).</param>
        /// <returns>The canonical request.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static string CanonicalRequest(SigV4Request request, SigV4Signature signature)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(signature);
            StringBuilder sb = new StringBuilder();
            sb.Append(request.Method.ToUpperInvariant()).Append('\n');
            sb.Append(CanonicalUri(request.RawPath)).Append('\n');
            sb.Append(CanonicalQuery(request.RawQuery, signature.IsPresigned)).Append('\n');
            foreach (string name in signature.SignedHeaders)
            {
                sb.Append(name).Append(':').Append(CanonicalHeaderValue(request.Header(name))).Append('\n');
            }

            sb.Append('\n');
            sb.Append(String.Join(";", signature.SignedHeaders)).Append('\n');
            sb.Append(signature.PayloadHash);
            return sb.ToString();
        }

        /// <summary>
        /// Build the string to sign from a canonical request.
        /// </summary>
        /// <param name="signature">Parsed signature (time and scope).</param>
        /// <param name="canonicalRequest">Canonical request.</param>
        /// <returns>The string to sign.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static string StringToSign(SigV4Signature signature, string canonicalRequest)
        {
            ArgumentNullException.ThrowIfNull(signature);
            ArgumentNullException.ThrowIfNull(canonicalRequest);
            return Algorithm + "\n" + signature.AmzDate + "\n" + signature.Scope + "\n" + Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)));
        }

        /// <summary>
        /// Derive the signing key: HMAC chains over <c>AWS4</c> plus the secret, the date, the region, the service, and
        /// <c>aws4_request</c>.
        /// </summary>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="date">Scope date, <c>yyyyMMdd</c>.</param>
        /// <param name="region">Region.</param>
        /// <param name="service">Service.</param>
        /// <returns>The 32-byte key.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static byte[] SigningKey(string secretKey, string date, string region, string service)
        {
            ArgumentNullException.ThrowIfNull(secretKey);
            ArgumentNullException.ThrowIfNull(date);
            ArgumentNullException.ThrowIfNull(region);
            ArgumentNullException.ThrowIfNull(service);
            byte[] key = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + secretKey), Encoding.UTF8.GetBytes(date));
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(region));
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(service));
            return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(Terminator));
        }

        /// <summary>
        /// Compute the signature a request should carry.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="signature">Parsed signature.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <returns>Lowercase hex signature.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static string Compute(SigV4Request request, SigV4Signature signature, string secretKey)
        {
            ArgumentNullException.ThrowIfNull(secretKey);
            string toSign = StringToSign(signature, CanonicalRequest(request, signature));
            byte[] key = SigningKey(secretKey, signature.ScopeDate, signature.Region, signature.Service);
            return Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));
        }

        /// <summary>
        /// Compare two hex signatures in constant time.
        /// </summary>
        /// <param name="expected">Expected signature.</param>
        /// <param name="presented">Presented signature.</param>
        /// <returns>True when equal (case-insensitive).</returns>
        public static bool Matches(string? expected, string? presented)
        {
            if (expected == null || presented == null) return false;
            return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected.ToLowerInvariant()), Encoding.ASCII.GetBytes(presented.Trim().ToLowerInvariant()));
        }

        /// <summary>
        /// Whether a payload hash is one PepperX accepts: 64 hex characters, <c>UNSIGNED-PAYLOAD</c>, or a SigV4 streaming
        /// value.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>True when accepted.</returns>
        public static bool IsAcceptedPayloadHash(string? value)
        {
            if (String.IsNullOrEmpty(value)) return false;
            if (IsHexSha256(value)) return true;
            return value == UnsignedPayload || value == StreamingPayload || value == StreamingPayloadTrailer || value == StreamingUnsignedPayloadTrailer;
        }

        /// <summary>
        /// Whether a value is 64 hex characters.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>True when it is.</returns>
        public static bool IsHexSha256(string? value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value)
            {
                if (!Uri.IsHexDigit(c)) return false;
            }

            return true;
        }

        /// <summary>
        /// The canonical URI: the path decoded once and encoded once with S3's rules (slashes kept, no dot-segment or
        /// slash normalization).
        /// </summary>
        /// <param name="rawPath">Path as received.</param>
        /// <returns>The canonical URI; <c>/</c> for an empty path.</returns>
        public static string CanonicalUri(string? rawPath)
        {
            if (String.IsNullOrEmpty(rawPath)) return "/";
            return UriEncode(PercentDecode(rawPath), false);
        }

        /// <summary>
        /// The canonical query string: every parameter decoded and encoded with SigV4's rules, sorted by name then
        /// value. <c>X-Amz-Signature</c> is left out for a presigned URL.
        /// </summary>
        /// <param name="rawQuery">Query as received, without the leading <c>?</c>.</param>
        /// <param name="presigned">Whether to leave out <c>X-Amz-Signature</c>.</param>
        /// <returns>The canonical query; empty when there is none.</returns>
        public static string CanonicalQuery(string? rawQuery, bool presigned)
        {
            if (String.IsNullOrEmpty(rawQuery)) return String.Empty;
            List<string> names = new List<string>();
            List<string> values = new List<string>();
            foreach (string part in rawQuery.Split('&'))
            {
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                byte[] name = PercentDecode(eq < 0 ? part : part.Substring(0, eq));
                if (name.Length == 0) continue;
                byte[] value = eq < 0 ? Array.Empty<byte>() : PercentDecode(part.Substring(eq + 1));
                if (presigned && Encoding.UTF8.GetString(name) == "X-Amz-Signature") continue;
                names.Add(UriEncode(name, true));
                values.Add(UriEncode(value, true));
            }

            List<int> order = new List<int>();
            for (int i = 0; i < names.Count; i++) order.Add(i);
            order.Sort((a, b) =>
            {
                int byName = String.CompareOrdinal(names[a], names[b]);
                return byName != 0 ? byName : String.CompareOrdinal(values[a], values[b]);
            });

            StringBuilder sb = new StringBuilder();
            foreach (int i in order)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(names[i]).Append('=').Append(values[i]);
            }

            return sb.ToString();
        }

        /// <summary>
        /// Query parameters decoded once (UTF-8), first value wins. For lookups; signatures use
        /// <see cref="CanonicalQuery"/>.
        /// </summary>
        /// <param name="rawQuery">Query as received.</param>
        /// <returns>The parameters, case-sensitive names. Never null.</returns>
        public static Dictionary<string, string> QueryValues(string? rawQuery)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (String.IsNullOrEmpty(rawQuery)) return result;
            foreach (string part in rawQuery.TrimStart('?').Split('&'))
            {
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                string name = Encoding.UTF8.GetString(PercentDecode(eq < 0 ? part : part.Substring(0, eq)));
                if (name.Length == 0 || result.ContainsKey(name)) continue;
                result[name] = eq < 0 ? String.Empty : Encoding.UTF8.GetString(PercentDecode(part.Substring(eq + 1)));
            }

            return result;
        }

        /// <summary>
        /// Encode bytes with SigV4's rules: unreserved characters (<c>A-Z a-z 0-9 - _ . ~</c>) stay, a slash stays when
        /// <paramref name="encodeSlash"/> is false, every other byte becomes <c>%XX</c> in uppercase hex.
        /// </summary>
        /// <param name="data">Bytes.</param>
        /// <param name="encodeSlash">Whether to encode <c>/</c>.</param>
        /// <returns>The encoded text.</returns>
        public static string UriEncode(byte[] data, bool encodeSlash)
        {
            ArgumentNullException.ThrowIfNull(data);
            StringBuilder sb = new StringBuilder(data.Length * 3);
            foreach (byte b in data)
            {
                char c = (char)b;
                bool unreserved = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.' || c == '~';
                if (unreserved || (c == '/' && !encodeSlash)) sb.Append(c);
                else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }

        /// <summary>
        /// Decode percent escapes into bytes; characters that are not escapes are taken as their UTF-8 bytes. A
        /// <c>+</c> stays a plus. A malformed escape is kept literally.
        /// </summary>
        /// <param name="raw">Encoded text.</param>
        /// <returns>The bytes.</returns>
        public static byte[] PercentDecode(string? raw)
        {
            if (String.IsNullOrEmpty(raw)) return Array.Empty<byte>();
            byte[] input = Encoding.UTF8.GetBytes(raw);
            byte[] output = new byte[input.Length];
            int n = 0;
            for (int i = 0; i < input.Length; i++)
            {
                if (input[i] == (byte)'%' && i + 2 < input.Length && IsHex(input[i + 1]) && IsHex(input[i + 2]))
                {
                    output[n++] = (byte)((HexValue(input[i + 1]) << 4) | HexValue(input[i + 2]));
                    i += 2;
                }
                else
                {
                    output[n++] = input[i];
                }
            }

            byte[] trimmed = new byte[n];
            Array.Copy(output, trimmed, n);
            return trimmed;
        }

        /// <summary>
        /// Lowercase hex of bytes.
        /// </summary>
        /// <param name="data">Bytes.</param>
        /// <returns>Hex.</returns>
        public static string Hex(byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data);
            return Convert.ToHexString(data).ToLowerInvariant();
        }

        /// <summary>
        /// Parse an ISO 8601 basic time (<c>yyyyMMddTHHmmssZ</c>).
        /// </summary>
        /// <param name="value">Text.</param>
        /// <param name="utc">The time, UTC.</param>
        /// <returns>True when well formed.</returns>
        public static bool TryParseAmzDate(string? value, out DateTime utc)
        {
            utc = DateTime.MinValue;
            if (String.IsNullOrEmpty(value)) return false;
            return DateTime.TryParseExact(value.Trim(), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc);
        }

        private static SigV4ParseResult ParseHeader(SigV4Request request, string authorization, SigV4ParseResult result)
        {
            const string code = S3ErrorCodes.AuthorizationHeaderMalformed;
            if (authorization.StartsWith("AWS ", StringComparison.Ordinal))
            {
                return Fail(result, 400, S3ErrorCodes.InvalidRequest, "Signature Version 2 is not supported; sign requests with AWS4-HMAC-SHA256.");
            }

            if (!authorization.StartsWith(Algorithm + " ", StringComparison.Ordinal))
            {
                return Fail(result, 400, code, "The authorization header is malformed; only AWS4-HMAC-SHA256 is supported.");
            }

            string? credential = null;
            string? signedHeaders = null;
            string? signature = null;
            foreach (string part in authorization.Substring(Algorithm.Length + 1).Split(','))
            {
                string item = part.Trim();
                int eq = item.IndexOf('=');
                if (eq <= 0) continue;
                string name = item.Substring(0, eq).Trim();
                string value = item.Substring(eq + 1).Trim();
                if (name == "Credential") credential = value;
                else if (name == "SignedHeaders") signedHeaders = value;
                else if (name == "Signature") signature = value;
            }

            if (credential == null || signedHeaders == null || signature == null)
            {
                return Fail(result, 400, code, "The authorization header is malformed; it needs Credential, SignedHeaders, and Signature.");
            }

            SigV4Signature parsed = new SigV4Signature();
            parsed.IsPresigned = false;
            if (!Fill(parsed, credential, signedHeaders, signature, result, code)) return result;

            string? amzDate = request.Header("x-amz-date");
            DateTime signedUtc;
            if (amzDate != null)
            {
                if (!TryParseAmzDate(amzDate, out signedUtc)) return Fail(result, 403, S3ErrorCodes.AccessDenied, "AWS authentication requires a valid Date or x-amz-date header.");
            }
            else
            {
                string? date = request.Header("Date");
                if (date == null || !DateTime.TryParseExact(date.Trim(), "r", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out signedUtc))
                {
                    return Fail(result, 403, S3ErrorCodes.AccessDenied, "AWS authentication requires a valid Date or x-amz-date header.");
                }
            }

            parsed.SignedUtc = signedUtc;
            parsed.AmzDate = signedUtc.ToString(DateFormat, CultureInfo.InvariantCulture);

            string? payload = request.Header("x-amz-content-sha256");
            if (payload == null) return Fail(result, 400, S3ErrorCodes.InvalidRequest, "Missing required header for this request: x-amz-content-sha256.");
            payload = payload.Trim();
            if (!IsAcceptedPayloadHash(payload)) return Fail(result, 400, S3ErrorCodes.InvalidArgument, "x-amz-content-sha256 must be UNSIGNED-PAYLOAD, a SigV4 streaming value, or a valid SHA-256 hex value.");
            parsed.PayloadHash = payload;

            foreach (string header in request.Headers.Keys)
            {
                if (!header.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase)) continue;
                if (!parsed.SignedHeaders.Contains(header.ToLowerInvariant()))
                {
                    return Fail(result, 403, S3ErrorCodes.AccessDenied, "There were headers present in the request which were not signed.");
                }
            }

            result.Signature = parsed;
            return result;
        }

        private static SigV4ParseResult ParseQuery(SigV4Request request, Dictionary<string, string> query, SigV4ParseResult result)
        {
            const string code = S3ErrorCodes.AuthorizationQueryParametersError;
            string? algorithm;
            if (!query.TryGetValue("X-Amz-Algorithm", out algorithm) || algorithm != Algorithm)
            {
                return Fail(result, 400, code, "X-Amz-Algorithm only supports \"AWS4-HMAC-SHA256\".");
            }

            string? credential;
            string? signedHeaders;
            string? signature;
            string? amzDate;
            string? expires;
            if (!query.TryGetValue("X-Amz-Credential", out credential)
                || !query.TryGetValue("X-Amz-SignedHeaders", out signedHeaders)
                || !query.TryGetValue("X-Amz-Signature", out signature)
                || !query.TryGetValue("X-Amz-Date", out amzDate)
                || !query.TryGetValue("X-Amz-Expires", out expires))
            {
                return Fail(result, 400, code, "Query-string authentication requires the X-Amz-Algorithm, X-Amz-Credential, X-Amz-Signature, X-Amz-Date, X-Amz-SignedHeaders, and X-Amz-Expires parameters.");
            }

            SigV4Signature parsed = new SigV4Signature();
            parsed.IsPresigned = true;
            if (!Fill(parsed, credential, signedHeaders, signature, result, code)) return result;

            DateTime signedUtc;
            if (!TryParseAmzDate(amzDate, out signedUtc)) return Fail(result, 400, code, "X-Amz-Date must be in the ISO8601 Long Format \"yyyyMMdd'T'HHmmss'Z'\".");
            parsed.SignedUtc = signedUtc;
            parsed.AmzDate = signedUtc.ToString(DateFormat, CultureInfo.InvariantCulture);

            int seconds;
            // X-Amz-Expires=0 parses: Amazon S3 answers it as an expired URL (403, SigV4Presign.IsExpired; probe PRE-3).
            if (!Int32.TryParse(expires, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds < 0)
            {
                return Fail(result, 400, code, "X-Amz-Expires must be a non-negative number of seconds.");
            }

            parsed.ExpiresSeconds = seconds;
            parsed.PayloadHash = UnsignedPayload;
            result.Signature = parsed;
            return result;
        }

        private static bool Fill(SigV4Signature parsed, string credential, string signedHeaders, string signature, SigV4ParseResult result, string code)
        {
            string[] parts = credential.Split('/');
            if (parts.Length < 5)
            {
                Fail(result, 400, code, "The credential is malformed; expecting \"<accessKey>/<date>/<region>/<service>/aws4_request\".");
                return false;
            }

            int n = parts.Length;
            parsed.AccessKey = String.Join("/", parts, 0, n - 4);
            parsed.ScopeDate = parts[n - 4];
            parsed.Region = parts[n - 3];
            parsed.Service = parts[n - 2];
            parsed.Terminator = parts[n - 1];
            if (parsed.AccessKey.Length == 0 || parsed.ScopeDate.Length != 8 || parsed.Region.Length == 0 || parsed.Service.Length == 0)
            {
                Fail(result, 400, code, "The credential is malformed; expecting \"<accessKey>/<date>/<region>/<service>/aws4_request\".");
                return false;
            }

            List<string> headers = new List<string>();
            foreach (string name in signedHeaders.Split(';'))
            {
                string trimmed = name.Trim().ToLowerInvariant();
                if (trimmed.Length > 0) headers.Add(trimmed);
            }

            if (!headers.Contains("host"))
            {
                Fail(result, 400, code, "The host header must be signed.");
                return false;
            }

            parsed.SignedHeaders = headers;
            string hex = signature.Trim();
            if (!IsHexSha256(hex))
            {
                Fail(result, 400, code, "The signature must be 64 hexadecimal characters.");
                return false;
            }

            parsed.Signature = hex.ToLowerInvariant();
            return true;
        }

        private static string CanonicalHeaderValue(string? value)
        {
            if (value == null) return String.Empty;
            StringBuilder sb = new StringBuilder(value.Length);
            bool space = false;
            foreach (char c in value.Trim())
            {
                if (c == ' ' || c == '\t')
                {
                    if (!space) sb.Append(' ');
                    space = true;
                }
                else
                {
                    sb.Append(c);
                    space = false;
                }
            }

            return sb.ToString();
        }

        private static bool IsHex(byte b)
        {
            return (b >= (byte)'0' && b <= (byte)'9') || (b >= (byte)'a' && b <= (byte)'f') || (b >= (byte)'A' && b <= (byte)'F');
        }

        private static int HexValue(byte b)
        {
            if (b >= (byte)'0' && b <= (byte)'9') return b - (byte)'0';
            if (b >= (byte)'a' && b <= (byte)'f') return b - (byte)'a' + 10;
            return b - (byte)'A' + 10;
        }

        private static SigV4ParseResult Fail(SigV4ParseResult result, int status, string code, string message)
        {
            result.Signature = null;
            result.StatusCode = status;
            result.ErrorCode = code;
            result.Message = message;
            return result;
        }
    }
}
