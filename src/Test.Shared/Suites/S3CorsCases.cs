namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using Touchstone.Core;

    /// <summary>
    /// S20.3: CORS on a node's S3 listener from <c>S3.CorsOrigins</c>. A listed origin's preflight is answered without
    /// authentication, other preflights are <c>403 AccessForbidden</c> as on Amazon S3, every response to a listed origin
    /// (errors included) carries the CORS headers, and with the setting empty (the default) the listener sends no CORS at
    /// all, as before. Includes the browser-style <c>fetch()</c> POST upload of S20. Part of <see cref="S3ProtocolSuite"/>,
    /// so Durable and Memory.
    /// </summary>
    internal static class S3CorsCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string AccessKey = "cors-access";
        private const string SecretKey = "cors-secret-key";
        private const string Region = "us-west-1";
        private const string PageOrigin = "http://app.example.test:5173";
        private const string OtherOrigin = "http://evil.example.test";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Cases.</returns>
        internal static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "CorsPreflight", "S20.3: with S3.CorsOrigins and S3.AllowAnonymous false, an unsigned preflight from a listed origin is 200 with the origin echoed, Vary: Origin, the S3 methods, the requested S3 headers (Authorization, Content-*, x-amz-*, If-*, Range, checksums, amz-sdk-*), Max-Age, and the exposed headers, on an object, a bucket, and the service; another origin, a method or header S3 does not take, are 403 AccessForbidden with Amazon S3's message and no CORS headers; an OPTIONS that is not a preflight is left to S3; * answers Access-Control-Allow-Origin: *", ct => PreflightAsync(ct)),
                new TestCaseDescriptor(SuiteId, "CorsResponses", "S20.3: every answer to a listed origin carries Access-Control-Allow-Origin, Vary: Origin, and Access-Control-Expose-Headers (ETag, x-amz-version-id, checksums, request ID, Content-Range, Last-Modified, and the object's x-amz-meta-* names): PutObject, GetObject, a range, HeadObject, ListObjectsV2, DeleteObject, a 404, and an unsigned request refused with AccessDenied; another origin and a request without one get none", ct => ResponsesAsync(ct)),
                new TestCaseDescriptor(SuiteId, "CorsUnset", "S20.3: without S3.CorsOrigins (the default) the S3 listener sends no CORS, as before: a preflight is not answered with CORS headers, and no response to a request with Origin carries any Access-Control-* header", ct => UnsetAsync(ct)),
                new TestCaseDescriptor(SuiteId, "CorsBrowserPostUpload", "S20.3 with S20: a page on a listed origin uploads with fetch() and a server-issued SigV4 policy: its preflight (fetch with a custom header) is 200 without a signature, the POST answers 204 and 201 (PostResponse) with Access-Control-Allow-Origin and ETag and Location exposed, a policy refusal (403) is readable by the page too, and a form from an unlisted origin gets no CORS headers", ct => BrowserPostAsync(ct))
            };
        }

        #endregion

        #region Private-Methods

        private static async Task PreflightAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
                s.S3.CorsOrigins = new List<string> { "https://other.example.test", PageOrigin + "/" };
            }, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            using (AmazonS3Client s3 = Client(server.S3ServiceUrl!))
            {
                string url = server.S3ServiceUrl!.TrimEnd('/');
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);

                // An SDK upload from a page: every header it may ask for is an S3 request header.
                string requested = "authorization, content-type, content-md5, x-amz-date, x-amz-content-sha256, x-amz-user-agent, x-amz-checksum-crc32, x-amz-sdk-checksum-algorithm, x-amz-meta-color, if-none-match, range, amz-sdk-invocation-id, amz-sdk-request";
                foreach (KeyValuePair<string, string> target in new Dictionary<string, string>
                {
                    { "PUT", url + "/" + bucket + "/docs/a.txt" },
                    { "POST", url + "/" + bucket },
                    { "GET", url + "/" },
                    { "DELETE", url + "/" + bucket + "/docs/a.txt" },
                    { "HEAD", url + "/" + bucket + "/docs/a.txt" }
                })
                {
                    using (HttpResponseMessage response = await PreflightRequestAsync(http, target.Value, PageOrigin, target.Key, requested, ct).ConfigureAwait(false))
                    {
                        string label = "preflight " + target.Key + " " + target.Value;
                        Check.Equal(200, (int)response.StatusCode, label + ": " + await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                        Check.Equal(PageOrigin, Header(response, "Access-Control-Allow-Origin"), label + ": the origin is echoed");
                        Check.True(Tokens(response, "Vary").Contains("Origin"), label + ": Vary: Origin");
                        Check.Equal("GET, PUT, POST, DELETE, HEAD", Header(response, "Access-Control-Allow-Methods"), label + ": the S3 methods");
                        Check.Equal(requested, Header(response, "Access-Control-Allow-Headers"), label + ": the requested headers are allowed");
                        Check.Equal("600", Header(response, "Access-Control-Max-Age"), label + ": Max-Age");
                        HashSet<string> exposed = Tokens(response, "Access-Control-Expose-Headers");
                        foreach (string name in new[] { "ETag", "x-amz-version-id", "x-amz-checksum-crc32", "x-amz-checksum-crc64nvme", "x-amz-request-id", "Content-Range", "Last-Modified" })
                        {
                            Check.True(exposed.Contains(name), label + ": " + name + " is exposed");
                        }

                        Check.True(Header(response, "x-amz-request-id") != null, label + ": a request ID");
                    }
                }

                // With no Access-Control-Request-Headers, the S3 request headers are listed.
                using (HttpResponseMessage response = await PreflightRequestAsync(http, url + "/" + bucket + "/k", PageOrigin, "GET", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)response.StatusCode, "a preflight naming no headers");
                    HashSet<string> allowed = Tokens(response, "Access-Control-Allow-Headers");
                    Check.True(allowed.Contains("Authorization") && allowed.Contains("Range") && allowed.Contains("x-amz-content-sha256"), "the default allowed headers: " + Header(response, "Access-Control-Allow-Headers"));
                }

                // Refused: an unlisted origin, a method S3 does not take, a header that is not an S3 request header.
                await ExpectForbiddenAsync(http, url + "/" + bucket + "/docs/a.txt", OtherOrigin, "PUT", "content-type", "an unlisted origin", ct).ConfigureAwait(false);
                await ExpectForbiddenAsync(http, url + "/" + bucket + "/docs/a.txt", PageOrigin, "PATCH", null, "PATCH", ct).ConfigureAwait(false);
                await ExpectForbiddenAsync(http, url + "/" + bucket + "/docs/a.txt", PageOrigin, "PUT", "content-type, x-custom-header", "x-custom-header", ct).ConfigureAwait(false);
                await ExpectForbiddenAsync(http, url + "/" + bucket + "/docs/a.txt", PageOrigin + ".evil", "PUT", null, "an origin that only starts with a listed one", ct).ConfigureAwait(false);

                // An OPTIONS that is not a preflight is S3's to answer, as before: no CORS preflight headers.
                using (HttpRequestMessage plain = new HttpRequestMessage(HttpMethod.Options, url + "/" + bucket))
                {
                    plain.Headers.TryAddWithoutValidation("Origin", PageOrigin);
                    using (HttpResponseMessage response = await http.SendAsync(plain, ct).ConfigureAwait(false))
                    {
                        Check.True((int)response.StatusCode != 200, "an OPTIONS without Access-Control-Request-Method is not a preflight: " + (int)response.StatusCode);
                        Check.Equal(null, Header(response, "Access-Control-Allow-Methods"), "and gets no preflight headers");
                    }
                }

                // Nothing was stored by the preflights.
                ListObjectsV2Response listed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct).ConfigureAwait(false);
                Check.Equal(0, (listed.S3Objects ?? new List<S3Object>()).Count, "preflights store nothing");
            }

            // "*" allows any origin and answers "*".
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s => s.S3.CorsOrigins = new List<string> { "*" }, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                string url = server.S3ServiceUrl!.TrimEnd('/');
                using (HttpResponseMessage response = await PreflightRequestAsync(http, url + "/any-bucket/k", OtherOrigin, "PUT", "x-amz-meta-a", ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)response.StatusCode, "* allows any origin");
                    Check.Equal("*", Header(response, "Access-Control-Allow-Origin"), "* is answered as *");
                }

                using (HttpRequestMessage get = new HttpRequestMessage(HttpMethod.Get, url + "/"))
                {
                    get.Headers.TryAddWithoutValidation("Origin", OtherOrigin);
                    using (HttpResponseMessage response = await http.SendAsync(get, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)response.StatusCode, "ListBuckets with *");
                        Check.Equal("*", Header(response, "Access-Control-Allow-Origin"), "an actual response with * says *");
                        Check.False(Tokens(response, "Vary").Contains("Origin"), "a * answer does not vary by origin");
                    }
                }
            }
        }

        private static async Task ResponsesAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s => s.S3.CorsOrigins = new List<string> { PageOrigin }, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                string url = server.S3ServiceUrl!.TrimEnd('/');
                string bucket = DbTest.NewContainerName();
                using (HttpResponseMessage created = await SendAsync(http, HttpMethod.Put, url + "/" + bucket, PageOrigin, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)created.StatusCode, "CreateBucket");
                    ExpectCors(created, "CreateBucket");
                }

                string key = url + "/" + bucket + "/docs/a.txt";
                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, key, PageOrigin, "hello cors", new Dictionary<string, string> { { "x-amz-meta-color", "blue" } }, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)put.StatusCode, "PutObject");
                    ExpectCors(put, "PutObject");
                    Check.True(Header(put, "ETag") != null, "PutObject has an ETag");
                }

                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, key, PageOrigin, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)get.StatusCode, "GetObject");
                    Check.Equal("hello cors", await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "GetObject body");
                    ExpectCors(get, "GetObject");
                    Check.True(Tokens(get, "Access-Control-Expose-Headers").Contains("x-amz-meta-color"), "the object's user metadata is exposed: " + Header(get, "Access-Control-Expose-Headers"));
                    Check.Equal(1, Tokens(get, "Vary").Count(v => v == "Origin"), "Vary: Origin once");
                }

                using (HttpResponseMessage range = await SendAsync(http, HttpMethod.Get, key, PageOrigin, null, new Dictionary<string, string> { { "Range", "bytes=0-4" } }, ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)range.StatusCode, "a range");
                    ExpectCors(range, "a range");
                    Check.True(range.Content.Headers.ContentRange != null, "Content-Range on the range");
                }

                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, key, PageOrigin, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)head.StatusCode, "HeadObject");
                    ExpectCors(head, "HeadObject");
                    Check.True(Tokens(head, "Access-Control-Expose-Headers").Contains("x-amz-meta-color"), "HeadObject exposes the user metadata");
                }

                using (HttpResponseMessage list = await SendAsync(http, HttpMethod.Get, url + "/" + bucket + "?list-type=2", PageOrigin, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)list.StatusCode, "ListObjectsV2");
                    ExpectCors(list, "ListObjectsV2");
                }

                using (HttpResponseMessage missing = await SendAsync(http, HttpMethod.Get, url + "/" + bucket + "/no-such-key", PageOrigin, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(404, (int)missing.StatusCode, "a missing key");
                    ExpectCors(missing, "a 404, so the page can read the error");
                }

                using (HttpResponseMessage other = await SendAsync(http, HttpMethod.Get, key, OtherOrigin, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)other.StatusCode, "CORS is not authorization: another origin is still served");
                    ExpectNoCors(other, "another origin");
                }

                using (HttpResponseMessage none = await SendAsync(http, HttpMethod.Get, key, null, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)none.StatusCode, "no Origin");
                    ExpectNoCors(none, "a request without Origin");
                }

                using (HttpResponseMessage deleted = await SendAsync(http, HttpMethod.Delete, key, PageOrigin, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)deleted.StatusCode, "DeleteObject");
                    ExpectCors(deleted, "DeleteObject");
                }
            }

            // An authenticated node: the refusal of an unsigned request is readable by the page.
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
                s.S3.CorsOrigins = new List<string> { PageOrigin };
            }, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            using (AmazonS3Client s3 = Client(server.S3ServiceUrl!))
            {
                string url = server.S3ServiceUrl!.TrimEnd('/');
                string bucket = DbTest.NewContainerName();
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
                using (HttpResponseMessage denied = await SendAsync(http, HttpMethod.Get, url + "/" + bucket + "/k", PageOrigin, null, null, ct).ConfigureAwait(false))
                {
                    string xml = await denied.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(403, (int)denied.StatusCode, "an unsigned request: " + xml);
                    Check.True(xml.Contains("<Code>AccessDenied</Code>", StringComparison.Ordinal), "AccessDenied: " + xml);
                    ExpectCors(denied, "AccessDenied");
                }
            }
        }

        private static async Task UnsetAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, null, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                Check.Equal(0, server.Settings!.S3.CorsOrigins.Count, "S3.CorsOrigins defaults to empty");
                string url = server.S3ServiceUrl!.TrimEnd('/');
                string bucket = DbTest.NewContainerName();
                using (HttpResponseMessage created = await SendAsync(http, HttpMethod.Put, url + "/" + bucket, PageOrigin, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)created.StatusCode, "CreateBucket");
                    ExpectNoCors(created, "CreateBucket");
                }

                using (HttpResponseMessage put = await SendAsync(http, HttpMethod.Put, url + "/" + bucket + "/k", PageOrigin, "v", new Dictionary<string, string> { { "x-amz-meta-color", "blue" } }, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)put.StatusCode, "PutObject");
                    ExpectNoCors(put, "PutObject");
                }

                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url + "/" + bucket + "/k", PageOrigin, null, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)get.StatusCode, "GetObject");
                    ExpectNoCors(get, "GetObject");
                }

                using (HttpResponseMessage preflight = await PreflightRequestAsync(http, url + "/" + bucket + "/k", PageOrigin, "PUT", "content-type", ct).ConfigureAwait(false))
                {
                    Check.True((int)preflight.StatusCode != 200, "a preflight is not answered: " + (int)preflight.StatusCode);
                    ExpectNoCors(preflight, "a preflight");
                }
            }
        }

        private static async Task BrowserPostAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, true, false, false, false, s =>
            {
                s.S3.AllowAnonymous = false;
                s.S3.StaticAccessKey = AccessKey;
                s.S3.StaticSecretKey = SecretKey;
                s.S3.CorsOrigins = new List<string> { PageOrigin };
            }, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }))
            using (AmazonS3Client s3 = Client(server.S3ServiceUrl!))
            {
                string url = server.S3ServiceUrl!.TrimEnd('/');
                string bucket = DbTest.NewContainerName();
                string target = url + "/" + bucket;
                await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);

                // fetch() with FormData is a simple request; a page that adds a header (here x-amz-meta-origin-page)
                // preflights first, unsigned.
                using (HttpResponseMessage preflight = await PreflightRequestAsync(http, target, PageOrigin, "POST", "x-amz-meta-origin-page", ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)preflight.StatusCode, "the POST upload's preflight: " + await preflight.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    Check.Equal(PageOrigin, Header(preflight, "Access-Control-Allow-Origin"), "the preflight allows the page");
                    Check.True(Tokens(preflight, "Access-Control-Allow-Methods").Contains("POST"), "POST is allowed");
                }

                // The server-issued policy (S20), signed with the node's credential.
                DateTime now = DateTime.UtcNow;
                List<string> conditions = new List<string>(S3PostFormBuilder.SigV4Conditions(AccessKey, Region, now))
                {
                    "{\"bucket\":\"" + bucket + "\"}",
                    "[\"starts-with\",\"$key\",\"uploads/\"]",
                    "[\"starts-with\",\"$success_action_status\",\"\"]",
                    "[\"content-length-range\",0,1024]"
                };
                string policy = S3PostFormBuilder.Policy(now.AddMinutes(10), conditions.ToArray());
                byte[] file = Encoding.UTF8.GetBytes("uploaded from a page");

                S3PostFormBuilder form = new S3PostFormBuilder { File = file, FileName = "page.txt" };
                form.Add("key", "uploads/${filename}").SignV4(policy, AccessKey, SecretKey, Region, now);
                using (HttpResponseMessage post = await form.PostAsync(http, target, PageOrigin, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)post.StatusCode, "the page's upload: " + await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
                    ExpectCors(post, "the page's upload");
                    HashSet<string> exposed = Tokens(post, "Access-Control-Expose-Headers");
                    Check.True(exposed.Contains("ETag") && exposed.Contains("Location"), "ETag and Location are readable by the page: " + Header(post, "Access-Control-Expose-Headers"));
                }

                S3PostFormBuilder created = new S3PostFormBuilder { File = file, FileName = "page201.txt" };
                created.Add("key", "uploads/${filename}").Add("success_action_status", "201").SignV4(policy, AccessKey, SecretKey, Region, now);
                using (HttpResponseMessage post = await created.PostAsync(http, target, PageOrigin, ct).ConfigureAwait(false))
                {
                    string xml = await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(201, (int)post.StatusCode, "success_action_status 201: " + xml);
                    Check.True(xml.Contains("<PostResponse", StringComparison.Ordinal), "the page reads a PostResponse: " + xml);
                    ExpectCors(post, "the 201 upload");
                }

                // A refusal is readable by the page too.
                S3PostFormBuilder outside = new S3PostFormBuilder { File = file };
                outside.Add("key", "elsewhere/x.txt").SignV4(policy, AccessKey, SecretKey, Region, now);
                using (HttpResponseMessage post = await outside.PostAsync(http, target, PageOrigin, ct).ConfigureAwait(false))
                {
                    string xml = await post.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(403, (int)post.StatusCode, "a key outside the policy: " + xml);
                    Check.True(xml.Contains("<Code>AccessDenied</Code>", StringComparison.Ordinal), "AccessDenied: " + xml);
                    ExpectCors(post, "the policy refusal");
                }

                // From an unlisted origin the upload is not refused (CORS is the browser's rule), but nothing is readable.
                S3PostFormBuilder elsewhere = new S3PostFormBuilder { File = file, FileName = "other.txt" };
                elsewhere.Add("key", "uploads/${filename}").SignV4(policy, AccessKey, SecretKey, Region, now);
                using (HttpResponseMessage post = await elsewhere.PostAsync(http, target, OtherOrigin, ct).ConfigureAwait(false))
                {
                    Check.Equal(204, (int)post.StatusCode, "an unlisted origin's form");
                    ExpectNoCors(post, "an unlisted origin's form");
                }

                ListObjectsV2Response listed = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }, ct).ConfigureAwait(false);
                Check.Equal("uploads/other.txt,uploads/page.txt,uploads/page201.txt", String.Join(",", (listed.S3Objects ?? new List<S3Object>()).Select(o => o.Key).OrderBy(k => k, StringComparer.Ordinal)), "the uploads inside the policy are stored");
            }
        }

        private static async Task ExpectForbiddenAsync(HttpClient http, string url, string origin, string method, string? headers, string label, CancellationToken ct)
        {
            using (HttpResponseMessage response = await PreflightRequestAsync(http, url, origin, method, headers, ct).ConfigureAwait(false))
            {
                string xml = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(403, (int)response.StatusCode, label + ": " + xml);
                Check.True(xml.Contains("<Code>AccessForbidden</Code>", StringComparison.Ordinal), label + ": AccessForbidden: " + xml);
                Check.True(xml.Contains("CORSResponse: This CORS request is not allowed.", StringComparison.Ordinal), label + ": Amazon S3's message: " + xml);
                Check.True(xml.Contains("<Method>" + method + "</Method>", StringComparison.Ordinal), label + ": the method: " + xml);
                ExpectNoCors(response, label);
            }
        }

        private static async Task<HttpResponseMessage> PreflightRequestAsync(HttpClient http, string url, string origin, string method, string? headers, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Options, url))
            {
                request.Headers.TryAddWithoutValidation("Origin", origin);
                request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", method);
                if (headers != null) request.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", headers);
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, string? origin, string? body, Dictionary<string, string>? headers, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (origin != null) request.Headers.TryAddWithoutValidation("Origin", origin);
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "text/plain");
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static void ExpectCors(HttpResponseMessage response, string label)
        {
            Check.Equal(PageOrigin, Header(response, "Access-Control-Allow-Origin"), label + ": Access-Control-Allow-Origin");
            Check.True(Tokens(response, "Vary").Contains("Origin"), label + ": Vary: Origin");
            HashSet<string> exposed = Tokens(response, "Access-Control-Expose-Headers");
            foreach (string name in new[] { "ETag", "x-amz-version-id", "x-amz-checksum-crc64nvme", "x-amz-request-id", "Content-Range", "Last-Modified" })
            {
                Check.True(exposed.Contains(name), label + ": " + name + " is exposed: " + Header(response, "Access-Control-Expose-Headers"));
            }
        }

        private static void ExpectNoCors(HttpResponseMessage response, string label)
        {
            foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers.Concat(response.Content.Headers))
            {
                Check.False(header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase), label + ": no CORS header, found " + header.Key);
            }
        }

        private static string? Header(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return String.Join(", ", values);
            if (response.Content.Headers.TryGetValues(name, out values)) return String.Join(", ", values);
            return null;
        }

        private static HashSet<string> Tokens(HttpResponseMessage response, string name)
        {
            HashSet<string> tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? value = Header(response, name);
            if (value == null) return tokens;
            foreach (string part in value.Split(','))
            {
                string token = part.Trim();
                if (token.Length > 0) tokens.Add(token);
            }

            return tokens;
        }

        private static AmazonS3Client Client(string url)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = url,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = Region,
                MaxErrorRetry = 0,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };
            return new AmazonS3Client(new BasicAWSCredentials(AccessKey, SecretKey), config);
        }

        #endregion
    }
}
