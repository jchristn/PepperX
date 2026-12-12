namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Idempotent <c>DeleteObject</c> through Warden (S03 in <c>S3_IMPROVEMENTS_PLAN.md</c>): a tenant deleting a key that
    /// does not exist gets <c>204</c>, twice in a row, in an unversioned bucket and in a versioned one (where the delete
    /// adds a marker); a bucket the tenant does not have is still <c>404 NoSuchBucket</c>; a credential without delete
    /// permission is still refused; and the successful deletes write no failure audit record. The case of
    /// <see cref="WardenS3EndToEndSuite"/> named <c>DeleteObjectIdempotent</c>.
    /// </summary>
    public static class WardenS3DeleteObjectCases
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
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-delete" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@delete.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(tenant.Id, "viewer@delete.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("plain", ct).ConfigureAwait(false);
                    await s3.PutBucketAsync("versioned", ct).ConfigureAwait(false);
                    await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = "versioned", VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } }, ct).ConfigureAwait(false);
                    long failuresBefore = await h.FailuresAsync(null, ct).ConfigureAwait(false);

                    // Unversioned: a never-written key, then an existing key deleted twice.
                    for (int i = 1; i <= 2; i++)
                    {
                        DeleteObjectResponse missing = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = "plain", Key = "missing" }, ct).ConfigureAwait(false);
                        Check.Equal(204, (int)missing.HttpStatusCode, "DeleteObject of a missing key through Warden, attempt " + i);
                        Check.True(String.IsNullOrEmpty(missing.DeleteMarker), "no delete marker in an unversioned bucket");
                    }

                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = "plain", Key = "real", ContentBody = "here" }, ct).ConfigureAwait(false);
                    for (int i = 1; i <= 2; i++)
                    {
                        DeleteObjectResponse real = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = "plain", Key = "real" }, ct).ConfigureAwait(false);
                        Check.Equal(204, (int)real.HttpStatusCode, "DeleteObject of an existing key through Warden, attempt " + i);
                    }

                    // Versioned: each delete of the missing key adds a marker.
                    List<string> markers = new List<string>();
                    for (int i = 1; i <= 2; i++)
                    {
                        DeleteObjectResponse marked = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = "versioned", Key = "missing" }, ct).ConfigureAwait(false);
                        Check.Equal(204, (int)marked.HttpStatusCode, "versioned DeleteObject of a missing key through Warden, attempt " + i);
                        Check.Equal("true", marked.DeleteMarker, "a delete marker, attempt " + i);
                        Check.True(!String.IsNullOrEmpty(marked.VersionId) && marked.VersionId != "null", "the marker's version ID: " + marked.VersionId);
                        markers.Add(marked.VersionId);
                    }
                    ListVersionsResponse versions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = "versioned" }, ct).ConfigureAwait(false);
                    Check.Equal(String.Join(",", markers[1], markers[0]), String.Join(",", versions.Versions.Select(v => v.VersionId)), "both markers listed, newest first");

                    // Successes are not failures: nothing was added to the failure audit.
                    Check.Equal(failuresBefore, await h.FailuresAsync(null, ct).ConfigureAwait(false), "no failure audit record for the deletes");

                    // A bucket the tenant does not have is still an error.
                    await ExpectSdkAsync(() => s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = "nobucket", Key = "missing" }, ct), 404, "NoSuchBucket", "DeleteObject in a missing bucket").ConfigureAwait(false);
                }

                // Authorization comes first: a read-only credential is refused whether or not the key exists.
                using (AmazonS3Client readOnly = h.S3Client(viewer))
                {
                    await ExpectSdkAsync(() => readOnly.DeleteObjectAsync(new DeleteObjectRequest { BucketName = "plain", Key = "missing" }, ct), 403, "AccessDenied", "a viewer deleting a missing key").ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region Private-Methods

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
