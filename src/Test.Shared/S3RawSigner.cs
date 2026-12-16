namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// A small, independent AWS signer for raw S3 requests in tests (S3_IMPROVEMENTS_PLAN.md S01): Signature Version 4
    /// in the Authorization header for any <c>x-amz-content-sha256</c> value, the <c>aws-chunked</c> body with chunk
    /// signatures (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c>, and with a signed trailer) or without them and with a trailer
    /// (<c>STREAMING-UNSIGNED-PAYLOAD-TRAILER</c>), Signature Version 4 query presigning, and Signature Version 2 in
    /// the header and the query. It exists so a test can build exactly the request a client sends, or a tampered one,
    /// without the SDK deciding the shape. Paths are signed as given, so keys must not need percent-encoding.
    /// Stateless and thread safe.
    /// </summary>
    public static class S3RawSigner
    {
        #region Public-Members

        /// <summary>
        /// The SHA-256 of no bytes, in lowercase hex.
        /// </summary>
        public const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

        #endregion

        #region Public-Methods

        /// <summary>
        /// The Signature Version 4 headers for a request: <c>x-amz-date</c>, <c>x-amz-content-sha256</c>, and
        /// <c>Authorization</c>. The canonical request signs <c>host</c>, <c>x-amz-content-sha256</c>,
        /// <c>x-amz-date</c>, and every header in <paramref name="extraHeaders"/>.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="url">Absolute URL, path-style; the query is signed in canonical order.</param>
        /// <param name="contentSha256">The <c>x-amz-content-sha256</c> value, which is also the canonical payload hash.</param>
        /// <param name="extraHeaders">Further headers to sign (names in any case), or null.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="region">Region.</param>
        /// <param name="now">Signing time (UTC).</param>
        /// <returns>Header name to value, including the extra headers.</returns>
        public static Dictionary<string, string> SignHeaders(string method, Uri url, string contentSha256, IDictionary<string, string>? extraHeaders, string accessKey, string secretKey, string region, DateTime now)
        {
            if (url == null) throw new ArgumentNullException(nameof(url));
            string amzDate = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string date = amzDate.Substring(0, 8);
            SortedDictionary<string, string> signed = new SortedDictionary<string, string>(StringComparer.Ordinal);
            signed["host"] = url.Authority;
            signed["x-amz-content-sha256"] = contentSha256;
            signed["x-amz-date"] = amzDate;
            if (extraHeaders != null)
            {
                foreach (KeyValuePair<string, string> header in extraHeaders) signed[header.Key.ToLowerInvariant()] = header.Value.Trim();
            }

            string signedHeaders = String.Join(";", signed.Keys);
            StringBuilder canonical = new StringBuilder();
            canonical.Append(method).Append('\n');
            canonical.Append(url.AbsolutePath).Append('\n');
            canonical.Append(CanonicalQuery(url.Query)).Append('\n');
            foreach (KeyValuePair<string, string> header in signed) canonical.Append(header.Key).Append(':').Append(header.Value).Append('\n');
            canonical.Append('\n').Append(signedHeaders).Append('\n').Append(contentSha256);

            string scope = date + "/" + region + "/s3/aws4_request";
            string toSign = "AWS4-HMAC-SHA256\n" + amzDate + "\n" + scope + "\n" + Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
            string signature = Hex(HMACSHA256.HashData(SigningKey(secretKey, date, region), Encoding.UTF8.GetBytes(toSign)));

            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (extraHeaders != null)
            {
                foreach (KeyValuePair<string, string> header in extraHeaders) headers[header.Key] = header.Value;
            }
            headers["x-amz-date"] = amzDate;
            headers["x-amz-content-sha256"] = contentSha256;
            headers["Authorization"] = "AWS4-HMAC-SHA256 Credential=" + accessKey + "/" + scope + ", SignedHeaders=" + signedHeaders + ", Signature=" + signature;
            return headers;
        }

        /// <summary>
        /// The seed signature in an Authorization header made by <see cref="SignHeaders"/>.
        /// </summary>
        /// <param name="authorization">The Authorization header value.</param>
        /// <returns>The signature, lowercase hex.</returns>
        public static string SignatureOf(string authorization)
        {
            if (authorization == null) throw new ArgumentNullException(nameof(authorization));
            int at = authorization.LastIndexOf("Signature=", StringComparison.Ordinal);
            if (at < 0) throw new ArgumentException("No Signature= in the header.", nameof(authorization));
            return authorization.Substring(at + "Signature=".Length).Trim();
        }

        /// <summary>
        /// An <c>aws-chunked</c> body with chunk signatures chained from a seed signature
        /// (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c>).
        /// </summary>
        /// <param name="chunks">The data chunks, in order; the terminal zero-length chunk is added.</param>
        /// <param name="seedSignature">The Authorization header's signature.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="region">Region.</param>
        /// <param name="now">The signing time of the request.</param>
        /// <param name="tamperChunk">Zero-based index of a chunk whose signature is replaced with zeros, or -1 for none.</param>
        /// <returns>The encoded body.</returns>
        public static byte[] SignedChunkedBody(IList<byte[]> chunks, string seedSignature, string secretKey, string region, DateTime now, int tamperChunk)
        {
            if (chunks == null) throw new ArgumentNullException(nameof(chunks));
            string amzDate = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string date = amzDate.Substring(0, 8);
            string scope = date + "/" + region + "/s3/aws4_request";
            byte[] key = SigningKey(secretKey, date, region);
            string previous = seedSignature;
            List<byte[]> all = new List<byte[]>(chunks);
            all.Add(Array.Empty<byte>());

            using (MemoryStream body = new MemoryStream())
            {
                for (int i = 0; i < all.Count; i++)
                {
                    byte[] data = all[i];
                    string toSign = "AWS4-HMAC-SHA256-PAYLOAD\n" + amzDate + "\n" + scope + "\n" + previous + "\n" + EmptySha256 + "\n" + Hex(SHA256.HashData(data));
                    string signature = Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));
                    previous = signature;
                    string sent = i == tamperChunk ? new string('0', 64) : signature;
                    Write(body, data.Length.ToString("x", CultureInfo.InvariantCulture) + ";chunk-signature=" + sent + "\r\n");
                    body.Write(data, 0, data.Length);
                    Write(body, "\r\n");
                }
                return body.ToArray();
            }
        }

        /// <summary>
        /// An <c>aws-chunked</c> body with chunk signatures chained from a seed signature and a signed trailer
        /// (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER</c>), as AWSSDK.S3 sends it: the terminal chunk is signed like
        /// any other, then the trailer lines, then <c>x-amz-trailer-signature</c> over
        /// <c>AWS4-HMAC-SHA256-TRAILER\n{date}\n{scope}\n{terminal chunk signature}\n{SHA-256 of the lines, each ended by
        /// \n}</c>.
        /// </summary>
        /// <param name="chunks">The data chunks, in order; the terminal zero-length chunk is added.</param>
        /// <param name="seedSignature">The Authorization header's signature.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="region">Region.</param>
        /// <param name="now">The signing time of the request.</param>
        /// <param name="trailerLines">Trailer lines, <c>name:value</c>, in order.</param>
        /// <returns>The encoded body.</returns>
        public static byte[] SignedChunkedTrailerBody(IList<byte[]> chunks, string seedSignature, string secretKey, string region, DateTime now, IList<string> trailerLines)
        {
            if (chunks == null) throw new ArgumentNullException(nameof(chunks));
            if (trailerLines == null) throw new ArgumentNullException(nameof(trailerLines));
            string amzDate = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string date = amzDate.Substring(0, 8);
            string scope = date + "/" + region + "/s3/aws4_request";
            byte[] key = SigningKey(secretKey, date, region);
            string previous = seedSignature;
            List<byte[]> all = new List<byte[]>(chunks);
            all.Add(Array.Empty<byte>());

            using (MemoryStream body = new MemoryStream())
            {
                foreach (byte[] data in all)
                {
                    string toSign = "AWS4-HMAC-SHA256-PAYLOAD\n" + amzDate + "\n" + scope + "\n" + previous + "\n" + EmptySha256 + "\n" + Hex(SHA256.HashData(data));
                    previous = Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));
                    Write(body, data.Length.ToString("x", CultureInfo.InvariantCulture) + ";chunk-signature=" + previous + "\r\n");
                    body.Write(data, 0, data.Length);
                    if (data.Length > 0) Write(body, "\r\n");
                }

                StringBuilder canonical = new StringBuilder();
                foreach (string line in trailerLines)
                {
                    canonical.Append(line).Append('\n');
                    Write(body, line + "\r\n");
                }

                string trailerToSign = "AWS4-HMAC-SHA256-TRAILER\n" + amzDate + "\n" + scope + "\n" + previous + "\n" + Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
                Write(body, "x-amz-trailer-signature:" + Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(trailerToSign))) + "\r\n\r\n");
                return body.ToArray();
            }
        }

        /// <summary>
        /// An <c>aws-chunked</c> body without chunk signatures and with one trailing header
        /// (<c>STREAMING-UNSIGNED-PAYLOAD-TRAILER</c>), as current SDKs send it.
        /// </summary>
        /// <param name="chunks">The data chunks, in order.</param>
        /// <param name="trailerName">Trailer header name, for example <c>x-amz-checksum-crc32</c>.</param>
        /// <param name="trailerValue">Trailer value.</param>
        /// <returns>The encoded body.</returns>
        public static byte[] UnsignedTrailerBody(IList<byte[]> chunks, string trailerName, string trailerValue)
        {
            if (chunks == null) throw new ArgumentNullException(nameof(chunks));
            using (MemoryStream body = new MemoryStream())
            {
                foreach (byte[] data in chunks)
                {
                    Write(body, data.Length.ToString("x", CultureInfo.InvariantCulture) + "\r\n");
                    body.Write(data, 0, data.Length);
                    Write(body, "\r\n");
                }
                Write(body, "0\r\n" + trailerName + ":" + trailerValue + "\r\n\r\n");
                return body.ToArray();
            }
        }

        /// <summary>
        /// A Signature Version 4 presigned URL (signed header <c>host</c>, payload <c>UNSIGNED-PAYLOAD</c>).
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="url">Absolute URL without a query.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="region">Region.</param>
        /// <param name="now">Signing time (UTC).</param>
        /// <param name="expiresSeconds">Lifetime in seconds.</param>
        /// <param name="extraQuery">Further query parameters to sign, or null.</param>
        /// <returns>The presigned URL.</returns>
        public static string PresignV4(string method, Uri url, string accessKey, string secretKey, string region, DateTime now, int expiresSeconds, IDictionary<string, string>? extraQuery = null)
        {
            if (url == null) throw new ArgumentNullException(nameof(url));
            string amzDate = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string date = amzDate.Substring(0, 8);
            string scope = date + "/" + region + "/s3/aws4_request";
            SortedDictionary<string, string> query = new SortedDictionary<string, string>(StringComparer.Ordinal);
            query["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256";
            query["X-Amz-Credential"] = accessKey + "/" + scope;
            query["X-Amz-Date"] = amzDate;
            query["X-Amz-Expires"] = expiresSeconds.ToString(CultureInfo.InvariantCulture);
            query["X-Amz-SignedHeaders"] = "host";
            if (extraQuery != null) foreach (KeyValuePair<string, string> extra in extraQuery) query[extra.Key] = extra.Value;
            string canonicalQuery = String.Join("&", query.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
            string canonical = method + "\n" + url.AbsolutePath + "\n" + canonicalQuery + "\nhost:" + url.Authority + "\n\nhost\nUNSIGNED-PAYLOAD";
            string toSign = "AWS4-HMAC-SHA256\n" + amzDate + "\n" + scope + "\n" + Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
            string signature = Hex(HMACSHA256.HashData(SigningKey(secretKey, date, region), Encoding.UTF8.GetBytes(toSign)));
            return url.GetLeftPart(UriPartial.Path) + "?" + canonicalQuery + "&X-Amz-Signature=" + signature;
        }

        /// <summary>
        /// A Signature Version 2 <c>Authorization</c> header for a request with no body, no Content-MD5, no
        /// Content-Type, and no <c>x-amz-*</c> headers.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="path">The path, for example <c>/bucket/key</c>.</param>
        /// <param name="date">The <c>Date</c> header value the request carries.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <returns>The Authorization header value.</returns>
        public static string SignV2Header(string method, string path, string date, string accessKey, string secretKey)
        {
            string toSign = method + "\n\n\n" + date + "\n" + path;
            return "AWS " + accessKey + ":" + Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(toSign)));
        }

        /// <summary>
        /// A Signature Version 2 presigned URL (<c>AWSAccessKeyId</c>, <c>Expires</c>, <c>Signature</c>).
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="url">Absolute URL without a query.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="expiresUnixSeconds">Expiry, in seconds since the Unix epoch.</param>
        /// <returns>The presigned URL.</returns>
        public static string PresignV2(string method, Uri url, string accessKey, string secretKey, long expiresUnixSeconds)
        {
            if (url == null) throw new ArgumentNullException(nameof(url));
            string expires = expiresUnixSeconds.ToString(CultureInfo.InvariantCulture);
            string toSign = method + "\n\n\n" + expires + "\n" + url.AbsolutePath;
            string signature = Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(toSign)));
            return url.GetLeftPart(UriPartial.Path) + "?AWSAccessKeyId=" + Uri.EscapeDataString(accessKey) + "&Expires=" + expires + "&Signature=" + Uri.EscapeDataString(signature);
        }

        /// <summary>
        /// Lowercase hex of bytes.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>Hex.</returns>
        public static string Hex(byte[] bytes)
        {
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        #endregion

        #region Private-Methods

        private static byte[] SigningKey(string secretKey, string date, string region)
        {
            byte[] kDate = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + secretKey), Encoding.UTF8.GetBytes(date));
            byte[] kRegion = HMACSHA256.HashData(kDate, Encoding.UTF8.GetBytes(region));
            byte[] kService = HMACSHA256.HashData(kRegion, Encoding.UTF8.GetBytes("s3"));
            return HMACSHA256.HashData(kService, Encoding.UTF8.GetBytes("aws4_request"));
        }

        private static string CanonicalQuery(string query)
        {
            if (String.IsNullOrEmpty(query) || query == "?") return String.Empty;
            List<KeyValuePair<string, string>> pairs = new List<KeyValuePair<string, string>>();
            foreach (string part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                string name = Uri.UnescapeDataString(eq < 0 ? part : part.Substring(0, eq));
                string value = eq < 0 ? String.Empty : Uri.UnescapeDataString(part.Substring(eq + 1));
                pairs.Add(new KeyValuePair<string, string>(Uri.EscapeDataString(name), Uri.EscapeDataString(value)));
            }
            return String.Join("&", pairs.OrderBy(p => p.Key, StringComparer.Ordinal).ThenBy(p => p.Value, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value));
        }

        private static void Write(MemoryStream stream, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }

        #endregion
    }
}
