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
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core.Models;
    using SyslogLogging;
    using Touchstone.Core;

    /// <summary>
    /// W9.6: the AWS SDK for .NET through Warden's S3 listener to an in-process PepperX node (Memory mode), with the
    /// container namespace either faked (<see cref="InMemoryS3ContainerResolver"/>) or Warden's own (W7, the default
    /// wiring: <see cref="NamespaceS3ContainerResolver"/> over <c>Database.Containers</c>). CRUD, copy (with source
    /// authorization), multipart, presigned URLs, streaming uploads, ListBuckets from the namespace, backend names never
    /// shown, two tenants with the same bucket name, CreateBucket and DeleteBucket through the namespace, wrong secret,
    /// another tenant's credential, a read-only credential, expired presigned URLs, anonymous, unsupported, and
    /// virtual-host requests.
    /// </summary>
    public static class WardenS3EndToEndSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "WardenS3EndToEnd",
                displayName: "Warden S3 data plane end to end",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenS3EndToEnd", "AwsSdk", "AWS SDK through Warden to PepperX: tenants, RBAC, rewrites, presigned URLs", ct => AwsSdkAsync(false, ct)),
                    new TestCaseDescriptor("WardenS3EndToEnd", "AwsSdkNamespace", "The same through Warden's own container namespace (W7): buckets are frontend containers", ct => AwsSdkAsync(true, ct))
                });
        }

        private static async Task<List<AuditRecord>> ContainerEventsAsync(WardenServer server, string tenantId, CancellationToken ct)
        {
            AuditFilter filter = new AuditFilter { EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.ContainerProvisioned, AuditEventTypeEnum.ContainerDeleted } };
            PepperX.Warden.Core.Responses.EnumerationResult<AuditRecord> page = await server.Audit!.EnumerateAsync(tenantId, filter, null, ct).ConfigureAwait(false);
            return page.Objects;
        }

        private static async Task<string?> StateOfAsync(WardenServer server, InMemoryS3ContainerResolver fake, bool useNamespace, string tenantId, string name, CancellationToken ct)
        {
            if (!useNamespace) return fake.StateOf(tenantId, name);
            FrontendContainer? container = await server.Database!.Containers.ReadByNameAsync(tenantId, name, ct).ConfigureAwait(false);
            return container?.State.ToString();
        }

        private static async Task AwsSdkAsync(bool useNamespace, CancellationToken ct)
        {
            await using (RestTestServer node = await RestTestServer.StartAsync(TestTargetEnum.Memory, true, false, false, false, null, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                WardenSettings settings = NewSettings(node);
                LoggingModule logging = new LoggingModule();
                logging.Settings.EnableConsole = false;
                InMemoryS3ContainerResolver containers = new InMemoryS3ContainerResolver();

                using (CancellationTokenSource cts = new CancellationTokenSource())
                using (WardenServer server = new WardenServer(settings, logging))
                {
                    if (!useNamespace) server.S3Containers = containers;
                    TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    server.Started += (s, e) => started.TrySetResult(true);
                    Task run = server.RunAsync(cts.Token);
                    await Task.WhenAny(started.Task, run, Task.Delay(20000, ct)).ConfigureAwait(false);
                    if (run.IsFaulted) throw run.Exception!.GetBaseException();
                    Check.True(started.Task.IsCompleted, "Warden started");
                    Check.NotNull(server.S3, "S3 handler registered");
                    IS3ContainerResolver resolver = server.S3Containers!;
                    Check.Equal(useNamespace, resolver is NamespaceS3ContainerResolver, "S3 buckets come from the namespace by default");
                    await WaitForOriginAsync(server, ct).ConfigureAwait(false);

                    int port = settings.DataPlane.S3.Port;
                    string endpoint = "http://127.0.0.1:" + port;
                    byte[]? secretKey;
                    KeyMaterial.TryDecode(settings.Auth.SecretEncryptionKey, out secretKey);
                    CredentialService credentials = new CredentialService(server.Database!, new SecretProtector(secretKey!));
                    TenantService tenants = new TenantService(server.Database!);
                    UserService users = new UserService(server.Database!, new IdentityOptions { PasswordIterations = 1000 });
                    AssignmentService assignments = new AssignmentService(server.Database!);

                    Tenant a = await tenants.CreateAsync(new Tenant { Name = "tenant-a", S3BaseDomain = "s3.tenant-a.test" }, ct).ConfigureAwait(false);
                    Tenant b = await tenants.CreateAsync(new Tenant { Name = "tenant-b" }, ct).ConfigureAwait(false);
                    CredentialSecret adminA = await CredentialAsync(users, credentials, assignments, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                    CredentialSecret adminB = await CredentialAsync(users, credentials, assignments, b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                    CredentialSecret viewerA = await CredentialAsync(users, credentials, assignments, a.Id, "viewer@a.example", BuiltInRoles.Viewer, ct).ConfigureAwait(false);

                    using (AmazonS3Client s3a = Client(endpoint, adminA))
                    using (AmazonS3Client s3b = Client(endpoint, adminB))
                    using (AmazonS3Client viewer = Client(endpoint, viewerA))
                    {
                        // Buckets: created through the namespace, listed from it, backend names never shown.
                        await s3a.PutBucketAsync("images", ct).ConfigureAwait(false);
                        await s3a.PutBucketAsync("archive", ct).ConfigureAwait(false);
                        Check.Equal("Active", await StateOfAsync(server, containers, useNamespace, a.Id, "images", ct).ConfigureAwait(false), "create finished in the namespace");
                        S3BucketMapping images = (await resolver.ResolveAsync(a.Id, "images", ct).ConfigureAwait(false))!;
                        S3BucketMapping archive = (await resolver.ResolveAsync(a.Id, "archive", ct).ConfigureAwait(false))!;
                        if (useNamespace)
                        {
                            // The bucket exists on the node under its backend name only.
                            using (HttpResponseMessage backend = await http.GetAsync(node.BaseUrl.TrimEnd('/') + "/v1.0/containers/" + images.BackendName, ct).ConfigureAwait(false))
                            {
                                Check.Equal(200, (int)backend.StatusCode, "the backend container exists on the node");
                            }

                            using (HttpResponseMessage frontend = await http.GetAsync(node.BaseUrl.TrimEnd('/') + "/v1.0/containers/images", ct).ConfigureAwait(false))
                            {
                                Check.Equal(404, (int)frontend.StatusCode, "no node container carries the frontend name");
                            }
                        }

                        Check.True(images.BackendName.StartsWith("wx-", StringComparison.Ordinal), "backend name");
                        ListBucketsResponse listed = await s3a.ListBucketsAsync(ct).ConfigureAwait(false);
                        Check.Equal("archive,images", Names(listed.Buckets), "ListBuckets answered from the namespace");
                        await ExpectErrorAsync(() => s3a.PutBucketAsync("images", ct), 409, "BucketAlreadyOwnedByYou", "create an existing bucket").ConfigureAwait(false);
                        await ExpectErrorAsync(() => s3a.PutBucketAsync("Bad_Name", ct), 400, "InvalidBucketName", "invalid bucket name").ConfigureAwait(false);

                        // Objects: single PutObject with a streaming (chunk-signed) body, read back.
                        await s3a.PutObjectAsync(new PutObjectRequest { BucketName = "images", Key = "hello.txt", ContentBody = "hello from tenant a" }, ct).ConfigureAwait(false);
                        Check.Equal("hello from tenant a", await ReadAsync(s3a, "images", "hello.txt", ct).ConfigureAwait(false), "GetObject through Warden");
                        GetObjectMetadataResponse head = await s3a.GetObjectMetadataAsync("images", "hello.txt", ct).ConfigureAwait(false);
                        Check.Equal(19L, head.ContentLength, "HeadObject");

                        ListObjectsV2Response objects = await s3a.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "images" }, ct).ConfigureAwait(false);
                        Check.Equal("images", objects.Name, "ListObjectsV2 names the frontend bucket");
                        Check.Equal(1, objects.S3Objects?.Count ?? 0, "one object");
                        ListObjectsResponse objectsV1 = await s3a.ListObjectsAsync(new ListObjectsRequest { BucketName = "images" }, ct).ConfigureAwait(false);
                        Check.Equal("images", objectsV1.Name, "ListObjects names the frontend bucket");

                        // Copy within and across buckets (x-amz-copy-source rewritten).
                        await s3a.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "images", SourceKey = "hello.txt", DestinationBucket = "images", DestinationKey = "copy.txt" }, ct).ConfigureAwait(false);
                        await s3a.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "images", SourceKey = "hello.txt", DestinationBucket = "archive", DestinationKey = "hello.txt" }, ct).ConfigureAwait(false);
                        Check.Equal("hello from tenant a", await ReadAsync(s3a, "archive", "hello.txt", ct).ConfigureAwait(false), "cross-bucket copy");
                        await ExpectErrorAsync(() => s3a.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "nothere", SourceKey = "x", DestinationBucket = "images", DestinationKey = "y" }, ct), 404, "NoSuchBucket", "copy from a missing bucket").ConfigureAwait(false);

                        // Multipart: results carry frontend names.
                        byte[] part1 = RandomNumberGenerator.GetBytes(5 * 1024 * 1024);
                        byte[] part2 = RandomNumberGenerator.GetBytes(1024);
                        InitiateMultipartUploadResponse init = await s3a.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = "images", Key = "big.bin" }, ct).ConfigureAwait(false);
                        Check.Equal("images", init.BucketName, "CreateMultipartUpload names the frontend bucket");
                        UploadPartResponse up1 = await s3a.UploadPartAsync(new UploadPartRequest { BucketName = "images", Key = "big.bin", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(part1) }, ct).ConfigureAwait(false);
                        UploadPartResponse up2 = await s3a.UploadPartAsync(new UploadPartRequest { BucketName = "images", Key = "big.bin", UploadId = init.UploadId, PartNumber = 2, InputStream = new MemoryStream(part2) }, ct).ConfigureAwait(false);
                        ListPartsResponse parts = await s3a.ListPartsAsync(new ListPartsRequest { BucketName = "images", Key = "big.bin", UploadId = init.UploadId }, ct).ConfigureAwait(false);
                        Check.Equal("images", parts.BucketName, "ListParts names the frontend bucket");
                        ListMultipartUploadsResponse uploads = await s3a.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = "images" }, ct).ConfigureAwait(false);
                        Check.Equal("images", uploads.BucketName, "ListMultipartUploads names the frontend bucket");
                        CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = "images", Key = "big.bin", UploadId = init.UploadId };
                        complete.AddPartETags(new List<PartETag> { new PartETag(1, up1.ETag), new PartETag(2, up2.ETag) });
                        CompleteMultipartUploadResponse completed = await s3a.CompleteMultipartUploadAsync(complete, ct).ConfigureAwait(false);
                        Check.Equal("images", completed.BucketName, "CompleteMultipartUpload names the frontend bucket");
                        Check.False((completed.Location ?? String.Empty).Contains("wx-", StringComparison.Ordinal), "Location names the frontend bucket: " + completed.Location);
                        GetObjectMetadataResponse bigHead = await s3a.GetObjectMetadataAsync("images", "big.bin", ct).ConfigureAwait(false);
                        Check.Equal((long)(part1.Length + part2.Length), bigHead.ContentLength, "assembled size");

                        // Error bodies name the frontend bucket (raw request signed by the test's own signer).
                        using (HttpResponseMessage missing = await SignedAsync(http, HttpMethod.Get, port, "/images/missing.txt", "", adminA, DateTime.UtcNow, ct).ConfigureAwait(false))
                        {
                            string body = await missing.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(404, (int)missing.StatusCode, "missing key: " + body);
                            Check.True(body.Contains("NoSuchKey", StringComparison.Ordinal), "NoSuchKey");
                            Check.False(body.Contains(images.BackendName, StringComparison.Ordinal), "error body never shows the backend name: " + body);
                        }

                        // Presigned URLs: the SDK's own, and an expired one.
                        string url = s3a.GetPreSignedURL(new GetPreSignedUrlRequest { BucketName = "images", Key = "hello.txt", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP });
                        using (HttpResponseMessage presigned = await http.GetAsync(url, ct).ConfigureAwait(false))
                        {
                            Check.Equal(200, (int)presigned.StatusCode, "presigned GET: " + await presigned.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                            Check.Equal("hello from tenant a", await presigned.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "presigned content");
                        }

                        SigV4Request expired = new SigV4Request();
                        expired.Method = "GET";
                        expired.RawPath = "/images/hello.txt";
                        Dictionary<string, string> expiredHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        expiredHeaders["Host"] = "127.0.0.1:" + port;
                        expired.Headers = expiredHeaders;
                        WardenS3Suite.Presign(expired, adminA.Credential.AccessKey, adminA.SecretKey, DateTime.UtcNow.AddHours(-2), 60);
                        using (HttpResponseMessage old = await http.GetAsync(endpoint + expired.RawPath + "?" + expired.RawQuery, ct).ConfigureAwait(false))
                        {
                            string body = await old.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(403, (int)old.StatusCode, "expired presigned URL: " + body);
                            Check.True(body.Contains("<Code>AccessDenied</Code>", StringComparison.Ordinal) && body.Contains("expired", StringComparison.Ordinal), "S3 XML says it expired");
                        }

                        // Replayed request outside the skew window.
                        using (HttpResponseMessage replay = await SignedAsync(http, HttpMethod.Get, port, "/images/hello.txt", "", adminA, DateTime.UtcNow.AddMinutes(-16), ct).ConfigureAwait(false))
                        {
                            string body = await replay.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(403, (int)replay.StatusCode, "request signed 16 minutes ago");
                            Check.True(body.Contains("RequestTimeTooSkewed", StringComparison.Ordinal), "RequestTimeTooSkewed: " + body);
                        }

                        // Wrong secret.
                        using (AmazonS3Client wrong = Client(endpoint, new CredentialSecret(adminA.Credential, adminA.SecretKey + "x")))
                        {
                            await ExpectErrorAsync(() => wrong.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "images" }, ct), 403, "AccessDenied", "wrong secret").ConfigureAwait(false);
                        }

                        // Tenant B: same bucket name, separate data; never sees tenant A's buckets.
                        ListBucketsResponse emptyB = await s3b.ListBucketsAsync(ct).ConfigureAwait(false);
                        Check.Equal(String.Empty, Names(emptyB.Buckets), "tenant B sees no buckets");
                        await ExpectErrorAsync(() => s3b.GetObjectAsync("images", "hello.txt", ct), 404, "NoSuchBucket", "tenant B cannot reach tenant A's bucket").ConfigureAwait(false);
                        await s3b.PutBucketAsync("images", ct).ConfigureAwait(false);
                        await s3b.PutObjectAsync(new PutObjectRequest { BucketName = "images", Key = "hello.txt", ContentBody = "tenant b" }, ct).ConfigureAwait(false);
                        Check.Equal("tenant b", await ReadAsync(s3b, "images", "hello.txt", ct).ConfigureAwait(false), "tenant B reads its own images");
                        Check.Equal("hello from tenant a", await ReadAsync(s3a, "images", "hello.txt", ct).ConfigureAwait(false), "tenant A still reads its own images");
                        await ExpectErrorAsync(() => s3b.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "archive", SourceKey = "hello.txt", DestinationBucket = "images", DestinationKey = "stolen" }, ct), 404, "NoSuchBucket", "tenant B cannot copy from tenant A's bucket").ConfigureAwait(false);

                        // A read-only credential: reads, but cannot write, delete, or copy into a bucket.
                        Check.Equal("hello from tenant a", await ReadAsync(viewer, "images", "hello.txt", ct).ConfigureAwait(false), "viewer reads");
                        Check.Equal("archive,images", Names((await viewer.ListBucketsAsync(ct).ConfigureAwait(false)).Buckets), "viewer lists buckets it can read");
                        await ExpectErrorAsync(() => viewer.PutObjectAsync(new PutObjectRequest { BucketName = "images", Key = "nope.txt", ContentBody = "x" }, ct), 403, "AccessDenied", "viewer cannot write").ConfigureAwait(false);
                        await ExpectErrorAsync(() => viewer.DeleteObjectAsync("images", "hello.txt", ct), 403, "AccessDenied", "viewer cannot delete").ConfigureAwait(false);
                        await ExpectErrorAsync(() => viewer.PutBucketAsync("viewerbucket", ct), 403, "AccessDenied", "viewer cannot create buckets").ConfigureAwait(false);

                        // CopyObject needs Read on the source: an editor of archive only cannot copy out of images.
                        CredentialSecret archiveEditor = await ScopedCredentialAsync(users, credentials, assignments, a.Id, "editor@a.example", BuiltInRoles.Editor, archive.ContainerId, ct).ConfigureAwait(false);
                        using (AmazonS3Client editor = Client(endpoint, archiveEditor))
                        {
                            await editor.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "archive", SourceKey = "hello.txt", DestinationBucket = "archive", DestinationKey = "again.txt" }, ct).ConfigureAwait(false);
                            await ExpectErrorAsync(() => editor.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "images", SourceKey = "hello.txt", DestinationBucket = "archive", DestinationKey = "leak.txt" }, ct), 403, "AccessDenied", "copy source without Read").ConfigureAwait(false);
                            Check.Equal("archive", Names((await editor.ListBucketsAsync(ct).ConfigureAwait(false)).Buckets), "a container-scoped editor lists only its bucket");
                        }

                        // Anonymous, unsupported, and virtual-host requests.
                        using (HttpResponseMessage anonymous = await http.GetAsync(endpoint + "/images/hello.txt", ct).ConfigureAwait(false))
                        {
                            string body = await anonymous.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(403, (int)anonymous.StatusCode, "anonymous refused");
                            Check.True(body.Contains("<Code>AccessDenied</Code>", StringComparison.Ordinal), "anonymous gets S3 XML: " + body);
                        }

                        using (HttpResponseMessage acl = await SignedAsync(http, HttpMethod.Get, port, "/images", "acl", adminA, DateTime.UtcNow, ct).ConfigureAwait(false))
                        {
                            Check.Equal(403, (int)acl.StatusCode, "unsupported subresource denied (fails closed)");
                        }

                        using (HttpResponseMessage virtualHost = await SignedAsync(http, HttpMethod.Get, port, "/hello.txt", "", adminA, DateTime.UtcNow, ct, "images.s3.tenant-a.test").ConfigureAwait(false))
                        {
                            string body = await virtualHost.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.Equal(400, (int)virtualHost.StatusCode, "virtual-host style refused: " + body);
                            Check.True(body.Contains("InvalidRequest", StringComparison.Ordinal), "InvalidRequest");
                        }

                        // DeleteBucket: refused while not empty (the mapping stays), then deleted.
                        await ExpectErrorAsync(() => s3a.DeleteBucketAsync("archive", ct), 409, "BucketNotEmpty", "delete a non-empty bucket").ConfigureAwait(false);
                        Check.Equal("Active", await StateOfAsync(server, containers, useNamespace, a.Id, "archive", ct).ConfigureAwait(false), "the failed delete restored the mapping");
                        await s3a.DeleteObjectAsync("archive", "hello.txt", ct).ConfigureAwait(false);
                        await s3a.DeleteObjectAsync("archive", "again.txt", ct).ConfigureAwait(false);
                        await s3a.DeleteBucketAsync("archive", ct).ConfigureAwait(false);
                        Check.Equal(null, await StateOfAsync(server, containers, useNamespace, a.Id, "archive", ct).ConfigureAwait(false), "the mapping is gone");
                        Check.Equal("images", Names((await s3a.ListBucketsAsync(ct).ConfigureAwait(false)).Buckets), "archive no longer listed");

                        // CreateBucket and DeleteBucket write the same container audit events as the REST container routes.
                        List<AuditRecord> events = await ContainerEventsAsync(server, a.Id, ct).ConfigureAwait(false);
                        Check.True(events.Exists(r => r.EventType == AuditEventTypeEnum.ContainerProvisioned && r.ResourceId == archive.ContainerId && r.Protocol == ProtocolEnum.S3), "CreateBucket is audited as ContainerProvisioned");
                        Check.True(events.Exists(r => r.EventType == AuditEventTypeEnum.ContainerDeleted && r.ResourceId == archive.ContainerId && r.Protocol == ProtocolEnum.S3 && r.ResourceType == "container"), "DeleteBucket is audited as ContainerDeleted");
                        if (useNamespace)
                        {
                            using (HttpResponseMessage gone = await http.GetAsync(node.BaseUrl.TrimEnd('/') + "/v1.0/containers/" + archive.BackendName, ct).ConfigureAwait(false))
                            {
                                Check.Equal(404, (int)gone.StatusCode, "the backend container was deleted on the node");
                            }

                            // The name is free again; a new bucket gets a new backend name.
                            await s3a.PutBucketAsync("archive", ct).ConfigureAwait(false);
                            S3BucketMapping again = (await resolver.ResolveAsync(a.Id, "archive", ct).ConfigureAwait(false))!;
                            Check.False(String.Equals(again.BackendName, archive.BackendName, StringComparison.Ordinal), "a recreated bucket has a new backend name");
                            Check.Equal(0, (await s3a.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "archive" }, ct).ConfigureAwait(false)).S3Objects?.Count ?? 0, "the recreated bucket is empty");
                            S3BucketMapping imagesB = (await resolver.ResolveAsync(b.Id, "images", ct).ConfigureAwait(false))!;
                            Check.False(String.Equals(imagesB.BackendName, images.BackendName, StringComparison.Ordinal), "tenants A and B have different backend containers for images");
                        }

                        Check.True(server.Authorization!.Denials > 0, "denials counted");
                    }

                    cts.Cancel();
                    await Task.WhenAny(run, Task.Delay(20000, CancellationToken.None)).ConfigureAwait(false);
                }
            }
        }

        private static async Task<CredentialSecret> CredentialAsync(UserService users, CredentialService credentials, AssignmentService assignments, string tenantId, string email, string role, CancellationToken ct)
        {
            User user = await users.CreateAsync(tenantId, new User { FirstName = "S3", LastName = "Test", Email = email }, "correct horse battery", ct).ConfigureAwait(false);
            await assignments.AssignAsync(tenantId, new UserRoleAssignment { UserId = user.Id, RoleName = role, ResourceScope = ResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
            CredentialSecret secret = await credentials.CreateAsync(tenantId, user.Id, "s3", AuthModeEnum.Hybrid, null, ct).ConfigureAwait(false);
            await assignments.GrantAsync(tenantId, new CredentialScopeAssignment { CredentialId = secret.Credential.Id, RoleName = role }, ct).ConfigureAwait(false);
            return secret;
        }

        private static async Task<CredentialSecret> ScopedCredentialAsync(UserService users, CredentialService credentials, AssignmentService assignments, string tenantId, string email, string role, string containerId, CancellationToken ct)
        {
            User user = await users.CreateAsync(tenantId, new User { FirstName = "S3", LastName = "Scoped", Email = email }, "correct horse battery", ct).ConfigureAwait(false);
            await assignments.AssignAsync(tenantId, new UserRoleAssignment { UserId = user.Id, RoleName = role, ResourceScope = ResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
            CredentialSecret secret = await credentials.CreateAsync(tenantId, user.Id, "s3-scoped", AuthModeEnum.Hybrid, null, ct).ConfigureAwait(false);
            await assignments.GrantAsync(tenantId, new CredentialScopeAssignment { CredentialId = secret.Credential.Id, RoleName = role, ResourceScope = ResourceScopeEnum.Resource, ResourceId = containerId }, ct).ConfigureAwait(false);
            return secret;
        }

        private static AmazonS3Client Client(string endpoint, CredentialSecret credential)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = endpoint,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1",
                MaxErrorRetry = 0,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };
            return new AmazonS3Client(new BasicAWSCredentials(credential.Credential.AccessKey, credential.SecretKey), config);
        }

        private static async Task<HttpResponseMessage> SignedAsync(HttpClient http, HttpMethod method, int port, string path, string query, CredentialSecret credential, DateTime when, CancellationToken ct, string? host = null)
        {
            SigV4Request request = new SigV4Request();
            request.Method = method.Method;
            request.RawPath = path;
            request.RawQuery = query;
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["Host"] = host ?? "127.0.0.1:" + port;
            request.Headers = headers;
            WardenS3Suite.SignHeader(request, credential.Credential.AccessKey, credential.SecretKey, when);
            using (HttpRequestMessage message = new HttpRequestMessage(method, "http://127.0.0.1:" + port + path + (query.Length > 0 ? "?" + query : "")))
            {
                foreach (KeyValuePair<string, string> header in request.Headers)
                {
                    if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) message.Headers.Host = header.Value;
                    else message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                return await http.SendAsync(message, ct).ConfigureAwait(false);
            }
        }

        private static async Task ExpectErrorAsync(Func<Task> action, int status, string code, string label)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, (int)ex.StatusCode, label + ": status (" + ex.ErrorCode + ": " + ex.Message + ")");
                Check.Equal(code, ex.ErrorCode, label + ": code");
                return;
            }

            throw new Exception("Assertion failed: " + label + " succeeded");
        }

        private static async Task<string> ReadAsync(AmazonS3Client client, string bucket, string key, CancellationToken ct)
        {
            using (GetObjectResponse response = await client.GetObjectAsync(bucket, key, ct).ConfigureAwait(false))
            using (StreamReader reader = new StreamReader(response.ResponseStream, Encoding.UTF8))
            {
                return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }
        }

        private static string Names(List<S3Bucket>? buckets)
        {
            List<string> names = new List<string>();
            if (buckets != null)
            {
                foreach (S3Bucket bucket in buckets) names.Add(bucket.BucketName);
            }

            names.Sort(StringComparer.Ordinal);
            return String.Join(",", names);
        }

        private static async Task WaitForOriginAsync(WardenServer server, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                foreach (OriginStatus status in server.DataPlane!.Daemon!.Origins.List())
                {
                    if (status.Identifier == DataPlaneIds.S3Origin && status.Health.HealthyInstanceCount > 0) return;
                }

                await Task.Delay(200, ct).ConfigureAwait(false);
            }

            throw new Exception("Assertion failed: the S3 origin never became healthy");
        }

        private static WardenSettings NewSettings(RestTestServer node)
        {
            Uri rest = new Uri(node.BaseUrl);
            Uri s3 = new Uri(node.S3ServiceUrl!);
            WardenSettings settings = new WardenSettings();
            settings.Management.Port = WardenTestPorts.Free();
            settings.Backend.NodeHostname = "127.0.0.1";
            settings.Backend.RestPort = rest.Port;
            settings.Backend.S3Port = s3.Port;
            settings.Backend.HealthCheckTimeoutMs = 1000;
            settings.DataPlane.Rest.Port = WardenTestPorts.Free();
            settings.DataPlane.S3.Port = WardenTestPorts.Free();
            settings.DataPlane.Websockets.Enabled = false;
            settings.DataPlane.McpHttp.Enabled = false;
            settings.DataPlane.McpTcp.Enabled = false;
            settings.DataPlane.Resp.Enabled = false;
            settings.Shutdown.ReadinessGraceMs = 0;
            settings.Security.AllowSecretsWithoutTls = true;
            settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
            settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
            settings.Logging.FileLogging = false;
            settings.Logging.ConsoleLogging = false;
            settings.SharedState.Enabled = false;
            settings.Database.Filename = Path.Combine(Path.GetTempPath(), "warden-test", "s3-" + Guid.NewGuid().ToString("N") + ".db");
            return settings;
        }
    }
}
