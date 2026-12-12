namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.S3;
    using Test.Shared.Suites.Warden;
    using Touchstone.Core;

    /// <summary>
    /// The upload modes current SDKs use (S05 in <c>S3_IMPROVEMENTS_PLAN.md</c>) on a node: each
    /// <c>x-amz-content-sha256</c> streaming mode stores the decoded bytes, with <c>S3.AllowAnonymous</c> true and false;
    /// a body whose decoded length is not its <c>x-amz-decoded-content-length</c> is <c>400 IncompleteBody</c>; Signature
    /// Version 4A is <c>501</c>; and nothing refused is stored. AWSSDK.S3 runs at its default checksum settings. Part of
    /// <see cref="S3ProtocolSuite"/>, so it runs in Durable and Memory mode.
    /// </summary>
    public static class S3UploadModeCases
    {
        private const string SuiteId = "S3Protocol";
        private const string AccessKey = "modes-access";
        private const string SecretKey = "modes-secret-key";

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Test cases.</returns>
        public static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "UploadModesAnonymous", "With S3.AllowAnonymous true, every STREAMING mode stores the decoded bytes; a wrong decoded length, SigV4a, and an unknown mode are refused and store nothing", ct => AnonymousAsync(ct)),
                new TestCaseDescriptor(SuiteId, "UploadModesAuthenticated", "With S3.AllowAnonymous false, STREAMING-UNSIGNED-PAYLOAD-TRAILER is verified (PutObject and UploadPart), a wrong signature or key is 403, and AWSSDK.S3 at its defaults uploads byte for byte", ct => AuthenticatedAsync(ct))
            };
        }

        #region Cases

        private static async Task AnonymousAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string bucket = DbTest.NewContainerName();
            string url = server.S3ServiceUrl!;
            byte[] payload = RandomNumberGenerator.GetBytes(70000);
            string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, payload);
            string chunkSignature = ";chunk-signature=" + new string('a', 64);

            using (HttpClient http = new HttpClient())
            {
                await ExpectStatusAsync(http, HttpMethod.Put, url + "/" + bucket, 200, "bucket created", ct).ConfigureAwait(false);

                // The three streaming modes, each stored as the decoded bytes.
                byte[] signedBody = Frame(payload, 8192, chunkSignature, null);
                byte[] signedTrailerBody = Frame(payload, 8192, chunkSignature, "x-amz-checksum-crc32:" + crc + "\r\nx-amz-trailer-signature:" + new string('b', 64) + "\r\n\r\n");
                byte[] unsignedTrailerBody = Frame(payload, 8192, null, "x-amz-checksum-crc32:" + crc + "\r\n\r\n");
                await PutAndReadAsync(http, url, bucket, "signed", SigV4.StreamingPayload, signedBody, payload, false, ct).ConfigureAwait(false);
                await PutAndReadAsync(http, url, bucket, "signed-trailer", SigV4.StreamingPayloadTrailer, signedTrailerBody, payload, true, ct).ConfigureAwait(false);
                await PutAndReadAsync(http, url, bucket, "unsigned-trailer", SigV4.StreamingUnsignedPayloadTrailer, unsignedTrailerBody, payload, true, ct).ConfigureAwait(false);

                // A decoded length other than the declared one, either way, and a malformed declaration.
                using (HttpResponseMessage longer = await PutRawAsync(http, url + "/" + bucket + "/refused", SigV4.StreamingUnsignedPayloadTrailer, unsignedTrailerBody, (payload.Length + 1).ToString(), true, ct).ConfigureAwait(false))
                {
                    await ExpectErrorAsync(longer, 400, "IncompleteBody", "declared one byte more than the body", ct).ConfigureAwait(false);
                }

                using (HttpResponseMessage shorter = await PutRawAsync(http, url + "/" + bucket + "/refused", SigV4.StreamingUnsignedPayloadTrailer, unsignedTrailerBody, (payload.Length - 1).ToString(), true, ct).ConfigureAwait(false))
                {
                    await ExpectErrorAsync(shorter, 400, "IncompleteBody", "declared one byte less than the body", ct).ConfigureAwait(false);
                }

                using (HttpResponseMessage overwrite = await PutRawAsync(http, url + "/" + bucket + "/signed", SigV4.StreamingPayload, signedBody, "1", false, ct).ConfigureAwait(false))
                {
                    await ExpectErrorAsync(overwrite, 400, "IncompleteBody", "a refused overwrite", ct).ConfigureAwait(false);
                }

                Check.True((await ReadAsync(http, url + "/" + bucket + "/signed", ct).ConfigureAwait(false)).AsSpan().SequenceEqual(payload), "a refused overwrite changes nothing");

                using (HttpResponseMessage malformed = await PutRawAsync(http, url + "/" + bucket + "/refused", SigV4.StreamingUnsignedPayloadTrailer, unsignedTrailerBody, "seventy", true, ct).ConfigureAwait(false))
                {
                    await ExpectErrorAsync(malformed, 400, "InvalidArgument", "x-amz-decoded-content-length that is not a number", ct).ConfigureAwait(false);
                }

                // Signature Version 4A and a STREAMING- value Amazon S3 does not define.
                using (HttpResponseMessage sigV4a = await PutRawAsync(http, url + "/" + bucket + "/refused", S3PayloadMode.StreamingEcdsaPayloadTrailer, unsignedTrailerBody, payload.Length.ToString(), true, ct).ConfigureAwait(false))
                {
                    await ExpectErrorAsync(sigV4a, 501, "NotImplemented", "SigV4a streaming", ct).ConfigureAwait(false);
                }

                using (HttpResponseMessage unknown = await PutRawAsync(http, url + "/" + bucket + "/refused", "STREAMING-SOMETHING-ELSE", unsignedTrailerBody, payload.Length.ToString(), true, ct).ConfigureAwait(false))
                {
                    await ExpectErrorAsync(unknown, 400, "InvalidArgument", "an unknown STREAMING- value", ct).ConfigureAwait(false);
                }

                // A broken trailer.
                byte[] badTrailer = Frame(payload, 8192, null, "not a field\r\n\r\n");
                using (HttpResponseMessage broken = await PutRawAsync(http, url + "/" + bucket + "/refused", SigV4.StreamingUnsignedPayloadTrailer, badTrailer, payload.Length.ToString(), true, ct).ConfigureAwait(false))
                {
                    await ExpectErrorAsync(broken, 400, "InvalidArgument", "a trailer line that is not a field", ct).ConfigureAwait(false);
                }

                await ExpectStatusAsync(http, HttpMethod.Get, url + "/" + bucket + "/refused", 404, "no refused upload stored anything", ct).ConfigureAwait(false);

                foreach (string key in new string[] { "signed", "signed-trailer", "unsigned-trailer" })
                {
                    await ExpectStatusAsync(http, HttpMethod.Delete, url + "/" + bucket + "/" + key, 204, "delete " + key, ct).ConfigureAwait(false);
                }

                await ExpectStatusAsync(http, HttpMethod.Delete, url + "/" + bucket, 204, "bucket deleted", ct).ConfigureAwait(false);
            }

            // AWSSDK.S3 at its defaults over HTTP: STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER with a CRC32 trailer.
            using (AmazonS3Client s3 = DefaultClient(url, "anything", "anything"))
            {
                await SdkRoundTripAsync(s3, DbTest.NewContainerName(), ct).ConfigureAwait(false);
            }
        }

        private static async Task AuthenticatedAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
                s.S3.MultipartMinPartBytes = 0;
            }, ct).ConfigureAwait(false))
            {
                string url = server.S3ServiceUrl!;
                int port = new Uri(url).Port;
                string bucket = DbTest.NewContainerName();
                byte[] payload = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 11);
                string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, payload);
                byte[] framed = Frame(payload, 65536, null, "x-amz-checksum-crc64nvme:" + crc + "\r\n\r\n");

                // Refusals are sent with a small body: a server that refuses before reading the body closes the connection,
                // which a client still sending a large one sees as a send error.
                byte[] small = Encoding.UTF8.GetBytes("refused upload");
                byte[] smallFramed = Frame(small, 8, null, "x-amz-checksum-crc64nvme:" + S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc64Nvme, small) + "\r\n\r\n");

                using (AmazonS3Client s3 = DefaultClient(url, AccessKey, SecretKey))
                {
                    await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                }

                using (HttpClient http = new HttpClient())
                {
                    // aws s3 cp at its defaults: STREAMING-UNSIGNED-PAYLOAD-TRAILER with a CRC64NVME trailer, signed in the
                    // Authorization header. S3Server 8.1.5 alone answered 403 SignatureDoesNotMatch.
                    using (HttpResponseMessage put = await SignedUnsignedTrailerAsync(http, port, "/" + bucket + "/cp.bin", "", framed, payload.Length, AccessKey, SecretKey, null, ct).ConfigureAwait(false))
                    {
                        string body = await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(200, (int)put.StatusCode, "signed STREAMING-UNSIGNED-PAYLOAD-TRAILER PutObject: " + body);
                        Check.Equal("\"" + Convert.ToHexString(MD5.HashData(payload)).ToLowerInvariant() + "\"", put.Headers.ETag?.Tag, "ETag is the MD5 of the decoded bytes");
                    }

                    using (AmazonS3Client s3 = DefaultClient(url, AccessKey, SecretKey))
                    {
                        await ExpectSdkBodyAsync(s3, bucket, "cp.bin", payload, ct).ConfigureAwait(false);
                    }

                    using (HttpResponseMessage wrongSecret = await SignedUnsignedTrailerAsync(http, port, "/" + bucket + "/refused", "", smallFramed, small.Length, AccessKey, "not-the-secret", null, ct).ConfigureAwait(false))
                    {
                        await ExpectErrorAsync(wrongSecret, 403, "SignatureDoesNotMatch", "wrong secret", ct).ConfigureAwait(false);
                    }

                    using (HttpResponseMessage wrongKey = await SignedUnsignedTrailerAsync(http, port, "/" + bucket + "/refused", "", smallFramed, small.Length, "someone-else", SecretKey, null, ct).ConfigureAwait(false))
                    {
                        await ExpectErrorAsync(wrongKey, 403, "AccessDenied", "unknown access key", ct).ConfigureAwait(false);
                    }

                    using (HttpResponseMessage tampered = await SignedUnsignedTrailerAsync(http, port, "/" + bucket + "/refused", "", smallFramed, small.Length, AccessKey, SecretKey, "x-amz-decoded-content-length", ct).ConfigureAwait(false))
                    {
                        await ExpectErrorAsync(tampered, 403, "SignatureDoesNotMatch", "a signed header changed after signing", ct).ConfigureAwait(false);
                    }

                    using (HttpResponseMessage mismatch = await SignedUnsignedTrailerAsync(http, port, "/" + bucket + "/refused", "", smallFramed, small.Length - 5, AccessKey, SecretKey, null, ct).ConfigureAwait(false))
                    {
                        await ExpectErrorAsync(mismatch, 400, "IncompleteBody", "a correctly signed but wrong decoded length", ct).ConfigureAwait(false);
                    }

                    using (HttpResponseMessage unsigned = await PutRawAsync(http, url + "/" + bucket + "/refused", SigV4.StreamingUnsignedPayloadTrailer, smallFramed, small.Length.ToString(), true, ct).ConfigureAwait(false))
                    {
                        await ExpectErrorAsync(unsigned, 403, "AccessDenied", "an unsigned STREAMING-UNSIGNED-PAYLOAD-TRAILER upload", ct).ConfigureAwait(false);
                    }

                    // UploadPart in the same mode, with the upload's query in the signature.
                    using (AmazonS3Client s3 = DefaultClient(url, AccessKey, SecretKey))
                    {
                        InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp.bin" }, ct).ConfigureAwait(false);
                        string query = "partNumber=1&uploadId=" + Uri.EscapeDataString(init.UploadId);
                        string etag;
                        using (HttpResponseMessage part = await SignedUnsignedTrailerAsync(http, port, "/" + bucket + "/mp.bin", query, framed, payload.Length, AccessKey, SecretKey, null, ct).ConfigureAwait(false))
                        {
                            string body = await part.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(200, (int)part.StatusCode, "signed STREAMING-UNSIGNED-PAYLOAD-TRAILER UploadPart: " + body);
                            etag = part.Headers.ETag?.Tag ?? String.Empty;
                        }

                        UploadPartResponse second = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp.bin", UploadId = init.UploadId, PartNumber = 2, InputStream = new MemoryStream(payload) }, ct).ConfigureAwait(false);
                        CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = "mp.bin", UploadId = init.UploadId };
                        complete.AddPartETags(new List<PartETag> { new PartETag(1, etag), new PartETag(2, second.ETag) });
                        await s3.CompleteMultipartUploadAsync(complete, ct).ConfigureAwait(false);
                        byte[] both = new byte[payload.Length * 2];
                        Buffer.BlockCopy(payload, 0, both, 0, payload.Length);
                        Buffer.BlockCopy(payload, 0, both, payload.Length, payload.Length);
                        await ExpectSdkBodyAsync(s3, bucket, "mp.bin", both, ct).ConfigureAwait(false);

                        try
                        {
                            await s3.GetObjectMetadataAsync(bucket, "refused", ct).ConfigureAwait(false);
                            throw new InvalidOperationException("a refused upload was stored");
                        }
                        catch (AmazonS3Exception ex)
                        {
                            Check.Equal(404, (int)ex.StatusCode, "no refused upload stored anything");
                        }

                        await s3.DeleteObjectAsync(bucket, "cp.bin", ct).ConfigureAwait(false);
                        await s3.DeleteObjectAsync(bucket, "mp.bin", ct).ConfigureAwait(false);
                        await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);

                        // AWSSDK.S3 at its defaults over HTTP, signed: STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER.
                        await SdkRoundTripAsync(s3, DbTest.NewContainerName(), ct).ConfigureAwait(false);
                    }
                }
            }
        }

        #endregion

        #region Helpers

        /// <summary>
        /// An AWSSDK.S3 client at its default checksum settings (<c>WHEN_SUPPORTED</c>), path style, over HTTP.
        /// </summary>
        /// <param name="url">S3 endpoint.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <returns>The client. The caller disposes it.</returns>
        internal static AmazonS3Client DefaultClient(string url, string accessKey, string secretKey)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = url,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1",
                MaxErrorRetry = 0
            };
            return new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config);
        }

        /// <summary>
        /// PutObject (small and multi-chunk) and a two-part multipart upload with the client's defaults, each read back
        /// byte for byte, then everything deleted.
        /// </summary>
        /// <param name="s3">Client.</param>
        /// <param name="bucket">A bucket name not in use.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task SdkRoundTripAsync(AmazonS3Client s3, string bucket, CancellationToken ct)
        {
            await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
            byte[] small = Encoding.UTF8.GetBytes("upload modes " + Guid.NewGuid().ToString("N"));
            byte[] large = RandomNumberGenerator.GetBytes(5 * 1024 * 1024 + 3);
            PutObjectResponse smallPut = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "small", InputStream = new MemoryStream(small) }, ct).ConfigureAwait(false);
            Check.Equal("\"" + Convert.ToHexString(MD5.HashData(small)).ToLowerInvariant() + "\"", smallPut.ETag, "small PutObject ETag");
            await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "large", InputStream = new MemoryStream(large) }, ct).ConfigureAwait(false);
            await ExpectSdkBodyAsync(s3, bucket, "small", small, ct).ConfigureAwait(false);
            await ExpectSdkBodyAsync(s3, bucket, "large", large, ct).ConfigureAwait(false);

            InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp" }, ct).ConfigureAwait(false);
            UploadPartResponse part1 = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(large) }, ct).ConfigureAwait(false);
            UploadPartResponse part2 = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId, PartNumber = 2, InputStream = new MemoryStream(small) }, ct).ConfigureAwait(false);
            CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId };
            complete.AddPartETags(new List<PartETag> { new PartETag(1, part1.ETag), new PartETag(2, part2.ETag) });
            await s3.CompleteMultipartUploadAsync(complete, ct).ConfigureAwait(false);
            byte[] both = new byte[large.Length + small.Length];
            Buffer.BlockCopy(large, 0, both, 0, large.Length);
            Buffer.BlockCopy(small, 0, both, large.Length, small.Length);
            await ExpectSdkBodyAsync(s3, bucket, "mp", both, ct).ConfigureAwait(false);

            foreach (string key in new string[] { "small", "large", "mp" })
            {
                await s3.DeleteObjectAsync(bucket, key, ct).ConfigureAwait(false);
            }

            await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Frame a payload as an <c>aws-chunked</c> body.
        /// </summary>
        /// <param name="payload">Payload.</param>
        /// <param name="chunkSize">Chunk size.</param>
        /// <param name="extension">Chunk extension (<c>;chunk-signature=...</c>), or null.</param>
        /// <param name="trailer">Everything after the terminal chunk line, or null for the empty line alone.</param>
        /// <returns>The framed body.</returns>
        internal static byte[] Frame(byte[] payload, int chunkSize, string? extension, string? trailer)
        {
            using (MemoryStream output = new MemoryStream())
            {
                int offset = 0;
                while (offset < payload.Length)
                {
                    int size = Math.Min(chunkSize, payload.Length - offset);
                    Ascii(output, size.ToString("x") + (extension ?? String.Empty) + "\r\n");
                    output.Write(payload, offset, size);
                    Ascii(output, "\r\n");
                    offset += size;
                }

                Ascii(output, "0" + (extension ?? String.Empty) + "\r\n");
                Ascii(output, trailer ?? "\r\n");
                return output.ToArray();
            }
        }

        /// <summary>
        /// Sign and send a <c>STREAMING-UNSIGNED-PAYLOAD-TRAILER</c> PUT as <c>aws s3 cp</c> does (every header signed,
        /// <c>Content-Encoding: aws-chunked</c>, a CRC64NVME trailer named in <c>x-amz-trailer</c>).
        /// </summary>
        /// <param name="http">HTTP client.</param>
        /// <param name="port">S3 port on 127.0.0.1.</param>
        /// <param name="path">Path, encoded.</param>
        /// <param name="query">Query, encoded, without the question mark.</param>
        /// <param name="framed">Framed body.</param>
        /// <param name="decodedLength">The <c>x-amz-decoded-content-length</c> to declare.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secret">Secret key.</param>
        /// <param name="tamper">A header to change after signing, or null.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The response. The caller disposes it.</returns>
        internal static async Task<HttpResponseMessage> SignedUnsignedTrailerAsync(HttpClient http, int port, string path, string query, byte[] framed, long decodedLength, string accessKey, string secret, string? tamper, CancellationToken ct)
        {
            return await SignedStreamingAsync(http, "http", port, path, query, SigV4.StreamingUnsignedPayloadTrailer, framed, decodedLength, accessKey, secret, tamper, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Sign and send a streaming PUT with the given <c>x-amz-content-sha256</c> mode.
        /// </summary>
        /// <param name="http">HTTP client.</param>
        /// <param name="scheme"><c>http</c> or <c>https</c>.</param>
        /// <param name="port">Port on 127.0.0.1.</param>
        /// <param name="path">Path, encoded.</param>
        /// <param name="query">Query, encoded, without the question mark.</param>
        /// <param name="mode">The <c>x-amz-content-sha256</c> value.</param>
        /// <param name="framed">Framed body.</param>
        /// <param name="decodedLength">The <c>x-amz-decoded-content-length</c> to declare.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secret">Secret key.</param>
        /// <param name="tamper">A header to change after signing, or null.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The response. The caller disposes it.</returns>
        internal static async Task<HttpResponseMessage> SignedStreamingAsync(HttpClient http, string scheme, int port, string path, string query, string mode, byte[] framed, long decodedLength, string accessKey, string secret, string? tamper, CancellationToken ct)
        {
            SigV4Request request = new SigV4Request();
            request.Method = "PUT";
            request.RawPath = path;
            request.RawQuery = query;
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["Host"] = "127.0.0.1:" + port;
            headers["Content-Encoding"] = "aws-chunked";
            headers["x-amz-content-sha256"] = mode;
            headers["x-amz-decoded-content-length"] = decodedLength.ToString();
            // Only a trailer mode names a trailer (S10 refuses a named checksum trailer the body does not carry).
            if (mode.EndsWith("-TRAILER", StringComparison.Ordinal)) headers["x-amz-trailer"] = "x-amz-checksum-crc64nvme";
            request.Headers = headers;
            WardenS3Suite.SignHeader(request, accessKey, secret, DateTime.UtcNow);
            Dictionary<string, string> sent = request.Headers;
            if (tamper != null) sent[tamper] = sent[tamper] + "0";

            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Put, scheme + "://127.0.0.1:" + port + path + (query.Length > 0 ? "?" + query : "")))
            {
                message.Content = new ByteArrayContent(framed);
                foreach (KeyValuePair<string, string> header in sent)
                {
                    if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) message.Headers.Host = header.Value;
                    else if (String.Equals(header.Key, "Content-Encoding", StringComparison.OrdinalIgnoreCase)) message.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    else message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                return await http.SendAsync(message, ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Check an S3 error response's status and code.
        /// </summary>
        /// <param name="response">Response.</param>
        /// <param name="status">Expected status.</param>
        /// <param name="code">Expected S3 code.</param>
        /// <param name="label">What is checked.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task ExpectErrorAsync(HttpResponseMessage response, int status, string code, string label, CancellationToken ct)
        {
            string xml = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            Check.Equal(status, (int)response.StatusCode, label + ": status, body " + xml);
            Check.True(xml.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": code " + code + ", got " + xml);
        }

        /// <summary>
        /// Read an object with the SDK and compare its bytes.
        /// </summary>
        /// <param name="s3">Client.</param>
        /// <param name="bucket">Bucket.</param>
        /// <param name="key">Key.</param>
        /// <param name="expected">Expected bytes.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task ExpectSdkBodyAsync(AmazonS3Client s3, string bucket, string key, byte[] expected, CancellationToken ct)
        {
            using (GetObjectResponse get = await s3.GetObjectAsync(bucket, key, ct).ConfigureAwait(false))
            using (MemoryStream buffer = new MemoryStream())
            {
                await get.ResponseStream.CopyToAsync(buffer, ct).ConfigureAwait(false);
                Check.Equal(expected.Length, (int)buffer.Length, key + ": length");
                Check.True(buffer.ToArray().AsSpan().SequenceEqual(expected), key + ": bytes round-trip");
            }
        }

        private static async Task PutAndReadAsync(HttpClient http, string url, string bucket, string key, string mode, byte[] framed, byte[] payload, bool trailer, CancellationToken ct)
        {
            using (HttpResponseMessage put = await PutRawAsync(http, url + "/" + bucket + "/" + key, mode, framed, payload.Length.ToString(), trailer, ct).ConfigureAwait(false))
            {
                string body = await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(200, (int)put.StatusCode, mode + ": PutObject " + body);
                Check.Equal("\"" + Convert.ToHexString(MD5.HashData(payload)).ToLowerInvariant() + "\"", put.Headers.ETag?.Tag, mode + ": ETag is the MD5 of the decoded bytes");
            }

            Check.True((await ReadAsync(http, url + "/" + bucket + "/" + key, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(payload), mode + ": stored byte for byte");
        }

        private static async Task<HttpResponseMessage> PutRawAsync(HttpClient http, string url, string mode, byte[] framed, string decodedLength, bool trailer, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url))
            {
                request.Headers.TryAddWithoutValidation("x-amz-content-sha256", mode);
                request.Headers.TryAddWithoutValidation("x-amz-decoded-content-length", decodedLength);
                if (trailer) request.Headers.TryAddWithoutValidation("x-amz-trailer", "x-amz-checksum-crc32");
                request.Content = new ByteArrayContent(framed);
                request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "aws-chunked");
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task<byte[]> ReadAsync(HttpClient http, string url, CancellationToken ct)
        {
            using (HttpResponseMessage response = await http.GetAsync(url, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)response.StatusCode, "read " + url);
                return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectStatusAsync(HttpClient http, HttpMethod method, string url, int status, string label, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (method == HttpMethod.Put) request.Content = new ByteArrayContent(Array.Empty<byte>());
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    Check.Equal(status, (int)response.StatusCode, label);
                }
            }
        }

        private static void Ascii(MemoryStream output, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            output.Write(bytes, 0, bytes.Length);
        }

        #endregion
    }
}
