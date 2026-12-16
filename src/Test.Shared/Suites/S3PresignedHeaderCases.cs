namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.S3;
    using Touchstone.Core;

    /// <summary>
    /// <c>x-amz-*</c> request headers carried in the query of a presigned URL (as the AWS SDK for JavaScript v3 sends them),
    /// on a node and through Warden, and the S3 answers for a key and a tag set over their limits. Cases of the
    /// <c>S3Protocol</c> suite.
    /// </summary>
    internal static class S3PresignedHeaderCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string AccessKey = "presign-headers";
        private const string SecretKey = "presign-headers-secret";
        private const string Region = "us-west-1";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The cases.
        /// </summary>
        /// <returns>The cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "PresignedHeaders", "x-amz-* headers in a presigned URL's query apply as headers: metadata, tags, copy source, and checksum (a mismatch is 400 BadDigest and stores nothing)", NodeAsync),
                new TestCaseDescriptor(SuiteId, "PresignedHeadersBehindWarden", "With S3.BehindWarden a node never reads x-amz-* headers from the query", BehindWardenAsync),
                new TestCaseDescriptor(SuiteId, "PresignedHeadersCore", "S3PresignedHeaders: which parameters become headers, precedence, signed headers, control characters, and the stripped query", _ => CoreAsync()),
                new TestCaseDescriptor(SuiteId, "KeyAndTagLimits", "A key over Storage.MaxKeyBytes is 400 KeyTooLongError and too many tags 400 InvalidTag; REST answers both 413", LimitsAsync)
            };
        }

        /// <summary>
        /// Presigned uploads and a copy with every header in the query, against a node or Warden.
        /// </summary>
        internal static async Task ExpectAppliedAsync(string baseUrl, string accessKey, string secretKey, string region, AmazonS3Client s3, string bucket, CancellationToken ct)
        {
            using (HttpClient http = new HttpClient())
            {
                string url = baseUrl.TrimEnd('/') + "/" + bucket + "/";
                string Presign(string key, params string[] headers)
                {
                    Dictionary<string, string> extra = new Dictionary<string, string>();
                    for (int i = 0; i < headers.Length; i += 2) extra[headers[i]] = headers[i + 1];
                    return S3RawSigner.PresignV4("PUT", new Uri(url + key), accessKey, secretKey, region, DateTime.UtcNow, 300, extra);
                }

                byte[] body = Encoding.UTF8.GetBytes("presigned headers");
                string crc = Convert.ToBase64String(Crc32(body));
                (int status, string text) = await PutAsync(http, Presign("src", "x-amz-meta-owner", "ada lovelace", "x-amz-tagging", "team=a&tier=gold", "x-amz-checksum-crc32", crc), body, ct).ConfigureAwait(false);
                Check.Equal(200, status, "presigned PUT with headers in the query: " + text);
                GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "src", ChecksumMode = ChecksumMode.ENABLED }, ct).ConfigureAwait(false);
                Check.Equal("ada lovelace", head.Metadata["owner"], "metadata from the query, decoded");
                Check.Equal(crc, head.ChecksumCRC32, "checksum from the query");
                GetObjectTaggingResponse tags = await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "src" }, ct).ConfigureAwait(false);
                Check.Equal(2, tags.Tagging.Count, "tags from the query");

                (status, text) = await PutAsync(http, Presign("bad", "x-amz-checksum-crc32", "AAAAAA=="), body, ct).ConfigureAwait(false);
                Check.Equal(400, status, "a checksum that does not match: " + text);
                Check.True(text.Contains("<Code>BadDigest</Code>", StringComparison.Ordinal), "BadDigest: " + text);
                await ExpectMissingAsync(s3, bucket, "bad", ct).ConfigureAwait(false);

                (status, text) = await PutAsync(http, Presign("copy", "x-amz-copy-source", "/" + bucket + "/src"), Array.Empty<byte>(), ct).ConfigureAwait(false);
                Check.Equal(200, status, "presigned CopyObject: " + text);
                Check.True(text.Contains("CopyObjectResult", StringComparison.Ordinal), "a copy, not an empty PutObject: " + text);
                Check.Equal((long)body.Length, (await s3.GetObjectMetadataAsync(bucket, "copy", ct).ConfigureAwait(false)).ContentLength, "the copy has the source's bytes");

                (status, text) = await PutAsync(http, Presign("control", "x-amz-meta-a", "one\r\nx-amz-acl: private"), body, ct).ConfigureAwait(false);
                Check.Equal(400, status, "a line break in a header value: " + text);
                Check.True(text.Contains("<Code>InvalidArgument</Code>", StringComparison.Ordinal), "InvalidArgument: " + text);

                // The parameters are signed: changing one fails the signature.
                (status, text) = await PutAsync(http, Presign("src", "x-amz-meta-owner", "ada").Replace("owner=ada", "owner=bob", StringComparison.Ordinal), body, ct).ConfigureAwait(false);
                Check.Equal(403, status, "a changed header parameter: " + text);
            }
        }

        /// <summary>
        /// PUT a body to a URL.
        /// </summary>
        internal static async Task<(int Status, string Body)> PutAsync(HttpClient http, string url, byte[] body, CancellationToken ct)
        {
            using (ByteArrayContent content = new ByteArrayContent(body))
            using (HttpResponseMessage response = await http.PutAsync(url, content, ct).ConfigureAwait(false))
            {
                return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }
        }

        /// <summary>
        /// The key has no object.
        /// </summary>
        internal static async Task ExpectMissingAsync(AmazonS3Client s3, string bucket, string key, CancellationToken ct)
        {
            try
            {
                await s3.GetObjectMetadataAsync(bucket, key, ct).ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return;
            }

            throw new Exception("expected no object at " + key);
        }

        #endregion

        #region Private-Methods

        private static async Task NodeAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await StartAsync(false, ct).ConfigureAwait(false))
            using (AmazonS3Client s3 = Client(server))
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                await ExpectAppliedAsync(server.S3ServiceUrl!, AccessKey, SecretKey, Region, s3, bucket, ct).ConfigureAwait(false);
            }
        }

        private static async Task BehindWardenAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await StartAsync(true, ct).ConfigureAwait(false))
            using (AmazonS3Client s3 = Client(server))
            using (HttpClient http = new HttpClient())
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "other", ContentBody = "another tenant's" }, ct).ConfigureAwait(false);
                Dictionary<string, string> extra = new Dictionary<string, string> { { "x-amz-copy-source", "/" + bucket + "/other" }, { "x-amz-meta-a", "b" } };
                string url = S3RawSigner.PresignV4("PUT", new Uri(server.S3ServiceUrl!.TrimEnd('/') + "/" + bucket + "/k"), AccessKey, SecretKey, Region, DateTime.UtcNow, 300, extra);
                (int status, string text) = await PutAsync(http, url, Encoding.UTF8.GetBytes("mine"), ct).ConfigureAwait(false);
                Check.Equal(200, status, "a plain PutObject: " + text);
                GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(bucket, "k", ct).ConfigureAwait(false);
                Check.Equal(4L, head.ContentLength, "the request body was stored, not a copy");
                Check.True(head.Metadata["a"] == null, "no metadata from the query");
            }
        }

        private static Task CoreAsync()
        {
            const string auth = "X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Credential=c&X-Amz-Date=d&X-Amz-Expires=60&X-Amz-SignedHeaders=host%3Bx-amz-acl&X-Amz-Signature=00";
            NameValueCollection headers = new NameValueCollection { { "x-amz-acl", "private" }, { "X-Amz-Meta-B", "unsigned" } };
            string query = "?" + auth + "&x-amz-acl=public-read&X-Amz-Meta-A=1%202&x%2Damz-meta-b=signed&x-amz-content-sha256=UNSIGNED-PAYLOAD&X-Amz-Security-Token=t&versionId=null";
            List<string> names = S3PresignedHeaders.Apply(query, headers, out string? invalid);
            Check.True((invalid) == null, "valid");
            Check.Equal(2, names.Count, "two headers set: " + String.Join(",", names));
            Check.Equal("1 2", headers["x-amz-meta-a"], "decoded value");
            Check.Equal("signed", headers["x-amz-meta-b"], "the signed query replaces an unsigned header; an encoded name is recognized");
            Check.Equal("private", headers["x-amz-acl"], "a header in X-Amz-SignedHeaders is left as sent");
            Check.True((headers["x-amz-content-sha256"]) == null, "payload framing is not a header");
            Check.True((headers["x-amz-security-token"]) == null, "the session token is not a header");
            Check.Equal(auth + "&x-amz-content-sha256=UNSIGNED-PAYLOAD&X-Amz-Security-Token=t&versionId=null", S3PresignedHeaders.Strip(query), "the stripped query, the rest as sent");

            NameValueCollection none = new NameValueCollection();
            Check.Equal(0, S3PresignedHeaders.Apply("x-amz-meta-a=1", none, out invalid).Count, "not presigned");
            Check.Equal(String.Empty, S3PresignedHeaders.Strip("x%2damz-copy-source=/b/k"), "stripped whether or not presigned");
            Check.True((S3PresignedHeaders.Strip("versionId=null&uploads")) == null, "nothing to strip");
            Check.True((S3PresignedHeaders.Strip(null)) == null, "no query");
            none["Authorization"] = "AWS4-HMAC-SHA256 x";
            Check.Equal(0, S3PresignedHeaders.Apply(query, none, out invalid).Count, "an Authorization header wins");
            NameValueCollection control = new NameValueCollection();
            Check.Equal(0, S3PresignedHeaders.Apply(auth + "&x-amz-meta-a=1%0D%0A2", control, out invalid).Count, "nothing copied");
            Check.Equal("x-amz-meta-a", invalid, "the parameter named");
            Check.Equal(0, control.Count, "headers unchanged");
            return Task.CompletedTask;
        }

        private static async Task LimitsAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.Storage.MaxTags = 3;
                s.Storage.MaxKeyBytes = 64;
            }, ct).ConfigureAwait(false))
            using (AmazonS3Client s3 = Client(server))
            {
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                AmazonS3Exception key = await ThrowsAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = new string('k', 65), ContentBody = "x" }, ct)).ConfigureAwait(false);
                Check.Equal("KeyTooLongError", key.ErrorCode, "key over the limit: " + key.Message);
                Check.Equal(400, (int)key.StatusCode, "status");
                List<Tag> four = new List<Tag>();
                for (int i = 0; i < 4; i++) four.Add(new Tag { Key = "t" + i, Value = "v" });
                AmazonS3Exception tags = await ThrowsAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", TagSet = four }, ct)).ConfigureAwait(false);
                Check.Equal("InvalidTag", tags.ErrorCode, "too many tags: " + tags.Message);
                Check.Equal(400, (int)tags.StatusCode, "status");
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x" }, ct).ConfigureAwait(false);
                tags = await ThrowsAsync(() => s3.PutObjectTaggingAsync(new PutObjectTaggingRequest { BucketName = bucket, Key = "k", Tagging = new Tagging { TagSet = four } }, ct)).ConfigureAwait(false);
                Check.Equal("InvalidTag", tags.ErrorCode, "PutObjectTagging with too many: " + tags.Message);
                using (HttpResponseMessage rest = await server.Client.PutAsync("/v1.0/containers/" + bucket + "/object?key=" + new string('k', 65), new ByteArrayContent(new byte[1]), ct).ConfigureAwait(false))
                    Check.Equal(413, (int)rest.StatusCode, "REST keeps 413 for a long key");
            }
        }

        private static async Task<AmazonS3Exception> ThrowsAsync(Func<Task> body)
        {
            try
            {
                await body().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                return ex;
            }

            throw new Exception("expected an S3 error");
        }

        private static Task<RestTestServer> StartAsync(bool behindWarden, CancellationToken ct)
        {
            return RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
                s.S3.BehindWarden = behindWarden;
            }, ct);
        }

        private static AmazonS3Client Client(RestTestServer server)
        {
            return new AmazonS3Client(AccessKey, SecretKey, new AmazonS3Config { ServiceURL = server.S3ServiceUrl, ForcePathStyle = true, AuthenticationRegion = Region, MaxErrorRetry = 0 });
        }

        private static byte[] Crc32(byte[] data)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte b in data)
            {
                crc ^= b;
                for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }

            crc = ~crc;
            return new byte[] { (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc };
        }

        #endregion
    }
}
