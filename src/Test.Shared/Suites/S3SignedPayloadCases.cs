namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using Touchstone.Core;

    /// <summary>
    /// Signed payloads (<c>x-amz-content-sha256</c> a hex SHA-256) on S3Server 8.5.1, which verifies the hash as the body
    /// streams instead of reading the body into one array (S3_IMPROVEMENTS_PLAN.md L4, S3Server 8.5.0 and 8.5.1). On a node
    /// with <c>S3.AllowAnonymous</c> false (part of <see cref="S3ProtocolSuite"/>, so Durable and Memory): a correctly
    /// hashed body is stored; a body that does not match its hash is <c>400 XAmzContentSHA256Mismatch</c> and stores
    /// nothing (a new key, an overwrite, an UploadPart, a document body checked with <c>Content-MD5</c>); a body cut short
    /// of its <c>Content-Length</c> stores nothing; a signed payload over 2 GiB streams and is stored (a long case, run
    /// with <c>PEPPERX_TEST_LARGE=1</c>, Durable only); and a header-signed request without <c>x-amz-content-sha256</c> over the array
    /// limit is still <c>400 EntityTooLarge</c>. <see cref="ExpectMismatchStoresNothingAsync"/> is shared with Warden's
    /// case (<c>WardenS3EndToEnd.SignedPayloadHash</c>).
    /// </summary>
    public static class S3SignedPayloadCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string AccessKey = "payload-access";
        private const string SecretKey = "payload-secret-key";
        private const string Region = "us-west-1";
        private const string LargeSkip = "Long case: set PEPPERX_TEST_LARGE=1 to store a signed payload over 2 GiB";

        #endregion

        #region Public-Members

        /// <summary>
        /// Cases skipped on the Memory target, with the reason.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>
        {
            { "SignedPayloadOver2GiB", "Memory mode holds every object in RAM; the over-2-GiB signed payload runs against a Durable node" }
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// The cases against a node, for <see cref="S3ProtocolSuite"/>.
        /// </summary>
        /// <returns>Test cases.</returns>
        public static List<TestCaseDescriptor> Build()
        {
            bool large = Environment.GetEnvironmentVariable("PEPPERX_TEST_LARGE") == "1";
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "SignedPayloadHashMismatch", "L4 (S3Server 8.5.1): with S3.AllowAnonymous false, a PutObject or UploadPart whose x-amz-content-sha256 is a hex digest is stored when the body matches, and is 400 XAmzContentSHA256Mismatch storing nothing when it does not: a new key (small and 3 MiB), an overwrite (the old object stays), an UploadPart (ListParts shows no part), and a PutObjectTagging body checked with Content-MD5 (the tags stay); a body cut short of its Content-Length stores nothing", ct => MismatchAsync(ct)),
                new TestCaseDescriptor(SuiteId, "UnhashedPayloadOverArrayLimit", "S26 finding, narrowed by L4: with S3.AllowAnonymous false, a header-signed PutObject without x-amz-content-sha256 (signed over the body's hash, which S3Server reads into one array) declaring 3 GiB is 400 EntityTooLarge with ProposedSize and MaxSizeAllowed and stores nothing; with a hex x-amz-content-sha256 the same declared size is no longer refused for its size (S3Server 8.5.1 streams it), so a forged signature is 403", ct => UnhashedOverArrayLimitAsync(ct)),
                new TestCaseDescriptor(SuiteId, "SignedPayloadOver2GiB", "L4 (S3Server 8.5.1): with S3.AllowAnonymous false, a PutObject of 2 GiB + 1 MiB whose x-amz-content-sha256 is its hex digest streams, is stored, and reads back with the same size and SHA-256; the same body with a wrong digest stores nothing", ct => Over2GiBAsync(ct), skipReason: large ? null : LargeSkip)
            };
        }

        /// <summary>
        /// Against a node or Warden whose signatures use <paramref name="accessKey"/> and <paramref name="secretKey"/>: a
        /// correctly hashed PutObject (3 MiB, streamed past any in-memory limit) is stored; a wrong hash is
        /// <c>400 XAmzContentSHA256Mismatch</c> and stores nothing for a new key (small and 3 MiB), an overwrite, and an
        /// UploadPart.
        /// </summary>
        /// <param name="url">S3 endpoint.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="region">Signing region.</param>
        /// <param name="s3">A client for the same endpoint, used to check what was stored.</param>
        /// <param name="bucket">An existing bucket.</param>
        /// <param name="label">Where the requests go, for messages.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task ExpectMismatchStoresNothingAsync(string url, string accessKey, string secretKey, string region, AmazonS3Client s3, string bucket, string label, CancellationToken ct)
        {
            using (HttpClient http = new HttpClient())
            {
                byte[] payload = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 17);
                byte[] other = RandomNumberGenerator.GetBytes(payload.Length);
                byte[] small = Encoding.ASCII.GetBytes("ten bytes!");

                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url, bucket + "/good.bin", null, payload, Hash(payload), accessKey, secretKey, region, null, ct).ConfigureAwait(false))
                {
                    await ExpectStatusAsync(put, 200, label + ": a 3 MiB body matching its x-amz-content-sha256", ct).ConfigureAwait(false);
                }

                await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "good.bin", payload, ct).ConfigureAwait(false);

                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url, bucket + "/bad.bin", null, payload, Hash(other), accessKey, secretKey, region, null, ct).ConfigureAwait(false))
                {
                    await ExpectMismatchAsync(put, label + ": a 3 MiB body with another body's hash", ct).ConfigureAwait(false);
                }

                await ExpectMissingAsync(s3, bucket, "bad.bin", label, ct).ConfigureAwait(false);

                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url, bucket + "/small.bin", null, small, Hash(Encoding.ASCII.GetBytes("other")), accessKey, secretKey, region, null, ct).ConfigureAwait(false))
                {
                    await ExpectMismatchAsync(put, label + ": a 10-byte body with another body's hash", ct).ConfigureAwait(false);
                }

                await ExpectMissingAsync(s3, bucket, "small.bin", label, ct).ConfigureAwait(false);

                // An overwrite with a mismatched body leaves the object as it was.
                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url, bucket + "/good.bin", null, other, Hash(payload), accessKey, secretKey, region, null, ct).ConfigureAwait(false))
                {
                    await ExpectMismatchAsync(put, label + ": an overwrite with a mismatched body", ct).ConfigureAwait(false);
                }

                await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "good.bin", payload, ct).ConfigureAwait(false);

                // An UploadPart with a mismatched body adds no part.
                InitiateMultipartUploadResponse created = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp.bin" }, ct).ConfigureAwait(false);
                string query = "partNumber=1&uploadId=" + Uri.EscapeDataString(created.UploadId);
                using (HttpResponseMessage part = await SendAsync(http, HttpMethod.Put, url, bucket + "/mp.bin", query, payload, Hash(other), accessKey, secretKey, region, null, ct).ConfigureAwait(false))
                {
                    await ExpectMismatchAsync(part, label + ": an UploadPart with a mismatched body", ct).ConfigureAwait(false);
                }

                ListPartsResponse parts = await s3.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "mp.bin", UploadId = created.UploadId }, ct).ConfigureAwait(false);
                Check.Equal(0, parts.Parts?.Count ?? 0, label + ": the refused UploadPart added no part");
                using (HttpResponseMessage part = await SendAsync(http, HttpMethod.Put, url, bucket + "/mp.bin", query, payload, Hash(payload), accessKey, secretKey, region, null, ct).ConfigureAwait(false))
                {
                    await ExpectStatusAsync(part, 200, label + ": an UploadPart matching its hash", ct).ConfigureAwait(false);
                }

                await s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = "mp.bin", UploadId = created.UploadId }, ct).ConfigureAwait(false);
                await s3.DeleteObjectAsync(bucket, "good.bin", ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Send a request signed with Signature Version 4 whose <c>x-amz-content-sha256</c> is <paramref name="signedHash"/>,
        /// with <paramref name="body"/> as its body (sent with <c>Content-Length</c>).
        /// </summary>
        /// <param name="http">Client.</param>
        /// <param name="method">Method.</param>
        /// <param name="url">S3 endpoint.</param>
        /// <param name="path">Bucket and key.</param>
        /// <param name="query">Query, or null.</param>
        /// <param name="body">Body.</param>
        /// <param name="signedHash">The hash to sign and send.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="region">Region.</param>
        /// <param name="extra">Further headers to sign and send, or null.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The response.</returns>
        public static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, string path, string? query, byte[] body, string signedHash, string accessKey, string secretKey, string region, Dictionary<string, string>? extra, CancellationToken ct)
        {
            Uri target = new Uri(url.TrimEnd('/') + "/" + path + (query != null ? "?" + query : ""));
            Dictionary<string, string> headers = S3RawSigner.SignHeaders(method.Method, target, signedHash, extra, accessKey, secretKey, region, DateTime.UtcNow);
            using (HttpRequestMessage request = new HttpRequestMessage(method, target))
            {
                request.Content = new ByteArrayContent(body);
                foreach (KeyValuePair<string, string> header in headers)
                {
                    if (String.Equals(header.Key, "Content-MD5", StringComparison.OrdinalIgnoreCase)) request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    else request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Lowercase hex SHA-256.
        /// </summary>
        /// <param name="data">Data.</param>
        /// <returns>The digest.</returns>
        public static string Hash(byte[] data)
        {
            return Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        }

        #endregion

        #region Private-Methods

        private static async Task MismatchAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await StartAsync(ct).ConfigureAwait(false))
            using (AmazonS3Client s3 = S3UploadModeCases.DefaultClient(server.S3ServiceUrl!, AccessKey, SecretKey))
            using (HttpClient http = new HttpClient())
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                await ExpectMismatchStoresNothingAsync(server.S3ServiceUrl!, AccessKey, SecretKey, Region, s3, bucket, "node", ct).ConfigureAwait(false);

                // A document body read whole to check its Content-MD5 is verified against its hash first.
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "doc.txt", ContentBody = "doc" }, ct).ConfigureAwait(false);
                byte[] tagging = Encoding.UTF8.GetBytes("<Tagging><TagSet><Tag><Key>k</Key><Value>v</Value></Tag></TagSet></Tagging>");
                byte[] otherTagging = Encoding.UTF8.GetBytes("<Tagging><TagSet><Tag><Key>k</Key><Value>x</Value></Tag></TagSet></Tagging>");
                Dictionary<string, string> md5 = new Dictionary<string, string> { { "Content-MD5", Convert.ToBase64String(MD5.HashData(tagging)) } };
                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, server.S3ServiceUrl!, bucket + "/doc.txt", "tagging", tagging, Hash(tagging), AccessKey, SecretKey, Region, md5, ct).ConfigureAwait(false))
                {
                    await ExpectStatusAsync(put, 200, "PutObjectTagging with Content-MD5 and a matching x-amz-content-sha256", ct).ConfigureAwait(false);
                }

                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, server.S3ServiceUrl!, bucket + "/doc.txt", "tagging", tagging, Hash(otherTagging), AccessKey, SecretKey, Region, md5, ct).ConfigureAwait(false))
                {
                    await ExpectMismatchAsync(put, "PutObjectTagging with Content-MD5 and another body's x-amz-content-sha256", ct).ConfigureAwait(false);
                }

                GetObjectTaggingResponse tags = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "doc.txt" }, ct).ConfigureAwait(false);
                Check.Equal(1, tags.Tagging.Count, "one tag");
                Check.Equal("v", tags.Tagging[0].Value, "the refused PutObjectTagging changed nothing");

                // A body cut short of its Content-Length (the client stops sending and closes): nothing is stored.
                Uri endpoint = new Uri(server.S3ServiceUrl!);
                byte[] whole = RandomNumberGenerator.GetBytes(256 * 1024);
                string answer = await TruncatedPutAsync(endpoint, bucket, "cut.bin", whole, 100 * 1024, ct).ConfigureAwait(false);
                Check.False(answer.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "a body cut short is not stored: " + FirstLine(answer));
                await ExpectMissingAsync(s3, bucket, "cut.bin", "node", ct).ConfigureAwait(false);

                await s3.DeleteObjectAsync(bucket, "doc.txt", ct).ConfigureAwait(false);
                await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
            }
        }

        private static async Task UnhashedOverArrayLimitAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await StartAsync(ct).ConfigureAwait(false))
            using (AmazonS3Client s3 = S3UploadModeCases.DefaultClient(server.S3ServiceUrl!, AccessKey, SecretKey))
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                Uri endpoint = new Uri(server.S3ServiceUrl!);
                long declared = 3L * 1024 * 1024 * 1024;

                // The client declares 3 GiB, sends a little, and closes its side: the node answers from the headers alone.
                string unhashed = await RawPutAsync(endpoint, bucket, "big.bin", declared, null, ct).ConfigureAwait(false);
                Check.True(unhashed.StartsWith("HTTP/1.1 400", StringComparison.Ordinal), "a body signed without x-amz-content-sha256 over the array limit: 400, got " + FirstLine(unhashed));
                Check.True(unhashed.Contains("<Code>EntityTooLarge</Code>", StringComparison.Ordinal), "EntityTooLarge, got " + unhashed);
                Check.True(unhashed.Contains("<ProposedSize>" + declared + "</ProposedSize>", StringComparison.Ordinal), "ProposedSize is the declared length");
                Check.True(unhashed.Contains("<MaxSizeAllowed>" + Array.MaxLength + "</MaxSizeAllowed>", StringComparison.Ordinal), "MaxSizeAllowed is the array limit");

                // A hex x-amz-content-sha256 at the same size passes this check (the forged signature is what refuses it).
                string hashed = await RawPutAsync(endpoint, bucket, "big.bin", declared, new string('a', 64), ct).ConfigureAwait(false);
                Check.False(hashed.Contains("<Code>EntityTooLarge</Code>", StringComparison.Ordinal), "a signed payload hash is not refused for its size, got " + FirstLine(hashed));
                Check.True(hashed.StartsWith("HTTP/1.1 403", StringComparison.Ordinal), "a forged signature: 403, got " + FirstLine(hashed));

                await ExpectMissingAsync(s3, bucket, "big.bin", "node", ct).ConfigureAwait(false);
                await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
            }
        }

        private static async Task Over2GiBAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await StartAsync(ct).ConfigureAwait(false))
            using (AmazonS3Client s3 = S3UploadModeCases.DefaultClient(server.S3ServiceUrl!, AccessKey, SecretKey))
            using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                long length = 2L * 1024 * 1024 * 1024 + 1024 * 1024;
                string hash = PatternHash(length);

                foreach ((string key, string signed, int status) in new (string, string, int)[] { ("wrong.bin", new string('0', 64), 400), ("big.bin", hash, 200) })
                {
                    Uri target = new Uri(server.S3ServiceUrl!.TrimEnd('/') + "/" + bucket + "/" + key);
                    Dictionary<string, string> headers = S3RawSigner.SignHeaders("PUT", target, signed, null, AccessKey, SecretKey, Region, DateTime.UtcNow);
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, target))
                    {
                        request.Content = new PatternContent(length);
                        foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                        {
                            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(status, (int)response.StatusCode, key + ": a " + length + "-byte signed payload: " + text);
                            if (status == 400) Check.True(text.Contains("<Code>XAmzContentSHA256Mismatch</Code>", StringComparison.Ordinal), "XAmzContentSHA256Mismatch: " + text);
                        }
                    }
                }

                await ExpectMissingAsync(s3, bucket, "wrong.bin", "node", ct).ConfigureAwait(false);
                GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(bucket, "big.bin", ct).ConfigureAwait(false);
                Check.Equal(length, head.ContentLength, "the stored size");
                using (GetObjectResponse read = await s3.GetObjectAsync(bucket, "big.bin", ct).ConfigureAwait(false))
                using (IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    byte[] buffer = new byte[1024 * 1024];
                    int n;
                    while ((n = await read.ResponseStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0) sha.AppendData(buffer, 0, n);
                    Check.Equal(hash, Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant(), "the stored bytes");
                }

                await s3.DeleteObjectAsync(bucket, "big.bin", ct).ConfigureAwait(false);
                await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
            }
        }

        private static async Task<RestTestServer> StartAsync(CancellationToken ct)
        {
            return await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
                s.S3.MultipartMinPartBytes = 0;
            }, ct).ConfigureAwait(false);
        }

        private static async Task ExpectStatusAsync(HttpResponseMessage response, int status, string label, CancellationToken ct)
        {
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Check.Equal(status, (int)response.StatusCode, label + ": " + body);
        }

        private static Task ExpectMismatchAsync(HttpResponseMessage response, string label, CancellationToken ct)
        {
            return S3UploadModeCases.ExpectErrorAsync(response, 400, "XAmzContentSHA256Mismatch", label, ct);
        }

        private static async Task ExpectMissingAsync(AmazonS3Client s3, string bucket, string key, string label, CancellationToken ct)
        {
            try
            {
                await s3.GetObjectMetadataAsync(bucket, key, ct).ConfigureAwait(false);
                throw new InvalidOperationException(label + ": a refused upload stored " + key);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(404, (int)ex.StatusCode, label + ": nothing stored at " + key);
            }
        }

        private static async Task<string> RawPutAsync(Uri endpoint, string bucket, string key, long contentLength, string? contentSha256, CancellationToken ct)
        {
            string date = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string signedHeaders = contentSha256 != null ? "host;x-amz-content-sha256;x-amz-date" : "host;x-amz-date";
            string head = "PUT /" + bucket + "/" + key + " HTTP/1.1\r\n"
                + "Host: " + endpoint.Authority + "\r\n"
                + "x-amz-date: " + date + "\r\n"
                + (contentSha256 != null ? "x-amz-content-sha256: " + contentSha256 + "\r\n" : "")
                + "Authorization: AWS4-HMAC-SHA256 Credential=" + AccessKey + "/" + date.Substring(0, 8) + "/" + Region + "/s3/aws4_request, SignedHeaders=" + signedHeaders + ", Signature=" + new string('0', 64) + "\r\n"
                + "Content-Length: " + contentLength.ToString(CultureInfo.InvariantCulture) + "\r\n"
                + "Connection: close\r\n\r\n";
            return await RawExchangeAsync(endpoint, Encoding.ASCII.GetBytes(head), new byte[4096], ct).ConfigureAwait(false);
        }

        private static async Task<string> TruncatedPutAsync(Uri endpoint, string bucket, string key, byte[] whole, int sent, CancellationToken ct)
        {
            Uri target = new Uri(endpoint.GetLeftPart(UriPartial.Authority) + "/" + bucket + "/" + key);
            Dictionary<string, string> headers = S3RawSigner.SignHeaders("PUT", target, Hash(whole), null, AccessKey, SecretKey, Region, DateTime.UtcNow);
            StringBuilder head = new StringBuilder();
            head.Append("PUT /").Append(bucket).Append('/').Append(key).Append(" HTTP/1.1\r\n");
            head.Append("Host: ").Append(endpoint.Authority).Append("\r\n");
            foreach (KeyValuePair<string, string> header in headers) head.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
            head.Append("Content-Length: ").Append(whole.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            head.Append("Connection: close\r\n\r\n");
            return await RawExchangeAsync(endpoint, Encoding.ASCII.GetBytes(head.ToString()), whole.AsSpan(0, sent).ToArray(), ct).ConfigureAwait(false);
        }

        private static async Task<string> RawExchangeAsync(Uri endpoint, byte[] head, byte[] body, CancellationToken ct)
        {
            using (System.Net.Sockets.TcpClient tcp = new System.Net.Sockets.TcpClient())
            {
                await tcp.ConnectAsync(endpoint.Host, endpoint.Port, ct).ConfigureAwait(false);
                using (System.Net.Sockets.NetworkStream stream = tcp.GetStream())
                {
                    await stream.WriteAsync(head, ct).ConfigureAwait(false);
                    await stream.WriteAsync(body, ct).ConfigureAwait(false);
                    tcp.Client.Shutdown(System.Net.Sockets.SocketShutdown.Send);
                    using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    using (MemoryStream response = new MemoryStream())
                    {
                        limit.CancelAfter(TimeSpan.FromSeconds(30));
                        try
                        {
                            await stream.CopyToAsync(response, limit.Token).ConfigureAwait(false);
                        }
                        catch (IOException)
                        {
                            // The node may reset after answering; what arrived is the answer.
                        }
                        catch (OperationCanceledException)
                        {
                            // No answer within the limit.
                        }

                        return Encoding.UTF8.GetString(response.ToArray());
                    }
                }
            }
        }

        private static string FirstLine(string text)
        {
            int end = text.IndexOf('\r');
            return end < 0 ? text : text.Substring(0, end);
        }

        /// <summary>
        /// The SHA-256 of <see cref="PatternContent"/> of a length, computed the same way it is sent.
        /// </summary>
        private static string PatternHash(long length)
        {
            using (IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] block = PatternContent.Block();
                long left = length;
                while (left > 0)
                {
                    int n = (int)Math.Min(block.Length, left);
                    sha.AppendData(block, 0, n);
                    left -= n;
                }

                return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            }
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// A body of a given length made of one repeated 1 MiB block, generated as it is sent.
        /// </summary>
        private sealed class PatternContent : HttpContent
        {
            private readonly long _Length;

            internal PatternContent(long length)
            {
                _Length = length;
                Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            }

            internal static byte[] Block()
            {
                byte[] block = new byte[1024 * 1024];
                for (int i = 0; i < block.Length; i++) block[i] = (byte)((i * 31 + (i >> 10)) & 0xFF);
                return block;
            }

            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            {
                byte[] block = Block();
                long left = _Length;
                while (left > 0)
                {
                    int n = (int)Math.Min(block.Length, left);
                    await stream.WriteAsync(block.AsMemory(0, n)).ConfigureAwait(false);
                    left -= n;
                }
            }

            protected override bool TryComputeLength(out long length)
            {
                length = _Length;
                return true;
            }
        }

        #endregion
    }
}
