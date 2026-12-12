namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Flexible checksums through Warden (S10.7 in <c>S3_IMPROVEMENTS_PLAN.md</c>): the checksum headers and the
    /// <c>x-amz-trailer</c> header are signed (Warden refuses an <c>x-amz-*</c> header the signature does not cover), the
    /// node verifies, stores, and returns the checksum exactly as it does directly (AWSSDK.S3 at its defaults, each
    /// algorithm, a wrong value refused with <c>400 BadDigest</c>), and a browser may send and read the checksum headers.
    /// The case of <see cref="WardenS3EndToEndSuite"/> named <c>Checksums</c>.
    /// </summary>
    public static class WardenS3ChecksumCases
    {
        #region Private-Members

        private const string Origin = "http://127.0.0.1:5173";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the case.
        /// </summary>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = w => w.Management.CorsOrigins = new List<string> { Origin };
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                int port = h.Settings.DataPlane.S3.Port;
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-checksum" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@checksum.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                byte[] body = RandomNumberGenerator.GetBytes(200 * 1024 + 7);

                AmazonS3Config config = new AmazonS3Config
                {
                    ServiceURL = h.S3Url,
                    ForcePathStyle = true,
                    UseHttp = true,
                    AuthenticationRegion = WardenHarness.S3Region,
                    MaxErrorRetry = 0
                };

                using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials(admin.Credential.AccessKey, admin.SecretKey), config))
                {
                    await s3.PutBucketAsync("checksums", ct).ConfigureAwait(false);

                    // At the SDK's defaults: a CRC32 trailer, signed, verified by the node, returned, and validated.
                    string crc = S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, body);
                    foreach (bool chunked in new bool[] { true, false })
                    {
                        string key = chunked ? "streamed" : "plain";
                        PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = "checksums", Key = key, InputStream = new MemoryStream(body), UseChunkEncoding = chunked }, ct).ConfigureAwait(false);
                        Check.Equal(crc, put.ChecksumCRC32, key + ": PutObject returns the CRC32");
                        using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = "checksums", Key = key, ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false))
                        using (MemoryStream read = new MemoryStream())
                        {
                            await get.ResponseStream.CopyToAsync(read, ct).ConfigureAwait(false);
                            Check.True(read.ToArray().AsSpan().SequenceEqual(body), key + ": bytes (validated)");
                            Check.Equal(crc, get.ChecksumCRC32, key + ": GetObject returns the CRC32");
                        }
                    }

                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = "checksums", Key = "plain", ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false);
                    Check.Equal(crc, head.ChecksumCRC32, "HeadObject returns the CRC32");

                    // Each algorithm the SDK can send.
                    foreach (ChecksumAlgorithm algorithm in new ChecksumAlgorithm[] { ChecksumAlgorithm.CRC32C, ChecksumAlgorithm.CRC64NVME, ChecksumAlgorithm.SHA1, ChecksumAlgorithm.SHA256 })
                    {
                        string key = "alg-" + algorithm.Value.ToLowerInvariant();
                        await s3.PutObjectAsync(new PutObjectRequest { BucketName = "checksums", Key = key, InputStream = new MemoryStream(body), ChecksumAlgorithm = algorithm }, ct).ConfigureAwait(false);
                        using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = "checksums", Key = key, ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false))
                        using (MemoryStream read = new MemoryStream())
                        {
                            await get.ResponseStream.CopyToAsync(read, ct).ConfigureAwait(false);
                            Check.True(read.ToArray().AsSpan().SequenceEqual(body), key + ": bytes (validated)");
                        }
                    }

                    // A wrong value is refused by the node, through Warden, and changes nothing.
                    try
                    {
                        await s3.PutObjectAsync(new PutObjectRequest { BucketName = "checksums", Key = "plain", InputStream = new MemoryStream(new byte[] { 1, 2, 3 }), ChecksumSHA256 = Convert.ToBase64String(new byte[32]) }, ct).ConfigureAwait(false);
                        throw new Exception("Assertion failed: a wrong ChecksumSHA256 was accepted through Warden");
                    }
                    catch (AmazonS3Exception ex)
                    {
                        Check.Equal(400, (int)ex.StatusCode, "a wrong checksum: status");
                        Check.Equal("BadDigest", ex.ErrorCode, "a wrong checksum: " + ex.Message);
                    }

                    Check.Equal((long)body.Length, (await s3.GetObjectMetadataAsync("checksums", "plain", ct).ConfigureAwait(false)).ContentLength, "the refused overwrite changed nothing");
                }

                // S10.7: a checksum header the signature does not cover is refused by Warden before it reaches the node.
                SigV4Request request = new SigV4Request();
                request.Method = "PUT";
                request.RawPath = "/checksums/unsigned";
                request.RawQuery = String.Empty;
                Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                headers["Host"] = "127.0.0.1:" + port;
                request.Headers = headers;
                WardenS3Suite.SignHeader(request, admin.Credential.AccessKey, admin.SecretKey, DateTime.UtcNow);
                using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:" + port + "/checksums/unsigned"))
                {
                    message.Content = new ByteArrayContent(body);
                    foreach (KeyValuePair<string, string> header in request.Headers)
                    {
                        if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) message.Headers.Host = header.Value;
                        else message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }

                    message.Headers.TryAddWithoutValidation("x-amz-checksum-crc32", S3ChecksumAlgorithm.ComputeBase64(S3ChecksumAlgorithmEnum.Crc32, body));
                    using (HttpResponseMessage response = await h.Http.SendAsync(message, ct).ConfigureAwait(false))
                    {
                        string xml = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(403, (int)response.StatusCode, "an unsigned x-amz-checksum-crc32: " + xml);
                    }
                }

                // A browser may send the checksum headers and read them back.
                using (HttpRequestMessage preflight = new HttpRequestMessage(HttpMethod.Options, "http://127.0.0.1:" + port + "/checksums/plain"))
                {
                    preflight.Headers.TryAddWithoutValidation("Origin", Origin);
                    preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "PUT");
                    using (HttpResponseMessage reply = await h.Http.SendAsync(preflight, ct).ConfigureAwait(false))
                    {
                        Check.Equal(204, (int)reply.StatusCode, "preflight");
                        string allowed = reply.Headers.TryGetValues("Access-Control-Allow-Headers", out IEnumerable<string>? values) ? String.Join(",", values) : String.Empty;
                        foreach (string name in new string[] { "x-amz-checksum-crc32", "x-amz-checksum-crc64nvme", "x-amz-sdk-checksum-algorithm", "x-amz-trailer", "x-amz-checksum-mode" })
                        {
                            Check.True(allowed.Contains(name, StringComparison.OrdinalIgnoreCase), "the default preflight allows " + name + ": " + allowed);
                        }
                    }
                }

                using (HttpRequestMessage get = new HttpRequestMessage(HttpMethod.Head, "http://127.0.0.1:" + port + "/checksums/plain"))
                {
                    SigV4Request signed = new SigV4Request();
                    signed.Method = "HEAD";
                    signed.RawPath = "/checksums/plain";
                    signed.RawQuery = String.Empty;
                    Dictionary<string, string> h2 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    h2["Host"] = "127.0.0.1:" + port;
                    h2["x-amz-checksum-mode"] = "ENABLED";
                    signed.Headers = h2;
                    WardenS3Suite.SignHeader(signed, admin.Credential.AccessKey, admin.SecretKey, DateTime.UtcNow);
                    foreach (KeyValuePair<string, string> header in signed.Headers)
                    {
                        if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) get.Headers.Host = header.Value;
                        else get.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }

                    get.Headers.TryAddWithoutValidation("Origin", Origin);
                    using (HttpResponseMessage reply = await h.Http.SendAsync(get, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)reply.StatusCode, "HeadObject from a browser origin");
                        string exposed = reply.Headers.TryGetValues("Access-Control-Expose-Headers", out IEnumerable<string>? values) ? String.Join(",", values) : String.Empty;
                        Check.True(exposed.Contains("x-amz-checksum-crc32", StringComparison.OrdinalIgnoreCase) && exposed.Contains("x-amz-checksum-type", StringComparison.OrdinalIgnoreCase), "the checksum headers are exposed: " + exposed);
                        Check.True(reply.Headers.TryGetValues("x-amz-checksum-crc32", out IEnumerable<string>? crcs) && crcs.First().Length > 0, "the checksum came back through Warden");
                    }
                }
            }
        }

        #endregion
    }
}
