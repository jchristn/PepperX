namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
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
    /// Browser-based POST uploads through Warden (S20.4 in <c>S3_IMPROVEMENTS_PLAN.md</c>): Warden verifies the policy
    /// signature with the credential <c>x-amz-credential</c> names, resolves the bucket in that credential's tenant,
    /// authorizes <c>Object:Update</c>, evaluates the policy against the bucket name the client used, and forwards to a
    /// node that trusts it (<c>S3.TrustedProxies</c>) with <c>x-pepperx-post-policy-verified</c>. Answers carry the
    /// frontend bucket name and Warden's origin, and a page on another origin may post and read the answer (CORS). The
    /// case of <see cref="WardenS3EndToEndSuite"/> named <c>PostUploads</c>.
    /// </summary>
    public static class WardenS3PostObjectCases
    {
        #region Private-Members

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
            options.ConfigureNode = s =>
            {
                s.S3.BehindWarden = true;
                s.S3.TrustedProxies = new List<string> { "127.0.0.1/32", "::1/128" };
            };
            options.Configure = w =>
            {
                w.Management.CorsOrigins = new List<string> { Origin };
                w.DataPlane.S3Protocol.DeleteObjectsBodyLimitBytes = 256 * 1024;
            };

            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }))
            {
                string url = h.S3Url.TrimEnd('/');
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-post" }, ct).ConfigureAwait(false);
                Tenant other = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-post-other" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@post.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(tenant.Id, "viewer@post.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                CredentialSecret stranger = await h.CredentialAsync(other.Id, "admin@post-other.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                byte[] text = Encoding.UTF8.GetBytes("uploaded from a page");

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("uploads", ct).ConfigureAwait(false);

                    // A browser-shaped form from a page on another origin: 201 with the frontend bucket name and Warden's
                    // origin, readable by the page.
                    S3PostFormBuilder form = Signed(admin, "uploads", "pages/${filename}", text, "photo.txt", "201");
                    using (HttpResponseMessage post = await form.PostAsync(http, url + "/uploads", Origin, ct).ConfigureAwait(false))
                    {
                        string xml = await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(201, (int)post.StatusCode, "a signed form through Warden: " + xml);
                        Check.True(xml.Contains("<Bucket>uploads</Bucket>", StringComparison.Ordinal), "PostResponse names the frontend bucket: " + xml);
                        Check.True(xml.Contains("<Key>pages/photo.txt</Key>", StringComparison.Ordinal), "PostResponse Key: " + xml);
                        Check.True(xml.Contains("<Location>" + url + "/uploads/pages%2Fphoto.txt</Location>", StringComparison.Ordinal) || xml.Contains("<Location>" + url + "/uploads/pages/photo.txt</Location>", StringComparison.Ordinal), "PostResponse Location is Warden's, with the frontend bucket: " + xml);
                        Check.Equal(Origin, Single(post, "Access-Control-Allow-Origin"), "the page may read the answer");
                    }

                    using (GetObjectResponse get = await s3.GetObjectAsync("uploads", "pages/photo.txt", ct).ConfigureAwait(false))
                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                    {
                        Check.Equal("uploaded from a page", await reader.ReadToEndAsync(ct).ConfigureAwait(false), "the form's file is stored");
                    }

                    // The default 204: Location with Warden's origin and the frontend name.
                    using (HttpResponseMessage post = await Signed(admin, "uploads", "pages/${filename}", text, "plain.txt", null).PostAsync(http, url + "/uploads", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(204, (int)post.StatusCode, "the default answer through Warden");
                        string location = post.Headers.Location?.ToString() ?? String.Empty;
                        Check.True(location.StartsWith(url + "/uploads/", StringComparison.Ordinal), "Location through Warden: " + location);
                    }

                    // success_action_redirect: the bucket parameter is the frontend name.
                    S3PostFormBuilder redirect = Signed(admin, "uploads", "pages/${filename}", text, "back.txt", null, "https://app.example.com/done");
                    using (HttpResponseMessage post = await redirect.PostAsync(http, url + "/uploads", Origin, ct).ConfigureAwait(false))
                    {
                        Check.Equal(303, (int)post.StatusCode, "success_action_redirect through Warden");
                        string location = post.Headers.Location?.ToString() ?? String.Empty;
                        Check.True(location.StartsWith("https://app.example.com/done?bucket=uploads&key=pages%2Fback.txt&etag=", StringComparison.Ordinal), "303 Location names the frontend bucket: " + location);
                    }

                    // AWSSDK.S3 CreatePresignedPost against Warden.
                    CreatePresignedPostRequest presign = new CreatePresignedPostRequest { BucketName = "uploads", Key = "sdk/${filename}", Expires = DateTime.UtcNow.AddMinutes(10) };
                    presign.Conditions.Add(S3PostCondition.StartsWith("key", "sdk/"));
                    presign.Conditions.Add(S3PostCondition.ContentLengthRange(1, 1024));
                    CreatePresignedPostResponse presigned = await s3.CreatePresignedPostAsync(presign).ConfigureAwait(false);
                    S3PostFormBuilder sdk = new S3PostFormBuilder { File = text, FileName = "sdk.txt" };
                    foreach (KeyValuePair<string, string> field in presigned.Fields) sdk.Add(field.Key, field.Value);
                    using (HttpResponseMessage post = await sdk.PostAsync(http, presigned.Url, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(204, (int)post.StatusCode, "the SDK's presigned POST through Warden to " + presigned.Url + ": " + await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    }

                    Check.Equal((long)text.Length, (await s3.GetObjectMetadataAsync("uploads", "sdk/sdk.txt", ct).ConfigureAwait(false)).ContentLength, "the SDK's upload is stored");

                    S3PostFormBuilder sdkTooBig = new S3PostFormBuilder { File = RandomNumberGenerator.GetBytes(2048), FileName = "big.txt" };
                    foreach (KeyValuePair<string, string> field in presigned.Fields) sdkTooBig.Add(field.Key, field.Value);
                    await ExpectAsync(http, presigned.Url, sdkTooBig, 400, "EntityTooLarge", "a file over the SDK's size range, refused by Warden", ct).ConfigureAwait(false);
                }

                // Each refusal.
                await ExpectAsync(http, url + "/uploads", Signed(admin, "uploads", "elsewhere/x.txt", text, "x.txt", null), 403, "AccessDenied", "a key outside the policy's prefix", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/uploads", Signed(admin, "another", "pages/x.txt", text, "x.txt", null), 403, "AccessDenied", "a policy for another bucket name", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/uploads", Signed(admin, "uploads", "pages/x.txt", text, "x.txt", null, null, DateTime.UtcNow.AddMinutes(-1)), 403, "AccessDenied", "an expired policy", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/uploads", Signed(admin, "uploads", "pages/x.txt", RandomNumberGenerator.GetBytes(5000), "x.txt", null), 400, "EntityTooLarge", "a file over content-length-range", ct, "<ProposedSize>5000</ProposedSize><MaxSizeAllowed>4096</MaxSizeAllowed>").ConfigureAwait(false);

                // S01.4: Amazon S3's answers for the form credential (POST-2, POST-3, POST-4) and the ${filename} order (POST-1).
                S3PostFormBuilder malformed = Signed(admin, "uploads", "pages/x.txt", text, "x.txt", null);
                Replace(malformed, "x-amz-credential", "not-a-credential");
                await ExpectAsync(http, url + "/uploads", malformed, 400, "InvalidArgument", "POST-2 a malformed x-amz-credential", ct, "the Credential is mal-formed").ConfigureAwait(false);
                S3PostFormBuilder ec2 = Signed(admin, "uploads", "pages/x.txt", text, "x.txt", null);
                Replace(ec2, "x-amz-credential", ec2.Fields.Find(f => f.Key == "x-amz-credential").Value.Replace("/s3/", "/ec2/", StringComparison.Ordinal));
                await ExpectAsync(http, url + "/uploads", ec2, 400, "InvalidArgument", "POST-4 a credential scope for another service", ct, "incorrect service").ConfigureAwait(false);

                DateTime signedAt = DateTime.UtcNow;
                string yesterday = signedAt.AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                using (HttpResponseMessage dated = await Custom(admin, "pages/dated.txt", text, "dated.txt", yesterday, signedAt, "[\"starts-with\",\"$key\",\"pages/\"]").PostAsync(http, url + "/uploads", Origin, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)dated.StatusCode, "POST-3 an x-amz-date a day after the credential scope is accepted: " + await dated.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                }

                using (HttpResponseMessage substituted = await Custom(admin, "pages/${filename}", text, "named.txt", null, signedAt, "[\"eq\",\"$key\",\"pages/named.txt\"]").PostAsync(http, url + "/uploads", Origin, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)substituted.StatusCode, "POST-1 an eq naming the substituted key holds: " + await substituted.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                }

                await ExpectAsync(http, url + "/uploads", Custom(admin, "pages/${filename}", text, "literal.txt", null, signedAt, "[\"eq\",\"$key\",\"pages/${filename}\"]"), 403, "AccessDenied", "POST-1 an eq naming the literal ${filename} fails", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/uploads", Signed(viewer, "uploads", "pages/x.txt", text, "x.txt", null), 403, "AccessDenied", "a viewer (no Object:Update)", ct).ConfigureAwait(false);
                await ExpectAsync(http, url + "/uploads", Signed(stranger, "uploads", "pages/x.txt", text, "x.txt", null), 404, "NoSuchBucket", "another tenant's credential: the bucket is not in its tenant", ct).ConfigureAwait(false);

                S3PostFormBuilder forged = Signed(admin, "uploads", "pages/x.txt", text, "x.txt", null);
                for (int i = 0; i < forged.Fields.Count; i++)
                {
                    if (forged.Fields[i].Key == "x-amz-signature") forged.Fields[i] = new KeyValuePair<string, string>("x-amz-signature", new string('0', 64));
                }

                await ExpectAsync(http, url + "/uploads", forged, 403, "AccessDenied", "a wrong signature", ct).ConfigureAwait(false);

                S3PostFormBuilder unsigned = new S3PostFormBuilder { File = text };
                unsigned.Add("key", "pages/anon.txt");
                await ExpectAsync(http, url + "/uploads", unsigned, 403, "AccessDenied", "an unsigned form", ct).ConfigureAwait(false);

                S3PostFormBuilder v2 = new S3PostFormBuilder { File = text };
                v2.Add("key", "pages/v2.txt").SignV2(S3PostFormBuilder.Policy(DateTime.UtcNow.AddMinutes(5), "{\"bucket\":\"uploads\"}", "[\"starts-with\",\"$key\",\"pages/\"]"), admin.Credential.AccessKey, admin.SecretKey);
                await ExpectAsync(http, url + "/uploads", v2, 400, "InvalidRequest", "a SigV2 form (Warden refuses SigV2, D7)", ct).ConfigureAwait(false);

                S3PostFormBuilder glacier = Signed(admin, "uploads", "pages/g.txt", text, "g.txt", null, null, null, "x-amz-storage-class", "GLACIER");
                await ExpectAsync(http, url + "/uploads", glacier, 400, "InvalidStorageClass", "a storage class field, refused by Warden", ct).ConfigureAwait(false);

                S3PostFormBuilder big = Signed(admin, "uploads", "pages/huge.bin", RandomNumberGenerator.GetBytes(300 * 1024), "huge.bin", null, null, null, null, null, 1024 * 1024);
                await ExpectAsync(http, url + "/uploads", big, 400, "EntityTooLarge", "a form over DataPlane.S3Protocol.DeleteObjectsBodyLimitBytes", ct).ConfigureAwait(false);

                // The preflight a page sends before a fetch with FormData.
                using (HttpRequestMessage preflight = new HttpRequestMessage(HttpMethod.Options, url + "/uploads"))
                {
                    preflight.Headers.TryAddWithoutValidation("Origin", Origin);
                    preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "POST");
                    preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "content-type");
                    using (HttpResponseMessage answer = await http.SendAsync(preflight, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)answer.StatusCode, "the preflight for a POST upload");
                        Check.Equal(Origin, Single(answer, "Access-Control-Allow-Origin"), "the preflight allows the page");
                    }
                }

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    ListObjectsV2Response listed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "uploads" }, ct).ConfigureAwait(false);
                    Check.Equal("pages/back.txt,pages/dated.txt,pages/named.txt,pages/photo.txt,pages/plain.txt,sdk/sdk.txt", String.Join(",", (listed.S3Objects ?? new List<S3Object>()).Select(o => o.Key).OrderBy(k => k, StringComparer.Ordinal)), "only the accepted forms stored anything");
                }
            }
        }

        #endregion

        #region Private-Methods

        private static S3PostFormBuilder Signed(CredentialSecret credential, string policyBucket, string key, byte[] file, string fileName, string? status, string? redirect = null, DateTime? expiration = null, string? extraName = null, string? extraValue = null, long maximum = 4096)
        {
            DateTime now = DateTime.UtcNow;
            List<string> conditions = new List<string>(S3PostFormBuilder.SigV4Conditions(credential.Credential.AccessKey, WardenHarness.S3Region, now))
            {
                "{\"bucket\":\"" + policyBucket + "\"}",
                "[\"starts-with\",\"$key\",\"pages/\"]",
                "[\"content-length-range\",1," + maximum + "]"
            };
            if (status != null) conditions.Add("{\"success_action_status\":\"" + status + "\"}");
            if (redirect != null) conditions.Add("{\"success_action_redirect\":\"" + redirect + "\"}");
            if (extraName != null) conditions.Add("{\"" + extraName + "\":\"" + extraValue + "\"}");
            string policy = S3PostFormBuilder.Policy(expiration ?? now.AddMinutes(10), conditions.ToArray());

            S3PostFormBuilder form = new S3PostFormBuilder { File = file, FileName = fileName };
            form.Add("key", key);
            if (status != null) form.Add("success_action_status", status);
            if (redirect != null) form.Add("success_action_redirect", redirect);
            if (extraName != null) form.Add(extraName, extraValue ?? String.Empty);
            form.SignV4(policy, credential.Credential.AccessKey, credential.SecretKey, WardenHarness.S3Region, now);
            return form;
        }

        private static async Task ExpectAsync(HttpClient http, string url, S3PostFormBuilder form, int status, string code, string label, CancellationToken ct, string? contains = null)
        {
            using (HttpResponseMessage post = await form.PostAsync(http, url, Origin, ct).ConfigureAwait(false))
            {
                string xml = await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)post.StatusCode, label + ": " + xml);
                Check.True(xml.Contains("<Code>" + code + "</Code>", StringComparison.Ordinal), label + ": " + code + ": " + xml);
                if (contains != null) Check.True(xml.Contains(contains, StringComparison.Ordinal), label + ": contains " + contains + ": " + xml);
            }
        }

        private static void Replace(S3PostFormBuilder form, string name, string value)
        {
            for (int i = 0; i < form.Fields.Count; i++)
            {
                if (form.Fields[i].Key == name) form.Fields[i] = new KeyValuePair<string, string>(name, value);
            }
        }

        /// <summary>
        /// A SigV4 form for bucket "uploads" with the given key condition, whose credential scope date may differ from
        /// its x-amz-date (the signing key uses the scope date, as a client signing with that scope would).
        /// </summary>
        private static S3PostFormBuilder Custom(CredentialSecret credential, string key, byte[] file, string fileName, string? scopeDate, DateTime signedAt, string keyCondition)
        {
            string date = scopeDate ?? signedAt.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            string amzDate = signedAt.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string scope = credential.Credential.AccessKey + "/" + date + "/" + WardenHarness.S3Region + "/s3/aws4_request";
            string policy = S3PostFormBuilder.Policy(signedAt.AddMinutes(10), "{\"bucket\":\"uploads\"}", keyCondition, "[\"content-length-range\",1,4096]",
                "{\"x-amz-algorithm\":\"AWS4-HMAC-SHA256\"}", "{\"x-amz-credential\":\"" + scope + "\"}", "{\"x-amz-date\":\"" + amzDate + "\"}");
            S3PostFormBuilder form = new S3PostFormBuilder { File = file, FileName = fileName };
            form.Add("key", key).Add("x-amz-algorithm", "AWS4-HMAC-SHA256").Add("x-amz-credential", scope).Add("x-amz-date", amzDate).Add("policy", policy);
            form.Add("x-amz-signature", S3PostForm.SignV4(policy, credential.SecretKey, date, WardenHarness.S3Region, "s3"));
            return form;
        }

        private static string? Single(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return values.FirstOrDefault();
            if (response.Content.Headers.TryGetValues(name, out values)) return values.FirstOrDefault();
            return null;
        }

        #endregion
    }
}
