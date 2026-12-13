namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Security.Cryptography;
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
    /// Signed payloads through Warden (<c>S3_IMPROVEMENTS_PLAN.md</c> L4): the node behind Warden verifies no signatures,
    /// so Warden checks <c>x-amz-content-sha256</c> itself, on the body it buffered for the decision or, for a body that
    /// streams past it, with <c>S3PayloadHashFilter</c> as it forwards. A mismatch is <c>400 XAmzContentSHA256Mismatch</c>
    /// and stores nothing. The case of <see cref="WardenS3EndToEndSuite"/> named <c>SignedPayloadHash</c>.
    /// </summary>
    public static class WardenS3SignedPayloadCases
    {
        #region Public-Methods

        /// <summary>
        /// A matching body is stored; a mismatched one stores nothing (a new key, small and 3 MiB, an overwrite, an
        /// UploadPart); an upload without a signed hash still works.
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
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-payload" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@payload.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                using (AmazonS3Client s3 = h.S3Client(admin))
                using (HttpClient http = new HttpClient())
                {
                    const string bucket = "payload";
                    await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                    await S3SignedPayloadCases.ExpectMismatchStoresNothingAsync(h.S3Url, admin.Credential.AccessKey, admin.SecretKey, WardenHarness.S3Region, s3, bucket, "through Warden", ct).ConfigureAwait(false);

                    // UNSIGNED-PAYLOAD has no hash to check and is forwarded as before.
                    byte[] payload = RandomNumberGenerator.GetBytes(2 * 1024 * 1024);
                    using (HttpResponseMessage put = await S3SignedPayloadCases.SendAsync(http, HttpMethod.Put, h.S3Url, bucket + "/unsigned.bin", null, payload, SigV4.UnsignedPayload, admin.Credential.AccessKey, admin.SecretKey, WardenHarness.S3Region, null, ct).ConfigureAwait(false))
                    {
                        string body = await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(200, (int)put.StatusCode, "UNSIGNED-PAYLOAD through Warden: " + body);
                    }

                    await S3UploadModeCases.ExpectSdkBodyAsync(s3, bucket, "unsigned.bin", payload, ct).ConfigureAwait(false);
                    await s3.DeleteObjectAsync(bucket, "unsigned.bin", ct).ConfigureAwait(false);
                    await s3.DeleteBucketAsync(bucket, ct).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
