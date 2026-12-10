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
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// <c>S3.AllowAnonymous</c>: with the default <c>true</c> a node verifies nothing (D14); with <c>false</c> every
    /// request must be signed with <c>S3.StaticAccessKey</c> and <c>S3.StaticSecretKey</c>.
    /// </summary>
    internal static class S3AuthenticationCases
    {
        #region Private-Members

        private const string AccessKey = "strict-access";
        private const string SecretKey = "strict-secret-key";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(new TestCaseDescriptor("S3Protocol", "AllowAnonymousDefault", "With S3.AllowAnonymous true (the default) a node accepts unsigned requests and any secret, as before", async ct =>
            {
                Check.True(new S3Settings().AllowAnonymous, "AllowAnonymous defaults to true");
                RestTestServer server = await SharedServer.GetAsync(ct);
                using (HttpClient http = new HttpClient())
                using (HttpResponseMessage response = await http.GetAsync(server.S3ServiceUrl + "/", ct))
                {
                    Check.Equal(200, (int)response.StatusCode, "unsigned ListBuckets");
                }

                using (AmazonS3Client wrong = Client(server.S3ServiceUrl!, "anything", "not-the-secret"))
                {
                    await wrong.ListBucketsAsync(ct);
                }
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "AllowAnonymousValidation", "S3.AllowAnonymous false needs a static access key and secret", _ =>
            {
                S3Settings settings = new S3Settings();
                settings.AllowAnonymous = false;
                Check.True(settings.Validate(out string? error), "false with the default keys is valid: " + error);
                settings.StaticSecretKey = "";
                Check.False(settings.Validate(out error), "false without a secret is refused");
                Check.True(error != null && error.Contains("S3.AllowAnonymous", StringComparison.Ordinal), "the error names the setting");
                settings.AllowAnonymous = true;
                Check.True(settings.Validate(out error), "true without a secret is valid");
                return Task.CompletedTask;
            }));

            cases.Add(new TestCaseDescriptor("S3Protocol", "AllowAnonymousFalse", "With S3.AllowAnonymous false: unsigned 403 AccessDenied, wrong secret 403 SignatureDoesNotMatch, wrong key 403 AccessDenied; the configured keys work for every upload form", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
                {
                    s.S3.AllowAnonymous = false;
                    s.S3.StaticAccessKey = AccessKey;
                    s.S3.StaticSecretKey = SecretKey;
                    s.S3.MultipartMinPartBytes = 0;
                }, ct))
                {
                    string url = server.S3ServiceUrl!;
                    string bucket = DbTest.NewContainerName();

                    using (HttpClient http = new HttpClient())
                    {
                        await ExpectRawAsync(http, HttpMethod.Get, url + "/", 403, "AccessDenied", "unsigned ListBuckets", ct);
                        await ExpectRawAsync(http, HttpMethod.Put, url + "/" + bucket, 403, "AccessDenied", "unsigned CreateBucket", ct);
                        await ExpectRawAsync(http, HttpMethod.Delete, url + "/" + bucket + "?cors", 403, "AccessDenied", "an unsigned unsupported subresource is refused by authentication first", ct);
                    }

                    using (HttpResponseMessage rest = await server.Client.GetAsync("/v1.0/containers/" + bucket, ct))
                    {
                        Check.Equal(404, (int)rest.StatusCode, "the unsigned CreateBucket created nothing");
                    }

                    using (AmazonS3Client wrongSecret = Client(url, AccessKey, "not-the-secret"))
                    {
                        await ExpectSdkAsync(() => wrongSecret.ListBucketsAsync(ct), 403, "SignatureDoesNotMatch", "wrong secret");
                        await ExpectSdkAsync(() => wrongSecret.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct), 403, "SignatureDoesNotMatch", "wrong secret CreateBucket");
                    }

                    using (AmazonS3Client wrongKey = Client(url, "someone-else", SecretKey))
                    {
                        await ExpectSdkAsync(() => wrongKey.ListBucketsAsync(ct), 403, "AccessDenied", "unknown access key");
                    }

                    using (AmazonS3Client s3 = Client(url, AccessKey, SecretKey))
                    {
                        await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }, ct);
                        Check.True((await s3.ListBucketsAsync(ct)).Buckets.Exists(b => b.BucketName == bucket), "bucket listed");

                        // Streaming (chunked) signed upload, the SDK's default, and a signed single-chunk payload.
                        byte[] large = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 17);
                        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "streamed", InputStream = new MemoryStream(large) }, ct);
                        await ExpectBodyAsync(s3, bucket, "streamed", large, ct);
                        byte[] small = Encoding.UTF8.GetBytes("signed-payload-" + Guid.NewGuid().ToString("N"));
                        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "signed", InputStream = new MemoryStream(small), UseChunkEncoding = false }, ct);
                        await ExpectBodyAsync(s3, bucket, "signed", small, ct);

                        // Multipart, with a Content-Type on initiation.
                        InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "mp", ContentType = "text/plain" }, ct);
                        UploadPartResponse part1 = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(small) }, ct);
                        UploadPartResponse part2 = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId, PartNumber = 2, InputStream = new MemoryStream(small), UseChunkEncoding = false }, ct);
                        CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = bucket, Key = "mp", UploadId = init.UploadId };
                        complete.AddPartETags(new List<PartETag> { new PartETag(1, part1.ETag), new PartETag(2, part2.ETag) });
                        await s3.CompleteMultipartUploadAsync(complete, ct);
                        byte[] both = new byte[small.Length * 2];
                        Buffer.BlockCopy(small, 0, both, 0, small.Length);
                        Buffer.BlockCopy(small, 0, both, small.Length, small.Length);
                        await ExpectBodyAsync(s3, bucket, "mp", both, ct);

                        await s3.PutObjectTaggingAsync(new PutObjectTaggingRequest { BucketName = bucket, Key = "signed", Tagging = new Tagging { TagSet = new List<Tag> { new Tag { Key = "k", Value = "v" } } } }, ct);
                        Check.Equal("v", (await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "signed" }, ct)).Tagging[0].Value, "tagging round-trips");
                        Check.Equal(3, (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct)).KeyCount ?? -1, "three objects listed");

                        // Signature Version 4 presigned URLs are refused: S3Server 8.1.2 verifies only signatures in the
                        // Authorization header, so a node cannot check one and must not accept it (docs/S3_API.md).
                        string presigned = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = bucket, Key = "signed", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP });
                        using (HttpClient http = new HttpClient())
                        {
                            await ExpectRawAsync(http, HttpMethod.Get, presigned, 403, "AccessDenied", "presigned GET", ct);
                        }

                        // A signed request for an unsupported subresource gets 501 after authentication.
                        try
                        {
                            await s3.DeleteCORSConfigurationAsync(new DeleteCORSConfigurationRequest { BucketName = bucket }, ct);
                            throw new InvalidOperationException("DeleteBucketCors succeeded");
                        }
                        catch (AmazonS3Exception ex)
                        {
                            Check.Equal(501, (int)ex.StatusCode, "signed DeleteBucketCors");
                        }

                        foreach (string key in new string[] { "streamed", "signed", "mp" })
                        {
                            await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = key }, ct);
                        }

                        await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = bucket }, ct);
                    }
                }
            }));

            return cases;
        }

        #endregion

        #region Private-Methods

        private static AmazonS3Client Client(string url, string accessKey, string secretKey)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = url,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1",
                MaxErrorRetry = 0,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };
            return new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config);
        }

        private static async Task ExpectBodyAsync(AmazonS3Client s3, string bucket, string key, byte[] expected, CancellationToken ct)
        {
            using (GetObjectResponse get = await s3.GetObjectAsync(bucket, key, ct).ConfigureAwait(false))
            using (MemoryStream buffer = new MemoryStream())
            {
                await get.ResponseStream.CopyToAsync(buffer, ct).ConfigureAwait(false);
                Check.Equal(expected.Length, (int)buffer.Length, key + ": length");
                Check.True(buffer.ToArray().AsSpan().SequenceEqual(expected), key + ": bytes round-trip");
            }
        }

        private static async Task ExpectRawAsync(HttpClient http, HttpMethod method, string url, int status, string code, string label, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
            {
                Check.Equal(status, (int)response.StatusCode, label + ": status");
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.True(text.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": code " + code + ", got " + text);
            }
        }

        private static async Task ExpectSdkAsync(Func<Task> call, int status, string code, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, (int)ex.StatusCode, label + ": status");
                Check.Equal(code, ex.ErrorCode, label + ": error code");
                return;
            }

            throw new InvalidOperationException(label + ": expected " + code + " but the request succeeded");
        }

        #endregion
    }
}
