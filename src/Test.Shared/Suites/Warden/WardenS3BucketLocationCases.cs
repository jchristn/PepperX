namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// GetBucketLocation through Warden: a bucket of the caller's tenant answers with its region, and a bucket the tenant
    /// does not have (missing, or another tenant's) is <c>404 NoSuchBucket</c>, as on Amazon S3 and on the node. The case of
    /// <see cref="WardenS3EndToEndSuite"/> named <c>BucketLocation</c>.
    /// </summary>
    public static class WardenS3BucketLocationCases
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
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-location" }, ct).ConfigureAwait(false);
                Tenant other = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-location-other" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@location.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret otherAdmin = await h.CredentialAsync(other.Id, "admin@location-other.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                using (AmazonS3Client s3 = h.S3Client(admin))
                using (AmazonS3Client otherS3 = h.S3Client(otherAdmin))
                {
                    await s3.PutBucketAsync("located", ct).ConfigureAwait(false);
                    await otherS3.PutBucketAsync("theirs", ct).ConfigureAwait(false);

                    GetBucketLocationResponse location = await s3.GetBucketLocationAsync(new GetBucketLocationRequest { BucketName = "located" }, ct).ConfigureAwait(false);
                    Check.Equal(200, (int)location.HttpStatusCode, "GetBucketLocation of the tenant's bucket through Warden");

                    await ExpectNoSuchBucketAsync(() => s3.GetBucketLocationAsync(new GetBucketLocationRequest { BucketName = "nobucket" }, ct), "GetBucketLocation of a missing bucket through Warden").ConfigureAwait(false);
                    await ExpectNoSuchBucketAsync(() => s3.GetBucketLocationAsync(new GetBucketLocationRequest { BucketName = "theirs" }, ct), "GetBucketLocation of another tenant's bucket through Warden").ConfigureAwait(false);

                    await otherS3.DeleteBucketAsync("theirs", ct).ConfigureAwait(false);
                    await s3.DeleteBucketAsync("located", ct).ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task ExpectNoSuchBucketAsync(Func<Task> call, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(404, (int)ex.StatusCode, label + ": status (" + ex.ErrorCode + ": " + ex.Message + ")");
                Check.Equal("NoSuchBucket", ex.ErrorCode, label + ": code");
                return;
            }

            throw new Exception("Assertion failed: " + label + " succeeded");
        }

        #endregion
    }
}
