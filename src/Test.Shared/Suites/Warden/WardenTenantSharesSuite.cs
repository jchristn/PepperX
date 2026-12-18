namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net.Http;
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
            gate.InFlight = listener => listener == "rest" ? serving : 1;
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
            Check.Equal(GatewayDecisionKindEnum.Continue, (await gate.DecideAsync(Request("alone"), CancellationToken.None).ConfigureAwait(false)).Kind, "alone on the listener");
            gate.Completed("alone");
            for (int i = 0; i < _Share; i++) gate.Completed("lost" + i);
            gate.InFlight = null;
            await WholeShareAsync(gate, "lost reports").ConfigureAwait(false);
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

        private static Task<WardenHarness> StartAsync(CancellationToken ct, TestTargetEnum nodes = TestTargetEnum.Memory)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.NodeTarget = nodes;
            options.Websockets = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = s => s.Backend.MaxParallelRequests = 2;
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

        private static GatewayDecisionContext Request(string id)
        {
            return new GatewayDecisionContext { RequestId = id, HandlerKey = DataPlaneIds.RestHandler, ListenerId = "rest", Path = "/v1.0/containers/box/object" };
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
