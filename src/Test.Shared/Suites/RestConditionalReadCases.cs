namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// Conditional reads on the REST object routes (S12.5 in <c>S3_IMPROVEMENTS_PLAN.md</c>, D5): REST <c>GET</c> and
    /// <c>HEAD</c> of an object send <c>ETag</c> and <c>Last-Modified</c> (the values S3 reports for the same object) and
    /// evaluate <c>If-Match</c>, <c>If-None-Match</c>, <c>If-Modified-Since</c>, and <c>If-Unmodified-Since</c> with the
    /// rules S3 <c>GetObject</c> uses: <c>304</c> with the validators and no body, <c>412</c> with the REST error body
    /// (<c>PreconditionFailed</c>; headers only on <c>HEAD</c>); a structured value compares its envelope's ETag; a
    /// named version compares its own; in analytics a <c>304</c> is a success and a <c>412</c> a client error with error
    /// kind <c>PreconditionFailed</c>. Part of <see cref="S3ProtocolSuite"/>, so it runs in Durable and Memory mode.
    /// </summary>
    public static class RestConditionalReadCases
    {
        #region Private-Members

        private const string SuiteId = "S3Protocol";
        private const string OtherEtag = "\"0123456789abcdef0123456789abcdef\"";
        private const string Past = "Sat, 01 Jan 2000 00:00:00 GMT";
        private const string Future = "Wed, 01 Jan 2098 00:00:00 GMT";

        /// <summary>
        /// The current time as an HTTP date: later than an object written before it, and not in the future, so an
        /// <c>If-Modified-Since</c> of it applies (one in the future is ignored, as Amazon S3 does; S01.4 probe CND-1).
        /// </summary>
        private static string Now => DateTime.UtcNow.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the cases.
        /// </summary>
        /// <returns>Test cases.</returns>
        public static List<TestCaseDescriptor> Build()
        {
            return new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "RestConditionalReadValidators", "S12.5: REST GET and HEAD of a string send ETag and Last-Modified, equal to what S3 HeadObject reports for the same object", ct => ValidatorsAsync(ct)),
                new TestCaseDescriptor(SuiteId, "RestConditionalReadEachHeader", "S12.5: REST GET and HEAD with each conditional header alone: 200, 304 with ETag and Last-Modified and no body, or 412 PreconditionFailed in the REST error body (no body on HEAD)", ct => EachHeaderAsync(ct)),
                new TestCaseDescriptor(SuiteId, "RestConditionalReadPrecedence", "S12.5: REST applies S3's precedence pairs", ct => PrecedenceAsync(ct)),
                new TestCaseDescriptor(SuiteId, "RestConditionalReadRanged", "S12.5: a REST Range read evaluates the conditions first: 304 and 412 as for a whole read, 206 when they hold", ct => RangedAsync(ct)),
                new TestCaseDescriptor(SuiteId, "RestConditionalReadStructured", "S12.5: a structured value over REST compares its envelope's ETag (the one S3 reports); an HSET changes it", ct => StructuredAsync(ct)),
                new TestCaseDescriptor(SuiteId, "RestConditionalReadVersioned", "S12.5: a REST read of a named version (string and structured) compares that version's ETag and write time; a missing key is 404 whatever the conditions", ct => VersionedAsync(ct)),
                new TestCaseDescriptor(SuiteId, "RestConditionalReadAnalytics", "S12.5: in analytics a REST 304 is a success and a REST 412 a client error with error kind PreconditionFailed", ct => AnalyticsAsync(ct),
                    skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable")
            };
        }

        #endregion

        #region Private-Methods

        private static async Task ValidatorsAsync(CancellationToken ct)
        {
            await WithObjectAsync("validators", async (http, server, container, url, etag, lastModified) =>
            {
                using (HttpResponseMessage s3Head = await SendAsync(http, HttpMethod.Head, server.S3ServiceUrl + "/" + container + "/k", null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)s3Head.StatusCode, "S3 HeadObject");
                    Check.Equal(s3Head.Headers.ETag?.Tag, etag, "REST GET's ETag is S3's");
                    Check.Equal(s3Head.Content.Headers.LastModified?.UtcDateTime, lastModified, "REST GET's Last-Modified is S3's");
                }
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, null, ct).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)head.StatusCode, "REST HEAD");
                    Check.Equal(etag, head.Headers.ETag?.Tag, "REST HEAD's ETag is GET's");
                    Check.Equal(lastModified, head.Content.Headers.LastModified?.UtcDateTime, "REST HEAD's Last-Modified is GET's");
                }
                Check.Equal("\"" + Convert.ToHexString(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes("validators"))).ToLowerInvariant() + "\"", etag, "the ETag of a string is its MD5");
            }, ct).ConfigureAwait(false);
        }

        private static async Task EachHeaderAsync(CancellationToken ct)
        {
            await WithObjectAsync("hello", async (http, server, container, url, etag, lastModified) =>
            {
                string unquoted = etag.Trim('"');

                await ExpectOkAsync(http, url, Headers("If-Match", etag), "If-Match with the ETag", ct);
                await ExpectOkAsync(http, url, Headers("If-Match", unquoted), "If-Match with the unquoted ETag", ct);
                await ExpectOkAsync(http, url, Headers("If-Match", OtherEtag + ", " + etag), "If-Match with a list holding the ETag", ct);
                await ExpectOkAsync(http, url, Headers("If-Match", "*"), "If-Match: *", ct);
                await ExpectFailedAsync(http, url, Headers("If-Match", OtherEtag), "If-Match", "If-Match with another ETag", ct);

                await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", etag), etag, lastModified, "If-None-Match with the ETag", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", "W/" + etag), etag, lastModified, "If-None-Match with the weak ETag", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", OtherEtag + ", " + etag), etag, lastModified, "If-None-Match with a list holding the ETag", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", "*"), etag, lastModified, "If-None-Match: *", ct);
                await ExpectOkAsync(http, url, Headers("If-None-Match", OtherEtag), "If-None-Match with another ETag", ct);

                await ExpectOkAsync(http, url, Headers("If-Modified-Since", Past), "If-Modified-Since in the past", ct);
                await ExpectOkAsync(http, url, Headers("If-Modified-Since", Http(lastModified.AddSeconds(-1))), "If-Modified-Since one second before Last-Modified", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-Modified-Since", Http(lastModified)), etag, lastModified, "If-Modified-Since at Last-Modified", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-Modified-Since", Now), etag, lastModified, "If-Modified-Since of now", ct);
                await ExpectOkAsync(http, url, Headers("If-Modified-Since", Future), "If-Modified-Since in the future is ignored, as Amazon S3 does (S01.4 CND-1)", ct);

                await ExpectOkAsync(http, url, Headers("If-Unmodified-Since", Http(lastModified)), "If-Unmodified-Since at Last-Modified", ct);
                await ExpectOkAsync(http, url, Headers("If-Unmodified-Since", Future), "If-Unmodified-Since in the future", ct);
                await ExpectFailedAsync(http, url, Headers("If-Unmodified-Since", Past), "If-Unmodified-Since", "If-Unmodified-Since in the past", ct);

                await ExpectOkAsync(http, url, Headers("If-Modified-Since", "yesterday"), "an invalid If-Modified-Since", ct);
                await ExpectOkAsync(http, url, Headers("If-Unmodified-Since", "not a date"), "an invalid If-Unmodified-Since", ct);
            }, ct).ConfigureAwait(false);
        }

        private static async Task PrecedenceAsync(CancellationToken ct)
        {
            await WithObjectAsync("precedence", async (http, server, container, url, etag, lastModified) =>
            {
                await ExpectOkAsync(http, url, Headers("If-Match", etag, "If-Unmodified-Since", Past), "a true If-Match with a false If-Unmodified-Since", ct);
                await ExpectFailedAsync(http, url, Headers("If-Match", OtherEtag, "If-Unmodified-Since", Future), "If-Match", "a false If-Match with a true If-Unmodified-Since", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", etag, "If-Modified-Since", Past), etag, lastModified, "a false If-None-Match with a true If-Modified-Since", ct);
                await ExpectOkAsync(http, url, Headers("If-None-Match", OtherEtag, "If-Modified-Since", Now), "a true If-None-Match with a false If-Modified-Since", ct);
                await ExpectNotModifiedAsync(http, url, Headers("If-Match", etag, "If-None-Match", etag), etag, lastModified, "a true If-Match with a false If-None-Match", ct);
                await ExpectFailedAsync(http, url, Headers("If-Match", OtherEtag, "If-None-Match", etag), "If-Match", "a false If-Match with a false If-None-Match", ct);
                await ExpectFailedAsync(http, url, Headers("If-Unmodified-Since", Past, "If-Modified-Since", Now), "If-Unmodified-Since", "a false If-Unmodified-Since with a false If-Modified-Since", ct);
                await ExpectOkAsync(http, url, Headers("If-Match", etag, "If-None-Match", OtherEtag, "If-Modified-Since", Now, "If-Unmodified-Since", Past), "all four, If-Match and If-None-Match true", ct);
            }, ct).ConfigureAwait(false);
        }

        private static async Task RangedAsync(CancellationToken ct)
        {
            await WithObjectAsync("0123456789", async (http, server, container, url, etag, lastModified) =>
            {
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, Headers("Range", "bytes=2-4", "If-Match", etag), ct).ConfigureAwait(false))
                {
                    Check.Equal(206, (int)get.StatusCode, "a ranged read with a true If-Match is 206");
                    Check.Equal("234", await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "the range");
                    Check.Equal(etag, get.Headers.ETag?.Tag, "the 206 carries the object's ETag");
                    Check.Equal(Http(lastModified), get.Content.Headers.LastModified?.UtcDateTime.ToString("r", CultureInfo.InvariantCulture), "Last-Modified on the 206");
                }
                await ExpectNotModifiedAsync(http, url, Headers("Range", "bytes=2-4", "If-None-Match", etag), etag, lastModified, "a ranged read with a matching If-None-Match", ct, headToo: false);
                await ExpectNotModifiedAsync(http, url, Headers("Range", "bytes=2-4", "If-Modified-Since", Now), etag, lastModified, "a ranged read with If-Modified-Since of now", ct, headToo: false);
                await ExpectFailedAsync(http, url, Headers("Range", "bytes=2-4", "If-Match", OtherEtag), "If-Match", "a ranged read with a false If-Match", ct, headToo: false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task StructuredAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string container = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                await DataTypeApi.CommandAsync(container, "h", "HSET", new object?[] { "f", "v", "g", "w" }, ct).ConfigureAwait(false);
                using (HttpClient http = new HttpClient())
                {
                    string url = RestUrl(server, container, "h");
                    string etag;
                    DateTime lastModified;
                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)get.StatusCode, "REST GET of the hash");
                        byte[] body = await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                        etag = get.Headers.ETag?.Tag ?? String.Empty;
                        lastModified = get.Content.Headers.LastModified?.UtcDateTime ?? throw new InvalidOperationException("REST GET of the hash has no Last-Modified");
                        Check.Equal("\"" + Convert.ToHexString(System.Security.Cryptography.MD5.HashData(body)).ToLowerInvariant() + "\"", etag, "the ETag is the MD5 of the envelope");
                    }
                    using (HttpResponseMessage s3Head = await SendAsync(http, HttpMethod.Head, server.S3ServiceUrl + "/" + container + "/h", null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(s3Head.Headers.ETag?.Tag, etag, "REST's envelope ETag is S3's");
                        Check.Equal(s3Head.Content.Headers.LastModified?.UtcDateTime, lastModified, "REST's Last-Modified is S3's");
                    }
                    using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, null, ct).ConfigureAwait(false))
                    {
                        Check.Equal(etag, head.Headers.ETag?.Tag, "REST HEAD reports GET's envelope ETag");
                        Check.Equal(lastModified, head.Content.Headers.LastModified?.UtcDateTime, "REST HEAD reports GET's Last-Modified");
                    }

                    await ExpectNotModifiedAsync(http, url, Headers("If-None-Match", etag), etag, lastModified, "a structured value with If-None-Match of its envelope ETag", ct);
                    await ExpectOkAsync(http, url, Headers("If-Match", etag), "a structured value with If-Match of its envelope ETag", ct);
                    await ExpectFailedAsync(http, url, Headers("If-Match", OtherEtag), "If-Match", "a structured value with another If-Match", ct);
                    await ExpectNotModifiedAsync(http, url, Headers("Range", "bytes=0-3", "If-None-Match", etag), etag, lastModified, "a ranged read of a structured value with If-None-Match", ct, headToo: false);

                    await DataTypeApi.CommandAsync(container, "h", "HSET", new object?[] { "f", "changed" }, ct).ConfigureAwait(false);
                    await ExpectOkAsync(http, url, Headers("If-None-Match", etag), "If-None-Match with the old envelope ETag after HSET", ct);
                    await ExpectFailedAsync(http, url, Headers("If-Match", etag), "If-Match", "If-Match with the old envelope ETag after HSET", ct);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(container, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task VersionedAsync(CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string container = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    using (HttpResponseMessage enable = await http.PutAsync(server.BaseUrl + "/v1.0/containers/" + container + "/versioning", new StringContent("{\"State\":\"Enabled\"}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)enable.StatusCode, "enable versioning");
                    }
                    string url = RestUrl(server, container, "v");
                    string v1 = await PutAsync(http, url, "version one", ct).ConfigureAwait(false);
                    await Task.Delay(1100, ct).ConfigureAwait(false);
                    await PutAsync(http, url, "version two", ct).ConfigureAwait(false);
                    string v1Url = url + "&versionId=" + Uri.EscapeDataString(v1);

                    (string v1Etag, DateTime v1Modified) = await ValidatorsOfAsync(http, v1Url, ct).ConfigureAwait(false);
                    (string v2Etag, DateTime v2Modified) = await ValidatorsOfAsync(http, url, ct).ConfigureAwait(false);
                    Check.True(v2Modified > v1Modified, "each version has its own Last-Modified");
                    Check.True(v1Etag != v2Etag, "each version has its own ETag");

                    await ExpectOkAsync(http, v1Url, Headers("If-Match", v1Etag), "version one with If-Match of its ETag", ct);
                    await ExpectFailedAsync(http, v1Url, Headers("If-Match", v2Etag), "If-Match", "version one with If-Match of the current ETag", ct);
                    await ExpectNotModifiedAsync(http, v1Url, Headers("If-None-Match", v1Etag), v1Etag, v1Modified, "version one with If-None-Match of its ETag", ct);
                    await ExpectOkAsync(http, v1Url, Headers("If-None-Match", v2Etag), "version one with If-None-Match of the current ETag", ct);
                    await ExpectNotModifiedAsync(http, v1Url, Headers("If-Modified-Since", Http(v1Modified)), v1Etag, v1Modified, "version one with If-Modified-Since its own write", ct);
                    await ExpectFailedAsync(http, url, Headers("If-Unmodified-Since", Http(v1Modified)), "If-Unmodified-Since", "the current version with If-Unmodified-Since version one's write", ct);
                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, v1Url, Headers("If-None-Match", v1Etag), ct).ConfigureAwait(false))
                    {
                        Check.Equal(v1, HeaderOf(get, "x-pepperx-version-id"), "the 304 of a version read names the version");
                    }

                    // A structured version compares its own envelope ETag.
                    await DataTypeApi.CommandAsync(container, "h", "HSET", new object?[] { "f", "one" }, ct).ConfigureAwait(false);
                    string hashUrl = RestUrl(server, container, "h");
                    string? h1;
                    using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, hashUrl, null, ct).ConfigureAwait(false))
                    {
                        h1 = HeaderOf(head, "x-pepperx-version-id");
                    }
                    await DataTypeApi.CommandAsync(container, "h", "HSET", new object?[] { "f", "two" }, ct).ConfigureAwait(false);
                    string h1Url = hashUrl + "&versionId=" + Uri.EscapeDataString(h1 ?? "null");
                    (string h1Etag, DateTime h1Modified) = await ValidatorsOfAsync(http, h1Url, ct).ConfigureAwait(false);
                    (string h2Etag, DateTime _) = await ValidatorsOfAsync(http, hashUrl, ct).ConfigureAwait(false);
                    Check.True(h1Etag != h2Etag, "each structured version has its own envelope ETag");
                    await ExpectNotModifiedAsync(http, h1Url, Headers("If-None-Match", h1Etag), h1Etag, h1Modified, "a structured version with If-None-Match of its envelope ETag", ct);
                    await ExpectFailedAsync(http, h1Url, Headers("If-Match", h2Etag), "If-Match", "a structured version with If-Match of the current envelope ETag", ct);

                    // A missing key is 404 whatever the conditions.
                    foreach (Dictionary<string, string> conditions in new[] { Headers("If-Match", v1Etag), Headers("If-None-Match", "*"), Headers("If-Unmodified-Since", Past) })
                    {
                        using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, RestUrl(server, container, "missing"), conditions, ct).ConfigureAwait(false))
                        {
                            Check.Equal(404, (int)get.StatusCode, "a missing key with conditions is 404");
                        }
                        using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, RestUrl(server, container, "missing"), conditions, ct).ConfigureAwait(false))
                        {
                            Check.Equal(404, (int)head.StatusCode, "HEAD of a missing key with conditions is 404");
                        }
                    }
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(container, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static async Task AnalyticsAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                string container = AnalyticsTestApi.NewName("restcond");
                using (HttpResponseMessage made = await http.PutAsync(server.BaseUrl + "/v1.0/containers", new StringContent("{\"Name\":\"" + container + "\"}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false))
                {
                    Check.Equal(201, (int)made.StatusCode, "create container");
                }
                string url = RestUrl(server, container, "k");
                await PutAsync(http, url, "analytics", ct).ConfigureAwait(false);
                (string etag, DateTime _) = await ValidatorsOfAsync(http, url, ct).ConfigureAwait(false);
                for (int i = 0; i < 3; i++)
                {
                    using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, Headers("If-None-Match", etag), ct).ConfigureAwait(false))
                    {
                        Check.Equal(304, (int)get.StatusCode, "304");
                    }
                }
                using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, Headers("If-Match", OtherEtag), ct).ConfigureAwait(false))
                {
                    Check.Equal(412, (int)get.StatusCode, "412 on GET");
                }
                using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, Headers("If-Match", OtherEtag), ct).ConfigureAwait(false))
                {
                    Check.Equal(412, (int)head.StatusCode, "412 on HEAD");
                }

                // The last request is recorded after its response is sent, so give the recorder a moment.
                JsonElement codes = default;
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    codes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=rest&groupBy=statusCode", ct).ConfigureAwait(false);
                    if (AnalyticsTestApi.RowCount(codes, "412") >= 2) break;
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }
                Check.Equal(3L, AnalyticsTestApi.RowCount(codes, "304"), "three 304s");
                Check.Equal(2L, AnalyticsTestApi.RowCount(codes, "412"), "two 412s: " + codes.ToString());
                JsonElement classes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=rest&groupBy=statusClass", ct).ConfigureAwait(false);
                Check.Equal(2L, AnalyticsTestApi.RowCount(classes, "ClientError"), "the 412s are the only client errors");
                JsonElement kinds = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=rest&groupBy=errorKind", ct).ConfigureAwait(false);
                Check.Equal(2L, AnalyticsTestApi.RowCount(kinds, "PreconditionFailed"), "PreconditionFailed is an error kind");
            }
        }

        private static async Task WithObjectAsync(string text, Func<HttpClient, RestTestServer, string, string, string, DateTime, Task> body, CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            string container = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            try
            {
                using (HttpClient http = new HttpClient())
                {
                    string url = RestUrl(server, container, "k");
                    await PutAsync(http, url, text, ct).ConfigureAwait(false);
                    (string etag, DateTime lastModified) = await ValidatorsOfAsync(http, url, ct).ConfigureAwait(false);
                    await body(http, server, container, url, etag, lastModified).ConfigureAwait(false);
                }
            }
            finally
            {
                await DataTypeApi.DeleteContainerAsync(container, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static string RestUrl(RestTestServer server, string container, string key)
        {
            return server.BaseUrl + "/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key);
        }

        private static async Task<string> PutAsync(HttpClient http, string url, string text, CancellationToken ct)
        {
            using (HttpResponseMessage put = await http.PutAsync(url, new ByteArrayContent(Encoding.UTF8.GetBytes(text)), ct).ConfigureAwait(false))
            {
                Check.Equal(201, (int)put.StatusCode, "REST PUT");
                return HeaderOf(put, "x-pepperx-version-id") ?? "null";
            }
        }

        private static async Task<(string Etag, DateTime LastModified)> ValidatorsOfAsync(HttpClient http, string url, CancellationToken ct)
        {
            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, null, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)get.StatusCode, "REST GET " + url);
                string etag = get.Headers.ETag?.Tag ?? throw new InvalidOperationException("REST GET " + url + " has no ETag");
                DateTime lastModified = get.Content.Headers.LastModified?.UtcDateTime ?? throw new InvalidOperationException("REST GET " + url + " has no Last-Modified");
                return (etag, lastModified);
            }
        }

        private static async Task ExpectOkAsync(HttpClient http, string url, Dictionary<string, string> conditions, string label, CancellationToken ct)
        {
            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, conditions, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)get.StatusCode, "REST GET with " + label + ": status");
                Check.True((await get.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length > 0, "REST GET with " + label + ": body");
            }
            using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, conditions, ct).ConfigureAwait(false))
            {
                Check.Equal(200, (int)head.StatusCode, "REST HEAD with " + label + ": status");
            }
        }

        private static async Task ExpectNotModifiedAsync(HttpClient http, string url, Dictionary<string, string> conditions, string etag, DateTime lastModified, string label, CancellationToken ct, bool headToo = true)
        {
            List<HttpMethod> methods = new List<HttpMethod> { HttpMethod.Get };
            if (headToo) methods.Add(HttpMethod.Head);
            foreach (HttpMethod method in methods)
            {
                string name = "REST " + method.Method + " with " + label;
                using (HttpResponseMessage response = await SendAsync(http, method, url, conditions, ct).ConfigureAwait(false))
                {
                    Check.Equal(304, (int)response.StatusCode, name + ": status");
                    Check.Equal(0, (await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, name + ": no body");
                    Check.Equal(etag, response.Headers.ETag?.Tag, name + ": ETag");
                    Check.Equal(Http(lastModified), response.Content.Headers.LastModified?.UtcDateTime.ToString("r", CultureInfo.InvariantCulture), name + ": Last-Modified");
                }
            }
        }

        private static async Task ExpectFailedAsync(HttpClient http, string url, Dictionary<string, string> conditions, string condition, string label, CancellationToken ct, bool headToo = true)
        {
            using (HttpResponseMessage get = await SendAsync(http, HttpMethod.Get, url, conditions, ct).ConfigureAwait(false))
            {
                Check.Equal(412, (int)get.StatusCode, "REST GET with " + label + ": status");
                string text = await get.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                JsonElement body = DataTypeApi.Parse(text);
                Check.Equal("PreconditionFailed", DataTypeApi.ErrorOf(body), "REST GET with " + label + ": Error, got " + text);
                Check.True(DataTypeApi.MessageOf(body).Contains(condition, StringComparison.Ordinal), "REST GET with " + label + ": the message names " + condition + ", got " + text);
                Check.Equal(412, body.GetProperty("StatusCode").GetInt32(), "REST GET with " + label + ": StatusCode");
            }
            if (!headToo) return;
            using (HttpResponseMessage head = await SendAsync(http, HttpMethod.Head, url, conditions, ct).ConfigureAwait(false))
            {
                Check.Equal(412, (int)head.StatusCode, "REST HEAD with " + label + ": status");
                Check.Equal(0, (await head.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)).Length, "REST HEAD with " + label + ": no body");
            }
        }

        private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string url, IDictionary<string, string>? headers, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers)
                    {
                        if (request.Headers.TryAddWithoutValidation(header.Key, header.Value)) continue;
                        if (request.Content == null) request.Content = new ByteArrayContent(Array.Empty<byte>());
                        request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static string? HeaderOf(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            if (response.Content != null && response.Content.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            return null;
        }

        private static Dictionary<string, string> Headers(params string[] pairs)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) headers[pairs[i]] = pairs[i + 1];
            return headers;
        }

        private static string Http(DateTime utc)
        {
            return DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("r", CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
