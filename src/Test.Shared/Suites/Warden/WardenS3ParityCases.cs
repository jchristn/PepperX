namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Warden data plane parity (S21 in <c>S3_IMPROVEMENTS_PLAN.md</c>). S21.1: an S3 preflight is answered by the rules a
    /// node's <c>S3.CorsOrigins</c> uses (<see cref="S3Cors.EvaluatePreflight"/>): <c>200</c> with the requested headers
    /// echoed when every one is an S3 request header, otherwise <c>403 AccessForbidden</c> with no CORS headers. S21.2: a
    /// forwarded response exposes the checksum, part-count, and content headers and its own <c>x-amz-meta-*</c> names.
    /// S21.4: <c>DataPlane.S3Protocol.PostObjectEnabled</c> and <c>BaseDomains</c> change through the management API's
    /// settings routes and apply at once; an invalid base domain is refused. The case of
    /// <see cref="WardenS3EndToEndSuite"/> named <c>DataPlaneParity</c>.
    /// </summary>
    public static class WardenS3ParityCases
    {
        #region Private-Members

        private const string Origin = "http://127.0.0.1:5173";
        private const string BaseDomain = "s3.parity.test";

        private static readonly string[] _PreflightHeaders = new string[]
        {
            "if-match", "if-none-match", "content-md5", "content-disposition", "cache-control", "x-amz-meta-color",
            "x-amz-checksum-crc32", "x-amz-sdk-checksum-algorithm", "x-amz-trailer", "x-amz-decoded-content-length"
        };

        private static readonly string[] _ExposedHeaders = new string[]
        {
            "x-amz-checksum-crc32", "x-amz-checksum-crc32c", "x-amz-checksum-crc64nvme", "x-amz-checksum-sha1", "x-amz-checksum-sha256",
            "x-amz-checksum-type", "x-amz-mp-parts-count", "Content-Disposition", "Content-Encoding", "Content-Language",
            "Cache-Control", "Expires", "Last-Modified", "ETag", "x-amz-version-id", "Retry-After"
        };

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
            options.Configure = w => w.Management.CorsOrigins = new List<string> { Origin };

            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }))
            {
                string url = h.S3Url.TrimEnd('/');
                int port = h.Settings.DataPlane.S3.Port;
                Tenant tenant = await h.Tenants.CreateAsync(new Tenant { Name = "tenant-parity" }, ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@parity.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);

                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("parity", ct).ConfigureAwait(false);
                    await PreflightAsync(http, url, ct).ConfigureAwait(false);
                    await ExposedAsync(http, s3, ct).ConfigureAwait(false);
                    await SettingsAsync(h, http, url, port, admin, ct).ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// S21.1: the requested S3 headers are echoed with 200; a header S3 does not take, a header name that is not a
        /// token, a method S3 does not take, and an unlisted origin are 403 AccessForbidden with no CORS headers.
        /// </summary>
        private static async Task PreflightAsync(HttpClient http, string url, CancellationToken ct)
        {
            string requested = String.Join(", ", _PreflightHeaders);
            using (HttpResponseMessage answer = await PreflightAsync(http, url + "/parity/doc.txt", Origin, "PUT", requested, ct).ConfigureAwait(false))
            {
                string body = await answer.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(200, (int)answer.StatusCode, "an allowed S3 preflight is 200, as Amazon S3 answers: " + body);
                Check.Equal(String.Empty, body, "and has no body");
                Check.Equal(Origin, HeaderOf(answer, "Access-Control-Allow-Origin"), "the origin is echoed");
                Check.Equal(requested, HeaderOf(answer, "Access-Control-Allow-Headers"), "the requested headers are echoed");
                Check.Equal(S3Cors.AllowedMethods, HeaderOf(answer, "Access-Control-Allow-Methods"), "the S3 methods");
                Check.Equal("600", HeaderOf(answer, "Access-Control-Max-Age"), "Max-Age");
                string vary = HeaderOf(answer, "Vary") ?? String.Empty;
                foreach (string name in new string[] { "Origin", "Access-Control-Request-Headers", "Access-Control-Request-Method" })
                {
                    Check.True(vary.Contains(name, StringComparison.OrdinalIgnoreCase), "Vary names " + name + ": " + vary);
                }

                Check.True(HeaderOf(answer, "x-amz-request-id") != null, "x-amz-request-id");
            }

            using (HttpResponseMessage answer = await PreflightAsync(http, url + "/parity", Origin, "POST", null, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)answer.StatusCode, "a preflight that names no headers");
                string allowed = HeaderOf(answer, "Access-Control-Allow-Headers") ?? String.Empty;
                Check.True(allowed.Contains("x-amz-checksum-crc64nvme", StringComparison.OrdinalIgnoreCase) && allowed.Contains("If-Match", StringComparison.OrdinalIgnoreCase), "is allowed the S3 request headers: " + allowed);
            }

            await RefusedAsync(http, url + "/parity/doc.txt", Origin, "PUT", "content-type, x-custom", "a header S3 does not take", ct).ConfigureAwait(false);
            await RefusedAsync(http, url + "/parity/doc.txt", Origin, "PUT", "x-amz-meta a", "a header name that is not a token", ct).ConfigureAwait(false);
            await RefusedAsync(http, url + "/parity/doc.txt", Origin, "PATCH", null, "PATCH", ct).ConfigureAwait(false);
            await RefusedAsync(http, url + "/parity/doc.txt", Origin, "OPTIONS", null, "OPTIONS", ct).ConfigureAwait(false);
            await RefusedAsync(http, url + "/parity/doc.txt", "http://127.0.0.1:6666", "PUT", null, "an unlisted origin", ct).ConfigureAwait(false);
            await RefusedAsync(http, url + "/", "http://127.0.0.1:5173.evil.example", "GET", null, "a look-alike origin", ct).ConfigureAwait(false);
        }

        /// <summary>
        /// S21.2: a forwarded GetObject from a page exposes every S3 response header a script needs and the object's own
        /// user metadata names; a page on another origin gets no CORS headers.
        /// </summary>
        private static async Task ExposedAsync(HttpClient http, AmazonS3Client s3, CancellationToken ct)
        {
            PutObjectRequest put = new PutObjectRequest { BucketName = "parity", Key = "doc.txt", ContentBody = "parity", ContentType = "text/plain" };
            put.Metadata.Add("color", "blue");
            put.Metadata.Add("shape", "round");
            put.Headers.ContentDisposition = "inline";
            await s3.PutObjectAsync(put, ct).ConfigureAwait(false);

            string link = s3.GetPreSignedURL(new GetPreSignedUrlRequest { BucketName = "parity", Key = "doc.txt", Verb = HttpVerb.GET, Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP });
            using (HttpRequestMessage get = new HttpRequestMessage(HttpMethod.Get, link))
            {
                get.Headers.TryAddWithoutValidation("Origin", Origin);
                get.Headers.TryAddWithoutValidation("x-amz-checksum-mode", "ENABLED");
                using (HttpResponseMessage answer = await http.SendAsync(get, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)answer.StatusCode, "presigned GET from a page: " + await answer.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    Check.Equal(Origin, HeaderOf(answer, "Access-Control-Allow-Origin"), "the forwarded answer allows the page");
                    List<string> exposed = Tokens(HeaderOf(answer, "Access-Control-Expose-Headers"));
                    foreach (string name in _ExposedHeaders.Concat(new string[] { "x-amz-meta-color", "x-amz-meta-shape" }))
                    {
                        Check.True(exposed.Contains(name, StringComparer.OrdinalIgnoreCase), name + " is exposed: " + String.Join(", ", exposed));
                    }

                    Check.Equal(exposed.Count, exposed.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "each exposed header once");
                    Check.Equal("blue", HeaderOf(answer, "x-amz-meta-color"), "the page can read the metadata it is shown");
                }
            }

            using (HttpRequestMessage get = new HttpRequestMessage(HttpMethod.Get, link))
            {
                get.Headers.TryAddWithoutValidation("Origin", "http://127.0.0.1:6666");
                using (HttpResponseMessage answer = await http.SendAsync(get, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)answer.StatusCode, "the same GET from another origin is served");
                    Check.Equal(null, HeaderOf(answer, "Access-Control-Allow-Origin"), "without CORS headers");
                    Check.Equal(null, HeaderOf(answer, "Access-Control-Expose-Headers"), "or exposed headers");
                }
            }
        }

        /// <summary>
        /// S21.4: the data-plane settings through <c>PUT /v1.0/settings</c>, applied at once.
        /// </summary>
        private static async Task SettingsAsync(WardenHarness h, HttpClient http, string url, int port, CredentialSecret admin, CancellationToken ct)
        {
            string adminToken = await h.AdminTokenAsync(ct).ConfigureAwait(false);
            Dictionary<string, string> bearer = WardenHarness.Bearer(adminToken, null);
            byte[] file = Encoding.UTF8.GetBytes("posted");

            WardenRestReply read = await h.HttpAsync(HttpMethod.Get, h.ManagementUrl + "/v1.0/settings", bearer, null, ct).ConfigureAwait(false);
            Check.Equal(200, read.Status, "settings read: " + read);
            using (JsonDocument doc = read.Json())
            {
                JsonElement s3 = doc.RootElement.GetProperty("dataPlane").GetProperty("s3Protocol");
                Check.True(s3.GetProperty("postObjectEnabled").GetBoolean(), "postObjectEnabled defaults to true");
                Check.Equal(0, s3.GetProperty("baseDomains").GetArrayLength(), "baseDomains defaults to empty");
            }

            using (HttpResponseMessage post = await Form(admin, "parity", "a.txt", file).PostAsync(http, url + "/parity", Origin, ct).ConfigureAwait(false))
            {
                Check.Equal(204, (int)post.StatusCode, "a POST upload while enabled: " + await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }

            // Off: refused before anything is forwarded, and audited.
            List<string> applied = await PutSettingsAsync(h, bearer, "{\"dataPlane\":{\"s3Protocol\":{\"postObjectEnabled\":false}}}", ct).ConfigureAwait(false);
            Check.True(applied.Contains("DataPlane.S3Protocol.PostObjectEnabled"), "postObjectEnabled applies live: " + String.Join(",", applied));
            Check.False(h.Settings.DataPlane.S3Protocol.PostObjectEnabled, "the running settings changed");
            long before = await h.FailuresAsync(admin.Credential.Id, ct).ConfigureAwait(false);
            using (HttpResponseMessage post = await Form(admin, "parity", "b.txt", file).PostAsync(http, url + "/parity", Origin, ct).ConfigureAwait(false))
            {
                string xml = await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(403, (int)post.StatusCode, "a POST upload while turned off: " + xml);
                Check.True(xml.Contains("<Code>AccessDenied</Code>", StringComparison.Ordinal) && xml.Contains("turned off", StringComparison.Ordinal), "AccessDenied says why: " + xml);
                Check.Equal(Origin, HeaderOf(post, "Access-Control-Allow-Origin"), "the page can read the refusal");
            }

            await h.ExpectAuditedAsync(admin.Credential.Id, before, "a POST upload while turned off", ct).ConfigureAwait(false);
            using (AmazonS3Client s3 = h.S3Client(admin))
            {
                ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = "parity", Prefix = "pages/" }, ct).ConfigureAwait(false);
                Check.Equal("pages/a.txt", String.Join(",", (list.S3Objects ?? new List<S3Object>()).Select(o => o.Key)), "nothing was stored while turned off");
                await s3.PutObjectAsync(new PutObjectRequest { BucketName = "parity", Key = "put.txt", ContentBody = "x" }, ct).ConfigureAwait(false);
            }

            applied = await PutSettingsAsync(h, bearer, "{\"dataPlane\":{\"s3Protocol\":{\"postObjectEnabled\":true}}}", ct).ConfigureAwait(false);
            Check.True(applied.Contains("DataPlane.S3Protocol.PostObjectEnabled"), "turned back on live");
            using (HttpResponseMessage post = await Form(admin, "parity", "c.txt", file).PostAsync(http, url + "/parity", Origin, ct).ConfigureAwait(false))
            {
                Check.Equal(204, (int)post.StatusCode, "a POST upload once enabled again: " + await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            }

            // Base domains: an invalid entry changes nothing; a valid one makes virtual-hosted requests work at once.
            WardenRestReply invalid = await h.HttpAsync(HttpMethod.Put, h.ManagementUrl + "/v1.0/settings", bearer, Json("{\"dataPlane\":{\"s3Protocol\":{\"baseDomains\":[\"http://s3.parity.test\"]}}}"), ct).ConfigureAwait(false);
            Check.Equal(400, invalid.Status, "a base domain with a scheme is refused: " + invalid);
            Check.True(invalid.Body.Contains("InvalidSettings", StringComparison.Ordinal) && invalid.Body.Contains("BaseDomains", StringComparison.Ordinal), "InvalidSettings names the field: " + invalid.Body);
            Check.Equal(0, h.Settings.DataPlane.S3Protocol.BaseDomains.Count, "nothing changed");

            LoopbackHttpClientFactory loopback = new LoopbackHttpClientFactory();
            using (AmazonS3Client virtualHosted = VirtualClient("http://" + BaseDomain + ":" + port, admin, loopback))
            {
                await ExpectStatusAsync(() => virtualHosted.GetObjectMetadataAsync("parity", "put.txt", ct), 404, "before the base domain is set, the host is not a bucket").ConfigureAwait(false);
                applied = await PutSettingsAsync(h, bearer, "{\"dataPlane\":{\"s3Protocol\":{\"baseDomains\":[\"*.S3.Parity.Test\"]}}}", ct).ConfigureAwait(false);
                Check.True(applied.Contains("DataPlane.S3Protocol.BaseDomains"), "baseDomains applies live: " + String.Join(",", applied));
                Check.Equal(BaseDomain, String.Join(",", h.Settings.DataPlane.S3Protocol.BaseDomains), "normalized");
                GetObjectMetadataResponse head = await virtualHosted.GetObjectMetadataAsync("parity", "put.txt", ct).ConfigureAwait(false);
                Check.Equal(200, (int)head.HttpStatusCode, "a virtual-hosted request once the base domain is set");
                Check.True(loopback.Hosts.Any(x => x.StartsWith("parity." + BaseDomain + ":", StringComparison.Ordinal)), "the SDK addressed the bucket by host: " + String.Join(", ", loopback.Hosts.Distinct()));
            }

            await PutSettingsAsync(h, bearer, "{\"dataPlane\":{\"s3Protocol\":{\"baseDomains\":[]}}}", ct).ConfigureAwait(false);
            Check.Equal(0, h.Settings.DataPlane.S3Protocol.BaseDomains.Count, "base domains cleared");
        }

        private static async Task<List<string>> PutSettingsAsync(WardenHarness h, Dictionary<string, string> bearer, string json, CancellationToken ct)
        {
            WardenRestReply reply = await h.HttpAsync(HttpMethod.Put, h.ManagementUrl + "/v1.0/settings", bearer, Json(json), ct).ConfigureAwait(false);
            Check.Equal(200, reply.Status, "PUT /v1.0/settings " + json + ": " + reply);
            List<string> applied = new List<string>();
            using (JsonDocument doc = reply.Json())
            {
                foreach (JsonElement field in doc.RootElement.GetProperty("appliedLive").EnumerateArray()) applied.Add(field.GetString() ?? String.Empty);
                foreach (JsonElement field in doc.RootElement.GetProperty("restartRequired").EnumerateArray())
                {
                    Check.False((field.GetString() ?? String.Empty).StartsWith("DataPlane.S3Protocol.", StringComparison.Ordinal), "no S3 protocol field waits for a restart: " + reply.Body);
                }
            }

            return applied;
        }

        private static StringContent Json(string json)
        {
            return new StringContent(json, Encoding.UTF8, "application/json");
        }

        private static S3PostFormBuilder Form(CredentialSecret credential, string bucket, string name, byte[] file)
        {
            DateTime now = DateTime.UtcNow;
            List<string> conditions = new List<string>(S3PostFormBuilder.SigV4Conditions(credential.Credential.AccessKey, WardenHarness.S3Region, now))
            {
                "{\"bucket\":\"" + bucket + "\"}",
                "[\"starts-with\",\"$key\",\"pages/\"]"
            };
            string policy = S3PostFormBuilder.Policy(now.AddMinutes(10), conditions.ToArray());
            S3PostFormBuilder form = new S3PostFormBuilder { File = file, FileName = name };
            form.Add("key", "pages/" + name);
            form.SignV4(policy, credential.Credential.AccessKey, credential.SecretKey, WardenHarness.S3Region, now);
            return form;
        }

        private static AmazonS3Client VirtualClient(string url, CredentialSecret credential, LoopbackHttpClientFactory loopback)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = url,
                ForcePathStyle = false,
                UseHttp = true,
                AuthenticationRegion = WardenHarness.S3Region,
                MaxErrorRetry = 0,
                HttpClientFactory = loopback
            };
            return new AmazonS3Client(new BasicAWSCredentials(credential.Credential.AccessKey, credential.SecretKey), config);
        }

        private static async Task ExpectStatusAsync(Func<Task> action, int status, string label)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (AmazonS3Exception ex)
            {
                Check.Equal(status, (int)ex.StatusCode, label + ": " + ex.ErrorCode);
                return;
            }

            throw new Exception("Assertion failed: " + label + ": succeeded");
        }

        private static async Task<HttpResponseMessage> PreflightAsync(HttpClient http, string target, string origin, string method, string? headers, CancellationToken ct)
        {
            using (HttpRequestMessage preflight = new HttpRequestMessage(HttpMethod.Options, target))
            {
                preflight.Headers.TryAddWithoutValidation("Origin", origin);
                preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Method", method);
                if (headers != null) preflight.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", headers);
                return await http.SendAsync(preflight, ct).ConfigureAwait(false);
            }
        }

        private static async Task RefusedAsync(HttpClient http, string target, string origin, string method, string? headers, string label, CancellationToken ct)
        {
            using (HttpResponseMessage answer = await PreflightAsync(http, target, origin, method, headers, ct).ConfigureAwait(false))
            {
                string body = await answer.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(403, (int)answer.StatusCode, "preflight refused (" + label + "): " + body);
                Check.True(body.Contains("<Code>AccessForbidden</Code>", StringComparison.Ordinal) && body.Contains("CORSResponse", StringComparison.Ordinal), "AccessForbidden with Amazon S3's message (" + label + "): " + body);
                Check.True(body.Contains("<Method>" + method + "</Method>", StringComparison.Ordinal), "the body names the method (" + label + "): " + body);
                foreach (string name in new string[] { "Access-Control-Allow-Origin", "Access-Control-Allow-Headers", "Access-Control-Allow-Methods", "Access-Control-Expose-Headers" })
                {
                    Check.Equal(null, HeaderOf(answer, name), name + " absent (" + label + ")");
                }
            }
        }

        private static List<string> Tokens(string? list)
        {
            List<string> tokens = new List<string>();
            if (String.IsNullOrEmpty(list)) return tokens;
            foreach (string part in list.Split(','))
            {
                string token = part.Trim();
                if (token.Length > 0) tokens.Add(token);
            }

            return tokens;
        }

        private static string? HeaderOf(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            if (response.Content.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            return null;
        }

        #endregion
    }
}
