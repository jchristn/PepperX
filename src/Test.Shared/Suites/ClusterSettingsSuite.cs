namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Settings;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// Settings with one value for the whole cluster: set on one controller, used by all of them and by the storage nodes.
    /// </summary>
    public static class ClusterSettingsSuite
    {
        private const string _Suite = "ClusterSettings";
        private const string _Path = "/v1.0/admin/settings";
        private const string _ForAll = _Path + "?scope=cluster";
        private const string _Cluster = _Path + "/cluster";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(_Suite, "Settings of the whole cluster", new List<TestCaseDescriptor>
            {
                Case("Spread", "A change on one controller is used by every controller, and by one that starts later", SpreadAsync),
                Case("Conflicts", "One controller cannot change such a setting by PUT, settings file, or CONFIG SET, until it is released", ConflictsAsync),
                Case("Invalid", "What cannot be set for the cluster is refused and changes nothing", InvalidAsync),
                Case("DoesNotFit", "A controller whose own settings do not fit says so, keeps them, and follows once they fit", DoesNotFitAsync),
                Case("Concurrent", "Changes of different settings on two controllers at the same time are both kept", ConcurrentAsync),
                Case("Offline", "A controller that stopped is Offline, and gets the settings when it starts again", OfflineAsync),
                new TestCaseDescriptor(_Suite, "StorageNodes", "Separate storage nodes get the interval and the speed of scrubbing, also after they start again", StorageNodesAsync, skipReason: Skip()),
                new TestCaseDescriptor(_Suite, "Memory", "Memory mode refuses settings of a cluster and takes its own", MemoryAsync)
            });
        }

        private static string? Skip()
        {
            return PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
        }

        private static TestCaseDescriptor Case(string id, string name, Func<RestTestServer, RestTestServer, CancellationToken, Task> run)
        {
            return new TestCaseDescriptor(_Suite, id, name, async (CancellationToken ct) =>
            {
                using (StorageNodeHarness storage = await StorageNodeHarness.StartAsync("Http", ct).ConfigureAwait(false))
                await using (RestTestServer first = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, false, false, settings =>
                {
                    settings.Cluster.NodeId = "node_first";
                    settings.Storage.Distributed.ClusterKey = StorageNodeHarness.ClusterKey;
                    settings.Storage.Distributed.Seeds = new List<string> { "http://127.0.0.1:" + storage.Settings.Rest.Port };
                }, ct).ConfigureAwait(false))
                await using (RestTestServer second = await JoinAsync(first, settings => settings.Cluster.NodeId = "node_second", ct).ConfigureAwait(false))
                    await run(first, second, ct).ConfigureAwait(false);
            }, skipReason: Skip());
        }

        private static Task<RestTestServer> JoinAsync(RestTestServer first, Action<PepperXSettings> configure, CancellationToken ct)
        {
            return RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, false, false, settings =>
            {
                settings.Database = first.Settings!.Database;
                settings.Storage.Distributed.ClusterKey = first.Settings.Storage.Distributed.ClusterKey;
                settings.Storage.Distributed.Seeds = first.Settings.Storage.Distributed.Seeds;
                configure(settings);
            }, ct);
        }

        private static async Task SpreadAsync(RestTestServer first, RestTestServer second, CancellationToken ct)
        {
            JsonElement before = await SendAsync(first, "GET", _Cluster, null, 200, ct).ConfigureAwait(false);
            Check.Equal("0", Text(before, "Revision"), "revision before any change");
            Check.Equal(2, before.GetProperty("Controllers").GetArrayLength(), "controllers");

            JsonElement answer = await SendAsync(first, "PUT", _ForAll, new { DistributedRepairConcurrency = 9, RespNotifyKeyspaceEvents = "KEA", RequestHistoryRetentionDays = 11, LogMinimumSeverity = "Warn" }, 200, ct).ConfigureAwait(false);
            JsonElement cluster = answer.GetProperty("Cluster");
            Check.Equal("1", Text(cluster, "Revision"), "revision");
            foreach (JsonElement controller in cluster.GetProperty("Controllers").EnumerateArray())
            {
                Check.Equal("Applied", Text(controller, "State"), "state of " + controller);
                Check.Equal("[\"RequestHistory.RetentionDays\"]", Text(controller, "RestartRequired"), "what waits for a restart");
            }
            Check.Equal("9", Text(cluster.GetProperty("Settings"), "DistributedRepairConcurrency"), "value of the cluster");
            Holds("Storage.Distributed.RepairConcurrency", Text(answer, "AppliedLive"), "applied live");
            Holds("RequestHistory.RetentionDays", Text(answer, "RestartRequired"), "for the next start");
            foreach (RestTestServer server in new RestTestServer[] { first, second })
            {
                Check.Equal(9, server.Settings!.Storage.Distributed.RepairConcurrency, "used setting");
                Check.Equal("AKE", server.Settings.Resp.NotifyKeyspaceEvents, "used flags");
                JsonElement shown = await SendAsync(server, "GET", _Path, null, 200, ct).ConfigureAwait(false);
                Check.Equal("[\"DistributedRepairConcurrency\",\"LogMinimumSeverity\",\"RequestHistoryRetentionDays\",\"RespNotifyKeyspaceEvents\"]", Text(shown, "SetForCluster"), "names shown");
            }

            await using (RestTestServer third = await JoinAsync(first, settings =>
            {
                settings.Cluster.NodeId = "node_third";
                settings.Storage.Distributed.RepairConcurrency = 2;
            }, ct).ConfigureAwait(false))
            {
                Check.Equal(9, third.Settings!.Storage.Distributed.RepairConcurrency, "the value of the cluster goes before its own");
                Check.Equal(11, third.Settings.RequestHistory.RetentionDays, "also for one that only a start can change");
                JsonElement state = await SendAsync(third, "GET", _Cluster, null, 200, ct).ConfigureAwait(false);
                JsonElement self = state.GetProperty("Controllers").EnumerateArray().Single(controller => Text(controller, "NodeId") == third.Settings!.Cluster.NodeId);
                Check.Equal("Applied", Text(self, "State"), "state of the new one");
                Check.Equal("[]", Text(self, "RestartRequired"), "nothing waits on the new one");
            }

            answer = await SendAsync(second, "PUT", _ForAll, new { DistributedRepairConcurrency = 5 }, 200, ct).ConfigureAwait(false);
            Check.Equal(5, first.Settings!.Storage.Distributed.RepairConcurrency, "changed from the other controller");
            Check.Equal(second.Settings!.Cluster.NodeId, Text(answer.GetProperty("Cluster"), "UpdatedBy"), "who changed it");
            Check.Equal("KEA", Text(answer.GetProperty("Cluster").GetProperty("Settings"), "RespNotifyKeyspaceEvents"), "the others stay");
        }

        private static async Task ConflictsAsync(RestTestServer first, RestTestServer second, CancellationToken ct)
        {
            await SendAsync(first, "PUT", _ForAll, new { DistributedRepairConcurrency = 9, RespNotifyKeyspaceEvents = "KEA", S3BaseDomains = new string[] { "S3.Example.com" } }, 200, ct).ConfigureAwait(false);
            await RefusedAsync(second, "PUT", _Path, new { DistributedRepairConcurrency = 3, DistributedHedgeAfterMs = 50 }, 409, "Conflict",
                "DistributedRepairConcurrency is set for the whole cluster. Change it for every controller with PUT /v1.0/admin/settings?scope=cluster, or first release it with DELETE /v1.0/admin/settings/cluster/DistributedRepairConcurrency.", ct).ConfigureAwait(false);
            Check.Equal(0, second.Settings!.Storage.Distributed.HedgeAfterMs, "nothing of a refused change is used");
            await RefusedAsync(second, "PUT", _Path, new { DistributedRepairConcurrency = 3, RespNotifyKeyspaceEvents = "" }, 409, "Conflict", "DistributedRepairConcurrency, RespNotifyKeyspaceEvents are set", ct).ConfigureAwait(false);

            // What GET answers can be sent back, with the values of the cluster in it, and a setting that is not set for the cluster.
            JsonObject shown = JsonNode.Parse((await SendAsync(second, "GET", _Path, null, 200, ct).ConfigureAwait(false)).GetRawText())!.AsObject();
            shown["DistributedHedgeAfterMs"] = 50;
            shown["DistributedRepairConcurrency"] = 9;
            shown["S3BaseDomains"] = new JsonArray("s3.example.COM");
            await SendAsync(second, "PUT", _Path, shown, 200, ct).ConfigureAwait(false);
            Check.Equal(50, second.Settings.Storage.Distributed.HedgeAfterMs, "its own setting");
            Check.Equal(0, first.Settings!.Storage.Distributed.HedgeAfterMs, "which is not that of the other");

            JsonObject file = JsonNode.Parse(JsonSerializer.Serialize(second.Settings))!.AsObject();
            file["Storage"]!["Distributed"]!["RepairConcurrency"] = 3;
            await RefusedAsync(second, "PUT", _Path + "/raw", file, 409, "Conflict", "DistributedRepairConcurrency is set", ct).ConfigureAwait(false);

            using (RespPushClient redis = await RespPushClient.ConnectAsync(second.RespPort, ct).ConfigureAwait(false))
            {
                string refused = await redis.CommandAsync("CONFIG", "SET", "notify-keyspace-events", "Kg").ConfigureAwait(false);
                Holds("set for the whole cluster", refused, "CONFIG SET");
                Holds("OK", await redis.CommandAsync("CONFIG", "SET", "notify-keyspace-events", "KEA").ConfigureAwait(false), "CONFIG SET to the value that it has");
                Holds("OK", await redis.CommandAsync("CONFIG", "SET", "stream-node-max-entries", "50").ConfigureAwait(false), "CONFIG SET of another setting");
            }

            JsonElement left = await SendAsync(first, "DELETE", _Cluster + "/DistributedRepairConcurrency", null, 200, ct).ConfigureAwait(false);
            Check.False(left.GetProperty("Settings").TryGetProperty("DistributedRepairConcurrency", out _), "released");
            Check.Equal(9, second.Settings.Storage.Distributed.RepairConcurrency, "a released setting keeps its value");
            await SendAsync(second, "PUT", _Path, new { DistributedRepairConcurrency = 3 }, 200, ct).ConfigureAwait(false);
            Check.Equal(3, second.Settings.Storage.Distributed.RepairConcurrency, "its own again");
            Check.Equal(9, first.Settings.Storage.Distributed.RepairConcurrency, "the other keeps its own");
            await RefusedAsync(first, "DELETE", _Cluster + "/DistributedRepairConcurrency", null, 404, "NotFound", "is not set for the whole cluster", ct).ConfigureAwait(false);
        }

        private static async Task InvalidAsync(RestTestServer first, RestTestServer second, CancellationToken ct)
        {
            await RefusedAsync(first, "PUT", _ForAll, new { DistributedRepairConcurrency = 0, DistributedHedgeAfterMs = 50 }, 400, "BadRequest", "DistributedRepairConcurrency", ct).ConfigureAwait(false);
            await RefusedAsync(first, "PUT", _ForAll, new { DistributedRepairConcurency = 2 }, 400, "BadRequest", "unknown setting", ct).ConfigureAwait(false);
            await RefusedAsync(first, "PUT", _ForAll, new { Mode = "Memory" }, 400, "BadRequest", "without scope=cluster", ct).ConfigureAwait(false);
            await RefusedAsync(first, "PUT", _ForAll, new { LogMinimumSeverity = "Loud" }, 400, "BadRequest", "LogMinimumSeverity: 'Loud' is not valid; use Debug, Info", ct).ConfigureAwait(false);
            await RefusedAsync(first, "PUT", _Path + "?scope=everyone", new { DistributedHedgeAfterMs = 50 }, 400, "BadRequest", "scope must be controller", ct).ConfigureAwait(false);
            JsonElement answer = await SendAsync(first, "PUT", _ForAll, new { }, 200, ct).ConfigureAwait(false);
            Check.Equal("0", Text(answer.GetProperty("Cluster"), "Revision"), "nothing was set");
            Check.Equal(0, second.Settings!.Storage.Distributed.HedgeAfterMs, "nor used");

            // Valid by itself, but not together with what the cluster has.
            await SendAsync(first, "PUT", _ForAll, new { DistributedStorageNodeSuspectAfterSeconds = 40 }, 200, ct).ConfigureAwait(false);
            await RefusedAsync(second, "PUT", _ForAll, new { DistributedStorageNodeDownAfterSeconds = 30 }, 400, "BadRequest", "must be Down later", ct).ConfigureAwait(false);
        }

        private static async Task DoesNotFitAsync(RestTestServer first, RestTestServer second, CancellationToken ct)
        {
            await SendAsync(second, "PUT", _Path, new { DistributedStorageNodeSuspectAfterSeconds = 300, DistributedStorageNodeDownAfterSeconds = 400 }, 200, ct).ConfigureAwait(false);
            JsonElement answer = await SendAsync(first, "PUT", _ForAll, new { DistributedStorageNodeDownAfterSeconds = 120, DistributedHedgeAfterMs = 70 }, 200, ct).ConfigureAwait(false);
            JsonElement state = ControllerOf(answer.GetProperty("Cluster"), second);
            Check.Equal("Failed", Text(state, "State"), "state of the one that they do not fit");
            Holds("must be Down later", Text(state, "Error"), "its reason");
            Check.Equal("Applied", Text(ControllerOf(answer.GetProperty("Cluster"), first), "State"), "state of the other");
            Check.Equal(400, second.Settings!.Storage.Distributed.StorageNodeDownAfterSeconds, "it keeps its own");
            Check.Equal(0, second.Settings.Storage.Distributed.HedgeAfterMs, "and uses none of them");

            await SendAsync(second, "PUT", _Path, new { DistributedStorageNodeSuspectAfterSeconds = 60 }, 200, ct).ConfigureAwait(false);
            await WaitAsync(async () => Text(ControllerOf(await SendAsync(first, "GET", _Cluster, null, 200, ct).ConfigureAwait(false), second), "State") == "Applied", "it follows once they fit", ct).ConfigureAwait(false);
            Check.Equal(120, second.Settings.Storage.Distributed.StorageNodeDownAfterSeconds, "the value of the cluster");
            Check.Equal(70, second.Settings.Storage.Distributed.HedgeAfterMs, "the other value of the cluster");
        }

        private static async Task ConcurrentAsync(RestTestServer first, RestTestServer second, CancellationToken ct)
        {
            for (int i = 1; i <= 10; i++)
            {
                Task<JsonElement> one = SendAsync(first, "PUT", _ForAll, new { DistributedRepairConcurrency = i }, 200, ct);
                Task<JsonElement> two = SendAsync(second, "PUT", _ForAll, new { DistributedHedgeAfterMs = 100 + i }, 200, ct);
                await Task.WhenAll(one, two).ConfigureAwait(false);
                await WaitAsync(() => Task.FromResult(new RestTestServer[] { first, second }.All(server => server.Settings!.Storage.Distributed.RepairConcurrency == i && server.Settings.Storage.Distributed.HedgeAfterMs == 100 + i)), "both controllers have both values", ct).ConfigureAwait(false);
            }
            JsonElement cluster = await SendAsync(first, "GET", _Cluster, null, 200, ct).ConfigureAwait(false);
            Check.Equal("20", Text(cluster, "Revision"), "one revision for each change");
        }

        private static async Task OfflineAsync(RestTestServer first, RestTestServer second, CancellationToken ct)
        {
            string id = "node_returns";
            RestTestServer third = await JoinAsync(first, settings => settings.Cluster.NodeId = id, ct).ConfigureAwait(false);
            await third.DisposeAsync().ConfigureAwait(false);
            await using (NpgsqlDataSource database = NpgsqlDataSource.Create(first.Settings!.Database.BuildConnectionString()))
            await using (NpgsqlCommand age = database.CreateCommand("UPDATE nodes SET last_heartbeat_utc = now() - interval '1 hour' WHERE id = '" + id + "';"))
                Check.Equal(1, await age.ExecuteNonQueryAsync(ct).ConfigureAwait(false), "rows of the stopped one");
            JsonElement answer = await SendAsync(first, "PUT", _ForAll, new { DistributedRepairConcurrency = 9 }, 200, ct).ConfigureAwait(false);
            JsonElement state = answer.GetProperty("Cluster").GetProperty("Controllers").EnumerateArray().Single(controller => Text(controller, "NodeId") == id);
            Check.Equal("Offline", Text(state, "State"), "state of the stopped one");
            await using (RestTestServer back = await JoinAsync(first, settings => settings.Cluster.NodeId = id, ct).ConfigureAwait(false))
            {
                Check.Equal(9, back.Settings!.Storage.Distributed.RepairConcurrency, "it gets them when it starts");
                JsonElement cluster = await SendAsync(second, "GET", _Cluster, null, 200, ct).ConfigureAwait(false);
                Check.Equal("Applied", Text(ControllerOf(cluster, back), "State"), "state after the return");
            }
        }

        private static async Task StorageNodesAsync(CancellationToken ct)
        {
            List<StorageNodeHarness> storage = new List<StorageNodeHarness>();
            try
            {
                for (int i = 0; i < 2; i++) storage.Add(await StorageNodeHarness.StartAsync("Http", ct, 1, "host" + i, "zone").ConfigureAwait(false));
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, false, false, false, settings =>
                {
                    settings.Storage.Distributed.ClusterKey = StorageNodeHarness.ClusterKey;
                    settings.Storage.Distributed.Seeds = storage.Select(node => "http://127.0.0.1:" + node.Settings.Rest.Port).ToList();
                    settings.Storage.Distributed.StorageNodeHealthIntervalSeconds = 1;
                }, ct).ConfigureAwait(false))
                {
                    JsonElement answer = await SendAsync(server, "PUT", _ForAll, new { DistributedRepairConcurrency = 3 }, 200, ct).ConfigureAwait(false);
                    Check.Equal("[]", Text(answer.GetProperty("Cluster"), "StorageNodes"), "no storage nodes while nothing concerns them");
                    answer = await SendAsync(server, "PUT", _ForAll, new { DistributedScrubIntervalHours = 24, DistributedScrubBytesPerSecond = 2097152 }, 200, ct).ConfigureAwait(false);
                    Check.Equal(0, answer.GetProperty("RestartRequired").GetArrayLength(), "no controller has to restart: " + answer);
                    foreach (JsonElement controller in answer.GetProperty("Cluster").GetProperty("Controllers").EnumerateArray()) Check.Equal(0, controller.GetProperty("RestartRequired").GetArrayLength(), "nor has " + controller);
                    List<JsonElement> states = answer.GetProperty("Cluster").GetProperty("StorageNodes").EnumerateArray().ToList();
                    Check.Equal(2, states.Count, "storage nodes");
                    Check.True(states.TrueForAll(state => Text(state, "State") == "Applied"), "states: " + answer.GetProperty("Cluster"));
                    foreach (StorageNodeHarness node in storage) await CheckScrubAsync(node, 24, 2097152, ct).ConfigureAwait(false);

                    storage[0].Stop();
                    storage[0].Settings.Scrub.IntervalHours = 300;
                    await storage[0].StartAsync(ct).ConfigureAwait(false);
                    await WaitAsync(async () => (await storage[0].Client.GetStatusAsync(ct).ConfigureAwait(false)).Settings.ScrubIntervalHours == 24, "a storage node that started again gets them again", ct).ConfigureAwait(false);

                    await SendAsync(server, "DELETE", _Cluster + "/DistributedScrubIntervalHours", null, 200, ct).ConfigureAwait(false);
                    await storage[1].Client.UpdateSettingsAsync(new StorageNodeRuntimeSettings { ScrubIntervalHours = 48, ScrubBytesPerSecond = 4194304 }, ct).ConfigureAwait(false);
                    await WaitAsync(async () => (await storage[1].Client.GetStatusAsync(ct).ConfigureAwait(false)).Settings.ScrubBytesPerSecond == 2097152, "what is still set returns", ct).ConfigureAwait(false);
                    await CheckScrubAsync(storage[1], 48, 2097152, ct).ConfigureAwait(false);
                    await Check.ThrowsAsync<StorageNodeException>(() => storage[1].Client.UpdateSettingsAsync(new StorageNodeRuntimeSettings { ScrubIntervalHours = 12, ScrubBytesPerSecond = 1 }, ct), "out of range").ConfigureAwait(false);
                    await CheckScrubAsync(storage[1], 48, 2097152, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                foreach (StorageNodeHarness node in storage) node.Dispose();
            }
        }

        private static async Task CheckScrubAsync(StorageNodeHarness node, int hours, long speed, CancellationToken ct)
        {
            StorageNodeRuntimeSettings settings = (await node.Client.GetStatusAsync(ct).ConfigureAwait(false)).Settings;
            Check.Equal(hours, settings.ScrubIntervalHours, "hours between scrubs");
            Check.Equal(speed, settings.ScrubBytesPerSecond, "speed of scrubs");
        }

        private static async Task MemoryAsync(CancellationToken ct)
        {
            await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, false, null, ct).ConfigureAwait(false))
            {
                await RefusedAsync(server, "PUT", _ForAll, new { MaxRenderMembers = 10 }, 409, "NotSupportedInMode", "Leave out scope=cluster", ct).ConfigureAwait(false);
                await RefusedAsync(server, "GET", _Cluster, null, 409, "NotSupportedInMode", "works alone", ct).ConfigureAwait(false);
                await RefusedAsync(server, "DELETE", _Cluster + "/MaxRenderMembers", null, 409, "NotSupportedInMode", "works alone", ct).ConfigureAwait(false);
                await SendAsync(server, "PUT", _Path + "?scope=controller", new { MaxRenderMembers = 10 }, 200, ct).ConfigureAwait(false);
            }
        }

        private static JsonElement ControllerOf(JsonElement cluster, RestTestServer server)
        {
            return cluster.GetProperty("Controllers").EnumerateArray().Single(controller => Text(controller, "NodeId") == server.Settings!.Cluster.NodeId);
        }

        private static async Task WaitAsync(Func<Task<bool>> isSo, string what, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!await isSo().ConfigureAwait(false))
            {
                Check.True(DateTime.UtcNow < deadline, what);
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }

        private static async Task<JsonElement> SendAsync(RestTestServer server, string method, string path, object? body, int status, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), path))
            {
                if (body != null) request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await server.Client.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(status, (int)response.StatusCode, method + " " + path + " answered: " + text);
                    using (JsonDocument document = JsonDocument.Parse(text)) return document.RootElement.Clone();
                }
            }
        }

        private static async Task RefusedAsync(RestTestServer server, string method, string path, object? body, int status, string error, string message, CancellationToken ct)
        {
            JsonElement answer = await SendAsync(server, method, path, body, status, ct).ConfigureAwait(false);
            Check.Equal(error, Text(answer, "Error"), "error of " + method + " " + path);
            Holds(message, Text(answer, "Message"), "message of " + method + " " + path);
        }

        private static void Holds(string part, string text, string what)
        {
            Check.True(text.Contains(part, StringComparison.Ordinal), what + ": " + text);
        }

        private static string Text(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out JsonElement value) ? value.ToString() : String.Empty;
        }
    }
}
