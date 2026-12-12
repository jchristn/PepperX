namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// The header policy through Warden (S15.2 in <c>S3_IMPROVEMENTS_PLAN.md</c>): Warden refuses the headers PepperX
    /// cannot honor before forwarding, from the same table as the node, and audits each refusal; it checks
    /// <c>x-amz-expected-bucket-owner</c> and <c>x-amz-source-expected-bucket-owner</c> against the tenant GUID (Q6) and
    /// does not forward them, so the node's own owner ID never decides; and it leaves
    /// <c>x-amz-server-side-encryption: AES256</c> to the node, which here attests to encryption at rest and reports it.
    /// The case of <see cref="WardenS3EndToEndSuite"/> named <c>HeaderPolicy</c>.
    /// </summary>
    public static class WardenS3HeaderPolicyCases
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
            options.ConfigureNode = s => s.S3.AttestEncryptionAtRest = true;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-headers" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@headers.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                string principal = admin.Credential.Id;

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("headers", ct).ConfigureAwait(false);

                    // The expected bucket owner is the tenant GUID; the node's own owner ID is not.
                    PutObjectResponse owned = await s3.PutObjectAsync(new PutObjectRequest { BucketName = "headers", Key = "source", ContentBody = "source", ExpectedBucketOwner = tenant.Id, StorageClass = S3StorageClass.Standard }, ct).ConfigureAwait(false);
                    Check.Equal(ServerSideEncryptionMethod.AES256, owned.ServerSideEncryptionMethod, "the attesting node reports AES256 through Warden");
                    using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = "headers", Key = "source", ExpectedBucketOwner = tenant.Id }, ct).ConfigureAwait(false))
                    {
                        Check.Equal(ServerSideEncryptionMethod.AES256, get.ServerSideEncryptionMethod, "GetObject reports AES256 through Warden");
                    }
                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "headers", SourceKey = "source", DestinationBucket = "headers", DestinationKey = "copy", ExpectedBucketOwner = tenant.Id, ExpectedSourceBucketOwner = tenant.Id }, ct).ConfigureAwait(false);

                    await RefusedAsync(h, principal, () => s3.GetObjectAsync(new GetObjectRequest { BucketName = "headers", Key = "source", ExpectedBucketOwner = "pepperx" }, ct), 403, "AccessDenied", "GetObject with the node's owner ID", ct).ConfigureAwait(false);
                    await RefusedAsync(h, principal, () => s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "headers", ExpectedBucketOwner = "111122223333" }, ct), 403, "AccessDenied", "ListObjectsV2 with a wrong owner", ct).ConfigureAwait(false);
                    await RefusedAsync(h, principal, () => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "headers", SourceKey = "source", DestinationBucket = "headers", DestinationKey = "copy2", ExpectedSourceBucketOwner = "111122223333" }, ct), 403, "AccessDenied", "CopyObject with a wrong source owner", ct).ConfigureAwait(false);

                    // The rows Warden refuses itself.
                    await RefusedAsync(h, principal, () => s3.PutObjectAsync(new PutObjectRequest { BucketName = "headers", Key = "k", ContentBody = "x", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AWSKMS }, ct), 501, "NotImplemented", "PutObject aws:kms", ct).ConfigureAwait(false);
                    await RefusedAsync(h, principal, () => s3.PutObjectAsync(new PutObjectRequest { BucketName = "headers", Key = "k", ContentBody = "x", StorageClass = S3StorageClass.Glacier }, ct), 400, "InvalidStorageClass", "PutObject GLACIER", ct).ConfigureAwait(false);
                    await RefusedAsync(h, principal, () => s3.PutObjectAsync(new PutObjectRequest { BucketName = "headers", Key = "k", ContentBody = "x", ObjectLockLegalHoldStatus = ObjectLockLegalHoldStatus.On }, ct), 501, "NotImplemented", "PutObject legal hold", ct).ConfigureAwait(false);
                    await RefusedAsync(h, principal, () => s3.PutObjectAsync(new PutObjectRequest { BucketName = "headers", Key = "k", ContentBody = "x", WebsiteRedirectLocation = "/elsewhere" }, ct), 501, "NotImplemented", "PutObject website redirect", ct).ConfigureAwait(false);
                    await RefusedAsync(h, principal, () => s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = "headers", Key = "mp", StorageClass = S3StorageClass.DeepArchive }, ct), 400, "InvalidStorageClass", "CreateMultipartUpload DEEP_ARCHIVE", ct).ConfigureAwait(false);
                    await RefusedAsync(h, principal, () => s3.PutBucketAsync(new PutBucketRequest { BucketName = "locked", ObjectLockEnabledForBucket = true }, ct), 501, "NotImplemented", "CreateBucket with object lock", ct).ConfigureAwait(false);

                    // AES256 reaches the node, which accepts it here (S3.AttestEncryptionAtRest).
                    PutObjectResponse aes = await s3.PutObjectAsync(new PutObjectRequest { BucketName = "headers", Key = "aes", ContentBody = "aes", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256 }, ct).ConfigureAwait(false);
                    Check.Equal(ServerSideEncryptionMethod.AES256, aes.ServerSideEncryptionMethod, "AES256 is accepted and echoed by the attesting node");

                    ListObjectsV2Response listed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "headers", ExpectedBucketOwner = tenant.Id }, ct).ConfigureAwait(false);
                    List<string> keys = new List<string>();
                    foreach (S3Object o in listed.S3Objects ?? new List<S3Object>()) keys.Add(o.Key);
                    Check.Equal("aes,copy,source", String.Join(",", keys), "only the accepted writes stored anything");
                    ListBucketsResponse buckets = await s3.ListBucketsAsync(ct).ConfigureAwait(false);
                    foreach (S3Bucket bucket in buckets.Buckets ?? new List<S3Bucket>()) Check.True(bucket.BucketName != "locked", "the refused CreateBucket created nothing");
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task RefusedAsync(WardenHarness h, string principal, Func<Task> call, int status, string code, string label, CancellationToken ct)
        {
            long before = await h.FailuresAsync(principal, ct).ConfigureAwait(false);
            try
            {
                await call().ConfigureAwait(false);
                throw new Exception("Assertion failed: " + label + " succeeded");
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, (int)ex.StatusCode, label + ": status (" + ex.ErrorCode + ": " + ex.Message + ")");
                Check.Equal(code, ex.ErrorCode, label + ": code");
            }

            await h.ExpectAuditedAsync(principal, before, label, ct).ConfigureAwait(false);
        }

        #endregion
    }
}
