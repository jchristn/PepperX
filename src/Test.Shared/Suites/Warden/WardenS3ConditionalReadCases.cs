namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Conditional reads through Warden (S12 in <c>S3_IMPROVEMENTS_PLAN.md</c>): the <c>If-*</c> headers reach the node
    /// (they are not <c>x-amz-*</c>, so no signing rule changes), a <c>304</c> comes back with <c>ETag</c> and
    /// <c>Last-Modified</c> and no body, a <c>412</c> with the XML error, for AWSSDK.S3 and for a presigned URL; a browser
    /// page may send the headers (CORS preflight); and neither is audited as a failure. The case of
    /// <see cref="WardenS3EndToEndSuite"/> named <c>ConditionalReads</c>.
    /// </summary>
    public static class WardenS3ConditionalReadCases
    {
        #region Private-Members

        private const string OtherEtag = "\"0123456789abcdef0123456789abcdef\"";
        private const string Origin = "http://127.0.0.1:5173";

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
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-conditional" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@conditional.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("cond", ct).ConfigureAwait(false);
                    PutObjectResponse put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = "cond", Key = "k", ContentBody = "conditional through warden" }, ct).ConfigureAwait(false);
                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync("cond", "k", ct).ConfigureAwait(false);
                    DateTime lastModified = head.LastModified!.Value.ToUniversalTime();
                    long failuresBefore = await h.FailuresAsync(null, ct).ConfigureAwait(false);

                    // AWSSDK.S3 through Warden: 304 and 412 on GetObject and HeadObject, 200 when the conditions hold.
                    await ExpectStatusAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = "cond", Key = "k", EtagToNotMatch = put.ETag }, ct), HttpStatusCode.NotModified, "GetObject EtagToNotMatch").ConfigureAwait(false);
                    await ExpectStatusAsync(() => s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = "cond", Key = "k", EtagToNotMatch = put.ETag }, ct), HttpStatusCode.NotModified, "GetObjectMetadata EtagToNotMatch").ConfigureAwait(false);
                    await ExpectStatusAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = "cond", Key = "k", ModifiedSinceDate = lastModified.AddMinutes(1) }, ct), HttpStatusCode.NotModified, "GetObject ModifiedSinceDate").ConfigureAwait(false);
                    await ExpectStatusAsync(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = "cond", Key = "k", EtagToMatch = OtherEtag }, ct), HttpStatusCode.PreconditionFailed, "GetObject EtagToMatch").ConfigureAwait(false);
                    await ExpectStatusAsync(() => s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = "cond", Key = "k", UnmodifiedSinceDate = lastModified.AddDays(-1) }, ct), HttpStatusCode.PreconditionFailed, "GetObjectMetadata UnmodifiedSinceDate").ConfigureAwait(false);
                    using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = "cond", Key = "k", EtagToMatch = put.ETag, ByteRange = new ByteRange(0, 10) }, ct).ConfigureAwait(false))
                    {
                        Check.Equal(HttpStatusCode.PartialContent, get.HttpStatusCode, "a ranged GetObject whose If-Match holds");
                        Check.Equal(lastModified, get.LastModified!.Value.ToUniversalTime(), "GetObject reports the write time as Last-Modified");
                    }

                    // A presigned GET with If-None-Match from a browser page: the 304 keeps its validators through the proxy.
                    h.Settings.Management.CorsOrigins = new List<string> { Origin };
                    string url = s3.GetPreSignedURL(new GetPreSignedUrlRequest { BucketName = "cond", Key = "k", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP });
                    using (HttpRequestMessage revalidate = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        revalidate.Headers.TryAddWithoutValidation("Origin", Origin);
                        revalidate.Headers.TryAddWithoutValidation("If-None-Match", put.ETag);
                        using (HttpResponseMessage response = await h.Http.SendAsync(revalidate, ct).ConfigureAwait(false))
                        {
                            Check.Equal(304, (int)response.StatusCode, "presigned GET with If-None-Match through Warden");
                            Check.Equal(0, (await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, "no body on the 304");
                            Check.Equal(put.ETag, response.Headers.ETag?.Tag, "ETag on the 304");
                            Check.Equal(lastModified.ToString("r", CultureInfo.InvariantCulture), response.Content.Headers.LastModified?.UtcDateTime.ToString("r", CultureInfo.InvariantCulture), "Last-Modified on the 304");
                            Check.Equal(Origin, HeaderOf(response, "Access-Control-Allow-Origin"), "the 304 carries Warden's CORS");
                        }
                    }
                    using (HttpRequestMessage stale = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        stale.Headers.TryAddWithoutValidation("If-Match", OtherEtag);
                        using (HttpResponseMessage response = await h.Http.SendAsync(stale, ct).ConfigureAwait(false))
                        {
                            Check.Equal(412, (int)response.StatusCode, "presigned GET with a stale If-Match through Warden");
                            string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                            Check.True(text.Contains("<Code>PreconditionFailed</Code>", StringComparison.Ordinal) && text.Contains("<Condition>If-Match</Condition>", StringComparison.Ordinal), "the 412 XML error: " + text);
                        }
                    }

                    using (HttpRequestMessage preflight = new HttpRequestMessage(HttpMethod.Options, h.S3Url + "/cond/k"))
                    {
                        preflight.Headers.Add("Origin", Origin);
                        preflight.Headers.Add("Access-Control-Request-Method", "GET");
                        using (HttpResponseMessage response = await h.Http.SendAsync(preflight, ct).ConfigureAwait(false))
                        {
                            Check.Equal(204, (int)response.StatusCode, "preflight");
                            string allowed = HeaderOf(response, "Access-Control-Allow-Headers") ?? String.Empty;
                            foreach (string header in new[] { "If-Match", "If-None-Match", "If-Modified-Since", "If-Unmodified-Since" })
                            {
                                Check.True(allowed.Contains(header, StringComparison.OrdinalIgnoreCase), "a page may send " + header + ": " + allowed);
                            }
                        }
                    }
                    h.Settings.Management.CorsOrigins = new List<string> { "*" };

                    // The 304s and 412s are the node's answers to authorized requests, not refusals Warden audits.
                    Check.Equal(failuresBefore, await h.FailuresAsync(null, ct).ConfigureAwait(false), "no failure audit record for the conditional reads");
                }
            }
        }

        #endregion

        #region Private-Methods

        private static async Task ExpectStatusAsync(Func<Task> call, HttpStatusCode status, string label)
        {
            try
            {
                await call().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, ex.StatusCode, label + ": status (" + ex.ErrorCode + ")");
                return;
            }
            throw new Exception("Assertion failed: " + label + " succeeded");
        }

        private static string? HeaderOf(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            if (response.Content != null && response.Content.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            return null;
        }

        #endregion
    }
}
