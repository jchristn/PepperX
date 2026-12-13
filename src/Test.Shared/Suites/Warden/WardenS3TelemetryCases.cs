namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using Touchstone.Core;

    /// <summary>
    /// The S25 outcome counters through Warden (<c>warden_s3_*</c>, S25.4 in <c>S3_IMPROVEMENTS_PLAN.md</c>): conditional
    /// outcomes read from the node's answer (<c>304</c>, <c>412</c>), an upload checksum's verdict (verified, and
    /// <c>BadDigest</c> as a mismatch), a header Warden refuses before forwarding and an ACL the node refuses after, and
    /// the request counter's <c>not_modified</c> status class. The case of <see cref="WardenS3EndToEndSuite"/> named
    /// <c>Telemetry</c>.
    /// </summary>
    public static class WardenS3TelemetryCases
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

            List<string> seen = new List<string>();
            object gate = new object();
            using (MeterListener listener = new MeterListener())
            {
                listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == WardenTelemetry.SourceName && instrument.Name.StartsWith("warden_s3_", StringComparison.Ordinal)) l.EnableMeasurementEvents(instrument);
                };
                listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                {
                    SortedDictionary<string, string> labels = new SortedDictionary<string, string>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, object?> tag in tags) labels[tag.Key] = tag.Value?.ToString() ?? String.Empty;
                    List<string> parts = new List<string>();
                    foreach (KeyValuePair<string, string> label in labels) parts.Add(label.Key + "=" + label.Value);
                    lock (gate) seen.Add(instrument.Name + "{" + String.Join(",", parts) + "}");
                });
                listener.Start();

                await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
                {
                    Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-telemetry" }, ct).ConfigureAwait(false);
                    CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@telemetry.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                    AmazonS3Config config = new AmazonS3Config
                    {
                        ServiceURL = h.S3Url,
                        ForcePathStyle = true,
                        UseHttp = true,
                        AuthenticationRegion = WardenHarness.S3Region,
                        MaxErrorRetry = 0
                    };

                    // At the SDK's checksum defaults (the harness client turns them off), so the checksum is sent.
                    using (AmazonS3Client s3 = new AmazonS3Client(new Amazon.Runtime.BasicAWSCredentials(admin.Credential.AccessKey, admin.SecretKey), config))
                    {
                        await s3.PutBucketAsync("telemetry", ct).ConfigureAwait(false);
                        PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = "telemetry", Key = "k", InputStream = new System.IO.MemoryStream(new byte[] { 1, 2, 3 }), ChecksumAlgorithm = ChecksumAlgorithm.SHA256 }, ct).ConfigureAwait(false);
                        await ExpectAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = "telemetry", Key = "bad", InputStream = new System.IO.MemoryStream(new byte[] { 1, 2, 3 }), ChecksumSHA256 = Convert.ToBase64String(new byte[32]) }, ct), HttpStatusCode.BadRequest, "wrong SHA256").ConfigureAwait(false);
                        await ExpectAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = "telemetry", Key = "k", EtagToNotMatch = put.ETag }, ct), HttpStatusCode.NotModified, "If-None-Match").ConfigureAwait(false);
                        await ExpectAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = "telemetry", Key = "k", EtagToMatch = "\"0123456789abcdef0123456789abcdef\"" }, ct), HttpStatusCode.PreconditionFailed, "stale If-Match").ConfigureAwait(false);
                        await ExpectAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = "telemetry", Key = "cold", ContentBody = "x", StorageClass = S3StorageClass.Glacier }, ct), HttpStatusCode.BadRequest, "GLACIER").ConfigureAwait(false);
                        await ExpectAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = "telemetry", Key = "public", ContentBody = "x", CannedACL = S3CannedACL.PublicRead }, ct), HttpStatusCode.BadRequest, "public-read").ConfigureAwait(false);
                    }
                }

                listener.RecordObservableInstruments();
            }

            List<string> snapshot;
            lock (gate) snapshot = new List<string>(seen);
            Expect(snapshot, "warden_s3_checksums_total{algorithm=sha256,operation=PutObject,outcome=verified}", "the node verified the SHA256 Warden forwarded");
            Expect(snapshot, "warden_s3_checksums_total{algorithm=sha256,operation=PutObject,outcome=mismatch}", "BadDigest from the node is a mismatch");
            Expect(snapshot, "warden_s3_conditional_requests_total{operation=GetObject,outcome=not_modified}", "304 is not_modified");
            Expect(snapshot, "warden_s3_conditional_requests_total{operation=GetObject,outcome=precondition_failed}", "412 is precondition_failed");
            Expect(snapshot, "warden_s3_requests_total{auth=signed,operation=GetObject,status_class=not_modified}", "a 304 has its own status class");
            Expect(snapshot, "warden_s3_requests_total{auth=signed,operation=GetObject,status_class=client_error}", "a 412 is a client error");
            Expect(snapshot, "warden_s3_refused_headers_total{header_family=storage_class,operation=PutObject,refused_by=warden}", "Warden refused the storage class");
            Expect(snapshot, "warden_s3_refused_headers_total{header_family=acl,operation=PutObject,refused_by=node}", "the node refused the ACL");
            foreach (string entry in snapshot)
            {
                Check.True(!entry.Contains("telemetry", StringComparison.Ordinal) && !entry.Contains(TenantName, StringComparison.Ordinal), "no bucket or tenant in a label: " + entry);
            }
        }

        #endregion

        #region Private-Members

        private const string TenantName = "tenant-telemetry";

        #endregion

        #region Private-Methods

        private static void Expect(List<string> seen, string series, string label)
        {
            Check.True(seen.Contains(series), label + ": " + series + " (seen: " + String.Join("; ", new HashSet<string>(seen)) + ")");
        }

        private static async Task ExpectAsync(Func<Task> call, HttpStatusCode status, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
                throw new Exception("Assertion failed: " + label + " succeeded");
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, ex.StatusCode, label + ": status (" + ex.ErrorCode + ")");
            }
        }

        #endregion
    }
}
