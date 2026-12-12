namespace Test.Shared.Suites.Warden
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
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Test.Shared.ExternalClients;
    using Touchstone.Core;

    /// <summary>
    /// Virtual-hosted-style addressing through Warden (S17 in <c>S3_IMPROVEMENTS_PLAN.md</c>): AWSSDK.S3 at its default
    /// (virtual-hosted) addressing against a tenant's own <c>S3BaseDomain</c> and against a shared
    /// <c>DataPlane.S3Protocol.BaseDomains</c> entry, through the loopback test resolver. The signature is verified against
    /// the Host it was made for, the bucket resolves in the credential's tenant and is forwarded path-style with its
    /// backend name; paths in responses (<c>Location</c>, <c>Resource</c>) use the request's style, and backend names are
    /// never shown. Path-style keeps working on both base domains. The case of <see cref="WardenS3EndToEndSuite"/> named
    /// <c>VirtualHosted</c>.
    /// </summary>
    public static class WardenS3VirtualHostCases
    {
        #region Private-Members

        private const string TenantDomain = "s3.tenant-v.test";
        private const string SharedDomain = "s3.localhost";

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
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                h.Settings.DataPlane.S3Protocol.BaseDomains = new List<string> { "*." + SharedDomain.ToUpperInvariant() };
                int port = h.Settings.DataPlane.S3.Port;
                Tenant v = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-v", S3BaseDomain = TenantDomain }, ct).ConfigureAwait(false);
                Tenant w = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-w" }, ct).ConfigureAwait(false);
                CredentialSecret adminV = await h.CredentialAsync(v.Id, "admin@v.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret adminW = await h.CredentialAsync(w.Id, "admin@w.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                LoopbackHttpClientFactory loopback = new LoopbackHttpClientFactory();
                byte[] payload = RandomNumberGenerator.GetBytes(48 * 1024 + 3);

                // The tenant's own base domain.
                using (AmazonS3Client s3 = Client("http://" + TenantDomain + ":" + port, false, adminV, loopback))
                {
                    await s3.PutBucketAsync("photos", ct).ConfigureAwait(false);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = "photos", Key = "dir/a b.bin", InputStream = new MemoryStream(payload) }, ct).ConfigureAwait(false);
                    Check.True(loopback.Hosts.Any(x => x.StartsWith("photos." + TenantDomain + ":", StringComparison.Ordinal)), "the SDK addressed the bucket by host: " + String.Join(", ", loopback.Hosts.Distinct()));
                    Check.True(Enumerable.SequenceEqual(payload, await ReadAsync(s3, "photos", "dir/a b.bin", ct).ConfigureAwait(false)), "GetObject (virtual-hosted, tenant base domain)");

                    ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "photos" }, ct).ConfigureAwait(false);
                    Check.Equal("photos", list.Name, "ListObjectsV2 names the frontend bucket");
                    Check.Equal("dir/a b.bin", String.Join(",", list.S3Objects.Select(o => o.Key)), "ListObjectsV2 (virtual-hosted)");

                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "photos", SourceKey = "dir/a b.bin", DestinationBucket = "photos", DestinationKey = "copy.bin" }, ct).ConfigureAwait(false);
                    Check.True(Enumerable.SequenceEqual(payload, await ReadAsync(s3, "photos", "copy.bin", ct).ConfigureAwait(false)), "CopyObject (virtual-hosted)");

                    InitiateMultipartUploadResponse initiated = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = "photos", Key = "mp.bin" }, ct).ConfigureAwait(false);
                    Check.Equal("photos", initiated.BucketName, "CreateMultipartUpload names the frontend bucket");
                    UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = "photos", Key = "mp.bin", UploadId = initiated.UploadId, PartNumber = 1, InputStream = new MemoryStream(payload) }, ct).ConfigureAwait(false);
                    CompleteMultipartUploadResponse completed = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = "photos", Key = "mp.bin", UploadId = initiated.UploadId, PartETags = new List<PartETag> { new PartETag(1, part.ETag) } }, ct).ConfigureAwait(false);
                    Check.Equal("photos", completed.BucketName, "CompleteMultipartUpload names the frontend bucket");
                    Check.Equal("http://photos." + TenantDomain + ":" + port + "/mp.bin", completed.Location, "CompleteMultipartUpload Location: an absolute URL in the virtual-hosted style on Warden's host, no backend name (S01.4)");

                    string presigned = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = "photos", Key = "copy.bin", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP }).ConfigureAwait(false);
                    Check.Equal("photos." + TenantDomain, new Uri(presigned).Host, "the presigned URL is virtual-hosted");
                    using (HttpClient http = loopback.CreateHttpClient())
                    {
                        using (HttpResponseMessage fetched = await http.GetAsync(presigned, ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)fetched.StatusCode, "presigned GET through Warden (virtual-hosted)");
                            Check.True(Enumerable.SequenceEqual(payload, await fetched.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)), "presigned GET bytes");
                        }

                        using (HttpResponseMessage anonymous = await http.GetAsync("http://photos." + TenantDomain + ":" + port + "/copy.bin", ct).ConfigureAwait(false))
                        {
                            string body = await anonymous.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(403, (int)anonymous.StatusCode, "an anonymous virtual-hosted request is refused: " + body);
                        }

                        // Errors name the resource in the request's style: the key alone, never the bucket or its backend name.
                        string missing = await SignedErrorAsync(http, HttpMethod.Get, "http://nothere." + TenantDomain + ":" + port + "/k", null, adminV, ct).ConfigureAwait(false);
                        Check.True(missing.Contains("<Code>NoSuchBucket</Code>", StringComparison.Ordinal) && missing.Contains("<Resource>/k</Resource>", StringComparison.Ordinal), "Warden's NoSuchBucket names /k: " + missing);
                        string acl = await SignedErrorAsync(http, HttpMethod.Put, "http://photos." + TenantDomain + ":" + port + "/acl.bin", new Dictionary<string, string> { { "x-amz-acl", "public-read" } }, adminV, ct).ConfigureAwait(false);
                        Check.True(acl.Contains("<Code>AccessControlListNotSupported</Code>", StringComparison.Ordinal), "a refused ACL (virtual-hosted): " + acl);
                        Check.True(acl.Contains("<Resource>/acl.bin</Resource>", StringComparison.Ordinal) && !acl.Contains("wx-", StringComparison.Ordinal), "the refused ACL names /acl.bin, no backend name: " + acl);
                    }

                    try
                    {
                        PutObjectRequest refused = new PutObjectRequest { BucketName = "photos", Key = "acl.bin", ContentBody = "x" };
                        refused.CannedACL = S3CannedACL.PublicRead;
                        await s3.PutObjectAsync(refused, ct).ConfigureAwait(false);
                        throw new Exception("Assertion failed: a public-read ACL through Warden should be refused");
                    }
                    catch (AmazonS3Exception ex)
                    {
                        Check.Equal("AccessControlListNotSupported", ex.ErrorCode, "a refused ACL (virtual-hosted)");
                    }

                    await ExpectNoSuchBucketAsync(() => s3.GetObjectAsync("nothere", "k", ct)).ConfigureAwait(false);

                    // Another tenant's credential under this tenant's base domain is a tenant conflict.
                    using (AmazonS3Client other = Client("http://" + TenantDomain + ":" + port, false, adminW, loopback))
                    {
                        try
                        {
                            await other.GetObjectMetadataAsync("photos", "copy.bin", ct).ConfigureAwait(false);
                            throw new Exception("Assertion failed: tenant W's credential on tenant V's base domain should be refused");
                        }
                        catch (AmazonS3Exception ex)
                        {
                            Check.Equal(400, (int)ex.StatusCode, "tenant conflict: " + ex.Message);
                        }
                    }

                    // Path-style on the tenant's base domain itself.
                    using (AmazonS3Client path = Client("http://" + TenantDomain + ":" + port, true, adminV, loopback))
                    {
                        Check.True(Enumerable.SequenceEqual(payload, await ReadAsync(path, "photos", "copy.bin", ct).ConfigureAwait(false)), "path-style on the tenant's base domain");
                        Check.Equal("photos", String.Join(",", (await path.ListBucketsAsync(ct).ConfigureAwait(false)).Buckets.Select(b => b.BucketName)), "path-style ListBuckets on the tenant's base domain");
                    }
                }

                // The shared base domain: the tenant comes from the credential.
                using (AmazonS3Client shared = Client("http://" + SharedDomain + ":" + port, false, adminW, loopback))
                using (AmazonS3Client sharedV = Client("http://" + SharedDomain + ":" + port, false, adminV, loopback))
                {
                    await shared.PutBucketAsync("photos", ct).ConfigureAwait(false);
                    await shared.PutObjectAsync(new PutObjectRequest { BucketName = "photos", Key = "w.txt", ContentBody = "tenant w" }, ct).ConfigureAwait(false);
                    Check.True(Enumerable.SequenceEqual(Encoding.UTF8.GetBytes("tenant w"), await ReadAsync(shared, "photos", "w.txt", ct).ConfigureAwait(false)), "tenant W through the shared base domain");
                    Check.True(Enumerable.SequenceEqual(payload, await ReadAsync(sharedV, "photos", "copy.bin", ct).ConfigureAwait(false)), "tenant V's own photos through the shared base domain");
                    await ExpectNoSuchKeyAsync(() => sharedV.GetObjectAsync("photos", "w.txt", ct)).ConfigureAwait(false);

                    DeleteObjectsResponse deleted = await shared.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = "photos", Objects = new List<KeyVersion> { new KeyVersion { Key = "w.txt" } } }, ct).ConfigureAwait(false);
                    Check.Equal(1, deleted.DeletedObjects.Count, "DeleteObjects (virtual-hosted, POST /?delete)");
                    await shared.DeleteBucketAsync("photos", ct).ConfigureAwait(false);

                    DeleteObjectsResponse cleared = await sharedV.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = "photos", Objects = new List<KeyVersion> { new KeyVersion { Key = "dir/a b.bin" }, new KeyVersion { Key = "copy.bin" }, new KeyVersion { Key = "mp.bin" } } }, ct).ConfigureAwait(false);
                    Check.Equal(3, cleared.DeletedObjects.Count, "DeleteObjects of three keys (virtual-hosted)");
                    await sharedV.DeleteBucketAsync("photos", ct).ConfigureAwait(false);
                }

                // Path-style on the shared base domain and on 127.0.0.1.
                using (AmazonS3Client path = Client("http://" + SharedDomain + ":" + port, true, adminV, loopback))
                {
                    Check.Equal(0, (await path.ListBucketsAsync(ct).ConfigureAwait(false)).Buckets?.Count ?? 0, "path-style ListBuckets on the shared base domain");
                }

                using (AmazonS3Client path = h.S3Client(adminV))
                {
                    await path.PutBucketAsync("plain", ct).ConfigureAwait(false);
                    await path.DeleteBucketAsync("plain", ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// boto3 (<c>tests/boto3/s3_trailers.py</c>) and the AWS SDK for JavaScript v3 (<c>tests/aws-sdk-js/s3_trailers.mjs</c>)
        /// with virtual-hosted addressing through Warden's TLS listener on a shared base domain, with a wildcard
        /// certificate (<c>*.s3.localhost</c>) and a loopback resolver: uploads with trailers, single-part and multipart,
        /// read back byte for byte. The case of <see cref="WardenS3EndToEndSuite"/> named <c>VirtualHostedSdks</c>.
        /// </summary>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunSdksAsync(CancellationToken ct)
        {
            ExternalTool node = ExternalToolResolver.Resolve(ExternalToolEnum.Node);
            using (WardenTestCertificate cert = WardenTestCertificate.Current())
            {
                WardenHarnessOptions options = new WardenHarnessOptions();
                options.NodeCount = 1;
                options.Websockets = false;
                options.McpHttp = false;
                options.McpTcp = false;
                options.Resp = false;
                options.Configure = w =>
                {
                    w.DataPlane.S3.Ssl = true;
                    w.DataPlane.S3.PemCertificateFile = cert.PemCertificateFile;
                    w.DataPlane.S3.PemPrivateKeyFile = cert.PemPrivateKeyFile;
                    w.DataPlane.S3Protocol.BaseDomains = new List<string> { SharedDomain };
                };

                await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
                {
                    string url = "https://" + SharedDomain + ":" + h.Settings.DataPlane.S3.Port;
                    Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-sdk-virtual" }, ct).ConfigureAwait(false);
                    CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@sdk-virtual.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);

                    {
                        ExternalTool boto3 = await InteropPackages.Boto3Async(ct).ConfigureAwait(false);
                        string script = ClientPins.RepositoryPath("tests", "boto3", "s3_trailers.py") ?? throw new InvalidOperationException("tests/boto3/s3_trailers.py not found");
                        ExternalRunRequest request = new ExternalRunRequest("-I", script, "--endpoint", url, "--expect-trailer", "--addressing", "virtual", "--resolve-loopback");
                        request.Environment["PEPPERX_S3_ACCESS_KEY"] = admin.Credential.AccessKey;
                        request.Environment["PEPPERX_S3_SECRET_KEY"] = admin.SecretKey;
                        request.Environment["AWS_CA_BUNDLE"] = cert.PemCertificateFile;
                        request.Timeout = TimeSpan.FromMinutes(5);
                        ExternalRunResult result = await boto3.RunAsync(request, ct).ConfigureAwait(false);
                        Check.Equal(0, result.ExitCode, "s3_trailers.py --addressing virtual through Warden over TLS: " + result.Describe());
                    }

                    {
                        string dir = await InteropPackages.AwsSdkJsAsync(ct).ConfigureAwait(false);
                        ExternalRunRequest request = new ExternalRunRequest(Path.Combine(dir, "s3_trailers.mjs"), "--endpoint", url, "--expect-trailer", "--addressing", "virtual", "--resolve-loopback");
                        request.WorkDirectory = dir;
                        request.Environment["PEPPERX_S3_ACCESS_KEY"] = admin.Credential.AccessKey;
                        request.Environment["PEPPERX_S3_SECRET_KEY"] = admin.SecretKey;
                        request.Environment["NODE_EXTRA_CA_CERTS"] = cert.PemCertificateFile;
                        request.Timeout = TimeSpan.FromMinutes(5);
                        ExternalRunResult result = await node.RunAsync(request, ct).ConfigureAwait(false);
                        Check.Equal(0, result.ExitCode, "s3_trailers.mjs --addressing virtual through Warden over TLS: " + result.Describe());
                    }
                }
            }
        }

        #endregion

        #region Private-Methods

        private static AmazonS3Client Client(string url, bool pathStyle, CredentialSecret credential, LoopbackHttpClientFactory loopback)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = url,
                ForcePathStyle = pathStyle,
                UseHttp = true,
                AuthenticationRegion = WardenHarness.S3Region,
                MaxErrorRetry = 0,
                HttpClientFactory = loopback
            };
            return new AmazonS3Client(new BasicAWSCredentials(credential.Credential.AccessKey, credential.SecretKey), config);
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

        private static async Task<string> SignedErrorAsync(HttpClient http, HttpMethod method, string url, Dictionary<string, string>? extra, CredentialSecret credential, CancellationToken ct)
        {
            Uri uri = new Uri(url);
            Dictionary<string, string> headers = S3RawSigner.SignHeaders(method.Method, uri, "UNSIGNED-PAYLOAD", extra, credential.Credential.AccessKey, credential.SecretKey, WardenHarness.S3Region, DateTime.UtcNow);
            using (HttpRequestMessage request = new HttpRequestMessage(method, uri))
            {
                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                if (method == HttpMethod.Put) request.Content = new ByteArrayContent(Encoding.ASCII.GetBytes("x"));
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.True((int)response.StatusCode >= 400, method.Method + " " + url + " fails: " + (int)response.StatusCode + " " + body);
                    return body;
                }
            }
        }

        private static async Task ExpectNoSuchBucketAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                throw new Exception("Assertion failed: expected NoSuchBucket");
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal("NoSuchBucket", ex.ErrorCode, "a bucket the tenant does not have (virtual-hosted)");
            }
        }

        private static async Task ExpectNoSuchKeyAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                throw new Exception("Assertion failed: expected NoSuchKey");
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal("NoSuchKey", ex.ErrorCode, "tenant V does not see tenant W's key in its own bucket of the same name");
            }
        }

        #endregion
    }
}
