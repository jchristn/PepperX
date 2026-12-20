namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using Touchstone.Core;

    /// <summary>
    /// Settings for the whole cluster: unit tests over the exchanges of <c>sdk/fixtures/settings/cluster-settings.json</c>,
    /// and a live test that needs a Durable controller and releases what it sets.
    /// </summary>
    public static class ClusterSettingsSuites
    {
        #region Private-Members

        private const string U = "SdkClusterSettingsUnit";
        private const string L = "SdkClusterSettings";

        private static readonly JsonObject _Fixture = JsonNode.Parse(FixtureExchangeHandler.FixtureText("settings", "cluster-settings.json"))!.AsObject();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the unit suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor UnitSuite()
        {
            return new TestSuiteDescriptor(U, "SDK: settings for the whole cluster (unit)", new List<TestCaseDescriptor>
            {
                Unit("Update", "An update sends scope=cluster and only the fields that are set, and reads Cluster and SetForCluster", UpdateAsync),
                Unit("Read", "A read maps every field, and a state that the SDK does not know reads as Unknown", ReadAsync),
                Unit("NothingSet", "A cluster without settings reads as empty", NothingSetAsync),
                Unit("Release", "A release names the setting, and gives null when it is not set", ReleaseAsync),
                Unit("Refused", "A local change is a Conflict, and Memory mode is NotSupportedInMode", RefusedAsync)
            });
        }

        /// <summary>
        /// Build the live suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor LiveSuite()
        {
            return new TestSuiteDescriptor(L, "SDK: settings for the whole cluster", new List<TestCaseDescriptor>
            {
                LiveCase("Lifecycle", "Set, read, refuse a local change, and release", LiveAsync)
            });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Unit(string caseId, string displayName, Func<Task> body)
        {
            return new TestCaseDescriptor(U, caseId, displayName, _ => body());
        }

        private static TestCaseDescriptor LiveCase(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            string? reason = SdkSuites.IsAvailable() && SdkSuites.NodeAdminSkipReason == null ? LiveSkipReason() : null;
            if (reason != null) return new TestCaseDescriptor(L, caseId, displayName, _ => Task.CompletedTask, skip: true, skipReason: reason);
            return SdkSuites.AdminCase(L, caseId, displayName, body);
        }

        private static string? LiveSkipReason()
        {
            using (PepperXRestClient client = SdkSuites.Rest())
            {
                if (client.ServerModeAsync(CancellationToken.None).GetAwaiter().GetResult() == ServerModeEnum.Memory) return "Settings for the whole cluster need Durable mode";
                List<string> set = client.ReadSettingsAsync(CancellationToken.None).GetAwaiter().GetResult().SetForCluster;
                return set.Contains(nameof(SettingsUpdateRequest.DistributedRepairConcurrency)) ? "DistributedRepairConcurrency is already set for this cluster" : null;
            }
        }

        private static FixtureExchangeHandler Handler(string name)
        {
            JsonNode exchange = _Fixture[name]!;
            return new FixtureExchangeHandler(exchange["StatusCode"]!.GetValue<int>(), null, exchange["Response"]!.ToJsonString());
        }

        private static PepperXRestClient Client(FixtureExchangeHandler handler)
        {
            return new PepperXRestClient("http://127.0.0.1:1", new HttpClient(handler));
        }

        private static void CheckRequest(string name, FixtureExchangeHandler handler)
        {
            JsonNode exchange = _Fixture[name]!;
            SdkSuites.AssertEqual(exchange["Method"]!.GetValue<string>(), handler.LastMethod, name + " method");
            SdkSuites.AssertEqual(exchange["Path"]!.GetValue<string>(), handler.LastPathAndQuery, name + " path");
        }

        private static void CheckCluster(ClusterSettings cluster)
        {
            SdkSuites.AssertEqual(7L, cluster.Revision, "revision");
            SdkSuites.AssertEqual(new DateTime(2026, 12, 19, 10, 15, 0, DateTimeKind.Utc), cluster.UpdatedUtc, "updated");
            SdkSuites.AssertEqual("nod_1", cluster.UpdatedBy, "updated by");
            SdkSuites.AssertEqual(5, cluster.Settings.Count, "settings");
            SdkSuites.AssertEqual(8, cluster.Settings[nameof(SettingsUpdateRequest.DistributedRepairConcurrency)].GetInt32(), "number");
            SdkSuites.AssertEqual(1073741824L, cluster.Settings[nameof(SettingsUpdateRequest.MemoryMaxMemoryBytes)].GetInt64(), "large number");
            SdkSuites.AssertEqual("Info", cluster.Settings[nameof(SettingsUpdateRequest.LogMinimumSeverity)].GetString(), "text");
            SdkSuites.AssertEqual(JsonValueKind.False, cluster.Settings[nameof(SettingsUpdateRequest.VerifyChecksumOnRead)].ValueKind, "boolean");
            SdkSuites.AssertEqual("/a,/b", String.Join(",", cluster.Settings[nameof(SettingsUpdateRequest.AnalyticsExcludePaths)].EnumerateArray().Select(path => path.GetString())), "list");

            SdkSuites.AssertEqual("nod_1:Applied,nod_2:Pending,nod_3:Failed,nod_4:Offline,nod_5:Unknown", String.Join(",", cluster.Controllers.Select(controller => controller.NodeId + ":" + controller.State)), "controllers");
            SdkSuites.AssertEqual("controller-1", cluster.Controllers[0].Hostname, "host of a controller");
            SdkSuites.AssertEqual("RequestHistory.RetentionDays", String.Join(",", cluster.Controllers[0].RestartRequired), "restart required");
            SdkSuites.AssertEqual(null, cluster.Controllers[0].Error, "no error");
            SdkSuites.AssertEqual("DistributedRepairConcurrency: 8 is out of range.", cluster.Controllers[2].Error, "error of a controller");
            SdkSuites.AssertEqual("stn_1:storage-1:Applied:,stn_2:storage-2:Failed:It does not answer.", String.Join(",", cluster.StorageNodes.Select(node => node.StorageNodeId + ":" + node.Hostname + ":" + node.State + ":" + node.Error)), "storage nodes");
        }

        private static async Task UpdateAsync()
        {
            FixtureExchangeHandler handler = Handler("Update");
            using (PepperXRestClient client = Client(handler))
            {
                ServerSettings settings = await client.UpdateClusterSettingsAsync(new SettingsUpdateRequest { LogMinimumSeverity = "Info", DistributedRepairConcurrency = 8 }).ConfigureAwait(false);
                CheckRequest("Update", handler);
                SdkSuites.Assert(JsonNode.DeepEquals(_Fixture["Update"]!["Body"], JsonNode.Parse(handler.LastBody)), "body: " + handler.LastBody);
                SdkSuites.AssertEqual(8, settings.Distributed.RepairConcurrency, "settings of the controller");
                SdkSuites.AssertEqual(2, settings.AppliedLive.Count, "applied live");
                SdkSuites.AssertEqual(5, settings.SetForCluster.Count, "set for the cluster");
                CheckCluster(settings.Cluster!);

                await ExpectAsync<ArgumentNullException>(() => client.UpdateClusterSettingsAsync(null!)).ConfigureAwait(false);
            }
        }

        private static async Task ReadAsync()
        {
            FixtureExchangeHandler handler = Handler("Read");
            using (PepperXRestClient client = Client(handler))
            {
                CheckCluster(await client.ReadClusterSettingsAsync().ConfigureAwait(false));
                CheckRequest("Read", handler);
            }
        }

        private static async Task NothingSetAsync()
        {
            using (PepperXRestClient client = Client(Handler("ReadNothingSet")))
            {
                ClusterSettings cluster = await client.ReadClusterSettingsAsync().ConfigureAwait(false);
                SdkSuites.Assert(cluster.Revision == 0 && cluster.Settings.Count == 0 && cluster.UpdatedUtc == null && cluster.UpdatedBy == null, "nothing set");
                SdkSuites.AssertEqual(1, cluster.Controllers.Count, "controllers");
            }

            using (PepperXRestClient client = Client(new FixtureExchangeHandler(200, null, "{\"Mode\":\"Durable\"}")))
            {
                ServerSettings settings = await client.ReadSettingsAsync().ConfigureAwait(false);
                SdkSuites.Assert(settings.Cluster == null && settings.SetForCluster.Count == 0, "a server without the fields");
            }
        }

        private static async Task ReleaseAsync()
        {
            FixtureExchangeHandler handler = Handler("Release");
            using (PepperXRestClient client = Client(handler))
            {
                ClusterSettings? left = await client.ReleaseClusterSettingAsync(_Fixture["Release"]!["Name"]!.GetValue<string>()).ConfigureAwait(false);
                CheckRequest("Release", handler);
                SdkSuites.AssertEqual(8L, left!.Revision, "revision");
                SdkSuites.AssertEqual("LogMinimumSeverity", String.Join(",", left.Settings.Keys), "what is left");

                await client.ReleaseClusterSettingAsync("a/b?c").ConfigureAwait(false);
                SdkSuites.AssertEqual("/v1.0/admin/settings/cluster/a%2Fb%3Fc", handler.LastPathAndQuery, "escaped name");
                await ExpectAsync<ArgumentNullException>(() => client.ReleaseClusterSettingAsync(String.Empty)).ConfigureAwait(false);
            }

            handler = Handler("ReleaseNotSet");
            using (PepperXRestClient client = Client(handler))
            {
                SdkSuites.Assert(await client.ReleaseClusterSettingAsync(_Fixture["ReleaseNotSet"]!["Name"]!.GetValue<string>()).ConfigureAwait(false) == null, "not set");
                CheckRequest("ReleaseNotSet", handler);
            }
        }

        private static async Task RefusedAsync()
        {
            FixtureExchangeHandler handler = Handler("LocalConflict");
            using (PepperXRestClient client = Client(handler))
            {
                PepperXException conflict = await ExpectAsync<PepperXException>(() => client.UpdateSettingsAsync(new SettingsUpdateRequest { DistributedRepairConcurrency = 9 })).ConfigureAwait(false);
                CheckRequest("LocalConflict", handler);
                SdkSuites.AssertEqual(ApiErrorEnum.Conflict, conflict.ErrorType, "error type");
                SdkSuites.AssertEqual(409, conflict.StatusCode, "status");
                SdkSuites.Assert(conflict.Message.Contains("DistributedRepairConcurrency"), "names the setting: " + conflict.Message);
            }

            using (PepperXRestClient client = Client(Handler("MemoryMode")))
            {
                await ExpectAsync<NotSupportedInModeException>(() => client.UpdateClusterSettingsAsync(new SettingsUpdateRequest())).ConfigureAwait(false);
                await ExpectAsync<NotSupportedInModeException>(() => client.ReadClusterSettingsAsync()).ConfigureAwait(false);
                await ExpectAsync<NotSupportedInModeException>(() => client.ReleaseClusterSettingAsync("LogMinimumSeverity")).ConfigureAwait(false);
            }
        }

        private static async Task LiveAsync(CancellationToken token)
        {
            const string Name = nameof(SettingsUpdateRequest.DistributedRepairConcurrency);
            using (PepperXRestClient client = SdkSuites.Rest(TimeSpan.FromSeconds(30)))
            {
                // The value that the controller already has, so that nothing is different afterwards.
                ServerSettings before = await client.ReadSettingsAsync(token).ConfigureAwait(false);
                int value = before.Distributed.RepairConcurrency;
                long revision = (await client.ReadClusterSettingsAsync(token).ConfigureAwait(false)).Revision;
                try
                {
                    ServerSettings updated = await client.UpdateClusterSettingsAsync(new SettingsUpdateRequest { DistributedRepairConcurrency = value }, token).ConfigureAwait(false);
                    SdkSuites.Assert(updated.SetForCluster.Contains(Name), "SetForCluster");
                    SdkSuites.Assert(updated.Cluster!.Revision > revision, "the revision grows");

                    ClusterSettings cluster = await client.ReadClusterSettingsAsync(token).ConfigureAwait(false);
                    SdkSuites.AssertEqual(value, cluster.Settings[Name].GetInt32(), "value");
                    SdkSuites.Assert(cluster.UpdatedUtc != null && cluster.UpdatedBy == before.NodeId, "who and when");
                    ControllerSettingsState self = cluster.Controllers.Single(controller => controller.NodeId == before.NodeId);
                    SdkSuites.AssertEqual(ControllerSettingsStateEnum.Applied, self.State, "state of this controller");

                    PepperXException conflict = await ExpectAsync<PepperXException>(() => client.UpdateSettingsAsync(new SettingsUpdateRequest { DistributedRepairConcurrency = value == 1 ? 2 : 1 }, token)).ConfigureAwait(false);
                    SdkSuites.AssertEqual(ApiErrorEnum.Conflict, conflict.ErrorType, "local change");
                }
                finally
                {
                    ClusterSettings? left = await client.ReleaseClusterSettingAsync(Name, token).ConfigureAwait(false);
                    SdkSuites.Assert(left != null && !left.Settings.ContainsKey(Name), "released");
                }
                SdkSuites.Assert(await client.ReleaseClusterSettingAsync(Name, token).ConfigureAwait(false) == null, "second release is null");
                ServerSettings after = await client.ReadSettingsAsync(token).ConfigureAwait(false);
                SdkSuites.Assert(!after.SetForCluster.Contains(Name) && after.Distributed.RepairConcurrency == value, "as before");
            }
        }

        private static async Task<T> ExpectAsync<T>(Func<Task> action) where T : Exception
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (T ex)
            {
                return ex;
            }
            throw new Exception("expected " + typeof(T).Name);
        }

        #endregion
    }
}
