namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Conditional writes through Warden (S13 in <c>S3_IMPROVEMENTS_PLAN.md</c>): <c>If-None-Match</c> and <c>If-Match</c>
    /// on <c>PutObject</c>, <c>CopyObject</c>, <c>CompleteMultipartUpload</c>, and <c>DeleteObject</c> reach the node,
    /// <c>412</c> and <c>404</c> come back as the node sends them, concurrent <c>If-None-Match: *</c> writers through
    /// Warden have exactly one winner, and nothing is audited as a failure. The case of
    /// <see cref="WardenS3EndToEndSuite"/> named <c>ConditionalWrites</c>.
    /// </summary>
    public static class WardenS3ConditionalWriteCases
    {
        #region Private-Members

        private const string OtherEtag = "\"0123456789abcdef0123456789abcdef\"";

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
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-conditional-write" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@conditional-write.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("condw", ct).ConfigureAwait(false);
                    long failuresBefore = await h.FailuresAsync(null, ct).ConfigureAwait(false);

                    PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = "condw", Key = "k", ContentBody = "first", IfNoneMatch = "*" }, ct).ConfigureAwait(false);
                    await ExpectAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = "condw", Key = "k", ContentBody = "second", IfNoneMatch = "*" }, ct), HttpStatusCode.PreconditionFailed, "PreconditionFailed", "PutObject IfNoneMatch * on an existing key").ConfigureAwait(false);
                    await ExpectAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = "condw", Key = "k", ContentBody = "second", IfMatch = OtherEtag }, ct), HttpStatusCode.PreconditionFailed, "PreconditionFailed", "PutObject with a stale IfMatch").ConfigureAwait(false);
                    await ExpectAsync(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = "condw", Key = "missing", ContentBody = "x", IfMatch = put.ETag }, ct), HttpStatusCode.NotFound, "NoSuchKey", "PutObject IfMatch on a missing key").ConfigureAwait(false);
                    PutObjectResponse swapped = await s3.PutObjectAsync(new PutObjectRequest { BucketName = "condw", Key = "k", ContentBody = "second", IfMatch = put.ETag }, ct).ConfigureAwait(false);

                    await ExpectAsync(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "condw", SourceKey = "k", DestinationBucket = "condw", DestinationKey = "k", IfNoneMatch = "*", MetadataDirective = S3MetadataDirective.REPLACE }, ct), HttpStatusCode.PreconditionFailed, "PreconditionFailed", "CopyObject IfNoneMatch * onto an existing key").ConfigureAwait(false);
                    await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = "condw", SourceKey = "k", DestinationBucket = "condw", DestinationKey = "copy", IfNoneMatch = "*" }, ct).ConfigureAwait(false);

                    InitiateMultipartUploadResponse init = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = "condw", Key = "k" }, ct).ConfigureAwait(false);
                    UploadPartResponse part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = "condw", Key = "k", UploadId = init.UploadId, PartNumber = 1, InputStream = new MemoryStream(Encoding.UTF8.GetBytes("multipart")) }, ct).ConfigureAwait(false);
                    CompleteMultipartUploadRequest complete = new CompleteMultipartUploadRequest { BucketName = "condw", Key = "k", UploadId = init.UploadId, IfNoneMatch = "*" };
                    complete.AddPartETags(new PartETag(1, part.ETag));
                    await ExpectAsync(() => s3.CompleteMultipartUploadAsync(complete, ct), HttpStatusCode.PreconditionFailed, "PreconditionFailed", "CompleteMultipartUpload IfNoneMatch * onto an existing key").ConfigureAwait(false);
                    complete.IfNoneMatch = null;
                    complete.IfMatch = swapped.ETag;
                    CompleteMultipartUploadResponse done = await s3.CompleteMultipartUploadAsync(complete, ct).ConfigureAwait(false);

                    await ExpectAsync(() => s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = "condw", Key = "k", IfMatch = swapped.ETag }, ct), HttpStatusCode.PreconditionFailed, "PreconditionFailed", "DeleteObject with a stale IfMatch").ConfigureAwait(false);
                    await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = "condw", Key = "k", IfMatch = done.ETag }, ct).ConfigureAwait(false);

                    // Concurrent creators through Warden: exactly one wins.
                    List<Task<string>> writers = new List<Task<string>>();
                    for (int i = 0; i < 16; i++)
                    {
                        string body = "writer-" + i;
                        writers.Add(Task.Run(async () =>
                        {
                            try
                            {
                                await s3.PutObjectAsync(new PutObjectRequest { BucketName = "condw", Key = "race", ContentBody = body, IfNoneMatch = "*" }, ct).ConfigureAwait(false);
                                return "won";
                            }
                            catch (AmazonS3Exception ex)
                            {
                                return (int)ex.StatusCode + " " + ex.ErrorCode;
                            }
                        }, ct));
                    }
                    int won = 0;
                    foreach (string outcome in await Task.WhenAll(writers).ConfigureAwait(false))
                    {
                        if (outcome == "won") { won++; continue; }
                        Check.True(outcome == "412 PreconditionFailed" || outcome == "409 ConditionalRequestConflict", "a losing writer through Warden: " + outcome);
                    }
                    Check.Equal(1, won, "exactly one writer won through Warden");

                    // The 412s, 404, and 409s are the node's answers to authorized requests, not refusals Warden audits.
                    Check.Equal(failuresBefore, await h.FailuresAsync(null, ct).ConfigureAwait(false), "no failure audit record for the conditional writes");
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task ExpectAsync(Func<Task> call, HttpStatusCode status, string code, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, ex.StatusCode, label + ": status (" + ex.ErrorCode + ")");
                Check.Equal(code, ex.ErrorCode, label + ": error code");
                return;
            }
            throw new Exception("Assertion failed: " + label + " succeeded");
        }

        #endregion
    }
}
