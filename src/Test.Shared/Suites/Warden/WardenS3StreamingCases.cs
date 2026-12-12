namespace Test.Shared.Suites.Warden
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Streaming <c>GetObject</c> through Warden (S02.7 in <c>S3_IMPROVEMENTS_PLAN.md</c>): a 3 GiB object is uploaded and
    /// read back whole through Warden's S3 listener, and Switchboard passes the node's streamed body through without
    /// buffering it: the process (Warden, the node, and the client) stays under 256 MiB above its working set before
    /// the read. A range across the 2 GiB mark is read too. The node is in Memory mode (the harness's nodes are), so the
    /// object itself is in the baseline. The case of <see cref="WardenS3EndToEndSuite"/> named <c>LargeGetObject</c>.
    /// </summary>
    public static class WardenS3StreamingCases
    {
        #region Private-Members

        private const long MiB = 1024L * 1024L;
        private const long GiB = 1024L * MiB;
        private const long Size = 3L * GiB;
        private const long WorkingSetBound = 256L * MiB;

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
            options.ConfigureNode = s =>
            {
                s.Storage.Memory.MaxMemoryBytes = 5L * GiB;
                s.Storage.Memory.MaxObjectBytes = 4L * GiB;
            };

            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-large" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@large.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);

                AmazonS3Config config = new AmazonS3Config
                {
                    ServiceURL = h.S3Url,
                    ForcePathStyle = true,
                    UseHttp = true,
                    AuthenticationRegion = WardenHarness.S3Region,
                    MaxErrorRetry = 0,
                    Timeout = TimeSpan.FromMinutes(10),
                    RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                    ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
                };
                using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials(admin.Credential.AccessKey, admin.SecretKey), config))
                {
                    await s3.PutBucketAsync("large", ct).ConfigureAwait(false);

                    PutObjectRequest put = new PutObjectRequest { BucketName = "large", Key = "big", InputStream = new GeneratedStream(Size), ContentType = "application/octet-stream" };
                    put.Headers.ContentLength = Size;
                    PutObjectResponse stored = await s3.PutObjectAsync(put, ct).ConfigureAwait(false);
                    Check.Equal(200, (int)stored.HttpStatusCode, "PutObject of 3 GiB through Warden");

                    long peak = await S3StreamingGetCases.MeasurePeakAsync("[Warden] GetObject of " + (Size / MiB) + " MiB", async () =>
                    {
                        using (GetObjectResponse get = await s3.GetObjectAsync("large", "big", ct).ConfigureAwait(false))
                        {
                            Check.Equal(Size, get.ContentLength, "GetObject Content-Length through Warden");
                            long read = await S3StreamingGetCases.VerifyPatternAsync(get.ResponseStream, 0, Size, ct).ConfigureAwait(false);
                            Check.Equal(Size, read, "GetObject through Warden returns every byte");
                            Check.Equal(-1, get.ResponseStream.ReadByte(), "the body ends at Content-Length");
                        }
                    }, ct).ConfigureAwait(false);
                    Check.True(peak < WorkingSetBound, "GetObject of 3 GiB through Warden: peak working set " + (peak / MiB) + " MiB above baseline, under " + (WorkingSetBound / MiB) + " MiB");

                    long first = 2L * GiB - 1000;
                    long last = 2L * GiB + 999;
                    using (GetObjectResponse range = await s3.GetObjectAsync(new GetObjectRequest { BucketName = "large", Key = "big", ByteRange = new ByteRange(first, last) }, ct).ConfigureAwait(false))
                    {
                        Check.Equal(206, (int)range.HttpStatusCode, "ranged GetObject through Warden");
                        Check.Equal("bytes " + first + "-" + last + "/" + Size, range.ContentRange, "Content-Range through Warden");
                        long read = await S3StreamingGetCases.VerifyPatternAsync(range.ResponseStream, first, last - first + 1, ct).ConfigureAwait(false);
                        Check.Equal(last - first + 1, read, "the range's bytes through Warden");
                    }

                    await s3.DeleteObjectAsync("large", "big", ct).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
