namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.Routes;
    using PepperX.Warden.Server.Serialization;
    using PepperX.Warden.Server.Services;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;
    using Touchstone.Core;

    /// <summary>
    /// W6.3 to W6.7 outside the store: header, URL, and body redaction; the bounded write queue and its drop counter;
    /// the data-plane body policy; metric and span names; the request history routes (scoping, enumeration, summary
    /// limits, deletes, disabled mode); and end-to-end capture from the management server's PostRouting hook. The
    /// route and capture cases use the provider <see cref="WardenTestDatabase.Provider"/> selects.
    /// </summary>
    public static class WardenAccountingSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: "WardenAccounting",
                displayName: "Warden accounting (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenAccounting", "Redaction", "Sensitive headers, query values, and JSON properties are masked", _ => RedactionAsync()),
                    new TestCaseDescriptor("WardenAccounting", "QueueDrops", "A full queue drops and counts entries without blocking; started, it writes the rest", _ => QueueDropsAsync()),
                    new TestCaseDescriptor("WardenAccounting", "BodyPolicy", "Data-plane bodies are dropped by default, kept and truncated when enabled; sampling applies to the data plane only", _ => BodyPolicyAsync()),
                    new TestCaseDescriptor("WardenAccounting", "Telemetry", "Every W6.6 instrument exists under its exact name with snake_case labels; stage spans are named stage:X", _ => TelemetryAsync()),
                    new TestCaseDescriptor("WardenAccounting", "StageBuckets", "warden_request_duration_seconds advises second-scale buckets, not the SDK's millisecond defaults", _ => StageBucketsAsync()),
                    new TestCaseDescriptor("WardenAccounting", "OtlpLogs", "EnableLogs wires a logger provider into the OTLP pipeline and forwards log lines at or above the minimum severity", _ => OtlpLogsAsync()),
                    new TestCaseDescriptor("WardenAccounting", "Routes", p + ": request history routes scope by tenant, page, summarize, and delete", _ => RoutesAsync()),
                    new TestCaseDescriptor("WardenAccounting", "RoutesDisabled", p + ": with recording off the routes answer empty pages and zero-filled summaries", _ => RoutesDisabledAsync()),
                    new TestCaseDescriptor("WardenAccounting", "ProbePaths", "Health and readiness paths match with any case, query string, or trailing slash; other paths do not", _ => ProbePathsAsync()),
                    new TestCaseDescriptor("WardenAccounting", "DataPlaneProbes", "REST data-plane probes are not recorded unless CaptureHealthChecks is set; the same path on another port is", _ => DataPlaneProbesAsync()),
                    new TestCaseDescriptor("WardenAccounting", "ManagementCapture", p + ": the management server records its requests through PostRouting, redacted, without health probes on either port", _ => ManagementCaptureAsync())
                });
        }

        private static Task StageBucketsAsync()
        {
            System.Diagnostics.Metrics.Histogram<double>? found = null;
            using (System.Diagnostics.Metrics.MeterListener listener = new System.Diagnostics.Metrics.MeterListener())
            {
                listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Name == WardenTelemetry.RequestDurationSeconds) found = instrument as System.Diagnostics.Metrics.Histogram<double>;
                };
                WardenTelemetry.RecordStage(ProtocolEnum.Rest, RequestStageEnum.Authenticate, 0.001);
                listener.Start();
            }

            Check.True(found != null, "the stage histogram is published as a double histogram");
            Check.Equal("s", found!.Unit, "unit");
            IReadOnlyList<double>? bounds = found.Advice?.HistogramBucketBoundaries;
            Check.True(bounds != null && bounds.Count > 0, "bucket advice");
            Check.True(bounds![0] <= 0.001, "resolves a millisecond (first bound " + bounds[0] + ")");
            Check.True(System.Linq.Enumerable.Contains(bounds, 1.0) && System.Linq.Enumerable.Contains(bounds, 10.0), "1 s and 10 s bounds");
            return Task.CompletedTask;
        }

        private static Task RedactionAsync()
        {
            NameValueCollection headers = new NameValueCollection();
            string[] secret = new string[] { "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "x-api-key", "X-Admin-Api-Key", "x-token", "X-Refresh-Token", "x-password", "x-secret-key", "x-signature", "x-amz-security-token" };
            foreach (string name in secret) headers[name] = "s3cr3t";
            headers["Content-Type"] = "application/json";
            headers["x-access-key"] = "access_abc";
            headers["x-correlation-id"] = "corr-1";
            Dictionary<string, string> redacted = RequestHistoryRedactor.Redact(headers);
            foreach (string name in secret) Check.Equal(RequestHistoryRedactor.Mask, redacted[name], name + " redacted");
            Check.Equal("application/json", redacted["content-type"], "content type kept");
            Check.Equal("access_abc", redacted["x-access-key"], "access key (an identifier) kept");
            Check.Equal("corr-1", redacted["x-correlation-id"], "correlation kept");

            string url = RequestHistoryRedactor.RedactUrl("/bucket/key?X-Amz-Signature=abc&X-Amz-Credential=AKIA%2F1&token=t&continuationToken=c1&x%2Dapi%2Dkey=k&flag");
            Check.Equal("/bucket/key?X-Amz-Signature=[redacted]&X-Amz-Credential=AKIA%2F1&token=[redacted]&continuationToken=c1&x%2Dapi%2Dkey=[redacted]&flag", url, "query values masked by name");
            Check.Equal("/plain", RequestHistoryRedactor.RedactUrl("/plain"), "no query");

            string? json = RequestHistoryRedactor.RedactJson("{\"credential\":{\"accessKey\":\"access_1\",\"secretKey\":\"secret_x\"},\"token\":\"tok\",\"items\":[{\"password\":\"p\",\"name\":\"n\"}],\"continuationToken\":\"c\",\"auth\":{\"tokenEncryptionKey\":\"k\",\"adminApiKeys\":[\"a\"]}}");
            Check.NotNull(json, "json redacted");
            Check.False(json!.Contains("secret_x") || json.Contains("tok\"") || json.Contains("\"p\"") || json.Contains("\"k\"") || json.Contains("\"a\""), "no secret survives");
            Check.True(json.Contains("access_1") && json.Contains("\"n\"") && json.Contains("\"c\""), "non-secrets kept");
            Check.False(RequestHistoryRedactor.RedactJson("{\"keytabBase64\":\"BQIAAAB\"}")!.Contains("BQIAAAB", StringComparison.Ordinal), "a Kerberos keytab is masked");
            Check.True(RequestHistoryRedactor.RedactJson("not json") == null, "a body that is not JSON is not kept");
            return Task.CompletedTask;
        }

        private static async Task QueueDropsAsync()
        {
            using (WardenMetricCapture metrics = new WardenMetricCapture())
            {
                RecordingStore store = new RecordingStore();
                RequestHistoryOptions options = new RequestHistoryOptions { QueueCapacity = 2 };
                RequestHistoryRecorder recorder = new RequestHistoryRecorder(store, options);
                long before = metrics.Sum(WardenTelemetry.HistoryDroppedTotal);
                Stopwatch watch = Stopwatch.StartNew();
                int queued = 0;
                for (int i = 0; i < 5; i++)
                {
                    if (recorder.Enqueue(WardenRequestHistorySuite.Entry("ten_a", DateTime.UtcNow))) queued++;
                }

                watch.Stop();
                Check.Equal(2, queued, "two fit");
                Check.Equal(3L, recorder.Dropped, "three dropped");
                Check.True(watch.ElapsedMilliseconds < 1000, "enqueue never blocks");
                Check.True(metrics.Sum(WardenTelemetry.HistoryDroppedTotal) - before >= 3, "warden_history_dropped_total counted");

                recorder.Start();
                DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                while (recorder.Written < 2 && DateTime.UtcNow < deadline) await Task.Delay(20).ConfigureAwait(false);
                Check.Equal(2L, recorder.Written, "queued entries written once started");

                store.Fail = true;
                Check.True(recorder.Enqueue(WardenRequestHistorySuite.Entry("ten_a", DateTime.UtcNow)), "queued");
                deadline = DateTime.UtcNow.AddSeconds(5);
                while (recorder.Dropped < 4 && DateTime.UtcNow < deadline) await Task.Delay(20).ConfigureAwait(false);
                Check.Equal(4L, recorder.Dropped, "a failed write is a drop");

                options.Enabled = false;
                Check.False(recorder.Enqueue(WardenRequestHistorySuite.Entry("ten_a", DateTime.UtcNow)), "disabled");
                Check.Equal(4L, recorder.Dropped, "disabled is not a drop");
                options.Enabled = true;

                await recorder.StopAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                Check.False(recorder.Enqueue(WardenRequestHistorySuite.Entry("ten_a", DateTime.UtcNow)), "stopped");
                Check.Equal(5L, recorder.Dropped, "after stop, entries are dropped and counted");
            }
        }

        private static Task BodyPolicyAsync()
        {
            RecordingStore store = new RecordingStore();
            RequestHistoryOptions options = new RequestHistoryOptions { MaxBodyBytes = 8 };
            RequestHistoryRecorder recorder = new RequestHistoryRecorder(store, options);

            RequestHistoryEntry rest = WardenRequestHistorySuite.Entry("ten_a", DateTime.UtcNow);
            rest.Protocol = ProtocolEnum.Rest;
            rest.RequestBody = "tenant data, twenty+";
            rest.ResponseBody = "more tenant data";
            rest.RequestHeaders["Authorization"] = "Bearer x";
            rest.Url = "/v1.0/containers/c/object?key=k&token=t";
            Check.True(recorder.Enqueue(rest), "queued");
            Check.True(rest.RequestBody == null && rest.ResponseBody == null, "data-plane bodies dropped by default");
            Check.Equal(20L, rest.RequestBodyBytes, "byte count kept");
            Check.Equal(RequestHistoryRedactor.Mask, rest.RequestHeaders["authorization"], "headers redacted on enqueue");
            Check.True(rest.Url.EndsWith("token=[redacted]", StringComparison.Ordinal), "URL redacted on enqueue");

            RequestHistoryEntry management = WardenRequestHistorySuite.Entry("ten_a", DateTime.UtcNow);
            management.RequestBody = "{\"name\":\"abcdefghij\"}";
            Check.True(recorder.Enqueue(management), "queued");
            Check.Equal(8, Encoding.UTF8.GetByteCount(management.RequestBody!), "management body truncated to MaxBodyBytes");
            Check.True(management.RequestBodyTruncated, "marked truncated");
            Check.Equal(21L, management.RequestBodyBytes, "original length kept");

            options.CaptureDataPlaneBodies = true;
            RequestHistoryEntry kept = WardenRequestHistorySuite.Entry("ten_a", DateTime.UtcNow);
            kept.Protocol = ProtocolEnum.S3;
            kept.ResponseBody = "0123456789";
            Check.True(recorder.Enqueue(kept), "queued");
            Check.Equal("01234567", kept.ResponseBody, "data-plane body kept and truncated when enabled");

            options.DataPlaneSampleRate = 0.0;
            RequestHistoryEntry unsampled = WardenRequestHistorySuite.Entry("ten_a", DateTime.UtcNow);
            unsampled.Protocol = ProtocolEnum.Rest;
            Check.False(recorder.Enqueue(unsampled), "data plane not sampled at rate 0");
            Check.True(recorder.Enqueue(WardenRequestHistorySuite.Entry("ten_a", DateTime.UtcNow)), "management always recorded");
            recorder.Dispose();
            return Task.CompletedTask;
        }

        private static Task OtlpLogsAsync()
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            logging.Settings.MinimumSeverity = Severity.Info;

            WardenTelemetrySettings off = new WardenTelemetrySettings();
            off.OtlpEndpoint = "http://127.0.0.1:4317";
            using (WardenTelemetryExporter inert = WardenTelemetryExporter.Start(off, "test", logging))
            {
                Check.False(inert.IsEnabled || inert.LogsEnabled, "every signal off: inert");
            }

            WardenTelemetrySettings metricsOnly = new WardenTelemetrySettings();
            metricsOnly.OtlpEndpoint = "http://127.0.0.1:4317";
            metricsOnly.EnableMetrics = true;
            using (WardenTelemetryExporter exporter = WardenTelemetryExporter.Start(metricsOnly, "test", logging))
            {
                Check.True(exporter.IsEnabled, "metrics pipeline running");
                Check.False(exporter.LogsEnabled, "logs stay off without EnableLogs");
            }

            WardenTelemetrySettings logsOnly = new WardenTelemetrySettings();
            logsOnly.OtlpEndpoint = "http://127.0.0.1:4317";
            logsOnly.EnableLogs = true;
            using (WardenTelemetryExporter exporter = WardenTelemetryExporter.Start(logsOnly, "test", logging))
            {
                Check.True(exporter.IsEnabled, "EnableLogs alone starts the pipeline");
                Check.True(exporter.LogsEnabled, "EnableLogs wires the logger provider");
                logging.Info("[OtlpLogsTest] a line while exporting");
            }

            WardenTelemetrySettings noEndpoint = new WardenTelemetrySettings();
            noEndpoint.EnableLogs = true;
            using (WardenTelemetryExporter exporter = WardenTelemetryExporter.Start(noEndpoint, "test", logging))
            {
                Check.False(exporter.LogsEnabled, "no endpoint: no export");
            }

            RecordingLogger recorder = new RecordingLogger();
            using (WardenOtlpLogBridge bridge = new WardenOtlpLogBridge(logging, recorder))
            {
                logging.Warn("[AuditService] could not store a record");
                logging.Debug("[AuditService] below the minimum severity");
                WardenOtlpLogBridge.Suppressed(() => logging.Error("[Radiant] exporter diagnostics"));
                logging.Error("plain line without a component");
            }

            logging.Warn("[AuditService] after the bridge is disposed");
            List<KeyValuePair<LogLevel, KeyValuePair<string, Dictionary<string, object?>>>> records = recorder.Records;
            Check.Equal(2, records.Count, "two lines forwarded: " + String.Join(" | ", records.ConvertAll(r => r.Value.Key)));
            Check.Equal(LogLevel.Warning, records[0].Key, "Warn maps to Warning");
            Check.Equal("[AuditService] could not store a record", records[0].Value.Key, "body is the line verbatim");
            Check.Equal("AuditService", records[0].Value.Value[WardenOtlpLogBridge.ComponentAttribute] as string, "component attribute");
            Check.Equal("Warn", records[0].Value.Value[WardenOtlpLogBridge.SeverityAttribute] as string, "original severity attribute");
            Check.Equal(LogLevel.Error, records[1].Key, "Error maps to Error");
            Check.False(records[1].Value.Value.ContainsKey(WardenOtlpLogBridge.ComponentAttribute), "no component on a plain line");
            Check.Equal(LogLevel.Critical, WardenOtlpLogBridge.MapSeverity(Severity.Emergency), "Emergency maps to Critical");
            return Task.CompletedTask;
        }

        private static Task TelemetryAsync()
        {
            using (WardenMetricCapture metrics = new WardenMetricCapture())
            {
                string[] names = new string[]
                {
                    "auth_requests_total", "session_events_total", "rbac_mutations_total", "authz_requests_total", "authz_denials_total",
                    "warden_requests_total", "warden_request_duration_seconds", "warden_rewrite_errors_total", "warden_containers_total",
                    "warden_reconcile_findings_total", "warden_cache_events_total", "warden_backend_calls_total",
                    "warden_shared_state_calls_total", "warden_history_dropped_total", "warden_connections", "warden_tenant_slots_held"
                };
                foreach (string name in names) Check.True(metrics.Instruments.ContainsKey(name), name + " published");

                WardenTelemetry.RecordAuthentication(AuthSchemeEnum.AccessKeySignature, AuthenticationResultEnum.NotFound);
                Check.True(metrics.Sum("auth_requests_total", "scheme=access_key_signature", "result=notfound") >= 1, "authn labels");
                WardenTelemetry.RecordAuthorization(AuthorizationResultEnum.DeniedExplicit, "TelemetryTest");
                Check.True(metrics.Sum("authz_requests_total", "result=denied_explicit", "request_type=TelemetryTest") >= 1, "authz labels");
                WardenTelemetry.RecordSessionEvent(SessionEventEnum.Refreshed, PrincipalTypeEnum.Credential);
                Check.True(metrics.Sum("session_events_total", "event=refreshed", "principal_type=credential") >= 1, "session labels");
                WardenTelemetry.RecordRbacMutation(RbacMutationEnum.CredentialRotated);
                Check.True(metrics.Sum("rbac_mutations_total", "mutation=credential_rotated") >= 1, "mutation label");
                WardenTelemetry.RecordRequest(ProtocolEnum.McpTcp, WardenTelemetry.OutcomeOf(502));
                Check.True(metrics.Sum("warden_requests_total", "protocol=mcp_tcp", "outcome=backend_error") >= 1, "request labels");
                WardenTelemetry.RecordStage(ProtocolEnum.Rest, RequestStageEnum.Authorize, 0.001);
                Check.True(metrics.Sum("warden_request_duration_seconds", "protocol=rest", "stage=authorize") >= 1, "stage histogram");
                WardenTelemetry.ConnectionOpened(ProtocolEnum.Resp);
                WardenTelemetry.ConnectionClosed(ProtocolEnum.Resp);
                Check.True(metrics.Sum("warden_connections", "protocol=resp") == 0, "connections up and down");
                WardenTelemetry.RecordCacheEvent("permissions", "hit");
                WardenTelemetry.RecordBackendCall("rest", "success");
                WardenTelemetry.RecordSharedStateCall("incr", "fallback");
                WardenTelemetry.RecordReconcileFinding("orphan");
                WardenTelemetry.RecordRewriteError(ProtocolEnum.S3);
                WardenTelemetry.SetContainerCount("Active", 3);
                Check.True(metrics.Sum("warden_backend_calls_total", "surface=rest", "outcome=success") >= 1, "backend labels");
                Check.True(metrics.Sum("warden_cache_events_total", "cache=permissions", "event=hit") >= 1, "cache labels");
                Check.Equal(RequestOutcomeEnum.Unauthenticated, WardenTelemetry.OutcomeOf(401), "401");
                Check.Equal(RequestOutcomeEnum.Denied, WardenTelemetry.OutcomeOf(403), "403");
                Check.Equal(RequestOutcomeEnum.ClientError, WardenTelemetry.OutcomeOf(404), "404");
                Check.Equal(RequestOutcomeEnum.ServerError, WardenTelemetry.OutcomeOf(500), "500");
            }

            List<string> spans = new List<string>();
            using (ActivityListener listener = new ActivityListener())
            {
                listener.ShouldListenTo = source => source.Name == WardenTelemetry.SourceName;
                listener.Sample = (ref ActivityCreationOptions<ActivityContext> options) => ActivitySamplingResult.AllDataAndRecorded;
                listener.ActivityStopped = activity => { lock (spans) spans.Add(activity.DisplayName); };
                ActivitySource.AddActivityListener(listener);
                foreach (StageSpanEnum stage in Enum.GetValues<StageSpanEnum>())
                {
                    using (Activity? span = WardenTelemetry.StartStage(stage))
                    {
                        Check.NotNull(span, "span started");
                        Check.NotNull(WardenTelemetry.TraceParent(span), "traceparent available");
                    }
                }
            }

            foreach (string expected in new string[] { "stage:Classify", "stage:Authenticate", "stage:Authorize", "stage:RewriteIn", "stage:RewriteOut" })
            {
                Check.True(spans.Contains(expected), expected + " span");
            }

            return Task.CompletedTask;
        }

        private static async Task RoutesAsync()
        {
            DatabaseSettings dbSettings = WardenTestDatabase.NewSettings();
            DatabaseDriverBase db = await WardenTestDatabase.OpenAsync(dbSettings).ConfigureAwait(false);
            try
            {
                DateTime now = DateTime.UtcNow.AddMinutes(-10);
                for (int i = 0; i < 5; i++) await db.RequestHistory.CreateAsync(WardenRequestHistorySuite.Entry("ten_a", now.AddSeconds(i), i == 4 ? 500 : 200, 10, "/v1.0/a/" + i)).ConfigureAwait(false);
                RequestHistoryEntry bEntry = WardenRequestHistorySuite.Entry("ten_b", now);
                await db.RequestHistory.CreateAsync(bEntry).ConfigureAwait(false);
                await db.RequestHistory.CreateAsync(WardenRequestHistorySuite.Entry(null, now, 401)).ConfigureAwait(false);

                WardenRequestHistorySettings settings = new WardenRequestHistorySettings();
                using (TestRouteHost host = new TestRouteHost(db, settings))
                using (HttpClient http = new HttpClient())
                {
                    string url = host.BaseUrl + RequestHistoryRoutes.BasePath;
                    Check.Equal(401, await StatusAsync(http, HttpMethod.Get, url, null, null).ConfigureAwait(false), "unauthenticated");

                    JsonElement page = await JsonAsync(http, HttpMethod.Get, url + "?maxResults=2", "a", 200).ConfigureAwait(false);
                    Check.Equal(5L, page.GetProperty("totalRecords").GetInt64(), "tenant A sees its five");
                    Check.Equal(2, page.GetProperty("objects").GetArrayLength(), "page size");
                    Check.False(page.GetProperty("endOfResults").GetBoolean(), "more pages");
                    string token = page.GetProperty("continuationToken").GetString()!;
                    JsonElement next = await JsonAsync(http, HttpMethod.Get, url + "?maxResults=2&continuationToken=" + token, "a", 200).ConfigureAwait(false);
                    Check.Equal(2, next.GetProperty("objects").GetArrayLength(), "second page by token");

                    JsonElement filtered = await JsonAsync(http, HttpMethod.Get, url + "?statusCode=500", "a", 200).ConfigureAwait(false);
                    Check.Equal(1L, filtered.GetProperty("totalRecords").GetInt64(), "status filter");
                    JsonElement posted = await JsonAsync(http, HttpMethod.Post, url + "/enumerate", "a", 200, "{\"maxResults\":2,\"statusCode\":200,\"ordering\":\"CreatedAscending\"}").ConfigureAwait(false);
                    JsonElement got = await JsonAsync(http, HttpMethod.Get, url + "?maxResults=2&statusCode=200&ordering=CreatedAscending", "a", 200).ConfigureAwait(false);
                    Check.Equal(4L, posted.GetProperty("totalRecords").GetInt64(), "POST filter");
                    Check.Equal(got.GetProperty("objects")[0].GetProperty("id").GetString(), posted.GetProperty("objects")[0].GetProperty("id").GetString(), "GET equals POST enumerate");
                    Check.Equal(400, await StatusAsync(http, HttpMethod.Get, url + "?ordering=NameAscending", "a").ConfigureAwait(false), "no name ordering");
                    Check.Equal(400, await StatusAsync(http, HttpMethod.Get, url + "?ordering=Sideways", "a").ConfigureAwait(false), "unknown ordering");
                    Check.Equal(400, await StatusAsync(http, HttpMethod.Get, url + "?continuationToken=" + bEntry.Id, "a").ConfigureAwait(false), "another tenant's token");
                    Check.Equal(1000, (await JsonAsync(http, HttpMethod.Get, url + "?maxResults=5000", "a", 200).ConfigureAwait(false)).GetProperty("maxResults").GetInt32(), "clamped to 1000");

                    JsonElement foreign = await JsonAsync(http, HttpMethod.Get, url + "?tenantId=ten_b", "a", 403).ConfigureAwait(false);
                    Check.True(!String.IsNullOrEmpty(foreign.GetProperty("requestId").GetString()), "the 403 for another tenant carries the request ID: " + foreign);
                    Check.Equal(5L, (await JsonAsync(http, HttpMethod.Get, url + "?tenantId=ten_a", "a", 200).ConfigureAwait(false)).GetProperty("totalRecords").GetInt64(), "naming its own tenant is fine");
                    Check.Equal(7L, (await JsonAsync(http, HttpMethod.Get, url, "admin", 200).ConfigureAwait(false)).GetProperty("totalRecords").GetInt64(), "administrator sees every tenant");
                    Check.Equal(1L, (await JsonAsync(http, HttpMethod.Get, url + "?tenantId=ten_b", "admin", 200).ConfigureAwait(false)).GetProperty("totalRecords").GetInt64(), "administrator narrows by tenant");

                    Check.Equal(404, await StatusAsync(http, HttpMethod.Get, url + "/" + bEntry.Id, "a").ConfigureAwait(false), "another tenant's entry is 404");
                    JsonElement full = await JsonAsync(http, HttpMethod.Get, url + "/" + bEntry.Id, "b", 200).ConfigureAwait(false);
                    Check.Equal(bEntry.Id, full.GetProperty("id").GetString(), "own entry read");

                    string from = Iso(now.AddMinutes(-5));
                    string to = Iso(now.AddMinutes(5));
                    JsonElement summary = await JsonAsync(http, HttpMethod.Get, url + "/summary?fromUtc=" + from + "&toUtc=" + to + "&bucketMinutes=1", "a", 200).ConfigureAwait(false);
                    Check.Equal(10, summary.GetProperty("buckets").GetArrayLength(), "every bucket filled");
                    Check.Equal(5L, summary.GetProperty("totalCount").GetInt64(), "tenant summary");
                    Check.Equal(1L, summary.GetProperty("totalFailure").GetInt64(), "failures");
                    Check.Equal(400, await StatusAsync(http, HttpMethod.Get, url + "/summary?fromUtc=" + from + "&toUtc=" + Iso(now.AddDays(1)) + "&bucketMinutes=1", "a").ConfigureAwait(false), "more than 1000 buckets is 400");
                    Check.Equal(400, await StatusAsync(http, HttpMethod.Get, url + "/summary?fromUtc=" + from + "&toUtc=" + to, "a").ConfigureAwait(false), "bucketMinutes required");
                    JsonElement noRange = await JsonAsync(http, HttpMethod.Get, url + "/summary?bucketMinutes=5", "a", 400).ConfigureAwait(false);
                    string noRangeMessage = noRange.GetProperty("message").GetString() ?? String.Empty;
                    Check.False(noRangeMessage.Contains("(Parameter", StringComparison.Ordinal), "range required, without the .NET parameter suffix: " + noRangeMessage);

                    Check.Equal(403, await StatusAsync(http, HttpMethod.Delete, url + "/" + bEntry.Id, "b").ConfigureAwait(false), "a plain user cannot delete");
                    Check.Equal(404, await StatusAsync(http, HttpMethod.Delete, url + "/" + bEntry.Id, "a-admin").ConfigureAwait(false), "a tenant administrator cannot delete another tenant's entry");
                    JsonElement deleted = await JsonAsync(http, HttpMethod.Delete, url + "?statusCode=500", "a-admin", 200).ConfigureAwait(false);
                    Check.Equal(1L, deleted.GetProperty("deletedCount").GetInt64(), "bulk delete by filter");
                    Check.Equal(204, await StatusAsync(http, HttpMethod.Delete, url + "/" + bEntry.Id, "admin").ConfigureAwait(false), "administrator deletes any entry");
                    Check.Equal(4L, (await JsonAsync(http, HttpMethod.Get, url, "a", 200).ConfigureAwait(false)).GetProperty("totalRecords").GetInt64(), "tenant A left with four");
                }
            }
            finally
            {
                await db.DisposeAsync().ConfigureAwait(false);
                await WardenTestDatabase.DropAsync(dbSettings).ConfigureAwait(false);
            }
        }

        private static async Task RoutesDisabledAsync()
        {
            DatabaseSettings dbSettings = WardenTestDatabase.NewSettings();
            DatabaseDriverBase db = await WardenTestDatabase.OpenAsync(dbSettings).ConfigureAwait(false);
            try
            {
                await db.RequestHistory.CreateAsync(WardenRequestHistorySuite.Entry("ten_a", DateTime.UtcNow)).ConfigureAwait(false);
                WardenRequestHistorySettings settings = new WardenRequestHistorySettings { Enabled = false };
                using (TestRouteHost host = new TestRouteHost(db, settings))
                using (HttpClient http = new HttpClient())
                {
                    string url = host.BaseUrl + RequestHistoryRoutes.BasePath;
                    JsonElement page = await JsonAsync(http, HttpMethod.Get, url, "a", 200).ConfigureAwait(false);
                    Check.True(page.GetProperty("totalRecords").GetInt64() == 0 && page.GetProperty("endOfResults").GetBoolean(), "empty page");
                    JsonElement summary = await JsonAsync(http, HttpMethod.Get, url + "/summary?fromUtc=" + Iso(DateTime.UtcNow.AddHours(-1)) + "&toUtc=" + Iso(DateTime.UtcNow) + "&bucketMinutes=15", "a", 200).ConfigureAwait(false);
                    Check.Equal(4, summary.GetProperty("buckets").GetArrayLength(), "zero-filled buckets");
                    Check.Equal(0L, summary.GetProperty("totalCount").GetInt64(), "nothing counted");
                }
            }
            finally
            {
                await db.DisposeAsync().ConfigureAwait(false);
                await WardenTestDatabase.DropAsync(dbSettings).ConfigureAwait(false);
            }
        }

        private static Task ProbePathsAsync()
        {
            Check.True(HealthProbePaths.IsProbe("/v1.0/api/health"), "health");
            Check.True(HealthProbePaths.IsProbe("/v1.0/api/ready"), "ready");
            Check.True(HealthProbePaths.IsProbe("/V1.0/API/READY/"), "case and trailing slash ignored");
            Check.True(HealthProbePaths.IsProbe("/v1.0/api/ready?verbose=1"), "query string ignored");
            Check.False(HealthProbePaths.IsProbe("/v1.0/api/readyz"), "a longer path is not a probe");
            Check.False(HealthProbePaths.IsProbe("/v1.0/containers/c/object"), "data path");
            Check.False(HealthProbePaths.IsProbe("/"), "root");
            Check.False(HealthProbePaths.IsProbe(null), "null");
            Check.False(HealthProbePaths.IsProbe(String.Empty), "empty");
            Check.Equal(2, HealthProbePaths.All.Count, "health and ready");
            return Task.CompletedTask;
        }

        private static Task DataPlaneProbesAsync()
        {
            RecordingStore store = new RecordingStore();
            RequestHistoryOptions options = new RequestHistoryOptions();
            using (RequestHistoryRecorder recorder = new RequestHistoryRecorder(store, options))
            {
                Check.False(recorder.RecordRequestCompleted(Summary("/v1.0/api/ready"), ProtocolEnum.Rest), "edge readiness probe on the REST port skipped");
                Check.False(recorder.RecordRequestCompleted(Summary("/v1.0/api/health"), ProtocolEnum.Rest), "liveness probe on the REST port skipped");
                Check.Equal(0L, recorder.Dropped, "a skipped probe is not a drop");
                Check.True(recorder.RecordRequestCompleted(Summary("/v1.0/containers/c/object"), ProtocolEnum.Rest), "data request recorded");
                Check.True(recorder.RecordRequestCompleted(Summary("/v1.0/api/ready"), ProtocolEnum.S3), "the same path on the S3 port is tenant traffic");

                options.CaptureHealthChecks = true;
                Check.True(recorder.RecordRequestCompleted(Summary("/v1.0/api/ready"), ProtocolEnum.Rest), "recorded with CaptureHealthChecks");
            }

            WardenSettings settings = new WardenSettings();
            Check.False(settings.RequestHistory.CaptureHealthChecks, "off by default");
            return Task.CompletedTask;
        }

        private static Switchboard.Core.GatewayRequestSummary Summary(string path)
        {
            return new Switchboard.Core.GatewayRequestSummary
            {
                Method = "GET",
                Path = path,
                StatusCode = 200,
                StartedUtc = DateTime.UtcNow,
                ListenerId = "rest"
            };
        }

        private static async Task ManagementCaptureAsync()
        {
            using (FakeNode node = new FakeNode())
            using (HttpClient http = new HttpClient())
            using (WardenMetricCapture metrics = new WardenMetricCapture())
            {
                WardenSettings settings = new WardenSettings();
                settings.Management.Port = WardenTestPorts.Free();
                WardenTestPorts.UseFreeDataPlanePorts(settings);
                settings.Backend.NodeHostname = "127.0.0.1";
                WardenTestPorts.UseNodeForEveryBackend(settings, node.Port);
                settings.Backend.HealthCheckTimeoutMs = 500;
                settings.Shutdown.ReadinessGraceMs = 0;
                settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
                settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
                settings.Logging.FileLogging = false;
                DatabaseSettings dbSettings = WardenTestDatabase.NewSettings();
                settings.Database = dbSettings;
                LoggingModule logging = new LoggingModule();
                logging.Settings.EnableConsole = false;
                string baseUrl = "http://127.0.0.1:" + settings.Management.Port;
                long before = metrics.Sum(WardenTelemetry.RequestsTotal, "protocol=management", "outcome=client_error");

                using (CancellationTokenSource cts = new CancellationTokenSource())
                using (WardenServer server = new WardenServer(settings, logging))
                {
                    TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    server.Started += (s, e) => started.TrySetResult(true);
                    Task run = server.RunAsync(cts.Token);
                    await Task.WhenAny(started.Task, Task.Delay(15000)).ConfigureAwait(false);
                    Check.True(started.Task.IsCompleted, "server started");
                    Check.NotNull(server.Audit, "audit service exposed");
                    Check.NotNull(server.RequestHistory, "recorder exposed");

                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/v1.0/nothing?token=abc&maxResults=5"))
                    {
                        request.Headers.TryAddWithoutValidation("Authorization", "Bearer secret-token");
                        request.Headers.TryAddWithoutValidation("x-api-key", "admin-key");
                        using (HttpResponseMessage response = await http.SendAsync(request).ConfigureAwait(false)) Check.Equal(404, (int)response.StatusCode, "unknown route");
                    }

                    using (HttpResponseMessage health = await http.GetAsync(baseUrl + "/v1.0/api/health").ConfigureAwait(false)) Check.Equal(200, (int)health.StatusCode, "health");
                    using (HttpResponseMessage ready = await http.GetAsync(baseUrl + "/v1.0/api/ready").ConfigureAwait(false)) Check.True((int)ready.StatusCode == 200 || (int)ready.StatusCode == 503, "readiness answered");

                    // The edge probes the REST data port, not the management port; those probes are not recorded either.
                    string restUrl = "http://127.0.0.1:" + settings.DataPlane.Rest.Port;
                    int restProbes = 0;
                    DateTime restDeadline = DateTime.UtcNow.AddSeconds(10);
                    while (restProbes == 0 && DateTime.UtcNow < restDeadline)
                    {
                        try
                        {
                            using (HttpResponseMessage probe = await http.GetAsync(restUrl + "/v1.0/api/ready").ConfigureAwait(false))
                            {
                                if ((int)probe.StatusCode == 200 || (int)probe.StatusCode == 503) restProbes++;
                            }
                        }
                        catch (HttpRequestException)
                        {
                            await Task.Delay(100).ConfigureAwait(false);
                        }
                    }

                    Check.Equal(1, restProbes, "REST data port answered its readiness probe");
                    using (HttpResponseMessage probe = await http.GetAsync(restUrl + "/v1.0/api/health").ConfigureAwait(false)) Check.Equal(200, (int)probe.StatusCode, "REST data port health");
                    using (HttpResponseMessage history = await http.GetAsync(baseUrl + RequestHistoryRoutes.BasePath).ConfigureAwait(false)) Check.Equal(401, (int)history.StatusCode, "history routes need authentication");

                    DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                    while (server.RequestHistory!.Written < 2 && DateTime.UtcNow < deadline) await Task.Delay(50).ConfigureAwait(false);
                    await Task.Delay(300).ConfigureAwait(false);

                    EnumerationResult<RequestHistoryEntry> all = await server.Database!.RequestHistory.EnumerateAsync(new RequestHistoryFilter { Protocol = ProtocolEnum.Management }, null).ConfigureAwait(false);
                    Check.Equal(2L, all.TotalRecords, "two requests recorded, the health and readiness probes skipped");
                    EnumerationResult<RequestHistoryEntry> liveness = await server.Database.RequestHistory.EnumerateAsync(new RequestHistoryFilter { PathContains = "/v1.0/api/health" }, null).ConfigureAwait(false);
                    EnumerationResult<RequestHistoryEntry> readiness = await server.Database.RequestHistory.EnumerateAsync(new RequestHistoryFilter { PathContains = "/v1.0/api/ready" }, null).ConfigureAwait(false);
                    Check.Equal(0L, liveness.TotalRecords + readiness.TotalRecords, "no probe recorded on either port");
                    EnumerationResult<RequestHistoryEntry> rest = await server.Database.RequestHistory.EnumerateAsync(new RequestHistoryFilter { Protocol = ProtocolEnum.Rest }, null).ConfigureAwait(false);
                    Check.Equal(0L, rest.TotalRecords, "nothing recorded on the REST data port");
                    EnumerationResult<RequestHistoryEntry> missing = await server.Database.RequestHistory.EnumerateAsync(new RequestHistoryFilter { PathContains = "/v1.0/nothing" }, null).ConfigureAwait(false);
                    Check.Equal(1L, missing.TotalRecords, "unknown route recorded");
                    RequestHistoryEntry entry = (await server.Database.RequestHistory.ReadAsync(missing.Objects[0].Id).ConfigureAwait(false))!;
                    Check.Equal(ProtocolEnum.Management, entry.Protocol, "protocol");
                    Check.Equal("GET", entry.Method, "method");
                    Check.Equal(404, entry.StatusCode, "status");
                    Check.Equal("127.0.0.1", entry.SourceIp, "source");
                    Check.Equal(RequestHistoryRedactor.Mask, entry.RequestHeaders["Authorization"], "authorization redacted");
                    Check.Equal(RequestHistoryRedactor.Mask, entry.RequestHeaders["x-api-key"], "api key redacted");
                    Check.Equal("/v1.0/nothing?token=[redacted]&maxResults=5", entry.Url, "query token redacted");
                    Check.True(entry.ResponseBody != null && entry.ResponseBody.Contains("NotFound"), "JSON response body kept");
                    Check.True(entry.TenantId == null, "no tenant without authentication");
                    Check.True(metrics.Sum(WardenTelemetry.RequestsTotal, "protocol=management", "outcome=client_error") - before >= 1, "warden_requests_total counted");

                    cts.Cancel();
                    await Task.WhenAny(run, Task.Delay(15000)).ConfigureAwait(false);
                    Check.True(run.IsCompleted, "server stopped");
                }

                await WardenTestDatabase.DropAsync(dbSettings).ConfigureAwait(false);
            }
        }

        private static string Iso(DateTime value)
        {
            return Uri.EscapeDataString(value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture));
        }

        private static async Task<int> StatusAsync(HttpClient http, HttpMethod method, string url, string? identity, string? body = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (identity != null) request.Headers.TryAddWithoutValidation(TestRouteHost.IdentityHeader, identity);
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await http.SendAsync(request).ConfigureAwait(false))
                {
                    return (int)response.StatusCode;
                }
            }
        }

        private static async Task<JsonElement> JsonAsync(HttpClient http, HttpMethod method, string url, string identity, int expected, string? body = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                request.Headers.TryAddWithoutValidation(TestRouteHost.IdentityHeader, identity);
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await http.SendAsync(request).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    Check.Equal(expected, (int)response.StatusCode, method + " " + url + " as " + identity + ": " + text);
                    using (JsonDocument doc = JsonDocument.Parse(text))
                    {
                        return doc.RootElement.Clone();
                    }
                }
            }
        }
    }
}
