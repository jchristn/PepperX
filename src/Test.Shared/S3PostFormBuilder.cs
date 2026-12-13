namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Builds browser-based POST upload forms for tests (S20): a policy document, its Signature Version 4 or Version 2
    /// signature (computed here, independently of PepperX's code), and the <c>multipart/form-data</c> body, with the
    /// fields in the order given and the file last, as a browser sends it. Not thread safe; build one per request.
    /// </summary>
    public sealed class S3PostFormBuilder
    {
        #region Public-Members

        /// <summary>Form fields, in order. Never null.</summary>
        public List<KeyValuePair<string, string>> Fields { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>File content. Never null.</summary>
        public byte[] File { get; set; } = Array.Empty<byte>();

        /// <summary>The file part's filename, or null for none.</summary>
        public string? FileName { get; set; } = "upload.bin";

        /// <summary>Fields to send after the file part (Amazon S3 ignores them). Never null.</summary>
        public List<KeyValuePair<string, string>> After { get; } = new List<KeyValuePair<string, string>>();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a field.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="value">Value.</param>
        /// <returns>This builder.</returns>
        public S3PostFormBuilder Add(string name, string value)
        {
            Fields.Add(new KeyValuePair<string, string>(name, value));
            return this;
        }

        /// <summary>
        /// A base64 policy document.
        /// </summary>
        /// <param name="expirationUtc">Expiration.</param>
        /// <param name="conditions">Conditions as JSON texts (<c>{"bucket":"b"}</c>, <c>["starts-with","$key","a/"]</c>).</param>
        /// <returns>The policy field's value.</returns>
        public static string Policy(DateTime expirationUtc, params string[] conditions)
        {
            string json = "{\"expiration\":\"" + expirationUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) + "\",\"conditions\":[" + String.Join(",", conditions) + "]}";
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        }

        /// <summary>
        /// Add the policy and the Signature Version 4 fields for it (<c>x-amz-algorithm</c>, <c>x-amz-credential</c>,
        /// <c>x-amz-date</c>, <c>policy</c>, <c>x-amz-signature</c>). The policy should name the first three in its
        /// conditions, as the SDKs' presigned POSTs do (see <see cref="SigV4Conditions"/>).
        /// </summary>
        /// <param name="policy">Base64 policy.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="region">Region.</param>
        /// <param name="whenUtc">Signing time.</param>
        /// <returns>This builder.</returns>
        public S3PostFormBuilder SignV4(string policy, string accessKey, string secretKey, string region, DateTime whenUtc)
        {
            string date = whenUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            Add("x-amz-algorithm", "AWS4-HMAC-SHA256");
            Add("x-amz-credential", Credential(accessKey, region, whenUtc));
            Add("x-amz-date", whenUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
            Add("policy", policy);
            byte[] key = Hmac(Encoding.UTF8.GetBytes("AWS4" + secretKey), date);
            key = Hmac(key, region);
            key = Hmac(key, "s3");
            key = Hmac(key, "aws4_request");
            Add("x-amz-signature", Convert.ToHexString(Hmac(key, policy)).ToLowerInvariant());
            return this;
        }

        /// <summary>
        /// Add the policy and the Signature Version 2 fields for it (<c>AWSAccessKeyId</c>, <c>policy</c>,
        /// <c>signature</c>).
        /// </summary>
        /// <param name="policy">Base64 policy.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <returns>This builder.</returns>
        public S3PostFormBuilder SignV2(string policy, string accessKey, string secretKey)
        {
            Add("AWSAccessKeyId", accessKey);
            Add("policy", policy);
            Add("signature", Convert.ToBase64String(HMACSHA1.HashData(Encoding.UTF8.GetBytes(secretKey), Encoding.UTF8.GetBytes(policy))));
            return this;
        }

        /// <summary>
        /// The <c>x-amz-credential</c> value.
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <param name="region">Region.</param>
        /// <param name="whenUtc">Signing time.</param>
        /// <returns>Credential.</returns>
        public static string Credential(string accessKey, string region, DateTime whenUtc)
        {
            return accessKey + "/" + whenUtc.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "/" + region + "/s3/aws4_request";
        }

        /// <summary>
        /// The conditions a Signature Version 4 form's own fields need.
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <param name="region">Region.</param>
        /// <param name="whenUtc">Signing time.</param>
        /// <returns>Three condition texts.</returns>
        public static string[] SigV4Conditions(string accessKey, string region, DateTime whenUtc)
        {
            return new string[]
            {
                "{\"x-amz-algorithm\":\"AWS4-HMAC-SHA256\"}",
                "{\"x-amz-credential\":\"" + Credential(accessKey, region, whenUtc) + "\"}",
                "{\"x-amz-date\":\"" + whenUtc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "\"}"
            };
        }

        /// <summary>
        /// The <c>multipart/form-data</c> body.
        /// </summary>
        /// <param name="boundary">Boundary.</param>
        /// <returns>Body bytes.</returns>
        public byte[] Body(string boundary)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                foreach (KeyValuePair<string, string> field in Fields) WriteField(ms, boundary, field.Key, field.Value);
                Write(ms, "--" + boundary + "\r\nContent-Disposition: form-data; name=\"file\"" + (FileName == null ? String.Empty : "; filename=\"" + FileName + "\"") + "\r\nContent-Type: application/octet-stream\r\n\r\n");
                ms.Write(File, 0, File.Length);
                Write(ms, "\r\n");
                foreach (KeyValuePair<string, string> field in After) WriteField(ms, boundary, field.Key, field.Value);
                Write(ms, "--" + boundary + "--\r\n");
                return ms.ToArray();
            }
        }

        /// <summary>
        /// The request content.
        /// </summary>
        /// <returns>Content with a <c>multipart/form-data</c> type and its boundary.</returns>
        public HttpContent Content()
        {
            string boundary = "----PepperXFormBoundary" + Guid.NewGuid().ToString("N");
            ByteArrayContent content = new ByteArrayContent(Body(boundary));
            content.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=" + boundary);
            return content;
        }

        /// <summary>
        /// POST the form to a bucket URL.
        /// </summary>
        /// <param name="http">Client (with redirects off to see a 303).</param>
        /// <param name="bucketUrl">Bucket URL, path-style or virtual-hosted.</param>
        /// <param name="origin">An <c>Origin</c> header to send, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The response.</returns>
        public async Task<HttpResponseMessage> PostAsync(HttpClient http, string bucketUrl, string? origin, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, bucketUrl))
            {
                request.Content = Content();
                if (origin != null) request.Headers.TryAddWithoutValidation("Origin", origin);
                return await http.SendAsync(request, token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private static void WriteField(MemoryStream ms, string boundary, string name, string value)
        {
            Write(ms, "--" + boundary + "\r\nContent-Disposition: form-data; name=\"" + name + "\"\r\n\r\n" + value + "\r\n");
        }

        private static void Write(MemoryStream ms, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            ms.Write(bytes, 0, bytes.Length);
        }

        private static byte[] Hmac(byte[] key, string data)
        {
            return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));
        }

        #endregion
    }
}
