namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.S3;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// S17: virtual-hosted-style addressing on a node with <c>S3.BaseDomains</c>. AWSSDK.S3 at its default (virtual-hosted)
    /// addressing, signing and checksums works against <c>{bucket}.s3.localhost</c> through the loopback test resolver;
    /// path-style keeps working on the base domain itself and on an IP address; errors and the multipart
    /// <c>Location</c> use the request's style; without base domains every host is path-style, as before.
    /// </summary>
    internal static class S3VirtualHostCases
    {
        #region Private-Members

        private const string AccessKey = "vhost-access";
        private const string SecretKey = "vhost-secret-key";
        private const string Region = "us-west-1";
        private const string BaseDomain = "s3.localhost";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(new TestCaseDescriptor("S3Protocol", "VirtualHostedAddressing", "S17: with S3.BaseDomains, AWSSDK.S3 at its defaults (virtual-hosted, signed, checksums) creates, writes, reads, lists, copies, uploads multipart, deletes, and presigns against {bucket}.s3.localhost; path-style still works on the base domain and on 127.0.0.1", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = AccessKey;
                    s.S3.StaticSecretKey = SecretKey;
                    s.S3.MultipartMinPartBytes = 0;
                    s.S3.BaseDomains = new List<string> { "*.S3.Localhost." };
                }, ct))
                {
                    int port = new Uri(server.S3ServiceUrl!).Port;
                    LoopbackHttpClientFactory loopback = new LoopbackHttpClientFactory();
                    string bucket = DbTest.NewContainerName();
                    string key = "dir/a b+c.txt";
                    byte[] payload = RandomNumberGenerator.GetBytes(70 * 1024 + 5);

                    using (AmazonS3Client s3 = Client("http://" + BaseDomain + ":" + port, false, loopback))
                    {
                        await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, InputStream = new MemoryStream(payload), ContentType = "application/octet-stream" }, ct);
                        Check.True(loopback.Hosts.Any(h => h.StartsWith(bucket + "." + BaseDomain + ":", StringComparison.Ordinal)), "the SDK addressed the bucket by host: " + String.Join(", ", loopback.Hosts.Distinct()));

                        Check.True(Enumerable.SequenceEqual(payload, await ReadAsync(s3, bucket, key, ct)), "GetObject returns the bytes (virtual-hosted)");
                        GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(bucket, key, ct);
                        Check.Equal(payload.LongLength, head.ContentLength, "HeadObject (virtual-hosted)");

                        ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "dir/" }, ct);
                        Check.Equal(key, String.Join(",", list.S3Objects.Select(o => o.Key)), "ListObjectsV2 (virtual-hosted, GET / on the bucket host)");
                        Check.Equal(bucket, list.Name, "ListObjectsV2 names the bucket");

                        await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = key, DestinationBucket = bucket, DestinationKey = "copy.bin" }, ct);
                        Check.True(Enumerable.SequenceEqual(payload, await ReadAsync(s3, bucket, "copy.bin", ct)), "CopyObject (virtual-hosted)");

                        InitiateMultipartUploadResponse initiated = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp.bin" }, ct);
                        List<PartETag> parts = new List<PartETag>();
                        for (int i = 1; i <= 2; i++)
                        {
                            UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp.bin", UploadId = initiated.UploadId, PartNumber = i, InputStream = new MemoryStream(payload) }, ct);
                            parts.Add(new PartETag(i, part.ETag));
                        }

                        CompleteMultipartUploadResponse completed = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = bucket, Key = "mp.bin", UploadId = initiated.UploadId, PartETags = parts }, ct);
                        Check.Equal("http://" + bucket + "." + BaseDomain + ":" + port + "/mp.bin", completed.Location, "CompleteMultipartUpload Location: an absolute URL in the request's (virtual-hosted) style, as Amazon S3 answers (S01.4)");
                        Check.Equal(payload.LongLength * 2, (await s3.GetObjectMetadataAsync(bucket, "mp.bin", ct)).ContentLength, "the multipart object (virtual-hosted)");

                        string presigned = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = bucket, Key = key, Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP });
                        Check.True(new Uri(presigned).Host == bucket + "." + BaseDomain, "the presigned URL is virtual-hosted: " + presigned);
                        using (HttpClient http = loopback.CreateHttpClient())
                        using (HttpResponseMessage fetched = await http.GetAsync(presigned, ct))
                        {
                            Check.Equal(200, (int)fetched.StatusCode, "presigned GET (virtual-hosted): " + await fetched.Content.ReadAsStringAsync(ct));
                            Check.True(Enumerable.SequenceEqual(payload, await fetched.Content.ReadAsByteArrayAsync(ct)), "presigned GET bytes");
                        }

                        // Path-style on the base domain itself (S3Server PX-5 workaround) and on 127.0.0.1.
                        using (AmazonS3Client pathOnDomain = Client("http://" + BaseDomain + ":" + port, true, loopback))
                        {
                            Check.True(Enumerable.SequenceEqual(payload, await ReadAsync(pathOnDomain, bucket, key, ct)), "path-style GetObject on the base domain");
                            Check.True((await pathOnDomain.ListBucketsAsync(ct)).Buckets.Any(b => b.BucketName == bucket), "path-style ListBuckets on the base domain");
                        }

                        using (AmazonS3Client pathOnIp = Client("http://127.0.0.1:" + port, true, null))
                        {
                            Check.True(Enumerable.SequenceEqual(payload, await ReadAsync(pathOnIp, bucket, "copy.bin", ct)), "path-style GetObject on 127.0.0.1");

                            // Path-style Location: the bucket in the path and the key percent-encoded, "/" included (S01.4).
                            InitiateMultipartUploadResponse pathInit = await pathOnIp.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "dir/mp 2.bin" }, ct);
                            UploadPartResponse pathPart = await pathOnIp.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "dir/mp 2.bin", UploadId = pathInit.UploadId, PartNumber = 1, InputStream = new MemoryStream(payload) }, ct);
                            CompleteMultipartUploadResponse pathDone = await pathOnIp.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = bucket, Key = "dir/mp 2.bin", UploadId = pathInit.UploadId, PartETags = new List<PartETag> { new PartETag(1, pathPart.ETag) } }, ct);
                            Check.Equal("http://127.0.0.1:" + port + "/" + bucket + "/dir%2Fmp%202.bin", pathDone.Location, "CompleteMultipartUpload Location: an absolute path-style URL");
                            await pathOnIp.DeleteObjectAsync(bucket, "dir/mp 2.bin", ct);
                        }

                        // An error names the resource in the request's style: the key alone on a virtual-hosted request.
                        using (HttpClient http = loopback.CreateHttpClient())
                        {
                            Uri url = new Uri("http://" + bucket + "." + BaseDomain + ":" + port + "/refused.bin");
                            Dictionary<string, string> extra = new Dictionary<string, string> { { "x-amz-acl", "public-read" } };
                            Dictionary<string, string> headers = S3RawSigner.SignHeaders("PUT", url, "UNSIGNED-PAYLOAD", extra, AccessKey, SecretKey, Region, DateTime.UtcNow);
                            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url))
                            {
                                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                                request.Content = new ByteArrayContent(Encoding.ASCII.GetBytes("x"));
                                using (HttpResponseMessage response = await http.SendAsync(request, ct))
                                {
                                    string body = await response.Content.ReadAsStringAsync(ct);
                                    Check.Equal(400, (int)response.StatusCode, "a refused ACL (virtual-hosted): " + body);
                                    Check.True(body.Contains("<Code>AccessControlListNotSupported</Code>", StringComparison.Ordinal), "AccessControlListNotSupported: " + body);
                                    Check.True(body.Contains("<Resource>/refused.bin</Resource>", StringComparison.Ordinal), "the error's Resource is the virtual-hosted path: " + body);
                                }
                            }
                        }

                        DeleteObjectsResponse deleted = await s3.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = bucket, Objects = new List<KeyVersion> { new KeyVersion { Key = key }, new KeyVersion { Key = "copy.bin" }, new KeyVersion { Key = "mp.bin" } } }, ct);
                        Check.Equal(3, deleted.DeletedObjects.Count, "DeleteObjects (virtual-hosted, POST /?delete)");
                        await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
                    }
                }
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "VirtualHostedDefaultOff", "S17: without S3.BaseDomains every host is path-style, as before: a request to {name}.s3.localhost is read by its path", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, null, ct))
                {
                    int port = new Uri(server.S3ServiceUrl!).Port;
                    LoopbackHttpClientFactory loopback = new LoopbackHttpClientFactory();
                    string bucket = DbTest.NewContainerName();
                    using (AmazonS3Client path = Client("http://127.0.0.1:" + port, true, null))
                    {
                        await path.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                        await path.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k.txt", ContentBody = "path-style" }, ct);
                    }

                    using (HttpClient http = loopback.CreateHttpClient())
                    using (HttpResponseMessage response = await http.GetAsync("http://" + bucket + "." + BaseDomain + ":" + port + "/" + bucket + "/k.txt", ct))
                    {
                        Check.Equal("path-style", await response.Content.ReadAsStringAsync(ct), "the path names the bucket whatever the host");
                    }

                    using (HttpClient http = loopback.CreateHttpClient())
                    using (HttpResponseMessage response = await http.GetAsync("http://" + bucket + "." + BaseDomain + ":" + port + "/", ct))
                    {
                        string body = await response.Content.ReadAsStringAsync(ct);
                        Check.True(body.Contains("<ListAllMyBucketsResult", StringComparison.Ordinal), "GET / is ListBuckets: " + body);
                    }
                }
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "VirtualHostedRules", "S17: base domain normalization, validation (S3.BaseDomains refuses a scheme, port, path, wildcard, or IP address), and the bucket a host names (the longest base domain wins; the base domain itself, an IP address, and a look-alike host are path-style)", ct =>
            {
                Check.Equal("s3.example.com", S3VirtualHost.Normalize(" *.S3.Example.COM. "), "normalized");
                Check.Equal("", S3VirtualHost.Normalize(null), "null is empty");

                foreach (string bad in new[] { "http://s3.example.com", "s3.example.com:9000", "s3.example.com/x", "*", "s3.*.com", "127.0.0.1", "a..b", "-a.com", "a_b.com" })
                {
                    S3Settings settings = new S3Settings();
                    settings.BaseDomains = new List<string> { bad };
                    string? error;
                    Check.False(settings.Validate(out error), "S3.BaseDomains '" + bad + "' is refused");
                    Check.True(error != null && error.Contains("S3.BaseDomains", StringComparison.Ordinal), "the error names the field: " + error);
                }

                S3Settings good = new S3Settings();
                good.BaseDomains = new List<string> { "s3.example.com", "*.files.example.org", "localhost" };
                string? none;
                Check.True(good.Validate(out none), "valid base domains: " + none);

                Check.Equal(0, new S3Settings().BaseDomains.Count, "S3.BaseDomains defaults to empty (path-style only)");
                string? before = Environment.GetEnvironmentVariable("PEPPERX_S3_BASE_DOMAINS");
                try
                {
                    Environment.SetEnvironmentVariable("PEPPERX_S3_BASE_DOMAINS", "s3.example.com, files.example.org");
                    PepperXSettings fromEnvironment = new PepperXSettings();
                    SettingsManager.ApplyEnvironmentOverrides(fromEnvironment);
                    Check.Equal("s3.example.com,files.example.org", String.Join(",", fromEnvironment.S3.BaseDomains), "PEPPERX_S3_BASE_DOMAINS (comma-separated) sets S3.BaseDomains");
                }
                finally
                {
                    Environment.SetEnvironmentVariable("PEPPERX_S3_BASE_DOMAINS", before);
                }

                List<string> domains = S3VirtualHost.NormalizeAll(new[] { "example.com", "s3.example.com", "S3.EXAMPLE.COM", "" });
                Check.Equal(2, domains.Count, "duplicates and blanks dropped");
                string? bucket;
                string? domain;
                Check.True(S3VirtualHost.TryGetBucket("Photos.S3.Example.com:9000", domains, out bucket, out domain), "virtual-hosted with a port");
                Check.Equal("photos", bucket, "bucket, lowercased");
                Check.Equal("s3.example.com", domain, "the longest base domain wins");
                Check.True(S3VirtualHost.TryGetBucket("my.bucket.example.com", domains, out bucket, out domain), "a dotted bucket");
                Check.Equal("my.bucket", bucket, "a dotted bucket name");
                Check.False(S3VirtualHost.TryGetBucket("s3.example.com", new[] { "s3.example.com" }, out bucket, out domain), "the base domain itself is path-style");
                Check.False(S3VirtualHost.TryGetBucket("evils3.example.com", new[] { "s3.example.com" }, out bucket, out domain), "a look-alike host is path-style");
                Check.False(S3VirtualHost.TryGetBucket("127.0.0.1:8001", domains, out bucket, out domain), "an IP address is path-style");
                Check.False(S3VirtualHost.TryGetBucket("[::1]:8001", domains, out bucket, out domain), "an IPv6 address is path-style");
                Check.False(S3VirtualHost.TryGetBucket("bucket.s3.example.com", null, out bucket, out domain), "no base domains: path-style");
                Check.False(S3VirtualHost.TryGetBucket("evil/x.s3.example.com", domains, out bucket, out domain), "a Host header that is not a host name names no bucket");
                Check.Equal(null, S3VirtualHost.MatchBaseDomain("s3.example.com", new[] { "s3.example.com" }), "MatchBaseDomain is null for the base domain itself (S3Server PX-5 workaround)");
                Check.Equal("s3.example.com", S3VirtualHost.MatchBaseDomain("b.s3.example.com", domains), "MatchBaseDomain for a bucket host");
                return Task.CompletedTask;
            }));

            return cases;
        }

        #endregion

        #region Private-Methods

        private static AmazonS3Client Client(string url, bool pathStyle, LoopbackHttpClientFactory? loopback)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = url,
                ForcePathStyle = pathStyle,
                UseHttp = true,
                AuthenticationRegion = Region,
                MaxErrorRetry = 0
            };
            if (loopback != null) config.HttpClientFactory = loopback;
            return new AmazonS3Client(new BasicAWSCredentials(AccessKey, SecretKey), config);
        }

        private static async Task<byte[]> ReadAsync(AmazonS3Client s3, string bucket, string key, CancellationToken ct)
        {
            using (GetObjectResponse response = await s3.GetObjectAsync(bucket, key, ct).ConfigureAwait(false))
            using (MemoryStream buffer = new MemoryStream())
            {
                await response.ResponseStream.CopyToAsync(buffer, ct).ConfigureAwait(false);
                return buffer.ToArray();
            }
        }

        #endregion
    }
}
