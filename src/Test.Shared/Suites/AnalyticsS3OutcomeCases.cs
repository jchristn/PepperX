namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.S3;
    using PepperX.Core.Telemetry;
    using Touchstone.Core;

    /// <summary>
    /// T-ANL-99 to T-ANL-102 (S25 in <c>S3_IMPROVEMENTS_PLAN.md</c>), part of <see cref="AnalyticsProtocolSuite"/>: the
    /// shared S3 outcome labels, the <c>pepperx.s3.*</c> outcome counters on a live node (conditional outcomes, checksum
    /// verdicts by algorithm, refused headers by family, the <c>not_modified</c> status class, bytes sent), the analytics
    /// error kinds of refusals made before an operation runs, and the S3 span attributes.
    /// </summary>
    public static class AnalyticsS3OutcomeCases
    {
        #region Private-Members

        private const string SuiteId = "AnalyticsProtocol";
        private const string StaleEtag = "\"0123456789abcdef0123456789abcdef\"";

        #endregion

        #region Public-Methods

        /// <summary>
        /// The cases.
        /// </summary>
        /// <param name="durable">Skip reason when the Durable database is unavailable, or null.</param>
        /// <returns>Cases.</returns>
        public static List<TestCaseDescriptor> Build(string? durable)
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            cases.Add(Case("T-ANL-99", "S3 outcome labels: status class, conditional and checksum outcomes, algorithms, authentication, header families, error codes", null, ct =>
            {
                LabelVectors();
                return Task.CompletedTask;
            }));
            cases.Add(Case("T-ANL-100", "pepperx.s3.* outcome counters: conditional outcomes, checksum verdicts by algorithm, Content-MD5, refused headers by family, the not_modified status class, and bytes sent, with no bucket or key in a label", durable, ct => CountersAsync(ct)));
            cases.Add(Case("T-ANL-101", "Analytics: refusals before the operation carry their error kind (InvalidStorageClass, AccessControlListNotSupported, BadDigest), 412 is a client error with PreconditionFailed, and 304 is a success in the status code distribution", durable, ct => AnalyticsAsync(ct)));
            cases.Add(Case("T-ANL-102", "S3 spans carry the conditional outcome, the checksum algorithm and outcome, the part number, and the error code", durable, ct => SpansAsync(ct)));
            return cases;
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, body, skipReason: skip);
        }

        private static void LabelVectors()
        {
            Check.Equal("success", S3TelemetryLabels.StatusClass(200), "200");
            Check.Equal("success", S3TelemetryLabels.StatusClass(206), "206");
            Check.Equal("not_modified", S3TelemetryLabels.StatusClass(304), "304 has its own class");
            Check.Equal("client_error", S3TelemetryLabels.StatusClass(412), "412");
            Check.Equal("client_error", S3TelemetryLabels.StatusClass(409), "409");
            Check.Equal("server_error", S3TelemetryLabels.StatusClass(503), "503");

            Check.Equal("not_modified", S3TelemetryLabels.ConditionalOutcome(304, null), "304");
            Check.Equal("precondition_failed", S3TelemetryLabels.ConditionalOutcome(412, "PreconditionFailed"), "412");
            Check.Equal("conflict", S3TelemetryLabels.ConditionalOutcome(409, "ConditionalRequestConflict"), "409");
            Check.Equal("error", S3TelemetryLabels.ConditionalOutcome(409, "BucketNotEmpty"), "another 409");
            Check.Equal("passed", S3TelemetryLabels.ConditionalOutcome(200, null), "200");
            Check.Equal("passed", S3TelemetryLabels.ConditionalOutcome(206, null), "206");
            Check.Equal("error", S3TelemetryLabels.ConditionalOutcome(404, "NoSuchKey"), "404");

            Dictionary<string, string> h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Func<string, string?> lookup = name => h.TryGetValue(name, out string? v) ? v : null;
            Check.True(!S3TelemetryLabels.IsConditional(lookup), "no condition");
            Check.True(S3TelemetryLabels.RequestChecksumAlgorithm(lookup) == null, "no checksum");
            h["if-none-match"] = "*";
            Check.True(S3TelemetryLabels.IsConditional(lookup), "If-None-Match");
            h.Clear();
            h["x-amz-copy-source-if-match"] = "\"e\"";
            Check.True(S3TelemetryLabels.IsConditional(lookup), "copy-source condition");
            h.Clear();
            h["x-amz-checksum-crc32c"] = "AAAAAA==";
            Check.Equal("crc32c", S3TelemetryLabels.RequestChecksumAlgorithm(lookup), "value header");
            h.Clear();
            h["x-amz-trailer"] = "x-amz-checksum-crc64nvme";
            Check.Equal("crc64nvme", S3TelemetryLabels.RequestChecksumAlgorithm(lookup), "trailer");
            h.Clear();
            h["x-amz-sdk-checksum-algorithm"] = "SHA1";
            Check.Equal("sha1", S3TelemetryLabels.RequestChecksumAlgorithm(lookup), "SDK algorithm");
            h.Clear();
            h["x-amz-checksum-mode"] = "ENABLED";
            Check.True(S3TelemetryLabels.RequestChecksumAlgorithm(lookup) == null, "the mode is not a checksum");

            Check.Equal("verified", S3TelemetryLabels.ChecksumOutcome(200, null), "verified");
            Check.Equal("mismatch", S3TelemetryLabels.ChecksumOutcome(400, "BadDigest"), "mismatch");
            Check.Equal("invalid", S3TelemetryLabels.ChecksumOutcome(400, "InvalidRequest"), "invalid");
            Check.Equal("invalid", S3TelemetryLabels.ChecksumOutcome(400, "InvalidDigest"), "invalid digest");
            Check.True(S3TelemetryLabels.ChecksumOutcome(404, "NoSuchBucket") == null, "undecided");

            Check.Equal("post_policy", S3TelemetryLabels.Authentication("PostObject", null, null), "POST upload");
            Check.Equal("signed", S3TelemetryLabels.Authentication("GetObject", "AWS4-HMAC-SHA256 Credential=x", null), "header");
            Check.Equal("presigned", S3TelemetryLabels.Authentication("GetObject", null, "X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Signature=ab"), "SigV4 presigned");
            Check.Equal("presigned", S3TelemetryLabels.Authentication("GetObject", null, "?AWSAccessKeyId=a&Expires=1&Signature=ab"), "SigV2 presigned");
            Check.Equal("anonymous", S3TelemetryLabels.Authentication("GetObject", null, "versionId=1"), "anonymous");

            Check.Equal("sse_c", S3TelemetryLabels.HeaderFamily("x-amz-server-side-encryption-customer-key"), "SSE-C");
            Check.Equal("sse_c", S3TelemetryLabels.HeaderFamily("x-amz-copy-source-server-side-encryption-customer-algorithm"), "copy SSE-C");
            Check.Equal("sse_kms", S3TelemetryLabels.HeaderFamily("x-amz-server-side-encryption-aws-kms-key-id"), "KMS");
            Check.Equal("sse_kms", S3TelemetryLabels.HeaderFamily("x-amz-server-side-encryption-bucket-key-enabled"), "bucket key");
            Check.Equal("encryption", S3TelemetryLabels.HeaderFamily("X-Amz-Server-Side-Encryption"), "SSE");
            Check.Equal("storage_class", S3TelemetryLabels.HeaderFamily("x-amz-storage-class"), "storage class");
            Check.Equal("object_lock", S3TelemetryLabels.HeaderFamily("x-amz-object-lock-mode"), "object lock");
            Check.Equal("object_lock", S3TelemetryLabels.HeaderFamily("x-amz-bucket-object-lock-enabled"), "bucket object lock");
            Check.Equal("website_redirect", S3TelemetryLabels.HeaderFamily("x-amz-website-redirect-location"), "website");
            Check.Equal("expected_bucket_owner", S3TelemetryLabels.HeaderFamily("x-amz-source-expected-bucket-owner"), "owner");
            Check.Equal("acl", S3TelemetryLabels.HeaderFamily("x-amz-grant-read"), "grant");
            Check.Equal("object_ownership", S3TelemetryLabels.HeaderFamily("x-amz-object-ownership"), "ownership");
            Check.Equal("other", S3TelemetryLabels.HeaderFamily("x-amz-meta-a"), "other");

            Check.Equal("PreconditionFailed", S3TelemetryLabels.ErrorCodeOf("<?xml version=\"1.0\"?><Error><Code>PreconditionFailed</Code><Message>m</Message></Error>"), "error body");
            Check.True(S3TelemetryLabels.ErrorCodeOf("<Error><Code>bad code</Code></Error>") == null, "not a code");
            Check.True(S3TelemetryLabels.ErrorCodeOf(null) == null, "no body");

            h.Clear();
            h["x-amz-acl"] = "public-read";
            Check.Equal("acl", S3TelemetryLabels.ForwardedRefusalFamily("PutObject", lookup, "AccessControlListNotSupported"), "forwarded ACL refusal");
            h.Clear();
            h["x-amz-server-side-encryption"] = "AES256";
            Check.Equal("encryption", S3TelemetryLabels.ForwardedRefusalFamily("PutObject", lookup, "NotImplemented"), "forwarded AES256 refusal");
            Check.True(S3TelemetryLabels.ForwardedRefusalFamily("PutObject", lookup, "NoSuchBucket") == null, "not a refusal");
        }

        private static async Task CountersAsync(CancellationToken ct)
        {
            List<string> seen = new List<string>();
            Dictionary<string, long> bytes = new Dictionary<string, long>(StringComparer.Ordinal);
            object gate = new object();
            using (MeterListener listener = new MeterListener())
            {
                listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == PepperXTelemetry.SourceName && instrument.Name.StartsWith("pepperx.s3.", StringComparison.Ordinal)) l.EnableMeasurementEvents(instrument);
                };
                listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                {
                    SortedDictionary<string, string> labels = new SortedDictionary<string, string>(StringComparer.Ordinal);
                    foreach (KeyValuePair<string, object?> tag in tags) labels[tag.Key] = tag.Value?.ToString() ?? String.Empty;
                    List<string> parts = new List<string>();
                    foreach (KeyValuePair<string, string> label in labels) parts.Add(label.Key + "=" + label.Value);
                    string series = instrument.Name + "{" + String.Join(",", parts) + "}";
                    lock (gate)
                    {
                        seen.Add(series);
                        if (instrument.Name.StartsWith("pepperx.s3.bytes.", StringComparison.Ordinal))
                        {
                            bytes.TryGetValue(series, out long current);
                            bytes[series] = current + value;
                        }
                    }
                });
                listener.Start();

                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                using (HttpClient s3 = new HttpClient { BaseAddress = new Uri(server.S3ServiceUrl!), Timeout = TimeSpan.FromSeconds(60) })
                {
                    string b = AnalyticsTestApi.NewName("s3out");
                    string etag = await ScenarioAsync(s3, b, ct);
                    Check.True(etag.Length > 0, "ETag");

                    string[] expected = new string[]
                    {
                        "pepperx.s3.checksums{pepperx.operation=ObjectWrite,pepperx.outcome=verified,pepperx.s3.algorithm=sha256}",
                        "pepperx.s3.checksums{pepperx.operation=ObjectWrite,pepperx.outcome=mismatch,pepperx.s3.algorithm=sha256}",
                        "pepperx.s3.checksums{pepperx.operation=ObjectWrite,pepperx.outcome=computed,pepperx.s3.algorithm=crc64nvme}",
                        "pepperx.s3.checksums{pepperx.operation=ObjectWrite,pepperx.outcome=invalid,pepperx.s3.algorithm=crc32}",
                        "pepperx.s3.checksums{pepperx.operation=ObjectWrite,pepperx.outcome=mismatch,pepperx.s3.algorithm=md5}",
                        "pepperx.s3.checksums{pepperx.operation=ObjectWrite,pepperx.outcome=verified,pepperx.s3.algorithm=md5}",
                        "pepperx.s3.conditional_requests{pepperx.operation=ObjectRead,pepperx.outcome=not_modified}",
                        "pepperx.s3.conditional_requests{pepperx.operation=ObjectRead,pepperx.outcome=precondition_failed}",
                        "pepperx.s3.conditional_requests{pepperx.operation=ObjectRead,pepperx.outcome=passed}",
                        "pepperx.s3.conditional_requests{pepperx.operation=ObjectWrite,pepperx.outcome=precondition_failed}",
                        "pepperx.s3.requests{pepperx.operation=ObjectRead,pepperx.s3.auth=anonymous,pepperx.status_class=not_modified}",
                        "pepperx.s3.requests{pepperx.operation=ObjectRead,pepperx.s3.auth=anonymous,pepperx.status_class=client_error}",
                        "pepperx.s3.requests{pepperx.operation=ObjectRead,pepperx.s3.auth=presigned,pepperx.status_class=success}",
                        "pepperx.s3.refused_headers{pepperx.operation=ObjectWrite,pepperx.s3.header_family=storage_class}",
                        "pepperx.s3.refused_headers{pepperx.operation=ObjectWrite,pepperx.s3.header_family=acl}",
                        "pepperx.s3.refused_headers{pepperx.operation=ObjectWrite,pepperx.s3.header_family=sse_c}"
                    };

                    // Counters are recorded after the response is sent; wait for the last ones briefly.
                    Stopwatch waited = Stopwatch.StartNew();
                    while (waited.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        bool all = true;
                        lock (gate)
                        {
                            foreach (string series in expected) all &= seen.Contains(series);
                        }

                        if (all) break;
                        await Task.Delay(50, ct);
                    }

                    List<string> snapshot;
                    Dictionary<string, long> byteTotals;
                    lock (gate)
                    {
                        snapshot = new List<string>(seen);
                        byteTotals = new Dictionary<string, long>(bytes);
                    }

                    foreach (string series in expected) Check.True(snapshot.Contains(series), series + " (seen: " + String.Join("; ", new HashSet<string>(snapshot)) + ")");
                    byteTotals.TryGetValue("pepperx.s3.bytes.sent{pepperx.operation=ObjectRead}", out long sent);
                    Check.True(sent >= 2 * 4096, "GetObject bytes sent: " + sent);
                    byteTotals.TryGetValue("pepperx.s3.bytes.received{pepperx.operation=ObjectWrite}", out long received);
                    Check.True(received >= 4096, "PutObject bytes received: " + received);
                    foreach (string series in snapshot)
                    {
                        Check.True(!series.Contains(b, StringComparison.Ordinal) && !series.Contains("=k", StringComparison.Ordinal), "no bucket or key in a label: " + series);
                    }
                }
            }
        }

        private static async Task AnalyticsAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
            using (HttpClient s3 = new HttpClient { BaseAddress = new Uri(server.S3ServiceUrl!), Timeout = TimeSpan.FromSeconds(60) })
            {
                string b = AnalyticsTestApi.NewName("s3kind");
                await ScenarioAsync(s3, b, ct);

                JsonElement kinds = default;
                for (int attempt = 0; attempt < 50; attempt++)
                {
                    if (attempt > 0) await Task.Delay(100, ct);
                    kinds = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=errorKind", ct);
                    if (AnalyticsTestApi.RowCount(kinds, "AccessControlListNotSupported") >= 1) break;
                }

                Check.Equal(1L, AnalyticsTestApi.RowCount(kinds, "InvalidStorageClass"), "a refused storage class is recorded with its error kind");
                Check.Equal(1L, AnalyticsTestApi.RowCount(kinds, "AccessControlListNotSupported"), "a refused ACL header is recorded with its error kind");
                Check.Equal(1L, AnalyticsTestApi.RowCount(kinds, "NotImplemented"), "a refused SSE-C header is recorded with its error kind");
                Check.Equal(2L, AnalyticsTestApi.RowCount(kinds, "BadDigest"), "a wrong SHA256 and a wrong Content-MD5 are BadDigest");
                Check.Equal(2L, AnalyticsTestApi.RowCount(kinds, "PreconditionFailed"), "a stale If-Match and a second If-None-Match: * are PreconditionFailed");
                Check.Equal(1L, AnalyticsTestApi.RowCount(kinds, "InvalidRequest"), "a malformed checksum is InvalidRequest");

                JsonElement codes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=statusCode", ct);
                Check.Equal(1L, AnalyticsTestApi.RowCount(codes, "304"), "one 304");
                Check.Equal(2L, AnalyticsTestApi.RowCount(codes, "412"), "two 412s");
                JsonElement classes = await AnalyticsTestApi.ViewAsync(server, "breakdown?range=hour&protocol=s3&groupBy=statusClass&operation=ObjectRead", ct);
                Check.True(AnalyticsTestApi.RowCount(classes, "Success") >= 3, "the 304 and the presigned and conditional GETs are successes");
                Check.Equal(1L, AnalyticsTestApi.RowCount(classes, "ClientError"), "the 412 is the only client error among the reads");
            }
        }

        private static async Task SpansAsync(CancellationToken ct)
        {
            List<Activity> stopped = new List<Activity>();
            object gate = new object();
            using (ActivityListener listener = new ActivityListener())
            {
                listener.ShouldListenTo = source => source.Name == PepperXTelemetry.SourceName;
                listener.Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded;
                listener.ActivityStopped = activity =>
                {
                    if (activity.OperationName.StartsWith("s3 ", StringComparison.Ordinal)) lock (gate) stopped.Add(activity);
                };
                ActivitySource.AddActivityListener(listener);

                await using (RestTestServer server = await AnalyticsTestApi.StartAsync(null, ct))
                using (HttpClient s3 = new HttpClient { BaseAddress = new Uri(server.S3ServiceUrl!), Timeout = TimeSpan.FromSeconds(60) })
                {
                    string b = AnalyticsTestApi.NewName("s3span");
                    await ScenarioAsync(s3, b, ct);
                    await SendAsync(s3, HttpMethod.Get, "/" + b + "/k?partNumber=1", null, null, ct);
                }
            }

            List<Activity> spans;
            lock (gate) spans = new List<Activity>(stopped);
            Check.True(Has(spans, "s3 ObjectRead", "pepperx.s3.condition", "not_modified"), "a 304 read is tagged not_modified");
            Check.True(Has(spans, "s3 ObjectRead", "pepperx.s3.condition", "precondition_failed"), "a 412 read is tagged precondition_failed");
            Check.True(Has(spans, "s3 ObjectRead", "pepperx.s3.error_code", "PreconditionFailed"), "the error code");
            Check.True(Has(spans, "s3 ObjectWrite", "pepperx.s3.checksum.outcome", "verified") && Has(spans, "s3 ObjectWrite", "pepperx.s3.checksum.algorithm", "sha256"), "a verified SHA256 write");
            Check.True(Has(spans, "s3 ObjectWrite", "pepperx.s3.checksum.outcome", "mismatch"), "a mismatched write");
            Check.True(Has(spans, "s3 ObjectReadPart", "pepperx.s3.part_number", "1"), "a part read has its own span name and the part number");
        }

        private static bool Has(List<Activity> spans, string name, string tag, string value)
        {
            foreach (Activity span in spans)
            {
                if (span.OperationName != name) continue;
                object? v = span.GetTagItem(tag);
                if (v != null && String.Equals(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture), value, StringComparison.Ordinal)) return true;
            }

            return false;
        }

        /// <summary>
        /// The requests every case sends to an anonymous node. Returns the ETag of <c>k</c>.
        /// </summary>
        private static async Task<string> ScenarioAsync(HttpClient s3, string b, CancellationToken ct)
        {
            byte[] body = new byte[4096];
            for (int i = 0; i < body.Length; i++) body[i] = (byte)(i * 7);
            string sha = Convert.ToBase64String(SHA256.HashData(body));

            Check.Equal(200, (await SendAsync(s3, HttpMethod.Put, "/" + b, null, null, ct)).Key, "CreateBucket");
            KeyValuePair<int, string> put = await SendAsync(s3, HttpMethod.Put, "/" + b + "/k", body, new Dictionary<string, string> { { "x-amz-checksum-sha256", sha } }, ct);
            Check.Equal(200, put.Key, "PutObject with SHA256");
            string etag = put.Value;
            Check.Equal(400, (await SendAsync(s3, HttpMethod.Put, "/" + b + "/bad", body, new Dictionary<string, string> { { "x-amz-checksum-sha256", Convert.ToBase64String(new byte[32]) } }, ct)).Key, "wrong SHA256");
            Check.Equal(400, (await SendAsync(s3, HttpMethod.Put, "/" + b + "/malformed", body, new Dictionary<string, string> { { "x-amz-checksum-crc32", "not base64" } }, ct)).Key, "malformed CRC32");
            Check.Equal(200, (await SendAsync(s3, HttpMethod.Put, "/" + b + "/plain", Encoding.UTF8.GetBytes("plain"), null, ct)).Key, "PutObject with no checksum");
            Check.Equal(400, (await SendAsync(s3, HttpMethod.Put, "/" + b + "/md5bad", body, new Dictionary<string, string> { { "Content-MD5", Convert.ToBase64String(new byte[16]) } }, ct)).Key, "wrong Content-MD5");
            Check.Equal(200, (await SendAsync(s3, HttpMethod.Put, "/" + b + "/md5", body, new Dictionary<string, string> { { "Content-MD5", Convert.ToBase64String(MD5.HashData(body)) } }, ct)).Key, "right Content-MD5");

            Check.Equal(304, (await SendAsync(s3, HttpMethod.Get, "/" + b + "/k", null, new Dictionary<string, string> { { "If-None-Match", etag } }, ct)).Key, "If-None-Match");
            Check.Equal(412, (await SendAsync(s3, HttpMethod.Get, "/" + b + "/k", null, new Dictionary<string, string> { { "If-Match", StaleEtag } }, ct)).Key, "stale If-Match");
            Check.Equal(200, (await SendAsync(s3, HttpMethod.Get, "/" + b + "/k", null, new Dictionary<string, string> { { "If-Match", etag } }, ct)).Key, "If-Match holds");
            Check.Equal(412, (await SendAsync(s3, HttpMethod.Put, "/" + b + "/k", body, new Dictionary<string, string> { { "If-None-Match", "*" } }, ct)).Key, "If-None-Match: * on an existing key");

            // An anonymous node ignores a presigned URL's signature; the query string still says how the client signed.
            Check.Equal(200, (await SendAsync(s3, HttpMethod.Get, "/" + b + "/k?X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Signature=00", null, null, ct)).Key, "presigned-style GET");

            Check.Equal(400, (await SendAsync(s3, HttpMethod.Put, "/" + b + "/cold", body, new Dictionary<string, string> { { "x-amz-storage-class", "GLACIER" } }, ct)).Key, "GLACIER");
            Check.Equal(400, (await SendAsync(s3, HttpMethod.Put, "/" + b + "/public", body, new Dictionary<string, string> { { "x-amz-acl", "public-read" } }, ct)).Key, "public-read");
            Check.Equal(501, (await SendAsync(s3, HttpMethod.Put, "/" + b + "/ssec", body, new Dictionary<string, string> { { "x-amz-server-side-encryption-customer-algorithm", "AES256" } }, ct)).Key, "SSE-C");
            return etag;
        }

        /// <summary>
        /// Send a request; returns the status and the ETag response header (or an empty string).
        /// </summary>
        private static async Task<KeyValuePair<int, string>> SendAsync(HttpClient s3, HttpMethod method, string path, byte[]? body, Dictionary<string, string>? headers, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, path))
            {
                if (body != null) request.Content = new ByteArrayContent(body);
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers)
                    {
                        if (String.Equals(header.Key, "Content-MD5", StringComparison.OrdinalIgnoreCase) && request.Content != null) request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        else request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }

                using (HttpResponseMessage response = await s3.SendAsync(request, ct))
                {
                    await response.Content.ReadAsByteArrayAsync(ct);
                    IEnumerable<string>? etags;
                    string etag = response.Headers.TryGetValues("ETag", out etags) ? String.Join(",", etags) : String.Empty;
                    return new KeyValuePair<int, string>((int)response.StatusCode, etag);
                }
            }
        }

        #endregion
    }
}
