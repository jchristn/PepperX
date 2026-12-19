namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.DataPlane;
    using Switchboard.Core;
    using Switchboard.Core.Telemetry;
    using Touchstone.Core;

    /// <summary>
    /// Each tenant's share of the requests under way to the nodes (<c>Backend.TenantShare</c>) at the gate: a slot is
    /// given back once, in whatever order a request takes it, is cancelled, and is reported finished.
    /// </summary>
    public static class WardenTenantSharesSuite
    {
        private const int _Share = 2;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "WardenTenantShares",
                displayName: "Warden tenant shares",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenTenantShares", "Orders", "Every order of taking a slot, cancelling, timing out, failing, and the report that the request ended gives the slot back once", _ => OrdersAsync()),
                    new TestCaseDescriptor("WardenTenantShares", "Storm", "After thousands of requests that end at random moments, the tenant has its whole share", _ => StormAsync()),
                    new TestCaseDescriptor("WardenTenantShares", "LostReport", "The slot of a request whose report was lost comes back once its listener serves no such request, never while it may still run", _ => LostReportAsync()),
                    new TestCaseDescriptor("WardenTenantShares", "RootRequests", "GET / and HEAD /, with and without credentials, do not free the slot of a running S3, REST, or MCP request, also after reports were lost", ct => RootRequestsAsync(ct)),
                    new TestCaseDescriptor("WardenTenantShares", "ListBucketsLoop", "A tenant that lists its buckets in a loop gets no more than its share", ct => ListBucketsLoopAsync(ct)),
                    new TestCaseDescriptor("WardenTenantShares", "ListBucketsFlood", "Buckets are created and deleted while another tenant floods ListBuckets", ct => ListBucketsFloodAsync(ct)),
                    new TestCaseDescriptor("WardenTenantShares", "Counted", "A listener counts every request that reaches the decision hook, except those that Warden knows it does not", ct => CountedAsync(ct)),
                    new TestCaseDescriptor("WardenTenantShares", "HadSlot", "A request that had its slot is not refused later, even if it was reported finished", _ => HadSlotAsync()),
                    new TestCaseDescriptor("WardenTenantShares", "AbortedUploads", "A tenant that aborts its uploads does not take the node away from another tenant, on REST, S3, MCP, and RESP", ct => AbortedUploadsAsync(ct)),
                    new TestCaseDescriptor("WardenTenantShares", "S3Refusal", "S3 over the share answers 503 SlowDown in XML, and a refused DeleteBucket or CreateBucket changes nothing", ct => S3RefusalAsync(ct)),
                    new TestCaseDescriptor("WardenTenantShares", "RestAndMcpRefusal", "REST and MCP requests refused over the share created no container and audited no delete", ct => RestAndMcpRefusalAsync(ct)),
                    new TestCaseDescriptor("WardenTenantShares", "RestoreRefusal", "A restore into a new container that is refused over the share, over REST or MCP, does not create it", ct => RestoreRefusalAsync(ct), skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"),
                    new TestCaseDescriptor("WardenTenantShares", "Visible", "The slots held are a metric, and reports that Switchboard drops are one warning with their number", _ => VisibleAsync())
                });
        }

        private static async Task OrdersAsync()
        {
            foreach (string order in new string[] { "normal", "twice", "in handler", "handler throws", "handler cancelled", "reported, then handler throws" })
            {
                DataPlaneGate gate = Gate();
                gate.Register(DataPlaneIds.RestHandler, (context, token) =>
                {
                    if (order == "in handler" || order.StartsWith("reported", StringComparison.Ordinal)) gate.Completed(context.RequestId);
                    if (order.EndsWith("throws", StringComparison.Ordinal)) throw new InvalidOperationException("test");
                    if (order == "handler cancelled") throw new OperationCanceledException();
                    return Task.FromResult(Forward());
                });

                for (int i = 0; i < _Share + 1; i++)
                {
                    string id = order + i;
                    try
                    {
                        await gate.DecideAsync(Request(id), CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    catch (OperationCanceledException)
                    {
                    }

                    if (order != "in handler" && !order.StartsWith("reported", StringComparison.Ordinal)) gate.Completed(id);
                    if (order == "twice") gate.Completed(id);
                }

                await WholeShareAsync(gate, order).ConfigureAwait(false);
            }

            // Orders while the request waits for a slot.
            foreach (string order in new string[] { "times out", "cancelled, then reported", "reported, then cancelled", "reported, then gets the slot", "gets the slot, then reported" })
            {
                DataPlaneGate gate = Gate();
                gate.SlotWait = TimeSpan.FromMilliseconds(order == "times out" ? 50 : 30000);
                gate.Register(DataPlaneIds.RestHandler, (context, token) => Task.FromResult(Forward()));
                for (int i = 0; i < _Share; i++) await gate.DecideAsync(Request("held" + i), CancellationToken.None).ConfigureAwait(false);
                using (CancellationTokenSource cancel = new CancellationTokenSource())
                {
                    Task<GatewayDecision> waiting = gate.DecideAsync(Request("waiting"), cancel.Token);
                    if (order.StartsWith("reported", StringComparison.Ordinal)) gate.Completed("waiting");
                    if (order.Contains("cancelled", StringComparison.Ordinal))
                    {
                        await cancel.CancelAsync().ConfigureAwait(false);
                        await Check.ThrowsAsync<OperationCanceledException>(async () => await waiting.ConfigureAwait(false), order).ConfigureAwait(false);
                    }

                    if (order.EndsWith("the slot", StringComparison.Ordinal) || order.StartsWith("gets", StringComparison.Ordinal)) gate.Completed("held0");
                    if (!order.Contains("cancelled", StringComparison.Ordinal)) await waiting.ConfigureAwait(false);
                    gate.Completed("waiting");
                    for (int i = 0; i < _Share; i++) gate.Completed("held" + i);
                }

                await WholeShareAsync(gate, order).ConfigureAwait(false);
            }
        }

        private static async Task StormAsync()
        {
            int seed = Environment.TickCount;
            DataPlaneGate gate = Gate();
            gate.SlotWait = TimeSpan.FromMilliseconds(5);
            gate.Register(DataPlaneIds.RestHandler, async (context, token) =>
            {
                await Task.Yield();
                return Forward();
            });

            List<Task> callers = new List<Task>();
            for (int k = 0; k < 16; k++)
            {
                int caller = k;
                callers.Add(Task.Run(async () =>
                {
                    Random random = new Random(seed + caller);
                    for (int i = 0; i < 500; i++)
                    {
                        string id = caller + "-" + i;
                        using (CancellationTokenSource cancel = new CancellationTokenSource())
                        {
                            Task<GatewayDecision> decision = gate.DecideAsync(Request(id), cancel.Token);
                            if (random.Next(3) == 0) await Task.Yield();
                            if (random.Next(3) == 0) await cancel.CancelAsync().ConfigureAwait(false);
                            bool early = random.Next(2) == 0;
                            if (early) gate.Completed(id);
                            try
                            {
                                await decision.ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                            }

                            if (!early) gate.Completed(id);
                        }
                    }
                }));
            }

            await Task.WhenAll(callers).ConfigureAwait(false);
            await WholeShareAsync(gate, "storm, seed " + seed).ConfigureAwait(false);
        }

        private static async Task LostReportAsync()
        {
            DataPlaneGate gate = Gate();
            int serving = 0;
            long dropped = 0;
            gate.InFlight = listener => listener == "rest" ? serving : 1;
            gate.DroppedReports = () => dropped;
            gate.Register(DataPlaneIds.RestHandler, (context, token) => Task.FromResult(Forward()));
            for (int i = 0; i < _Share; i++)
            {
                serving++;
                Check.Equal(GatewayDecisionKindEnum.Continue, (await gate.DecideAsync(Request("lost" + i), CancellationToken.None).ConfigureAwait(false)).Kind, "request " + i);
            }

            // Both may still run, then one of them.
            for (int running = _Share; running > 0; running--)
            {
                serving = running + 1;
                Check.Equal(GatewayDecisionKindEnum.Respond, (await gate.DecideAsync(Request("over" + running), CancellationToken.None).ConfigureAwait(false)).Kind, "over the share while " + running + " run");
                gate.Completed("over" + running);
            }

            // A request that Switchboard no longer waits for is not the one being served.
            serving = 1;
            using (CancellationTokenSource gone = new CancellationTokenSource())
            {
                await gone.CancelAsync().ConfigureAwait(false);
                await Check.ThrowsAsync<OperationCanceledException>(async () => await gate.DecideAsync(Request("gone"), gone.Token).ConfigureAwait(false), "cancelled").ConfigureAwait(false);
                gate.Completed("gone");
            }

            gate.InFlight = null;
            Check.Equal(GatewayDecisionKindEnum.Respond, (await gate.DecideAsync(Request("unknown"), CancellationToken.None).ConfigureAwait(false)).Kind, "still over the share");
            gate.Completed("unknown");

            // The listener serves only the request that asks, so the others have ended, and their reports never came.
            gate.InFlight = listener => 1;
            Check.Equal(GatewayDecisionKindEnum.Respond, (await gate.DecideAsync(Request("early"), CancellationToken.None).ConfigureAwait(false)).Kind, "no report was dropped, so they may still run");
            gate.Completed("early");
            dropped = 1;
            Check.Equal(GatewayDecisionKindEnum.Respond, (await gate.DecideAsync(Request("root", "/"), CancellationToken.None).ConfigureAwait(false)).Kind, "the listener does not count GET /, so the one it serves is another");
            gate.Completed("root");
            Check.Equal(GatewayDecisionKindEnum.Continue, (await gate.DecideAsync(Request("alone"), CancellationToken.None).ConfigureAwait(false)).Kind, "alone on the listener");
            gate.Completed("alone");

            // Done for the one dropped report; what runs now is not looked at again until another is dropped.
            for (int i = 0; i < _Share; i++) await gate.DecideAsync(Request("later" + i), CancellationToken.None).ConfigureAwait(false);
            Check.Equal(GatewayDecisionKindEnum.Respond, (await gate.DecideAsync(Request("over"), CancellationToken.None).ConfigureAwait(false)).Kind, "over the share again");
            gate.Completed("over");
            for (int i = 0; i < _Share; i++) gate.Completed("later" + i);

            // Requests that the listener does not count are never taken for ended.
            for (int i = 0; i < _Share; i++) await gate.DecideAsync(Request("list" + i, "/"), CancellationToken.None).ConfigureAwait(false);
            dropped = 2;
            Check.Equal(GatewayDecisionKindEnum.Respond, (await gate.DecideAsync(Request("counted"), CancellationToken.None).ConfigureAwait(false)).Kind, "running GET / requests keep their slots");
            gate.Completed("counted");
            for (int i = 0; i < _Share; i++) gate.Completed("list" + i);
            for (int i = 0; i < _Share; i++) gate.Completed("lost" + i);
            gate.InFlight = null;
            await WholeShareAsync(gate, "lost reports").ConfigureAwait(false);
        }

        private static async Task RootRequestsAsync(CancellationToken ct)
        {
            foreach (string surface in new string[] { "S3", "REST", "MCP" })
            {
                await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
                {
                    h.Server.DataPlane!.Gate.SlotWait = TimeSpan.FromMilliseconds(100);
                    Tenant tenant = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                    CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                    Tenant other = await h.TenantAsync("tenant-b", ct).ConfigureAwait(false);
                    CredentialSecret stranger = await h.CredentialAsync(other.Id, "viewer@b.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                    await BigAsync(h, admin, ct).ConfigureAwait(false);
                    string root = surface == "S3" ? h.S3Url : surface == "REST" ? h.RestUrl : new Uri(h.McpUrl).GetLeftPart(UriPartial.Authority);
                    using (HttpClient client = new HttpClient())
                    using (HttpResponseMessage running = await HoldOpenAsync(h, surface, admin, client, ct).ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)running.StatusCode, surface + ": the running request");
                        for (int round = 0; round < 2; round++)
                        {
                            foreach (HttpMethod method in new HttpMethod[] { HttpMethod.Get, HttpMethod.Head })
                            {
                                foreach (CredentialSecret? who in new CredentialSecret?[] { null, stranger, admin })
                                {
                                    for (int i = 0; i < 5; i++) await RootAsync(client, method, root, surface, who, ct).ConfigureAwait(false);
                                    string probe = await ProbeAsync(h, surface, admin, ct).ConfigureAwait(false);
                                    Check.True(probe.StartsWith("429 ", StringComparison.Ordinal) || probe.StartsWith("503 SlowDown", StringComparison.Ordinal), surface + ", round " + round + ": after " + method + " / by " + (who == null ? "nobody" : who == admin ? "the tenant" : "another tenant") + " the running request still holds the tenant's slot: " + probe);
                                }
                            }

                            // The second round is after Switchboard dropped a report.
                            HookTelemetry.RecordCompletionDropped("request");
                        }
                    }
                }
            }
        }

        private static async Task ListBucketsLoopAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct, TestTargetEnum.Memory, 8).ConfigureAwait(false))
            {
                h.Server.DataPlane!.Gate.SlotWait = TimeSpan.FromMilliseconds(100);
                Tenant tenant = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                await BigAsync(h, admin, ct).ConfigureAwait(false);
                List<IDisposable> open = new List<IDisposable>();
                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    int running = 0;
                    try
                    {
                        // S3 and REST downloads in turn, each the only request of its listener when it starts.
                        for (int i = 0; i < 12; i++)
                        {
                            HttpClient client = new HttpClient();
                            open.Add(client);
                            HttpResponseMessage download = await HoldOpenAsync(h, i % 2 == 0 ? "S3" : "REST", admin, client, ct).ConfigureAwait(false);
                            open.Add(download);
                            if (download.IsSuccessStatusCode) running++;
                            for (int n = 0; n < 5; n++)
                            {
                                try
                                {
                                    await s3.ListBucketsAsync(ct).ConfigureAwait(false);
                                }
                                catch (AmazonS3Exception e) when (e.ErrorCode == "SlowDown")
                                {
                                }
                            }
                        }
                    }
                    finally
                    {
                        foreach (IDisposable item in open) item.Dispose();
                    }

                    Check.Equal(4, running, "downloads under way at once, with a share of 4");
                }
            }
        }

        private static async Task ListBucketsFloodAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct, TestTargetEnum.Memory, 256).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("victim", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@victim.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Tenant other = await h.TenantAsync("flood", ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(other.Id, "viewer@flood.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                using (AmazonS3Client s3 = h.S3Client(admin))
                using (AmazonS3Client loud = h.S3Client(viewer))
                {
                    long listed = 0;
                    List<Task> flood = new List<Task>();
                    for (int k = 0; k < 8; k++)
                    {
                        flood.Add(Task.Run(async () =>
                        {
                            while (!stop.IsCancellationRequested)
                            {
                                await loud.ListBucketsAsync(CancellationToken.None).ConfigureAwait(false);
                                Interlocked.Increment(ref listed);
                            }
                        }));
                    }

                    ConcurrentDictionary<string, int> answers = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
                    for (int i = 0; i < 60; i++)
                    {
                        string name = "bucket-" + i;
                        answers.AddOrUpdate("create " + await S3AnswerAsync(() => s3.PutBucketAsync(name, ct)).ConfigureAwait(false), 1, (_, n) => n + 1);
                        answers.AddOrUpdate("delete " + await S3AnswerAsync(() => s3.DeleteBucketAsync(name, ct)).ConfigureAwait(false), 1, (_, n) => n + 1);
                    }

                    await stop.CancelAsync().ConfigureAwait(false);
                    await Task.WhenAll(flood).ConfigureAwait(false);
                    List<string> seen = new List<string>();
                    foreach (KeyValuePair<string, int> answer in answers) seen.Add(answer.Key + " x" + answer.Value);
                    seen.Sort(StringComparer.Ordinal);
                    Check.Equal("create ok x60, delete ok x60", String.Join(", ", seen), "during " + listed + " ListBuckets requests of another tenant");
                }
            }
        }

        // Every way to write a path at each HTTP listener, one request at a time, so a counted request sees a count of 1.
        private static async Task CountedAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                DataPlaneGate gate = h.Server.DataPlane!.Gate;
                Func<string, int> inFlight = gate.InFlight!;
                ConcurrentQueue<string> wrong = new ConcurrentQueue<string>();
                int seen = 0;
                foreach (string key in new string[] { DataPlaneIds.S3Handler, DataPlaneIds.RestHandler, DataPlaneIds.McpHttpHandler })
                {
                    gate.Register(key, (context, token) =>
                    {
                        Interlocked.Increment(ref seen);
                        int count = inFlight(context.ListenerId ?? String.Empty);
                        if (DataPlaneGate.IsCounted(context.Method, context.Path) && count != 1) wrong.Enqueue(key + " " + context.Method + " '" + context.Path + "': " + count);
                        return Task.FromResult(GatewayDecision.Respond(200, "text/plain", "ok"));
                    });
                }

                foreach (string url in new string[] { h.S3Url, h.RestUrl, h.McpUrl })
                {
                    Uri target = new Uri(url);
                    foreach (string method in new string[] { "GET", "HEAD", "POST", "PUT", "DELETE", "PATCH", "OPTIONS", "get" })
                    {
                        foreach (string path in new string[] { "/", "/?a=b", "//", "///", "/.", "/..", "/%2F", "/%20", "?a", "*", "/A", "/favicon.ico", "/mcp", "/mcp/", "/v1.0/containers/", "/v1.0/api/health", "/_sb/live", "http://" + target.Authority, "http://" + target.Authority + "/", "http://" + target.Authority + "//x" })
                        {
                            await RawAsync(target, method, path, ct).ConfigureAwait(false);

                            // The listener is done with a request a moment after its connection closed.
                            Check.True(await TestWait.UntilAsync(() => Task.FromResult(inFlight(DataPlaneIds.S3Listener) + inFlight(DataPlaneIds.RestListener) + inFlight(DataPlaneIds.McpHttpListener) == 0), ct).ConfigureAwait(false), "the request ended: " + method + " " + path);
                        }
                    }
                }

                Check.True(seen > 200, "requests that reached the hook: " + seen);
                Check.Equal(0, wrong.Count, "requests that a listener does not count: " + String.Join("; ", wrong));
                Check.False(DataPlaneGate.IsCounted("GET", "/") || DataPlaneGate.IsCounted("HEAD", "/") || DataPlaneGate.IsCounted("GET", null) || DataPlaneGate.IsCounted("GET", "//"), "the root is not");
                Check.True(DataPlaneGate.IsCounted("POST", "/") && DataPlaneGate.IsCounted("GET", "/a"), "others are");
            }
        }

        // Switchboard takes an upload whose client left for a failure of the node when the read of the body fails before it
        // sees that the client is gone, so this only sometimes happens, and the uploads are many.
        private static async Task AbortedUploadsAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions { NodeCount = 1, Websockets = false, McpTcp = false };
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("attacker", ct).ConfigureAwait(false);
                CredentialSecret attacker = await h.CredentialAsync(tenant.Id, "a@attacker.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Tenant other = await h.TenantAsync("victim", ct).ConfigureAwait(false);
                CredentialSecret victim = await h.CredentialAsync(other.Id, "b@victim.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                foreach (CredentialSecret who in new CredentialSecret[] { attacker, victim }) Check.Equal(201, (await h.RestAsync(HttpMethod.Put, "/v1.0/containers", WardenHarness.Headers(who), "{\"Name\":\"box\"}", ct).ConfigureAwait(false)).Status, "create box");
                Uri target = new Uri(h.RestUrl);
                StringBuilder head = new StringBuilder("PUT /v1.0/containers/box/object?key=cut HTTP/1.1\r\nHost: " + target.Authority + "\r\nContent-Length: 1000000\r\n");
                foreach (KeyValuePair<string, string> header in WardenHarness.Headers(attacker)) head.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
                byte[] start = Encoding.ASCII.GetBytes(head.Append("\r\n").ToString());
                Dictionary<string, int> answers = new Dictionary<string, int>(StringComparer.Ordinal);
                long cut = 0;
                using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                using (AmazonS3Client s3 = h.S3Client(victim))
                {
                    List<Task> uploads = new List<Task>();
                    for (int k = 0; k < 16; k++)
                    {
                        uploads.Add(Task.Run(async () =>
                        {
                            while (!stop.IsCancellationRequested)
                            {
                                try
                                {
                                    using (TcpClient tcp = new TcpClient())
                                    {
                                        await tcp.ConnectAsync(target.Host, target.Port, CancellationToken.None).ConfigureAwait(false);
                                        NetworkStream stream = tcp.GetStream();
                                        await stream.WriteAsync(start, CancellationToken.None).ConfigureAwait(false);
                                        await stream.WriteAsync(new byte[50000], CancellationToken.None).ConfigureAwait(false);
                                        await Task.Delay(10, CancellationToken.None).ConfigureAwait(false);
                                    }

                                    Interlocked.Increment(ref cut);
                                }
                                catch (Exception e) when (e is IOException || e is SocketException)
                                {
                                    // Answered and closed before the upload was cut.
                                }
                            }
                        }));
                    }

                    while (Interlocked.Read(ref cut) < 1500)
                    {
                        ct.ThrowIfCancellationRequested();
                        Add(answers, "REST " + (await h.RestAsync(HttpMethod.Get, "/v1.0/containers/box/object?key=none", WardenHarness.Headers(victim), null, ct).ConfigureAwait(false)).Status);
                        Add(answers, "S3 " + await S3AnswerAsync(() => s3.GetObjectAsync("box", "none", ct)).ConfigureAwait(false));
                        Add(answers, "MCP " + (await h.Mcp(WardenHarness.Headers(victim)).InitializeAsync(ct).ConfigureAwait(false)).Status);
                        Add(answers, "RESP " + await RespAnswerAsync(h, victim, ct).ConfigureAwait(false));
                    }

                    await stop.CancelAsync().ConfigureAwait(false);
                    await Task.WhenAll(uploads).ConfigureAwait(false);
                }

                List<string> seen = new List<string>(answers.Keys);
                seen.Sort(StringComparer.Ordinal);
                Check.Equal("MCP 200, RESP ok, REST 404, S3 404 NoSuchKey", String.Join(", ", seen), "the other tenant's answers during " + cut + " cut uploads");
                foreach (OriginServer origin in SwitchboardSettingsBuilder.Configuration(h.Settings).Origins) Check.Equal(0, origin.MaxFailures, origin.Identifier + ": no ejection after failed requests");
            }
        }

        private static void Add(Dictionary<string, int> counts, string key)
        {
            counts[key] = counts.TryGetValue(key, out int count) ? count + 1 : 1;
        }

        // A new session, which needs a connection to the node.
        private static async Task<string> RespAnswerAsync(WardenHarness h, CredentialSecret who, CancellationToken ct)
        {
            try
            {
                using (RespPushClient client = await h.RespAsync(ct).ConfigureAwait(false))
                {
                    string signedIn = await client.CommandAsync("AUTH", who.Credential.AccessKey, who.SecretKey).ConfigureAwait(false);
                    string exists = await client.CommandAsync("EXISTS", "none").ConfigureAwait(false);
                    return signedIn.StartsWith("+OK", StringComparison.Ordinal) && !exists.StartsWith('-') ? "ok" : signedIn.Trim() + " " + exists.Trim();
                }
            }
            catch (Exception e) when (e is IOException || e is SocketException)
            {
                return "closed";
            }
        }

        private static async Task HadSlotAsync()
        {
            DataPlaneGate gate = Gate();
            foreach (string id in new string[] { "first", "second" })
            {
                gate.Register(DataPlaneIds.RestHandler, async (context, token) =>
                {
                    Check.True(await gate.TakeSlotAsync(context, "tenant", token).ConfigureAwait(false), "before the change");
                    gate.Completed(context.RequestId);
                    for (int i = 0; i < _Share; i++) gate.Slots!.Begin(id + i, "rest");
                    for (int i = 0; i < _Share; i++) Check.True(await gate.Slots!.EnterAsync("tenant", id + i, TimeSpan.Zero, token).ConfigureAwait(false), "taken by others");
                    Check.True(await gate.TakeSlotAsync(context, "tenant", token).ConfigureAwait(false), "after the change");
                    return Forward();
                });
                Check.Equal(GatewayDecisionKindEnum.Continue, (await gate.DecideAsync(Request(id), CancellationToken.None).ConfigureAwait(false)).Kind, "the gate does not refuse it");
                for (int i = 0; i < _Share; i++) gate.Completed(id + i);
            }

            await WholeShareAsync(gate, "had a slot").ConfigureAwait(false);
        }

        private static async Task BigAsync(WardenHarness h, CredentialSecret admin, CancellationToken ct)
        {
            Dictionary<string, string> headers = WardenHarness.Headers(admin);
            Check.Equal(201, (await h.RestAsync(HttpMethod.Put, "/v1.0/containers", headers, "{\"Name\":\"box\"}", ct).ConfigureAwait(false)).Status, "create box");
            WardenRestReply stored = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/box/object?key=big", headers, new ByteArrayContent(new byte[64 * 1024 * 1024]), ct).ConfigureAwait(false);
            Check.True(stored.Status >= 200 && stored.Status < 300, "write 64 MiB: " + stored.Status);
        }

        // A request that stays under way: a download that nobody reads, or an MCP event stream.
        private static async Task<HttpResponseMessage> HoldOpenAsync(WardenHarness h, string surface, CredentialSecret admin, HttpClient client, CancellationToken ct)
        {
            if (surface == "S3")
            {
                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    string url = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = "box", Key = "big", Expires = DateTime.UtcNow.AddMinutes(10), Protocol = Protocol.HTTP }).ConfigureAwait(false);
                    return await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                }
            }

            Dictionary<string, string> headers = WardenHarness.Headers(admin);
            string target = h.RestUrl + "/v1.0/containers/box/object?key=big";
            if (surface == "MCP")
            {
                WardenMcpHttpClient mcp = h.Mcp(headers);
                await mcp.InitializeAsync(ct).ConfigureAwait(false);
                headers = new Dictionary<string, string>(headers) { ["Accept"] = "text/event-stream", ["MCP-Session-Id"] = mcp.Session! };
                target = h.McpUrl;
            }

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, target))
            {
                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            }
        }

        private static async Task RootAsync(HttpClient client, HttpMethod method, string root, string surface, CredentialSecret? who, CancellationToken ct)
        {
            Uri target = new Uri(root.TrimEnd('/') + "/");
            Dictionary<string, string> headers = new Dictionary<string, string>();
            if (who != null && surface != "S3") headers = WardenHarness.Headers(who);
            if (who != null && surface == "S3") headers = S3RawSigner.SignHeaders(method.Method, target, S3RawSigner.EmptySha256, null, who.Credential.AccessKey, who.SecretKey, WardenHarness.S3Region, DateTime.UtcNow);
            using (HttpRequestMessage request = new HttpRequestMessage(method, target))
            {
                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                using (HttpResponseMessage answer = await client.SendAsync(request, ct).ConfigureAwait(false)) await answer.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            }
        }

        // Another request of the tenant on the same listener.
        private static async Task<string> ProbeAsync(WardenHarness h, string surface, CredentialSecret admin, CancellationToken ct)
        {
            if (surface == "S3")
            {
                using (AmazonS3Client s3 = h.S3Client(admin)) return await S3AnswerAsync(() => s3.GetObjectAsync("box", "none", ct)).ConfigureAwait(false);
            }

            Dictionary<string, string> headers = WardenHarness.Headers(admin);
            if (surface == "REST") return (await h.RestAsync(HttpMethod.Get, "/v1.0/containers/box/object?key=none", headers, null, ct).ConfigureAwait(false)).ToString();
            using (StringContent content = new StringContent(Call(1, "pepperx_object_read", "{\"container\":\"box\",\"key\":\"none\"}"), Encoding.UTF8, "application/json"))
            {
                return (await h.HttpAsync(HttpMethod.Post, h.McpUrl, headers, content, ct).ConfigureAwait(false)).ToString();
            }
        }

        private static async Task<string> S3AnswerAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                return "ok";
            }
            catch (AmazonS3Exception e)
            {
                return (int)e.StatusCode + " " + e.ErrorCode;
            }
        }

        private static async Task RawAsync(Uri target, string method, string path, CancellationToken ct)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (TcpClient tcp = new TcpClient())
            {
                limit.CancelAfter(TimeSpan.FromSeconds(20));
                await tcp.ConnectAsync(target.Host, target.Port, limit.Token).ConfigureAwait(false);
                NetworkStream stream = tcp.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes(method + " " + path + " HTTP/1.1\r\nHost: " + target.Authority + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), limit.Token).ConfigureAwait(false);

                // Read to the end: the connection closes after the answer.
                byte[] buffer = new byte[4096];
                try
                {
                    while (await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false) > 0)
                    {
                    }
                }
                catch (IOException)
                {
                    // Refused by the web server with a reset.
                }
            }
        }

        private static async Task S3RefusalAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                using (AmazonS3Client s3 = h.S3Client(admin))
                {
                    await s3.PutBucketAsync("gone", ct).ConfigureAwait(false);
                    await HoldAsync(h, tenant.Id, ct).ConfigureAwait(false);
                    await SlowDownAsync(() => s3.DeleteBucketAsync("gone", ct), "DeleteBucket").ConfigureAwait(false);
                    await SlowDownAsync(() => s3.PutBucketAsync("fresh", ct), "CreateBucket").ConfigureAwait(false);
                    await SlowDownAsync(() => s3.GetObjectAsync("gone", "k", ct), "GetObject").ConfigureAwait(false);
                    string url = await s3.GetPreSignedURLAsync(new GetPreSignedUrlRequest { BucketName = "gone", Key = "k", Expires = DateTime.UtcNow.AddMinutes(5), Protocol = Protocol.HTTP }).ConfigureAwait(false);
                    using (HttpResponseMessage raw = await h.Http.GetAsync(url, ct).ConfigureAwait(false))
                    {
                        string body = await raw.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        Check.Equal(503, (int)raw.StatusCode, "status: " + body);
                        Check.Equal("application/xml", raw.Content.Headers.ContentType?.MediaType, "content type");
                        Check.Equal("1", raw.Headers.RetryAfter?.ToString(), "Retry-After");
                        Check.True(body.Contains("<Code>SlowDown</Code>", StringComparison.Ordinal), body);
                    }

                    h.Server.DataPlane!.Gate.Completed("held");
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = "gone", Key = "k", ContentBody = "v" }, ct).ConfigureAwait(false);
                    await s3.PutBucketAsync("fresh", ct).ConfigureAwait(false);
                    await s3.DeleteBucketAsync("fresh", ct).ConfigureAwait(false);
                }
            }
        }

        private static async Task RestAndMcpRefusalAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> headers = WardenHarness.Headers(admin);
                Check.Equal(201, (await h.RestAsync(HttpMethod.Put, "/v1.0/containers", headers, "{\"Name\":\"box\"}", ct).ConfigureAwait(false)).Status, "create box");
                await HoldAsync(h, tenant.Id, ct).ConfigureAwait(false);
                string set = "{\"Command\":\"SET\",\"Arguments\":[\"k\",\"v\"]}";
                Check.Equal(429, (await h.RestAsync(HttpMethod.Post, "/v1.0/containers/fromrest/command", headers, set, ct).ConfigureAwait(false)).Status, "REST command that creates its container");
                string[] calls = new string[]
                {
                    Call(1, "pepperx_command", "{\"container\":\"frommcp\",\"command\":\"SET\",\"arguments\":[\"k\",\"v\"]}"),
                    "[" + Call(1, "pepperx_container_create", "{\"name\":\"frombatch\"}") + "," + Call(2, "pepperx_object_read", "{\"container\":\"box\",\"key\":\"k\"}") + "]",
                    "[" + Call(1, "pepperx_container_delete", "{\"container\":\"box\",\"force\":true}") + "," + Call(2, "pepperx_container_list", "{}") + "," + Call(3, "pepperx_command", "{\"container\":\"box\",\"command\":\"GET\",\"arguments\":[\"k\"]}") + "]",
                    Call(1, "pepperx_object_delete", "{\"container\":\"box\",\"key\":\"k\",\"versionId\":\"v1\"}")
                };

                foreach (string call in calls)
                {
                    using (StringContent content = new StringContent(call, Encoding.UTF8, "application/json"))
                    {
                        WardenRestReply reply = await h.HttpAsync(HttpMethod.Post, h.McpUrl, headers, content, ct).ConfigureAwait(false);
                        Check.Equal(429, reply.Status, call + ": " + reply);
                    }
                }

                h.Server.DataPlane!.Gate.Completed("held");
                foreach (string name in new string[] { "fromrest", "frommcp", "frombatch" })
                {
                    Check.Equal(404, (await h.RestAsync(HttpMethod.Head, "/v1.0/containers/" + name, headers, null, ct).ConfigureAwait(false)).Status, name + " was not created");
                }

                Check.Equal(200, (await h.RestAsync(HttpMethod.Head, "/v1.0/containers/box", headers, null, ct).ConfigureAwait(false)).Status, "box was not deleted");
                AuditFilter deletes = new AuditFilter();
                deletes.EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.ObjectVersionDeleted };
                Check.Equal(0, (await h.Server.Audit!.EnumerateSystemAsync(deletes, new EnumerationQuery(), ct).ConfigureAwait(false)).Objects.Count, "version deletes audited");
                Check.Equal(200, (await h.RestAsync(HttpMethod.Post, "/v1.0/containers/fromrest/command", headers, set, ct).ConfigureAwait(false)).Status, "the same command later");
            }
        }

        private static async Task RestoreRefusalAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct, TestTargetEnum.Durable).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@a.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
                Dictionary<string, string> headers = WardenHarness.Headers(admin);
                Check.Equal(201, (await h.RestAsync(HttpMethod.Put, "/v1.0/containers", headers, "{\"Name\":\"box\"}", ct).ConfigureAwait(false)).Status, "create box");
                WardenRestReply made = await h.RestAsync(HttpMethod.Post, "/v1.0/backups", headers, "{\"Name\":\"nightly\",\"Container\":\"box\"}", ct).ConfigureAwait(false);
                Check.True(made.Status >= 200 && made.Status < 300, "backup: " + made);
                string id = made.Json().RootElement.GetProperty("Id").GetString()!;
                await HoldAsync(h, tenant.Id, ct).ConfigureAwait(false);
                string restore = "{\"TargetContainer\":\"fromrest\"}";
                Check.Equal(429, (await h.RestAsync(HttpMethod.Post, "/v1.0/backups/" + id + "/restore", headers, restore, ct).ConfigureAwait(false)).Status, "REST restore over the share");
                string call = Call(1, "pepperx_backup_restore", "{\"backupId\":\"" + id + "\",\"targetContainer\":\"frommcp\"}");
                using (StringContent content = new StringContent(call, Encoding.UTF8, "application/json"))
                {
                    WardenRestReply reply = await h.HttpAsync(HttpMethod.Post, h.McpUrl, headers, content, ct).ConfigureAwait(false);
                    Check.Equal(429, reply.Status, "MCP restore over the share: " + reply);
                }

                h.Server.DataPlane!.Gate.Completed("held");
                foreach (string name in new string[] { "fromrest", "frommcp" })
                {
                    Check.Equal(404, (await h.RestAsync(HttpMethod.Head, "/v1.0/containers/" + name, headers, null, ct).ConfigureAwait(false)).Status, name + " was not created");
                }

                WardenRestReply later = await h.RestAsync(HttpMethod.Post, "/v1.0/backups/" + id + "/restore", headers, restore, ct).ConfigureAwait(false);
                Check.True(later.Status >= 200 && later.Status < 300, "the same restore later: " + later);
                Check.Equal(200, (await h.RestAsync(HttpMethod.Head, "/v1.0/containers/fromrest", headers, null, ct).ConfigureAwait(false)).Status, "then its container exists");
            }
        }

        private static async Task VisibleAsync()
        {
            // Other tests hold slots too, so the number is compared only after this test's large, even changes.
            using (WardenMetricCapture metrics = new WardenMetricCapture())
            {
                TenantSlots slots = new TenantSlots(5000);
                for (int i = 0; i < 5000; i++)
                {
                    slots.Begin("r" + i, "rest");
                    Check.True(await slots.EnterAsync("tenant", "r" + i, TimeSpan.Zero, CancellationToken.None).ConfigureAwait(false), "slot " + i);
                }

                long held = metrics.Sum(WardenTelemetry.TenantSlotsHeld);
                Check.True(held >= 4500 && held <= 5500, "held: " + held);
                for (int i = 0; i < 5000; i++)
                {
                    slots.Exit("r" + i);
                    slots.Exit("r" + i);
                }

                held = metrics.Sum(WardenTelemetry.TenantSlotsHeld);
                Check.True(held >= -500 && held <= 500, "held afterwards: " + held);
            }

            ConcurrentQueue<string> lines = new ConcurrentQueue<string>();
            using (DroppedReportWatch watch = new DroppedReportWatch(line => lines.Enqueue(line), TimeSpan.FromMinutes(10)))
            {
                HookTelemetry.RecordCompletionDropped("tcp_session");
                for (int i = 0; i < 3; i++) HookTelemetry.RecordCompletionDropped("request");
                Check.Equal(0, lines.Count, "collected first");
            }

            Check.Equal(1, lines.Count, "one warning");
            Check.True(lines.TryPeek(out string? warning) && warning.Contains("dropped the reports of 3 finished requests", StringComparison.Ordinal), warning ?? "none");
            using (DroppedReportWatch watch = new DroppedReportWatch(line => lines.Enqueue(line), TimeSpan.FromMilliseconds(50)))
            {
                HookTelemetry.RecordCompletionDropped("request");
                await TestWait.UntilAsync(() => lines.Count == 2, CancellationToken.None, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            }

            Check.Equal(2, lines.Count, "a warning while it runs");
        }

        private static string Call(int id, string tool, string arguments)
        {
            return "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + arguments + "}}";
        }

        private static async Task SlowDownAsync(Func<Task> action, string label)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (AmazonS3Exception e)
            {
                Check.Equal("503 SlowDown", (int)e.StatusCode + " " + e.ErrorCode, label);
                return;
            }

            throw new InvalidOperationException(label + " was not refused");
        }

        private static Task<WardenHarness> StartAsync(CancellationToken ct, TestTargetEnum nodes = TestTargetEnum.Memory, int requests = 2)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.NodeTarget = nodes;
            options.Websockets = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = s => s.Backend.MaxParallelRequests = requests;
            return WardenHarness.StartAsync(options, ct);
        }

        // Takes the tenant's only slot, until the gate is told that "held" has ended.
        private static async Task HoldAsync(WardenHarness h, string tenantId, CancellationToken ct)
        {
            DataPlaneGate gate = h.Server.DataPlane!.Gate;
            gate.InFlight = null;
            gate.SlotWait = TimeSpan.FromMilliseconds(100);
            gate.Slots!.Begin("held", DataPlaneIds.RestListener);
            Check.True(await gate.Slots.EnterAsync(tenantId, "held", TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "the slot is taken");
        }

        private static DataPlaneGate Gate()
        {
            DataPlaneGate gate = new DataPlaneGate(null);
            gate.Slots = new TenantSlots(_Share);
            gate.SlotWait = TimeSpan.FromMilliseconds(50);
            return gate;
        }

        private static GatewayDecisionContext Request(string id, string path = "/v1.0/containers/box/object")
        {
            return new GatewayDecisionContext { RequestId = id, HandlerKey = DataPlaneIds.RestHandler, ListenerId = "rest", Method = "GET", Path = path };
        }

        private static GatewayDecision Forward()
        {
            GatewayDecision decision = GatewayDecision.Continue();
            decision.Identity = "tenant/user";
            return decision;
        }

        private static async Task WholeShareAsync(DataPlaneGate gate, string order)
        {
            gate.SlotWait = TimeSpan.FromMilliseconds(50);
            gate.Register(DataPlaneIds.RestHandler, (context, token) => Task.FromResult(Forward()));
            int free = 0;
            while (free <= _Share && (await gate.DecideAsync(Request("probe" + free), CancellationToken.None).ConfigureAwait(false)).Kind == GatewayDecisionKindEnum.Continue) free++;
            Check.Equal(_Share, free, "requests the tenant may have under way afterwards: " + order);
        }
    }
}
