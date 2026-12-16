namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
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
    /// Presigned <c>x-amz-*</c> query parameters through Warden, against a node that would itself read them from the query
    /// (<c>S3.BehindWarden</c> false, the misconfiguration): Warden applies them and never forwards them, so a copy source
    /// can only name a bucket the caller's tenant can see.
    /// </summary>
    public static class WardenS3PresignedHeaderCases
    {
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
            options.ConfigureNode = s => s.S3.BehindWarden = false;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant victim = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-victim" }, ct).ConfigureAwait(false);
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-presign" }, ct).ConfigureAwait(false);
                CredentialSecret other = await h.CredentialAsync(victim.Id, "admin@victim.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@presign.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                using (AmazonS3Client s3 = h.S3Client(admin))
                using (AmazonS3Client s3Other = h.S3Client(other))
                using (HttpClient http = new HttpClient())
                {
                    await s3Other.PutBucketAsync("secrets", ct).ConfigureAwait(false);
                    await s3Other.PutObjectAsync(new PutObjectRequest { BucketName = "secrets", Key = "k", ContentBody = "private to the victim" }, ct).ConfigureAwait(false);
                    await s3.PutBucketAsync("uploads", ct).ConfigureAwait(false);
                    string access = admin.Credential.AccessKey;
                    await S3PresignedHeaderCases.ExpectAppliedAsync(h.S3Url, access, admin.SecretKey, WardenHarness.S3Region, s3, "uploads", ct).ConfigureAwait(false);

                    // The victim's bucket, by the name its tenant uses and by every name the node stores.
                    List<string> names = new List<string> { "secrets" };
                    await foreach (string backend in BackendNamesAsync(h, ct).ConfigureAwait(false)) names.Add(backend);
                    Check.True(names.Count >= 3, "the backend bucket names: " + String.Join(",", names));
                    byte[] body = Encoding.UTF8.GetBytes("mine");
                    int n = 0;
                    foreach (string name in names)
                    {
                        Dictionary<string, string> source = new Dictionary<string, string> { { "x-amz-copy-source", "/" + name + "/k" } };
                        string key = "stolen-" + n++;
                        Uri target = new Uri(h.S3Url.TrimEnd('/') + "/uploads/" + key);
                        string presigned = S3RawSigner.PresignV4("PUT", target, access, admin.SecretKey, WardenHarness.S3Region, DateTime.UtcNow, 300, source);
                        (int status, string text) = await S3PresignedHeaderCases.PutAsync(http, presigned, Array.Empty<byte>(), ct).ConfigureAwait(false);
                        Check.True(status == 403 || status == 404, "a presigned copy from " + name + " is refused: " + status + " " + text);
                        await S3PresignedHeaderCases.ExpectMissingAsync(s3, "uploads", key, ct).ConfigureAwait(false);

                        // Signed by header, so the parameter is no header, and must not reach the node as one.
                        Uri withQuery = new Uri(target + "?x-amz-copy-source=" + Uri.EscapeDataString("/" + name + "/k"));
                        using (HttpResponseMessage put = await S3SignedPayloadCases.SendAsync(http, HttpMethod.Put, h.S3Url, "uploads/" + key, withQuery.Query.TrimStart('?'), body, SigV4.UnsignedPayload, access, admin.SecretKey, WardenHarness.S3Region, null, ct).ConfigureAwait(false))
                            Check.Equal(200, (int)put.StatusCode, "a header-signed PUT with the parameter: " + await put.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                        Check.Equal((long)body.Length, (await s3.GetObjectMetadataAsync("uploads", key, ct).ConfigureAwait(false)).ContentLength, "it stored its own body");
                    }
                }
            }
        }

        private static async IAsyncEnumerable<string> BackendNamesAsync(WardenHarness h, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            using (HttpClient http = new HttpClient())
            {
                string json = await http.GetStringAsync(h.Nodes[0].BaseUrl.TrimEnd('/') + "/v1.0/containers", ct).ConfigureAwait(false);
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(json, "\"Name\":\\s*\"([^\"]+)\"")) yield return m.Groups[1].Value;
            }
        }
    }
}
