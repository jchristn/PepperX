namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core.Telemetry;
    using Touchstone.Core;

    /// <summary>
    /// W8: PepperX's REST API through Warden's REST port to an in-process PepperX node (Memory mode), over the real
    /// container namespace (W7). Two tenants with the same container name on every route family, denials for each
    /// built-in role, system-administrator-only routes, unmapped routes, body limits, a streamed upload and download,
    /// a full page of 1000 rows, and no backend (<c>wx-</c>) name in any response.
    /// </summary>
    public static class WardenRestEndToEndSuite
    {
        private const string _SuiteId = "WardenRestEndToEnd";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden REST data plane end to end",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Rest", "REST through Warden to PepperX: tenants, roles, rewrites, limits, streaming", ct => RestAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "ManyRequests", "More than 30 requests at once to one node are served, not refused with 429", ct => ManyRequestsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "TenantShare", "A tenant holding slow downloads leaves half of a node's parallel requests to other tenants", ct => TenantShareAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "TenantShareLostReport", "A slot whose request's end was never reported comes back with the next request of a quiet listener, and stays while a download runs", ct => TenantShareLostReportAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "TenantShareSetting", "backend.tenantShare sets the share as a number of requests, or turns it off", ct => TenantShareSettingAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "UnknownRoute", "A method and path PepperX does not serve answers 404 NotFound, audited and never forwarded; a PepperX route Warden refuses stays 403 (UT-13)", ct => UnknownRouteAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "EmptyTenantAnalytics", "A tenant with no containers reads empty analytics (200) on every per-container view and grouping, never another tenant's; without Analytics:Read it gets 403", ct => EmptyTenantAnalyticsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "RateLimited", "Failed sign-ins past the limit answer 429 TooManyRequests with Retry-After, even with the right secret", ct => RateLimitedAsync(ct))
                });
        }

        private static async Task ManyRequestsAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant a = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = await CredentialAsync(h, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                WardenRestReply reply = await SendAsync(h.Http, HttpMethod.Put, h.RestUrl + "/v1.0/containers", adminA, Json("{\"Name\":\"images\"}"), ct).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "create images: " + reply);
                string value = new string('v', 256 * 1024);
                reply = await SendAsync(h.Http, HttpMethod.Post, h.RestUrl + "/v1.0/containers/images/command", adminA, Json("{\"Command\":\"SET\",\"Arguments\":[\"big\",\"" + value + "\"]}"), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "write: " + reply);
                int refused = 0;
                int other = 0;
                List<Task> callers = new List<Task>();
                for (int i = 0; i < 100; i++)
                {
                    callers.Add(Task.Run(async () =>
                    {
                        for (int n = 0; n < 5; n++)
                        {
                            WardenRestReply got = await SendAsync(h.Http, HttpMethod.Post, h.RestUrl + "/v1.0/containers/images/command", adminA, Json("{\"Command\":\"GET\",\"Arguments\":[\"big\"]}"), ct).ConfigureAwait(false);
                            if (got.Status == 429) Interlocked.Increment(ref refused);
                            else if (got.Status != 200) Interlocked.Increment(ref other);
                        }
                    }, ct));
                }

                await Task.WhenAll(callers).ConfigureAwait(false);
                Check.Equal(0, refused, "requests refused with 429, of 500");
                Check.Equal(0, other, "requests that failed otherwise");
            }
        }

        private static async Task TenantShareAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = s => s.Backend.MaxParallelRequests = 4;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant a = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                Tenant b = await h.TenantAsync("tenant-b", ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = await CredentialAsync(h, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> adminB = await CredentialAsync(h, b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Check.Equal(201, (await SendAsync(h.Http, HttpMethod.Put, h.RestUrl + "/v1.0/containers", adminA, Json("{\"Name\":\"box\"}"), ct).ConfigureAwait(false)).Status, "create A's container");
                Check.Equal(201, (await SendAsync(h.Http, HttpMethod.Put, h.RestUrl + "/v1.0/containers", adminB, Json("{\"Name\":\"vbox\"}"), ct).ConfigureAwait(false)).Status, "create B's container");
                using (HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, h.RestUrl + "/v1.0/containers/box/object?key=big"))
                {
                    foreach (KeyValuePair<string, string> header in adminA) put.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    put.Content = new ByteArrayContent(new byte[64 * 1024 * 1024]);
                    using (HttpResponseMessage stored = await h.Http.SendAsync(put, ct).ConfigureAwait(false)) Check.True(stored.IsSuccessStatusCode, "write 64 MiB: " + (int)stored.StatusCode);
                }

                // A's downloads are read by nobody, so each holds its request to the node.
                List<HttpClient> clients = new List<HttpClient>();
                List<Task<HttpResponseMessage>> downloads = new List<Task<HttpResponseMessage>>();
                try
                {
                    for (int i = 0; i < 4; i++)
                    {
                        HttpClient client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
                        clients.Add(client);
                        HttpRequestMessage get = new HttpRequestMessage(HttpMethod.Get, h.RestUrl + "/v1.0/containers/box/object?key=big");
                        foreach (KeyValuePair<string, string> header in adminA) get.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        downloads.Add(client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct));
                    }

                    await Task.Delay(3000, ct).ConfigureAwait(false);
                    using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        limit.CancelAfter(10000);
                        Stopwatch time = Stopwatch.StartNew();
                        WardenRestReply reply;
                        try
                        {
                            reply = await SendAsync(h.Http, HttpMethod.Get, h.RestUrl + "/v1.0/containers/vbox/object?key=none", adminB, null, limit.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            throw new InvalidOperationException("B got no answer in 10 s while A held its downloads");
                        }

                        Check.Equal(404, reply.Status, "B's read of a missing object, after " + time.ElapsedMilliseconds + " ms");
                    }
                }
                finally
                {
                    foreach (HttpClient client in clients) client.Dispose();
                    foreach (Task<HttpResponseMessage> download in downloads)
                    {
                        if (download.IsCompletedSuccessfully) download.Result.Dispose();
                    }
                }
            }
        }

        private static async Task TenantShareLostReportAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = s => s.Backend.MaxParallelRequests = 2;

            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant a = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = await CredentialAsync(h, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Check.Equal(201, (await SendAsync(h.Http, HttpMethod.Put, h.RestUrl + "/v1.0/containers", adminA, Json("{\"Name\":\"box\"}"), ct).ConfigureAwait(false)).Status, "create A's container");
                using (HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, h.RestUrl + "/v1.0/containers/box/object?key=big"))
                {
                    foreach (KeyValuePair<string, string> header in adminA) put.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    put.Content = new ByteArrayContent(new byte[64 * 1024 * 1024]);
                    using (HttpResponseMessage stored = await h.Http.SendAsync(put, ct).ConfigureAwait(false)) Check.True(stored.IsSuccessStatusCode, "write 64 MiB: " + (int)stored.StatusCode);
                }

                // A request that nobody will report as ended holds the only slot.
                TenantSlots slots = h.Server.DataPlane!.Gate.Slots!;
                Check.True(await TestWait.UntilAsync(async () =>
                {
                    slots.Begin("lost", DataPlaneIds.RestListener);
                    return await slots.EnterAsync(a.Id, "lost", TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
                }, ct).ConfigureAwait(false), "the slot is taken");
                Check.Equal(429, (await SendAsync(h.Http, HttpMethod.Get, h.RestUrl + "/v1.0/containers/box/object?key=none", adminA, null, ct).ConfigureAwait(false)).Status, "no report was dropped, so the request may still run");
                HookTelemetry.RecordCompletionDropped("request");

                // Switchboard is done with the request before this one a moment after it was answered.
                Check.True(await TestWait.UntilAsync(async () => (await SendAsync(h.Http, HttpMethod.Get, h.RestUrl + "/v1.0/containers/box/object?key=none", adminA, null, ct).ConfigureAwait(false)).Status == 404, ct).ConfigureAwait(false), "the next request, alone on the listener");

                // A download that nobody reads is under way, so its slot stays.
                using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
                using (HttpRequestMessage get = new HttpRequestMessage(HttpMethod.Get, h.RestUrl + "/v1.0/containers/box/object?key=big"))
                {
                    foreach (KeyValuePair<string, string> header in adminA) get.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    using (HttpResponseMessage download = await client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)download.StatusCode, "the download");
                        for (int i = 0; i < 3; i++)
                        {
                            Check.Equal(429, (await SendAsync(h.Http, HttpMethod.Get, h.RestUrl + "/v1.0/containers/box/object?key=none", adminA, null, ct).ConfigureAwait(false)).Status, "over the share while the download runs");
                        }
                    }
                }
            }
        }

        private static async Task TenantShareSettingAsync(CancellationToken ct)
        {
            BackendSettings backend = new BackendSettings();
            Check.True(backend.TenantShare == 0.5, "half by default");
            foreach (double bad in new double[] { -1, 1.5, 65537, Double.NaN, Double.PositiveInfinity })
            {
                Check.Throws<ArgumentOutOfRangeException>(() => backend.TenantShare = bad, "refused: " + bad);
            }

            foreach (double good in new double[] { 0, 0.25, 1, 3, 65536 }) backend.TenantShare = good;

            // One request for each tenant, and no limit.
            foreach (double share in new double[] { 1, 0 })
            {
                WardenHarnessOptions options = new WardenHarnessOptions();
                options.NodeCount = 1;
                options.S3 = false;
                options.Websockets = false;
                options.McpHttp = false;
                options.McpTcp = false;
                options.Resp = false;
                options.Configure = s =>
                {
                    s.Backend.MaxParallelRequests = 4;
                    s.Backend.TenantShare = share;
                };

                await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
                {
                    Tenant a = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                    Tenant b = await h.TenantAsync("tenant-b", ct).ConfigureAwait(false);
                    Dictionary<string, string> adminA = await CredentialAsync(h, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                    Dictionary<string, string> adminB = await CredentialAsync(h, b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                    Check.Equal(201, (await SendAsync(h.Http, HttpMethod.Put, h.RestUrl + "/v1.0/containers", adminA, Json("{\"Name\":\"box\"}"), ct).ConfigureAwait(false)).Status, "create A's container");
                    Check.Equal(201, (await SendAsync(h.Http, HttpMethod.Put, h.RestUrl + "/v1.0/containers", adminB, Json("{\"Name\":\"vbox\"}"), ct).ConfigureAwait(false)).Status, "create B's container");
                    using (HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, h.RestUrl + "/v1.0/containers/box/object?key=big"))
                    {
                        foreach (KeyValuePair<string, string> header in adminA) put.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        put.Content = new ByteArrayContent(new byte[64 * 1024 * 1024]);
                        using (HttpResponseMessage stored = await h.Http.SendAsync(put, ct).ConfigureAwait(false)) Check.True(stored.IsSuccessStatusCode, "write 64 MiB: " + (int)stored.StatusCode);
                    }

                    // One download of A that nobody reads holds one request.
                    using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
                    using (HttpRequestMessage get = new HttpRequestMessage(HttpMethod.Get, h.RestUrl + "/v1.0/containers/box/object?key=big"))
                    {
                        foreach (KeyValuePair<string, string> header in adminA) get.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        Task<HttpResponseMessage> download = client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct);
                        try
                        {
                            await Task.Delay(3000, ct).ConfigureAwait(false);
                            WardenRestReply own = await SendAsync(h.Http, HttpMethod.Get, h.RestUrl + "/v1.0/containers/box/object?key=none", adminA, null, ct).ConfigureAwait(false);
                            Check.Equal(share == 1 ? 429 : 404, own.Status, "A's next request with share " + share);
                            Check.Equal(404, (await SendAsync(h.Http, HttpMethod.Get, h.RestUrl + "/v1.0/containers/vbox/object?key=none", adminB, null, ct).ConfigureAwait(false)).Status, "B with share " + share);
                        }
                        finally
                        {
                            if (download.IsCompletedSuccessfully) download.Result.Dispose();
                        }
                    }
                }
            }
        }

        private static async Task UnknownRouteAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                HttpClient http = h.Http;
                string rest = h.RestUrl;
                Tenant a = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = await CredentialAsync(h, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                WardenRestReply reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers", adminA, Json("{\"Name\":\"images\"}"), ct).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "create images: " + reply);
                FrontendContainer images = (await h.Server.Namespace!.ResolveAsync(a.Id, "images", ct).ConfigureAwait(false))!;

                // Routes PepperX does not serve: the method and path match no row of PepperX's route table.
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/images", adminA, Json("{}"), ct).ConfigureAwait(false);
                ExpectNotFound(reply, "PUT on a container (the UT-13 report)");
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/not-a-route", adminA, null, ct).ConfigureAwait(false);
                ExpectNotFound(reply, "an unknown path");
                reply = await SendAsync(http, new HttpMethod("PATCH"), rest + "/v1.0/containers/images/object?key=a", adminA, Json("{}"), ct).ConfigureAwait(false);
                ExpectNotFound(reply, "a known path with a method PepperX does not serve on it");

                // Anonymous callers learn nothing about routes; they are refused as before.
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/images", new Dictionary<string, string>(), Json("{}"), ct).ConfigureAwait(false);
                Check.Equal(401, reply.Status, "anonymous on an unknown route is still refused: " + reply);

                // Routes PepperX has that Warden deliberately refuses keep 403.
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/settings", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "a system-only PepperX route for a tenant administrator: " + reply);
                Check.True(reply.Body.Contains("\"error\":\"" + AuthorizationFailure.DeniedCode + "\"", StringComparison.Ordinal), "AuthorizationDenied: " + reply.Body);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/images/command", adminA, Json("{\"Command\":\"FROBNICATE\"}"), ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "a PepperX route carrying a command Warden has not mapped: " + reply);

                // Audited: an AuthorizationDenied record with the NotFound result, the Unmapped request type, and 404.
                AuditFilter filter = new AuditFilter();
                filter.EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.AuthorizationDenied };
                filter.AuthorizationResult = AuthorizationResultEnum.NotFound;
                AuditRecord? found = null;
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (found == null && DateTime.UtcNow < deadline)
                {
                    EnumerationQuery query = new EnumerationQuery();
                    query.MaxResults = 100;
                    EnumerationResult<AuditRecord> page = await h.Server.Audit!.EnumerateSystemAsync(filter, query, ct).ConfigureAwait(false);
                    foreach (AuditRecord record in page.Objects)
                    {
                        if (record.DenialReason != null && record.DenialReason.Contains("PepperX has no route PUT /v1.0/containers/images", StringComparison.Ordinal)) found = record;
                    }

                    if (found == null) await Task.Delay(50, ct).ConfigureAwait(false);
                }

                Check.NotNull(found, "the unknown route is audited");
                Check.Equal(404, found!.StatusCode, "audited with the status the caller got");
                Check.Equal("Unmapped", found.RequestType, "audited as an unmapped request");
                Check.Equal(a.Id, found.TenantId, "in the caller's tenant");

                // Never forwarded: a forwarded read of the same container reaches the node; the PUT never did.
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "read images: " + reply);
                DateTime until = DateTime.UtcNow.AddSeconds(10);
                while (await h.NodeRequestsAsync(0, "GET", images.BackendName, ct).ConfigureAwait(false) == 0 && DateTime.UtcNow < until) await Task.Delay(50, ct).ConfigureAwait(false);
                Check.True(await h.NodeRequestsAsync(0, "GET", images.BackendName, ct).ConfigureAwait(false) >= 1, "the forwarded read reached the node");
                Check.Equal(0L, await h.NodeRequestsAsync(0, "PUT", images.BackendName, ct).ConfigureAwait(false), "the unknown PUT never reached the node");
                Check.Equal(0L, await h.NodeRequestsAsync(0, null, "not-a-route", ct).ConfigureAwait(false), "the unknown path never reached the node");
            }
        }

        private static void ExpectNotFound(WardenRestReply reply, string what)
        {
            Check.Equal(404, reply.Status, what + ": " + reply);
            using (JsonDocument doc = reply.Json())
            {
                Check.Equal("NotFound", doc.RootElement.GetProperty("error").GetString(), what + ": error code");
            }
        }

        private static async Task EmptyTenantAnalyticsAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                HttpClient http = h.Http;
                string rest = h.RestUrl;
                Tenant busy = await h.TenantAsync("busy", ct).ConfigureAwait(false);
                Tenant empty = await h.TenantAsync("empty", ct).ConfigureAwait(false);
                Dictionary<string, string> adminBusy = await CredentialAsync(h, busy.Id, "admin@busy.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> adminEmpty = await CredentialAsync(h, empty.Id, "admin@empty.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> viewerEmpty = await CredentialAsync(h, empty.Id, "viewer@empty.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                Dictionary<string, string> nobodyEmpty = await CredentialAsync(h, empty.Id, "nobody@empty.example", null, null, ct).ConfigureAwait(false);
                Dictionary<string, string> system = await AdminTokenAsync(http, rest, ct).ConfigureAwait(false);
                Dictionary<string, string> systemInEmpty = new Dictionary<string, string>(system, StringComparer.OrdinalIgnoreCase);
                systemInEmpty["x-tenant-guid"] = empty.Id;

                // Traffic in another tenant, flushed into the rollups, so a leak would show.
                WardenRestReply reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers", adminBusy, Json("{\"Name\":\"busy-data\"}"), ct).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "busy tenant creates a container: " + reply);
                for (int i = 0; i < 5; i++)
                {
                    reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/busy-data/object?key=k" + i, adminBusy, new StringContent("value", Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                    Check.True(reply.Status == 200 || reply.Status == 201, "write: " + reply);
                }

                await h.Node.Server.Analytics!.Flush.FlushNowAsync(ct).ConfigureAwait(false);
                FrontendContainer busyData = (await h.Server.Namespace!.ResolveAsync(busy.Id, "busy-data", ct).ConfigureAwait(false))!;

                string[] views = new string[]
                {
                    "series?metric=requests",
                    "series?metric=requests&groupBy=statusClass",
                    "series?metric=errors&groupBy=protocol",
                    "series?metric=latency&groupBy=operation",
                    "series?metric=throughput&groupBy=container",
                    "breakdown",
                    "breakdown?groupBy=operation&orderBy=errors",
                    "breakdown?groupBy=commandFamily&protocol=Resp",
                    "breakdown?groupBy=statusCode",
                    "breakdown?groupBy=client",
                    "breakdown?groupBy=errorKind",
                    "breakdown?groupBy=container",
                    "breakdown?groupBy=protocol",
                    "histogram?measure=total",
                    "histogram?measure=ttfb",
                    "slow-requests",
                    "top-keys"
                };

                foreach (Dictionary<string, string> caller in new Dictionary<string, string>[] { systemInEmpty, adminEmpty })
                {
                    string who = ReferenceEquals(caller, systemInEmpty) ? "system administrator in the empty tenant" : "the empty tenant's administrator";
                    foreach (string view in views)
                    {
                        reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/" + view, caller, null, ct).ConfigureAwait(false);
                        Check.Equal(200, reply.Status, who + ", " + view + ": " + reply);
                        Check.False(reply.Body.Contains(busyData.Id, StringComparison.Ordinal) || reply.Body.Contains(busyData.BackendName, StringComparison.Ordinal), who + ", " + view + ": no other tenant's container: " + reply);
                        using (JsonDocument doc = reply.Json())
                        {
                            JsonElement root = doc.RootElement;
                            JsonElement value;
                            if (root.TryGetProperty("Totals", out value)) Check.Equal(0L, value.GetProperty("Count").GetInt64(), who + ", " + view + ": no requests counted");
                            if (root.TryGetProperty("TotalCount", out value)) Check.Equal(0L, value.GetInt64(), who + ", " + view + ": no requests counted");
                            if (root.TryGetProperty("Rows", out value)) Check.Equal(0, value.GetArrayLength(), who + ", " + view + ": no rows");
                            if (root.TryGetProperty("Entries", out value)) Check.Equal(0, value.GetArrayLength(), who + ", " + view + ": no slow requests");
                            if (root.TryGetProperty("Keys", out value)) Check.Equal(0, value.GetArrayLength(), who + ", " + view + ": no keys");
                            if (root.TryGetProperty("Count", out value) && value.ValueKind == JsonValueKind.Number) Check.Equal(0L, value.GetInt64(), who + ", " + view + ": empty histogram");
                        }
                    }
                }

                // Only a caller without Analytics:Read is refused, and naming a container the caller cannot read still is.
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/series", viewerEmpty, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "Viewer grants no Analytics:Read: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/breakdown", nobodyEmpty, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "a principal with no grants reads no analytics: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/series?containers=busy-data", adminEmpty, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "naming another tenant's container is still refused: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/series?containers=" + busyData.BackendName, systemInEmpty, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "a system administrator in the empty tenant cannot name the busy tenant's backend container: " + reply);
            }
        }

        private static async Task RateLimitedAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = s => s.Auth.LoginRateLimitAttempts = 2;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("limited", ct).ConfigureAwait(false);
                Dictionary<string, string> good = await CredentialAsync(h, tenant.Id, "limited@example.com", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> wrong = new Dictionary<string, string>(good, StringComparer.OrdinalIgnoreCase);
                wrong["x-secret-key"] = "secret_wrong";
                string url = h.RestUrl + "/v1.0/containers";
                for (int i = 0; i < 2; i++)
                {
                    WardenRestReply failed = await SendAsync(h.Http, HttpMethod.Get, url, wrong, null, ct).ConfigureAwait(false);
                    Check.Equal(401, failed.Status, "wrong secret " + (i + 1) + ": " + failed);
                }

                WardenRestReply limited = await SendAsync(h.Http, HttpMethod.Get, url, good, null, ct).ConfigureAwait(false);
                Check.Equal(429, limited.Status, "limited after two failures, even with the right secret: " + limited);
                using (JsonDocument doc = limited.Json())
                {
                    Check.Equal("TooManyRequests", doc.RootElement.GetProperty("error").GetString(), "error code");
                }

                Check.True(limited.Headers.Contains("Retry-After", StringComparison.OrdinalIgnoreCase), "Retry-After header: " + limited.Headers);
            }
        }

        private static async Task RestAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = s => s.DataPlane.RestProtocol.DecisionBodyLimitBytes = 128 * 1024;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                HttpClient http = h.Http;
                WardenServer server = h.Server;
                Check.NotNull(server.Rest, "REST handler registered");
                Check.NotNull(server.Namespace, "namespace built");
                Check.NotNull(server.Provisioning, "provisioning built");
                Check.NotNull(server.RespIndexes, "RESP indexes built");

                string rest = h.RestUrl;
                Tenant a = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                Tenant b = await h.TenantAsync("tenant-b", ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = await CredentialAsync(h, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> adminB = await CredentialAsync(h, b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> viewerA = await CredentialAsync(h, a.Id, "viewer@a.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                Dictionary<string, string> memberA = await CredentialAsync(h, a.Id, "member@a.example", BuiltInRoles.TenantMember, null, ct).ConfigureAwait(false);
                Dictionary<string, string> nobodyA = await CredentialAsync(h, a.Id, "nobody@a.example", null, null, ct).ConfigureAwait(false);
                WardenRestReply reply;

                // Containers: created through the namespace; the same name in two tenants.
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers", adminA, Json("{\"Name\":\"images\"}"), ct).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "tenant A creates images: " + reply);
                using (JsonDocument doc = reply.Json())
                {
                    Check.Equal("images", doc.RootElement.GetProperty("Name").GetString(), "create answers the frontend name");
                    Check.True((doc.RootElement.GetProperty("Id").GetString() ?? String.Empty).Length > 0, "create answers Warden's container ID");
                }

                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers", adminA, Json("{\"Name\":\"archive\",\"RespDatabaseIndex\":3}"), ct).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "tenant A creates archive with a RESP index: " + reply);
                Check.True(reply.Body.Contains("\"RespDatabaseIndex\":3", StringComparison.Ordinal), "the tenant's RESP index is shown: " + reply);
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers", adminA, Json("{\"Name\":\"images\"}"), ct).ConfigureAwait(false);
                Check.Equal(409, reply.Status, "create an existing container: " + reply);
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers", adminB, Json("{\"Name\":\"images\"}"), ct).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "tenant B creates its own images: " + reply);
                FrontendContainer imagesA = (await server.Namespace!.ResolveAsync(a.Id, "images", ct).ConfigureAwait(false))!;
                FrontendContainer imagesB = (await server.Namespace!.ResolveAsync(b.Id, "images", ct).ConfigureAwait(false))!;
                FrontendContainer archiveA = (await server.Namespace!.ResolveAsync(a.Id, "archive", ct).ConfigureAwait(false))!;
                Check.True(imagesA.BackendName.StartsWith("wx-", StringComparison.Ordinal), "backend name");
                Check.False(String.Equals(imagesA.BackendName, imagesB.BackendName, StringComparison.Ordinal), "separate backend containers");

                // Container reads and lists. A response from the node records the backend stage.
                using (WardenMetricCapture metrics = new WardenMetricCapture())
                {
                    reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images", adminA, null, ct).ConfigureAwait(false);
                    Check.Equal(200, reply.Status, "read container: " + reply);
                    DateTime until = DateTime.UtcNow.AddSeconds(5);
                    while (metrics.Sum(WardenTelemetry.RequestDurationSeconds, "protocol=rest", "stage=backend") == 0 && DateTime.UtcNow < until) await Task.Delay(20, ct).ConfigureAwait(false);
                    Check.True(metrics.Sum(WardenTelemetry.RequestDurationSeconds, "protocol=rest", "stage=backend") >= 1, "backend stage recorded for a node's response");
                }

                Check.True(reply.Body.Contains("\"Name\":\"images\"", StringComparison.Ordinal), "read names the frontend container: " + reply);
                Check.True(reply.Body.Contains("\"Id\":\"" + imagesA.Id + "\"", StringComparison.Ordinal), "read shows Warden's container ID: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers?ordering=KeyAscending", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "list containers: " + reply);
                Check.Equal("archive,images", Names(reply, "Name"), "tenant A lists its own containers");
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/enumerate", adminB, Json("{\"Ordering\":\"KeyAscending\"}"), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "enumerate containers: " + reply);
                Check.Equal("images", Names(reply, "Name"), "tenant B lists only its own containers");
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers?maxResults=1&ordering=KeyAscending", adminA, null, ct).ConfigureAwait(false);
                string continuation;
                using (JsonDocument doc = reply.Json())
                {
                    Check.Equal(2, doc.RootElement.GetProperty("TotalRecords").GetInt32(), "total records");
                    continuation = doc.RootElement.GetProperty("ContinuationToken").GetString() ?? String.Empty;
                }

                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers?maxResults=1&ordering=KeyAscending&continuationToken=" + Uri.EscapeDataString(continuation), adminA, null, ct).ConfigureAwait(false);
                Check.Equal("images", Names(reply, "Name"), "the second page follows the continuation token");

                // Objects: the same key in both tenants' images.
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/images/object?key=hello.txt", adminA, Text("hello from tenant a"), ct).ConfigureAwait(false);
                Check.True(reply.Status == 200 || reply.Status == 201, "tenant A writes: " + reply);
                Check.Equal(imagesA.Id, ContainerIdOf(reply), "the write reply shows Warden's container ID, not the node's: " + reply);
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/images/object?key=hello.txt", adminB, Text("tenant b"), ct).ConfigureAwait(false);
                Check.True(reply.Status == 200 || reply.Status == 201, "tenant B writes: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images/object?key=hello.txt", adminA, null, ct).ConfigureAwait(false);
                Check.Equal("hello from tenant a", reply.Body, "tenant A reads its own object");
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images/object?key=hello.txt", adminB, null, ct).ConfigureAwait(false);
                Check.Equal("tenant b", reply.Body, "tenant B reads its own object");
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images/object/metadata?key=hello.txt", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "metadata: " + reply);
                Check.True(reply.Body.Contains("\"ContainerName\":\"images\"", StringComparison.Ordinal), "metadata names the frontend container: " + reply);
                Check.Equal(imagesA.Id, ContainerIdOf(reply), "metadata shows Warden's container ID: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/archive/object?key=hello.txt", adminB, null, ct).ConfigureAwait(false);
                Check.Equal(404, reply.Status, "tenant B cannot reach tenant A's archive: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images/object?key=missing.txt", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(404, reply.Status, "missing key: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images/objects", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "list objects: " + reply);
                Check.Equal("hello.txt", Names(reply, "Key"), "list objects");
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/images/objects/enumerate", adminB, Json("{\"Containers\":[\"" + imagesA.BackendName + "\"]}"), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "enumerate objects: " + reply);
                Check.Equal("hello.txt", Names(reply, "Key"), "enumerate ignores a smuggled Containers list");

                // CORS on forwarded responses: the node's own CORS headers are replaced by Warden's policy
                // (Management.CorsOrigins), so a browser sees one consistent set; the node's exposed headers stay exposed.
                Dictionary<string, string> fromPage = new Dictionary<string, string>(adminA);
                fromPage["Origin"] = "http://127.0.0.1:5173";
                Dictionary<string, string> fromElsewhere = new Dictionary<string, string>(adminA);
                fromElsewhere["Origin"] = "http://127.0.0.1:6666";
                string[] forwarded = new string[]
                {
                    "/v1.0/containers/images/object?key=hello.txt",
                    "/v1.0/containers/images/object/metadata?key=hello.txt",
                    "/v1.0/containers/images/objects"
                };
                foreach (string path in forwarded)
                {
                    reply = await SendAsync(http, HttpMethod.Get, rest + path, fromPage, null, ct).ConfigureAwait(false);
                    Check.Equal(200, reply.Status, "forwarded " + path + ": " + reply);
                    Check.Equal("*", HeaderOf(reply, "Access-Control-Allow-Origin"), "one Access-Control-Allow-Origin on " + path + ": " + reply.Headers);
                    Check.Equal(null, HeaderOf(reply, "Access-Control-Allow-Methods"), "no preflight headers from the node on " + path + ": " + reply.Headers);
                    string exposed = HeaderOf(reply, "Access-Control-Expose-Headers") ?? String.Empty;
                    Check.True(exposed.Contains("Retry-After", StringComparison.OrdinalIgnoreCase) && exposed.Contains("x-pepperx-labels", StringComparison.OrdinalIgnoreCase) && exposed.Contains("x-pepperx-version-id", StringComparison.OrdinalIgnoreCase) && exposed.Contains("x-pepperx-delete-marker", StringComparison.OrdinalIgnoreCase), "Warden's and the node's exposed headers on " + path + ": " + exposed);
                }

                // Every method of the data plane is allowed to a page: PATCH changes a file's attributes.
                Dictionary<string, string> preflight = new Dictionary<string, string> { { "Origin", "http://127.0.0.1:5173" }, { "Access-Control-Request-Method", "PATCH" }, { "Access-Control-Request-Headers", "authorization" } };
                reply = await SendAsync(http, HttpMethod.Options, rest + "/v1.0/containers/images/fs/objects/root", preflight, null, ct).ConfigureAwait(false);
                Check.Equal(204, reply.Status, "preflight: " + reply);
                foreach (string allowed in new string[] { "GET", "HEAD", "PUT", "POST", "PATCH", "DELETE" })
                {
                    Check.True((HeaderOf(reply, "Access-Control-Allow-Methods") ?? String.Empty).Split(", ").Contains(allowed, StringComparer.Ordinal), allowed + " is allowed by the preflight: " + reply.Headers);
                }

                h.Settings.Management.CorsOrigins = new List<string> { "http://127.0.0.1:5173" };
                foreach (string path in forwarded)
                {
                    reply = await SendAsync(http, HttpMethod.Get, rest + path, fromPage, null, ct).ConfigureAwait(false);
                    Check.Equal("http://127.0.0.1:5173", HeaderOf(reply, "Access-Control-Allow-Origin"), "an allowed origin is echoed on " + path + ": " + reply.Headers);
                    Check.True((HeaderOf(reply, "Vary") ?? String.Empty).Contains("Origin", StringComparison.OrdinalIgnoreCase), "and varies by origin on " + path + ": " + reply.Headers);
                    reply = await SendAsync(http, HttpMethod.Get, rest + path, fromElsewhere, null, ct).ConfigureAwait(false);
                    Check.Equal(200, reply.Status, "another origin is still answered on " + path + ": " + reply);
                    Check.Equal(null, HeaderOf(reply, "Access-Control-Allow-Origin"), "but the node's * is gone on " + path + ": " + reply.Headers);
                    Check.Equal(null, HeaderOf(reply, "Access-Control-Expose-Headers"), "and so are its exposed headers on " + path + ": " + reply.Headers);
                }

                h.Settings.Management.CorsOrigins = new List<string> { "*" };

                // Commands and transactions: classified from the body; auto-create on write.
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/images/command?key=counter", adminA, Json("{\"Command\":\"INCR\"}"), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "INCR: " + reply);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/images/command?key=counter", adminB, Json("{\"Command\":\"GET\"}"), ct).ConfigureAwait(false);
                Check.True(reply.Body.Contains("null", StringComparison.Ordinal), "tenant B's images has no counter: " + reply);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/sessions/command?key=s1", adminA, Json("{\"Command\":\"SET\",\"Arguments\":[\"v\"]}"), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "a write command creates its container: " + reply);
                Check.NotNull(await server.Namespace!.ResolveAsync(a.Id, "sessions", ct).ConfigureAwait(false), "sessions created through the namespace");
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/nothere/command?key=s1", adminA, Json("{\"Command\":\"GET\"}"), ct).ConfigureAwait(false);
                Check.Equal(404, reply.Status, "a read command on a missing container: " + reply);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/images/command", adminA, Json("{\"Command\":\"FROBNICATE\"}"), ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "an unknown command is refused: " + reply);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/images/command?key=x", adminA, Json("{\"Command\":\"SET\",\"Arguments\":[\"" + new string('x', 200 * 1024) + "\"]}"), ct).ConfigureAwait(false);
                Check.Equal(413, reply.Status, "a command body over the decision body limit: " + reply);

                StringBuilder transaction = new StringBuilder("{\"Commands\":[");
                for (int i = 0; i < 1000; i++)
                {
                    if (i > 0) transaction.Append(',');
                    transaction.Append("{\"Key\":\"row-").Append(i.ToString("D4")).Append("\",\"Command\":\"SET\",\"Arguments\":[\"v\"]}");
                }

                transaction.Append("]}");
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/archive/transaction", adminA, Json(transaction.ToString()), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "1000-command transaction: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/archive/objects?maxResults=1000", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "a 1000-row page: " + reply);
                using (JsonDocument doc = reply.Json())
                {
                    Check.Equal(1000, doc.RootElement.GetProperty("Objects").GetArrayLength(), "1000 rows within the response buffer");
                }

                // Cross-container search: only the caller's tenant.
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/objects/enumerate", adminB, Json("{\"MaxResults\":1000}"), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "tenant B searches: " + reply);
                Check.Equal("hello.txt", Names(reply, "Key"), "tenant B finds only its own objects");
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/objects/enumerate", adminA, Json("{\"Containers\":[\"images\"]}"), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "tenant A searches images: " + reply);
                Check.True(reply.Body.Contains("\"ContainerName\":\"images\"", StringComparison.Ordinal), "search results name frontend containers: " + reply);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/objects/enumerate", adminB, Json("{\"Containers\":[\"archive\"]}"), ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "tenant B cannot search tenant A's archive: " + reply);

                // Copy source: resolved in the caller's tenant and authorized for read.
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/archive/multipart-uploads?key=copied.txt", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "initiate: " + reply);
                string uploadId;
                using (JsonDocument doc = reply.Json()) uploadId = doc.RootElement.GetProperty("UploadId").GetString() ?? String.Empty;
                Dictionary<string, string> copyHeaders = new Dictionary<string, string>(adminA);
                copyHeaders["x-pepperx-copy-source"] = "images/hello.txt";
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/archive/multipart-uploads/" + uploadId + "/parts/1", copyHeaders, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "copy a part from images: " + reply);
                string etag;
                using (JsonDocument doc = reply.Json()) etag = doc.RootElement.GetProperty("ETag").GetString() ?? String.Empty;
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/archive/multipart-uploads/" + uploadId + "/complete", adminA, Json("{\"Parts\":[{\"PartNumber\":1,\"ETag\":\"" + etag + "\"}]}"), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "complete: " + reply);
                Check.True(reply.Body.Contains("\"ContainerName\":\"archive\"", StringComparison.Ordinal), "complete names the frontend container: " + reply);
                string? completed = ContainerIdOf(reply);
                Check.True(completed == null || completed == archiveA.Id, "complete never shows another container's ID: " + reply);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/images/multipart-uploads?key=stolen.txt", adminB, null, ct).ConfigureAwait(false);
                string uploadB;
                using (JsonDocument doc = reply.Json()) uploadB = doc.RootElement.GetProperty("UploadId").GetString() ?? String.Empty;
                Dictionary<string, string> stealHeaders = new Dictionary<string, string>(adminB);
                stealHeaders["x-pepperx-copy-source"] = "archive/copied.txt";
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/images/multipart-uploads/" + uploadB + "/parts/1", stealHeaders, null, ct).ConfigureAwait(false);
                Check.Equal(404, reply.Status, "tenant B cannot copy from tenant A's archive: " + reply);

                // RESP index: the tenant's own mapping.
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/images/resp-index", adminA, Json("{\"Index\":3}"), ct).ConfigureAwait(false);
                Check.Equal(409, reply.Status, "index 3 is archive's: " + reply);
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/images/resp-index", adminB, Json("{\"Index\":3}"), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "tenant B claims its own index 3: " + reply);
                Check.True(reply.Body.Contains("\"RespDatabaseIndex\":3", StringComparison.Ordinal), "answer shows the index: " + reply);

                // Analytics: per-container views narrowed to the tenant; node-wide views are system only. Flush the
                // node's recorder first so the traffic above is in the rollups both tenants read.
                await h.Node.Server.Analytics!.Flush.FlushNowAsync(ct).ConfigureAwait(false);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/breakdown?groupBy=container", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "tenant analytics: " + reply);
                Check.False(reply.Body.Contains(imagesB.BackendName, StringComparison.Ordinal), "no other tenant's container");
                List<string> rowsA = AnalyticsContainerIds(reply);
                Check.True(rowsA.Contains(imagesA.Id), "tenant A sees its own images traffic: " + reply);
                Check.False(rowsA.Contains(imagesB.Id), "tenant A never sees tenant B's images: " + reply);
                FrontendContainer sessionsA = (await server.Namespace!.ResolveAsync(a.Id, "sessions", ct).ConfigureAwait(false))!;
                foreach (string id in rowsA) Check.True(id == imagesA.Id || id == archiveA.Id || id == sessionsA.Id || id == "(other)", "tenant A's rows are its own containers: " + id);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/breakdown?groupBy=container", adminB, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "tenant B analytics: " + reply);
                List<string> rowsB = AnalyticsContainerIds(reply);
                Check.True(rowsB.Contains(imagesB.Id), "tenant B sees its own images traffic: " + reply);
                foreach (string id in rowsB) Check.True(id == imagesB.Id || id == "(other)", "tenant B's rows are only its images: " + id);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/series?containers=archive", adminB, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "tenant B cannot name tenant A's archive in analytics: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/series?container=archive", adminB, null, ct).ConfigureAwait(false);
                Check.Equal(404, reply.Status, "tenant B's single container filter cannot name tenant A's archive: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/series?containers=" + imagesA.BackendName, adminB, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "tenant B cannot name tenant A's backend container: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/series?containers=images,archive", adminB, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "a list with a foreign name is narrowed to the caller's own: " + reply);
                Check.False(reply.Body.Contains(archiveA.Id, StringComparison.Ordinal), "tenant A's archive is not in tenant B's series: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/top-keys", adminB, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "tenant B top keys: " + reply);
                Check.False(reply.Body.Contains(imagesA.Id, StringComparison.Ordinal) || reply.Body.Contains(archiveA.Id, StringComparison.Ordinal), "tenant B's top keys show none of tenant A's containers: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/slow-requests", adminB, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "tenant B slow requests: " + reply);
                Check.False(reply.Body.Contains(imagesA.Id, StringComparison.Ordinal) || reply.Body.Contains(archiveA.Id, StringComparison.Ordinal), "tenant B's slow requests show none of tenant A's containers: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/breakdown?groupBy=container", viewerA, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "Viewer grants no Analytics:Read: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/breakdown?groupBy=container", nobodyA, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "a principal with no grants reads no analytics: " + reply);

                // A system administrator: with a tenant header the per-container views are that tenant's (as for its
                // own principals); the node-wide views are the whole node.
                Dictionary<string, string> system = await AdminTokenAsync(http, rest, ct).ConfigureAwait(false);
                Dictionary<string, string> systemInA = new Dictionary<string, string>(system, StringComparer.OrdinalIgnoreCase);
                systemInA["x-tenant-guid"] = a.Id;
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/breakdown?groupBy=container", systemInA, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "system administrator in tenant A: " + reply);
                List<string> rowsSystem = AnalyticsContainerIds(reply);
                Check.True(rowsSystem.Contains(imagesA.Id), "the system administrator sees tenant A's images: " + reply);
                Check.False(rowsSystem.Contains(imagesB.Id), "in tenant A, not tenant B's images: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/catalog", system, null, ct, true).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "node analytics for a system administrator: " + reply);
                Check.True(reply.Body.Contains(imagesA.BackendName, StringComparison.Ordinal) && reply.Body.Contains(imagesB.BackendName, StringComparison.Ordinal), "the node catalog lists every tenant's backend containers: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/analytics/catalog", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "node analytics are system only: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/stats", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "admin routes are system only: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/api/request-history", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "node request history is system only: " + reply);

                // Backups: lists narrowed to the tenant (empty in Memory mode); a node backup is system only.
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/backups", viewerA, null, ct).ConfigureAwait(false);
                Check.True(reply.Status == 403 || reply.Status == 200, "viewer lists backups: " + reply);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/backups", adminA, Json("{\"Name\":\"node\"}"), ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "a node backup is system only: " + reply);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/backups", adminB, Json("{\"Name\":\"b1\",\"Container\":\"archive\"}"), ct).ConfigureAwait(false);
                Check.Equal(404, reply.Status, "tenant B cannot back up tenant A's archive: " + reply);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/backups", adminA, Json("{\"Name\":\"a1\",\"Container\":\"archive\"}"), ct).ConfigureAwait(false);
                Check.True(reply.Status == 201 || reply.Status == 409, "tenant A backs up archive (409 in Memory mode): " + reply);

                // Streamed upload and download (no Content-Length), checked by SHA-256.
                byte[] large = RandomNumberGenerator.GetBytes(16 * 1024 * 1024);
                using (HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, rest + "/v1.0/containers/images/object?key=large.bin"))
                {
                    foreach (KeyValuePair<string, string> header in adminA) put.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    put.Headers.TransferEncodingChunked = true;
                    put.Content = new StreamContent(new MemoryStream(large));
                    put.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    using (HttpResponseMessage response = await http.SendAsync(put, ct).ConfigureAwait(false))
                    {
                        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.True((int)response.StatusCode == 200 || (int)response.StatusCode == 201, "streamed upload: " + (int)response.StatusCode + " " + body);
                        NoLeak(body, "streamed upload", true);
                    }
                }

                using (HttpRequestMessage get = new HttpRequestMessage(HttpMethod.Get, rest + "/v1.0/containers/images/object?key=large.bin"))
                {
                    foreach (KeyValuePair<string, string> header in adminA) get.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    using (HttpResponseMessage response = await http.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    using (Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)response.StatusCode, "streamed download");
                        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
                        Check.Equal(Convert.ToHexString(SHA256.HashData(large)), Convert.ToHexString(hash), "the download matches the upload");
                    }
                }

                // Roles.
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images/object?key=hello.txt", viewerA, null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "viewer reads: " + reply);
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/images/object?key=nope.txt", viewerA, Text("x"), ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "viewer cannot write: " + reply);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/images/command?key=counter", viewerA, Json("{\"Command\":\"INCR\"}"), ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "viewer cannot run a write command: " + reply);
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/containers/images/command?key=counter", viewerA, Json("{\"Command\":\"GET\"}"), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "viewer runs a read command: " + reply);
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers", viewerA, Json("{\"Name\":\"viewerbox\"}"), ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "viewer cannot create containers: " + reply);
                reply = await SendAsync(http, HttpMethod.Delete, rest + "/v1.0/containers/images", viewerA, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "viewer cannot delete containers: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers?ordering=KeyAscending", viewerA, null, ct).ConfigureAwait(false);
                Check.Equal("archive,images,sessions", Names(reply, "Name"), "viewer lists every container it can read");

                Dictionary<string, string> editorA = await CredentialAsync(h, a.Id, "editor@a.example", BuiltInRoles.Editor, archiveA.Id, ct).ConfigureAwait(false);
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/archive/object?key=e.txt", editorA, Text("e"), ct).ConfigureAwait(false);
                Check.True(reply.Status == 200 || reply.Status == 201, "archive editor writes archive: " + reply);
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/images/object?key=e.txt", editorA, Text("e"), ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "archive editor cannot write images: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers", editorA, null, ct).ConfigureAwait(false);
                Check.Equal("archive", Names(reply, "Name"), "archive editor lists only archive");
                reply = await SendAsync(http, HttpMethod.Post, rest + "/v1.0/objects/enumerate", editorA, Json("{\"MaxResults\":1000}"), ct).ConfigureAwait(false);
                Check.False(reply.Body.Contains("\"ContainerName\":\"images\"", StringComparison.Ordinal), "archive editor's search never includes images");
                reply = await SendAsync(http, HttpMethod.Delete, rest + "/v1.0/containers/archive", editorA, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "editor cannot delete containers: " + reply);

                Dictionary<string, string> containerAdminA = await CredentialAsync(h, a.Id, "cadmin@a.example", BuiltInRoles.ContainerAdmin, archiveA.Id, ct).ConfigureAwait(false);
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/archive/tags", containerAdminA, Json("{\"team\":\"ops\"}"), ct).ConfigureAwait(false);
                Check.True(reply.Status >= 200 && reply.Status < 300, "container admin updates its container's tags: " + reply);
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers/images/tags", containerAdminA, Json("{\"team\":\"ops\"}"), ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "container admin cannot touch another container: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/stats", containerAdminA, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "container admin cannot reach admin routes: " + reply);

                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images/object?key=hello.txt", memberA, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "tenant member cannot read objects: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers", memberA, null, ct).ConfigureAwait(false);
                Check.True(reply.Status == 403 || Names(reply, "Name").Length == 0, "tenant member lists no containers: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images/object?key=hello.txt", nobodyA, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "a user with no assignment is refused: " + reply);
                reply = await SendAsync(http, HttpMethod.Put, rest + "/v1.0/containers", nobodyA, Json("{\"Name\":\"nobody\"}"), ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "a user with no assignment cannot create: " + reply);

                // Anonymous, unmapped, wrong secret.
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images/object?key=hello.txt", new Dictionary<string, string>(), null, ct).ConfigureAwait(false);
                    Check.Equal(401, reply.Status, "anonymous refused: " + reply);
                    Check.True(reply.Body.Contains("\"error\":\"NotAuthorized\"", StringComparison.Ordinal), "anonymous gets the documented authentication code: " + reply.Body);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/not-a-route", adminA, null, ct).ConfigureAwait(false);
                Check.Equal(404, reply.Status, "a route PepperX does not serve is not found (UT-13): " + reply);
                Dictionary<string, string> wrong = new Dictionary<string, string>(adminA);
                wrong["x-secret-key"] = wrong["x-secret-key"] + "x";
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers", wrong, null, ct).ConfigureAwait(false);
                Check.Equal(401, reply.Status, "wrong secret: " + reply);
                    Check.True(reply.Body.Contains("\"error\":\"NotAuthorized\"", StringComparison.Ordinal), "a wrong secret gets the same code: " + reply.Body);
                    reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/backups?container=no-such-container", adminA, null, ct).ConfigureAwait(false);
                    Check.True(reply.Body.Contains("NotSupportedInMode", StringComparison.Ordinal), "a backup list selecting no container still gets the Memory-mode node's answer: " + reply.Body);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/api/health", new Dictionary<string, string>(), null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "health is anonymous: " + reply);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/openapi.json", new Dictionary<string, string>(), null, ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "OpenAPI is anonymous: " + reply.Status);
                Check.True(reply.Body.Contains("x-warden-system-admin-only", StringComparison.Ordinal), "OpenAPI marks system-only routes");
                Check.True(reply.Body.Contains("bearerAuth", StringComparison.Ordinal), "OpenAPI carries Warden's security schemes");

                // System administrators.
                Dictionary<string, string> root = await AdminTokenAsync(http, rest, ct).ConfigureAwait(false);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/admin/stats", root, null, ct, true).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "a system administrator reaches admin routes: " + reply.Status);
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers", root, null, ct).ConfigureAwait(false);
                Check.Equal(400, reply.Status, "a system administrator must name the tenant: " + reply);
                Dictionary<string, string> rootInA = new Dictionary<string, string>(root);
                rootInA["x-tenant-guid"] = a.Id;
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers?ordering=KeyAscending", rootInA, null, ct).ConfigureAwait(false);
                Check.Equal("archive,images,sessions", Names(reply, "Name"), "a system administrator in tenant A sees tenant A's containers");

                // Delete: through the namespace; a non-empty container needs force.
                reply = await SendAsync(http, HttpMethod.Delete, rest + "/v1.0/containers/sessions", adminA, null, ct).ConfigureAwait(false);
                Check.True(reply.Status == 409 || reply.Status == 204, "delete a non-empty container: " + reply);
                reply = await SendAsync(http, HttpMethod.Delete, rest + "/v1.0/containers/sessions?force=true", adminA, null, ct).ConfigureAwait(false);
                Check.True(reply.Status == 204 || reply.Status == 404, "force delete: " + reply);
                Check.Equal(null, await server.Namespace!.ResolveAsync(a.Id, "sessions", ct).ConfigureAwait(false), "the mapping is gone");
                reply = await SendAsync(http, HttpMethod.Get, rest + "/v1.0/containers/images/object?key=hello.txt", adminB, null, ct).ConfigureAwait(false);
                Check.Equal("tenant b", reply.Body, "tenant B's images untouched");

                Check.True(server.Authorization!.Denials > 0, "denials counted");
            }
        }

        private static async Task<WardenRestReply> SendAsync(HttpClient http, HttpMethod method, string url, Dictionary<string, string> headers, HttpContent? content, CancellationToken ct, bool raw = false)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                if (content != null) request.Content = content;
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    WardenRestReply reply = new WardenRestReply();
                    reply.Status = (int)response.StatusCode;
                    reply.Bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    reply.Body = Encoding.UTF8.GetString(reply.Bytes);
                    StringBuilder sb = new StringBuilder();
                    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers) sb.Append(header.Key).Append(": ").Append(String.Join(",", header.Value)).Append('\n');
                    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Content.Headers) sb.Append(header.Key).Append(": ").Append(String.Join(",", header.Value)).Append('\n');
                    reply.Headers = sb.ToString();
                    // The OpenAPI document's examples show PepperX's ID format; it names no container.
                    bool ids = !url.Contains("/openapi.json", StringComparison.Ordinal);
                    if (!raw) NoLeak(reply.Body, method + " " + url, ids);
                    if (!raw) NoLeak(reply.Headers, method + " " + url + " headers", ids);
                    return reply;
                }
            }
        }

        private static string? ContainerIdOf(WardenRestReply reply)
        {
            using (JsonDocument doc = reply.Json())
            {
                JsonElement id;
                return doc.RootElement.TryGetProperty("ContainerId", out id) ? id.GetString() : null;
            }
        }

        private static string? HeaderOf(WardenRestReply reply, string name)
        {
            string? value = null;
            foreach (string line in reply.Headers.Split('\n'))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0 || !String.Equals(line.Substring(0, colon).Trim(), name, StringComparison.OrdinalIgnoreCase)) continue;
                string found = line.Substring(colon + 1).Trim();
                value = value == null ? found : value + "," + found;
            }

            return value;
        }

        private static void NoLeak(string text, string label, bool ids)
        {
            Check.False(text.Contains("wx-", StringComparison.Ordinal), label + " never shows a backend name: " + (text.Length > 600 ? text.Substring(0, 600) : text));
            if (ids) Check.False(text.Contains("ctr_", StringComparison.Ordinal), label + " never shows a backend container ID: " + (text.Length > 600 ? text.Substring(0, 600) : text));
        }

        private static HttpContent Json(string json)
        {
            return new StringContent(json, Encoding.UTF8, "application/json");
        }

        private static HttpContent Text(string text)
        {
            return new StringContent(text, Encoding.UTF8, "text/plain");
        }

        private static string Names(WardenRestReply reply, string property)
        {
            List<string> names = new List<string>();
            if (reply.Status != 200) return "status " + reply.Status + ": " + reply.Body;
            using (JsonDocument doc = reply.Json())
            {
                foreach (JsonElement item in doc.RootElement.GetProperty("Objects").EnumerateArray())
                {
                    names.Add(item.GetProperty(property).GetString() ?? String.Empty);
                }
            }

            names.Sort(StringComparer.Ordinal);
            return String.Join(",", names);
        }

        private static List<string> AnalyticsContainerIds(WardenRestReply reply)
        {
            List<string> ids = new List<string>();
            if (reply.Status != 200) return ids;
            using (JsonDocument doc = reply.Json())
            {
                JsonElement rows;
                if (!doc.RootElement.TryGetProperty("Rows", out rows) || rows.ValueKind != JsonValueKind.Array) return ids;
                foreach (JsonElement row in rows.EnumerateArray())
                {
                    JsonElement id;
                    if (row.TryGetProperty("ContainerId", out id) && id.ValueKind == JsonValueKind.String) ids.Add(id.GetString() ?? String.Empty);
                    else if (row.TryGetProperty("Value", out id) && id.ValueKind == JsonValueKind.String && id.GetString() == "(other)") ids.Add("(other)");
                }
            }

            return ids;
        }

        private static async Task<Dictionary<string, string>> CredentialAsync(WardenHarness h, string tenantId, string email, string? role, string? containerId, CancellationToken ct)
        {
            CredentialSecret secret = await h.CredentialAsync(tenantId, email, role, containerId, ct).ConfigureAwait(false);
            return WardenHarness.Headers(secret);
        }

        private static async Task<Dictionary<string, string>> AdminTokenAsync(HttpClient http, string rest, CancellationToken ct)
        {
            using (HttpRequestMessage issue = new HttpRequestMessage(HttpMethod.Post, rest + "/v1.0/token"))
            {
                issue.Headers.Add("x-email", WardenHarness.AdminEmail);
                issue.Headers.Add("x-password", WardenHarness.Password);
                using (HttpResponseMessage response = await http.SendAsync(issue, ct).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)response.StatusCode, "administrator token: " + body);
                    using (JsonDocument doc = JsonDocument.Parse(body))
                    {
                        Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        headers["Authorization"] = "Bearer " + (doc.RootElement.GetProperty("token").GetString() ?? String.Empty);
                        return headers;
                    }
                }
            }
        }
    }
}
