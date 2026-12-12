namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Verifies AWS Signature Version 2 query-string authentication (presigned URLs carrying <c>AWSAccessKeyId</c>,
    /// <c>Expires</c>, and <c>Signature</c>), what boto3 makes by default for a custom endpoint. The string to sign is
    /// the method, <c>Content-MD5</c>, <c>Content-Type</c>, <c>Expires</c>, the <c>x-amz-*</c> headers, and the
    /// canonicalized resource: the path as sent plus the sub-resources and <c>response-*</c> overrides in the query,
    /// sorted, with their values decoded. S3Server 8.1.2 signs the <c>response-*</c> values still URL-encoded, so a
    /// presigned link with <c>response-content-disposition</c> failed with <c>403 SignatureDoesNotMatch</c>; the node
    /// therefore verifies these URLs itself. Stateless and thread-safe.
    /// </summary>
    public static class SigV2Presign
    {
        #region Public-Members

        /// <summary>
        /// The query parameters Signature Version 2 query authentication adds, which name no operation.
        /// </summary>
        public static readonly IReadOnlyList<string> QueryParameters = new string[]
        {
            "AWSAccessKeyId",
            "Expires",
            "Signature"
        };

        #endregion

        #region Private-Members

        // The query parameters that are part of the canonicalized resource (as botocore's HmacV1 signer lists them).
        private static readonly HashSet<string> _SubResources = new HashSet<string>(StringComparer.Ordinal)
        {
            "accelerate", "acl", "analytics", "cors", "defaultObjectAcl", "delete", "inventory", "legal-hold",
            "lifecycle", "location", "logging", "metrics", "notification", "object-lock", "partNumber", "policy",
            "replication", "requestPayment", "response-cache-control", "response-content-disposition",
            "response-content-encoding", "response-content-language", "response-content-type", "response-expires",
            "restore", "retention", "select", "select-type", "storageClass", "tagging", "torrent", "uploadId", "uploads",
            "versionId", "versioning", "versions", "website", "ownershipControls"
        };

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
        /// Verify a Signature Version 2 presigned request: 403 <c>AccessDenied</c> for a missing or malformed
        /// <c>Expires</c>, an expired URL ("Request has expired."), or an unknown access key; 403
        /// <c>SignatureDoesNotMatch</c> for a signature that does not match; 400 <c>InvalidRequest</c> for a request that
        /// also has an <c>Authorization</c> header.
        /// </summary>
        /// <param name="request">The request as received (method, raw path, raw query, headers).</param>
        /// <param name="secretFor">Returns the secret key for an access key, or null when the access key is unknown.</param>
        /// <param name="nowUtc">The current time, UTC.</param>
        /// <returns>The result. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> or <paramref name="secretFor"/> is null.</exception>
        public static SigV2PresignResult Verify(SigV4Request request, Func<string, string?> secretFor, DateTime nowUtc)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(secretFor);
            SigV2PresignResult result = new SigV2PresignResult();
            Dictionary<string, string> headers = request.Headers ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (headers.Keys.Any(k => String.Equals(k, "Authorization", StringComparison.OrdinalIgnoreCase)))
            {
                return Fail(result, 400, S3ErrorCodes.InvalidRequest, "Only one auth mechanism allowed; only the X-Amz-Algorithm query parameter, Signature query string parameter or the Authorization header should be specified.");
            }

            Dictionary<string, string> query = SigV4.QueryValues(request.RawQuery);
            query.TryGetValue("AWSAccessKeyId", out string? accessKey);
            query.TryGetValue("Signature", out string? signature);
            query.TryGetValue("Expires", out string? expiresText);
            result.AccessKey = accessKey;

            long expires;
            if (String.IsNullOrEmpty(expiresText) || !Int64.TryParse(expiresText, NumberStyles.None, CultureInfo.InvariantCulture, out expires))
            {
                return Fail(result, 403, S3ErrorCodes.AccessDenied, "Query-string authentication requires the Signature, Expires and AWSAccessKeyId parameters.");
            }

            DateTime now = nowUtc.Kind == DateTimeKind.Utc ? nowUtc : nowUtc.ToUniversalTime();
            if (new DateTimeOffset(now).ToUnixTimeSeconds() > expires) return Fail(result, 403, S3ErrorCodes.AccessDenied, "Request has expired.");

            string? secret = String.IsNullOrEmpty(accessKey) ? null : secretFor(accessKey);
            if (String.IsNullOrEmpty(secret)) return Fail(result, 403, S3ErrorCodes.AccessDenied, "Access Denied.");

            string expected = Compute(request.Method ?? "GET", request.RawPath, query, headers, expiresText, secret);
            if (String.IsNullOrEmpty(signature) || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature)))
            {
                return Fail(result, 403, S3ErrorCodes.SignatureDoesNotMatch, "The request signature we calculated does not match the signature you provided. Check your key and signing method.");
            }

            return result;
        }

        /// <summary>
        /// The base64 HMAC-SHA1 Signature Version 2 signature of a query-authenticated request.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="rawPath">Path as sent, percent-encoded, without the query.</param>
        /// <param name="query">Decoded query parameters.</param>
        /// <param name="headers">Request headers, names in any case.</param>
        /// <param name="expires">The <c>Expires</c> value as sent.</param>
        /// <param name="secret">Secret key.</param>
        /// <returns>The signature.</returns>
        public static string Compute(string method, string? rawPath, IDictionary<string, string> query, IDictionary<string, string> headers, string expires, string secret)
        {
            ArgumentNullException.ThrowIfNull(query);
            ArgumentNullException.ThrowIfNull(headers);
            StringBuilder sb = new StringBuilder();
            sb.Append(method.ToUpperInvariant()).Append('\n');
            sb.Append(Header(headers, "Content-MD5")).Append('\n');
            sb.Append(Header(headers, "Content-Type")).Append('\n');
            sb.Append(expires).Append('\n');

            SortedDictionary<string, string> amz = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> header in headers)
            {
                string name = header.Key.Trim().ToLowerInvariant();
                if (!name.StartsWith("x-amz-", StringComparison.Ordinal)) continue;
                amz[name] = amz.TryGetValue(name, out string? existing) ? existing + "," + header.Value.Trim() : header.Value.Trim();
            }

            foreach (KeyValuePair<string, string> header in amz) sb.Append(header.Key).Append(':').Append(header.Value).Append('\n');

            sb.Append(String.IsNullOrEmpty(rawPath) ? "/" : rawPath);
            List<string> subresources = query.Keys.Where(k => _SubResources.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            for (int i = 0; i < subresources.Count; i++)
            {
                sb.Append(i == 0 ? '?' : '&').Append(subresources[i]);
                string value = query[subresources[i]];
                if (value.Length > 0) sb.Append('=').Append(value);
            }

            using (HMACSHA1 hmac = new HMACSHA1(Encoding.UTF8.GetBytes(secret)))
            {
                return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())));
            }
        }

        #endregion

        #region Private-Methods

        private static string Header(IDictionary<string, string> headers, string name)
        {
            foreach (KeyValuePair<string, string> header in headers)
            {
                if (String.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)) return header.Value.Trim();
            }

            return String.Empty;
        }

        private static SigV2PresignResult Fail(SigV2PresignResult result, int status, string code, string message)
        {
            result.StatusCode = status;
            result.ErrorCode = code;
            result.Message = message;
            return result;
        }

        #endregion
    }
}
