namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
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
    /// ACLs, Object Ownership, and the owner through Warden (S16.7 and Q6 in <c>S3_IMPROVEMENTS_PLAN.md</c>): the six ACL
    /// and ownership operations are authorized from the scope map (reads <c>Container:Read</c> or <c>Object:Read</c>,
    /// writes <c>Container:Update</c> or <c>Object:Update</c>) and forwarded; every response that carries an owner
    /// (ACLs, <c>ListObjects</c>, <c>ListObjectVersions</c>, <c>ListParts</c>, <c>ListMultipartUploads</c>) names the
    /// tenant GUID and the tenant name instead of the node's <c>pepperx</c>; an owner-only policy read through Warden
    /// can be written back; and a non-default ACL is refused by the node through Warden as directly, a refused
    /// <c>CreateBucket</c> leaving no bucket. The case of <see cref="WardenS3EndToEndSuite"/> named <c>AccessControl</c>.
    /// </summary>
    public static class WardenS3AccessControlCases
    {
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
                int port = h.Settings.DataPlane.S3.Port;
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-acl" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@acl.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(tenant.Id, "viewer@acl.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("acls", ct).ConfigureAwait(false);
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = "acls", Key = "k", ContentBody = "v" }, ct).ConfigureAwait(false);

                    // Q6: the owner is the tenant in every response that carries one.
                    GetBucketAclResponse acl = await s3.GetBucketAclAsync(new GetBucketAclRequest { BucketName = "acls" }, ct).ConfigureAwait(false);
                    ExpectTenant(acl.Owner, tenant, "GetBucketAcl owner");
                    Check.Equal(1, acl.Grants.Count, "GetBucketAcl: one grant");
                    Check.Equal(tenant.Id, acl.Grants[0].Grantee.CanonicalUser, "GetBucketAcl: the grant is the tenant's");
                    Check.Equal(tenant.Name, acl.Grants[0].Grantee.DisplayName, "GetBucketAcl: the grantee's name");
                    Check.Equal(S3Permission.FULL_CONTROL, acl.Grants[0].Permission, "GetBucketAcl: FULL_CONTROL");
                    GetObjectAclResponse objectAcl = await s3.GetObjectAclAsync(new GetObjectAclRequest { BucketName = "acls", Key = "k" }, ct).ConfigureAwait(false);
                    ExpectTenant(objectAcl.Owner, tenant, "GetObjectAcl owner");
                    Check.Equal(tenant.Id, objectAcl.Grants[0].Grantee.CanonicalUser, "GetObjectAcl: the grant is the tenant's");

                    ListObjectsResponse v1 = await s3.ListObjectsAsync(new ListObjectsRequest { BucketName = "acls" }, ct).ConfigureAwait(false);
                    ExpectTenant(v1.S3Objects[0].Owner, tenant, "ListObjects owner");
                    ListObjectsV2Response v2 = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "acls", FetchOwner = true }, ct).ConfigureAwait(false);
                    if (v2.S3Objects[0].Owner != null) ExpectTenant(v2.S3Objects[0].Owner, tenant, "ListObjectsV2 owner");
                    ListVersionsResponse versions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = "acls" }, ct).ConfigureAwait(false);
                    ExpectTenant(versions.Versions[0].Owner, tenant, "ListObjectVersions owner");
                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = "acls", Key = "mp" }, ct).ConfigureAwait(false);
                    ListMultipartUploadsResponse uploads = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = "acls" }, ct).ConfigureAwait(false);
                    ExpectTenant(uploads.MultipartUploads[0].Owner, tenant, "ListMultipartUploads owner");
                    Check.Equal(tenant.Id, uploads.MultipartUploads[0].Initiator.Id, "ListMultipartUploads initiator");
                    ListPartsResponse parts = await s3.ListPartsAsync(new ListPartsRequest { BucketName = "acls", Key = "mp", UploadId = init.UploadId }, ct).ConfigureAwait(false);
                    ExpectTenant(parts.Owner, tenant, "ListParts owner");
                    Check.Equal(tenant.Id, parts.Initiator.Id, "ListParts initiator");
                    await s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = "acls", Key = "mp", UploadId = init.UploadId }, ct).ConfigureAwait(false);

                    // No body through Warden names the node's owner.
                    foreach (string query in new string[] { "acl=", "versions=" })
                    {
                        string body = await SignedGetAsync(h.Http, port, "/acls", query, admin, ct).ConfigureAwait(false);
                        Check.False(body.Contains(">" + S3AccessControl.NodeOwnerId + "<", StringComparison.Ordinal), "?" + query + " does not name the node's owner: " + body);
                        Check.True(body.Contains("<ID>" + tenant.Id + "</ID>", StringComparison.Ordinal), "?" + query + " names the tenant: " + body);
                    }

                    // Writes: the defaults and the policy read through Warden (which names the tenant) are accepted.
                    await s3.PutBucketAclAsync(new PutBucketAclRequest { BucketName = "acls", ACL = S3CannedACL.Private }, ct).ConfigureAwait(false);
                    await s3.PutObjectAclAsync(new PutObjectAclRequest { BucketName = "acls", Key = "k", ACL = S3CannedACL.BucketOwnerFullControl }, ct).ConfigureAwait(false);
                    S3AccessControlList back = new S3AccessControlList { Owner = acl.Owner, Grants = acl.Grants };
                    await s3.PutBucketAclAsync(new PutBucketAclRequest { BucketName = "acls", AccessControlPolicy = back }, ct).ConfigureAwait(false);
                    await s3.PutObjectAclAsync(new PutObjectAclRequest { BucketName = "acls", Key = "k", AccessControlPolicy = back }, ct).ConfigureAwait(false);
                    GetBucketOwnershipControlsResponse ownership = await s3.GetBucketOwnershipControlsAsync(new GetBucketOwnershipControlsRequest { BucketName = "acls" }, ct).ConfigureAwait(false);
                    Check.Equal(ObjectOwnership.BucketOwnerEnforced, ownership.OwnershipControls.Rules[0].ObjectOwnership, "BucketOwnerEnforced through Warden");
                    await s3.PutBucketOwnershipControlsAsync(new PutBucketOwnershipControlsRequest { BucketName = "acls", OwnershipControls = Controls(ObjectOwnership.BucketOwnerEnforced) }, ct).ConfigureAwait(false);

                    // Refusals: the node's answers, unchanged; a refused CreateBucket leaves no bucket.
                    await ExpectSdkAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = "acls", Key = "public", ContentBody = "v", CannedACL = S3CannedACL.PublicRead }, ct), 400, "AccessControlListNotSupported", "PutObject public-read").ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.PutBucketAclAsync(new PutBucketAclRequest { BucketName = "acls", ACL = S3CannedACL.PublicReadWrite }, ct), 400, "AccessControlListNotSupported", "PutBucketAcl public-read-write").ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.PutBucketOwnershipControlsAsync(new PutBucketOwnershipControlsRequest { BucketName = "acls", OwnershipControls = Controls(ObjectOwnership.ObjectWriter) }, ct), 400, "InvalidRequest", "PutBucketOwnershipControls ObjectWriter").ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.PutBucketAsync(new PutBucketRequest { BucketName = "public", CannedACL = S3CannedACL.PublicRead }, ct), 400, "AccessControlListNotSupported", "CreateBucket public-read").ConfigureAwait(false);
                    ListBucketsResponse buckets = await s3.ListBucketsAsync(ct).ConfigureAwait(false);
                    Check.Equal(1, buckets.Buckets?.Count ?? 0, "the refused CreateBucket left no bucket");
                    await s3.PutBucketAsync("public", ct).ConfigureAwait(false);
                    await s3.DeleteBucketAsync("public", ct).ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.GetBucketAclAsync(new GetBucketAclRequest { BucketName = "missing" }, ct), 404, "NoSuchBucket", "GetBucketAcl of a bucket the tenant does not have").ConfigureAwait(false);
                }

                // The scope map: a viewer reads ACLs and ownership but cannot write them.
                using (AmazonS3Client s3 = h.S3Client(viewer))
                {
                    ExpectTenant((await s3.GetBucketAclAsync(new GetBucketAclRequest { BucketName = "acls" }, ct).ConfigureAwait(false)).Owner, tenant, "viewer GetBucketAcl");
                    ExpectTenant((await s3.GetObjectAclAsync(new GetObjectAclRequest { BucketName = "acls", Key = "k" }, ct).ConfigureAwait(false)).Owner, tenant, "viewer GetObjectAcl");
                    await s3.GetBucketOwnershipControlsAsync(new GetBucketOwnershipControlsRequest { BucketName = "acls" }, ct).ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.PutBucketAclAsync(new PutBucketAclRequest { BucketName = "acls", ACL = S3CannedACL.Private }, ct), 403, "AccessDenied", "viewer PutBucketAcl").ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.PutObjectAclAsync(new PutObjectAclRequest { BucketName = "acls", Key = "k", ACL = S3CannedACL.Private }, ct), 403, "AccessDenied", "viewer PutObjectAcl").ConfigureAwait(false);
                    await ExpectSdkAsync(() => s3.PutBucketOwnershipControlsAsync(new PutBucketOwnershipControlsRequest { BucketName = "acls", OwnershipControls = Controls(ObjectOwnership.BucketOwnerEnforced) }, ct), 403, "AccessDenied", "viewer PutBucketOwnershipControls").ConfigureAwait(false);
                }

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.DeleteObjectAsync("acls", "k", ct).ConfigureAwait(false);
                    await s3.DeleteBucketAsync("acls", ct).ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region Private-Methods

        private static void ExpectTenant(Owner? owner, Tenant tenant, string label)
        {
            Check.True(owner != null, label + ": present");
            Check.Equal(tenant.Id, owner!.Id, label + ": ID is the tenant GUID");
            Check.Equal(tenant.Name, owner.DisplayName, label + ": DisplayName is the tenant name");
        }

        private static OwnershipControls Controls(ObjectOwnership value)
        {
            return new OwnershipControls { Rules = new List<OwnershipControlsRule> { new OwnershipControlsRule { ObjectOwnership = value } } };
        }

        private static async Task<string> SignedGetAsync(HttpClient http, int port, string path, string query, CredentialSecret credential, CancellationToken ct)
        {
            SigV4Request request = new SigV4Request();
            request.Method = "GET";
            request.RawPath = path;
            request.RawQuery = query;
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["Host"] = "127.0.0.1:" + port;
            request.Headers = headers;
            WardenS3Suite.SignHeader(request, credential.Credential.AccessKey, credential.SecretKey, DateTime.UtcNow);
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port + path + "?" + query))
            {
                foreach (KeyValuePair<string, string> header in request.Headers)
                {
                    if (String.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase)) message.Headers.Host = header.Value;
                    else message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                using (HttpResponseMessage response = await http.SendAsync(message, ct).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)response.StatusCode, "GET " + path + "?" + query + ": " + body);
                    return body;
                }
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
                Check.Equal(status, (int)ex.StatusCode, label + ": status (" + ex.ErrorCode + ": " + ex.Message + ")");
                Check.Equal(code, ex.ErrorCode, label + ": code");
                return;
            }

            throw new Exception("Assertion failed: " + label + " succeeded");
        }

        #endregion
    }
}
