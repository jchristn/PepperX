namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// <c>Content-MD5</c> through Warden (S09.3 in <c>S3_IMPROVEMENTS_PLAN.md</c>): Warden forwards the header unchanged,
    /// so the node refuses a wrong digest with <c>400 BadDigest</c> and a malformed one with <c>400 InvalidDigest</c> on
    /// <c>PutObject</c>, <c>UploadPart</c>, <c>DeleteObjects</c>, object and bucket tagging, <c>PutBucketVersioning</c>,
    /// and <c>PutBucketLifecycleConfiguration</c>, a refused request changes nothing, and the CORS preflight allows the
    /// header. The case of <see cref="WardenS3EndToEndSuite"/> named <c>ContentMd5</c>.
    /// </summary>
    public static class WardenS3ContentMd5Cases
    {
        #region Private-Members

        private const string Ns = "xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"";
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
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-md5" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@md5.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                byte[] body = RandomNumberGenerator.GetBytes(64 * 1024 + 5);
                byte[] other = RandomNumberGenerator.GetBytes(1024);
                string right = ContentMd5.Compute(body);
                string wrong = ContentMd5.Compute(other);

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("digests", ct).ConfigureAwait(false);

                    // PutObject and UploadPart through the SDK, streaming (aws-chunked) and single-chunk.
                    foreach (bool chunked in new bool[] { true, false })
                    {
                        string key = chunked ? "streamed" : "plain";
                        await s3.PutObjectAsync(new PutObjectRequest { BucketName = "digests", Key = key, InputStream = new MemoryStream(body), MD5Digest = right, UseChunkEncoding = chunked }, ct).ConfigureAwait(false);
                        await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = "digests", Key = key, InputStream = new MemoryStream(other), MD5Digest = right, UseChunkEncoding = chunked }, ct), "BadDigest", key + " PutObject with a wrong digest").ConfigureAwait(false);
                        await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = "digests", Key = "never-" + key, InputStream = new MemoryStream(other), MD5Digest = "AAAA", UseChunkEncoding = chunked }, ct), "InvalidDigest", key + " PutObject with a malformed digest").ConfigureAwait(false);
                        Check.Equal((long)body.Length, (await s3.GetObjectMetadataAsync("digests", key, ct).ConfigureAwait(false)).ContentLength, key + ": the refused overwrite changed nothing");
                    }

                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = "digests", Key = "mp" }, ct).ConfigureAwait(false);
                    UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = "digests", Key = "mp", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(body), MD5Digest = right }, ct).ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.UploadPartAsync(new UploadPartRequest { BucketName = "digests", Key = "mp", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(other), MD5Digest = right }, ct), "BadDigest", "UploadPart with a wrong digest").ConfigureAwait(false);
                    ListPartsResponse parts = await s3.ListPartsAsync(new ListPartsRequest { BucketName = "digests", Key = "mp", UploadId = init.UploadId }, ct).ConfigureAwait(false);
                    Check.Equal(1, parts.Parts?.Count ?? 0, "one staged part");
                    Check.Equal(part.ETag, parts.Parts![0].ETag, "the refused UploadPart kept the staged part");
                    await s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = "digests", Key = "mp", UploadId = init.UploadId }, ct).ConfigureAwait(false);
                }

                // The XML-body operations, signed by hand so each carries exactly the Content-MD5 under test.
                List<S3DocumentRequest> documents = new List<S3DocumentRequest>
                {
                    new S3DocumentRequest("DeleteObjects", HttpMethod.Post, "/digests", "delete=", "<Delete " + Ns + "><Object><Key>plain</Key></Object></Delete>"),
                    new S3DocumentRequest("PutObjectTagging", HttpMethod.Put, "/digests/streamed", "tagging=", "<Tagging " + Ns + "><TagSet><Tag><Key>env</Key><Value>prod</Value></Tag></TagSet></Tagging>"),
                    new S3DocumentRequest("PutBucketTagging", HttpMethod.Put, "/digests", "tagging=", "<Tagging " + Ns + "><TagSet><Tag><Key>team</Key><Value>core</Value></Tag></TagSet></Tagging>"),
                    new S3DocumentRequest("PutBucketVersioning", HttpMethod.Put, "/digests", "versioning=", "<VersioningConfiguration " + Ns + "><Status>Enabled</Status></VersioningConfiguration>"),
                    new S3DocumentRequest("PutBucketLifecycleConfiguration", HttpMethod.Put, "/digests", "lifecycle=", "<LifecycleConfiguration " + Ns + "><Rule><ID>a</ID><Filter><Prefix></Prefix></Filter><Status>Enabled</Status><NoncurrentVersionExpiration><NoncurrentDays>10</NoncurrentDays></NoncurrentVersionExpiration></Rule></LifecycleConfiguration>")
                };

                foreach (S3DocumentRequest document in documents)
                {
                    await ExpectRawAsync(h.Http, port, document, wrong, admin, 400, "BadDigest", ct).ConfigureAwait(false);
                    await ExpectRawAsync(h.Http, port, document, "not-a-digest", admin, 400, "InvalidDigest", ct).ConfigureAwait(false);
                }

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    Check.Equal(2, (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "digests" }, ct).ConfigureAwait(false)).S3Objects?.Count ?? 0, "the refused DeleteObjects deleted nothing");
                    Check.Equal(0, (await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = "digests", Key = "streamed" }, ct).ConfigureAwait(false)).Tagging?.Count ?? 0, "the refused PutObjectTagging set no tag");
                    Check.True((await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = "digests" }, ct).ConfigureAwait(false)).VersioningConfig?.Status != VersionStatus.Enabled, "the refused PutBucketVersioning left versioning off");
                }

                foreach (S3DocumentRequest document in documents)
                {
                    await ExpectRawAsync(h.Http, port, document, ContentMd5.Compute(document.Body), admin, 200, null, ct).ConfigureAwait(false);
                }

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    Check.Equal(1, (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "digests" }, ct).ConfigureAwait(false)).S3Objects?.Count ?? 0, "DeleteObjects with the right digest deleted the key");
                    Check.Equal("prod", (await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = "digests", Key = "streamed" }, ct).ConfigureAwait(false)).Tagging[0].Value, "the object tag is set");
                    Check.Equal(VersionStatus.Enabled, (await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = "digests" }, ct).ConfigureAwait(false)).VersioningConfig.Status, "versioning is enabled");
                }

                // A browser may send the header: the preflight Warden answers allows it.
                using (HttpRequestMessage preflight = new HttpRequestMessage(HttpMethod.Options, "http://127.0.0.1:" + port + "/digests/plain"))
                {
                    preflight.Headers.TryAddWithoutValidation("Origin", Origin);
                    preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "PUT");
                    preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "content-md5");
                    using (HttpResponseMessage reply = await h.Http.SendAsync(preflight, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)reply.StatusCode, "preflight");
                        string allowed = reply.Headers.TryGetValues("Access-Control-Allow-Headers", out IEnumerable<string>? values) ? String.Join(",", values) : String.Empty;
                        Check.True(allowed.Contains("Content-MD5", StringComparison.OrdinalIgnoreCase), "the preflight allows Content-MD5: " + allowed);
                    }
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task ExpectRawAsync(HttpClient http, int port, S3DocumentRequest document, string contentMd5, CredentialSecret credential, int status, string? code, CancellationToken ct)
        {
            SigV4Request request = new SigV4Request();
            request.Method = document.Method.Method;
            request.RawPath = document.Path;
            request.RawQuery = document.Query;
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["Host"] = "127.0.0.1:" + port;
            headers[ContentMd5.HeaderName] = contentMd5;
            request.Headers = headers;
            WardenS3Suite.SignHeader(request, credential.Credential.AccessKey, credential.SecretKey, DateTime.UtcNow);
            using (HttpRequestMessage message = new HttpRequestMessage(document.Method, "http://127.0.0.1:" + port + document.Path + "?" + document.Query))
            {
                message.Content = new ByteArrayContent(document.Body);
                foreach (KeyValuePair<string, string> header in request.Headers)
                {
                    if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) message.Headers.Host = header.Value;
                    else if (String.Equals(header.Key, ContentMd5.HeaderName, StringComparison.OrdinalIgnoreCase)) message.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    else message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                using (HttpResponseMessage response = await http.SendAsync(message, ct).ConfigureAwait(false))
                {
                    string xml = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    string label = document.Name + " with Content-MD5 '" + contentMd5 + "'";
                    if (code == null)
                    {
                        int actual = (int)response.StatusCode;
                        Check.True(actual == 200 || actual == 204, label + ": status " + actual + ": " + xml);
                        return;
                    }

                    Check.Equal(status, (int)response.StatusCode, label + ": status: " + xml);
                    Check.True(xml.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": code " + code + ": " + xml);
                }
            }
        }

        private static async Task ExpectSdkAsync(Func<Task> call, string code, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(400, (int)ex.StatusCode, label + ": status (" + ex.ErrorCode + ": " + ex.Message + ")");
                Check.Equal(code, ex.ErrorCode, label + ": code");
                return;
            }

            throw new Exception("Assertion failed: " + label + " succeeded");
        }

        #endregion
    }
}
