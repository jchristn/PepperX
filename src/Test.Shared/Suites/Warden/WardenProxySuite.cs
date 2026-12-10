namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// W14.5: proxy status through the management API on a running Warden with its REST data plane in front of an
    /// in-process PepperX node: the node and instance shapes, drain and undrain changing routing and readiness, a drain
    /// applied by a second replica on the same database, replica listing and departure, and system-administrator-only
    /// access.
    /// </summary>
    public static class WardenProxySuite
    {
        private const string _SuiteId = "WardenProxy";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden proxy status and drain (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "NodeIds", "node IDs are addresses or instance identifiers; anything else names no node", _ => NodeIdsAsync()),
                    new TestCaseDescriptor(_SuiteId, "Status", p + ": nodes and instances answer the documented shapes with health, drain state, in-flight requests, TCP sessions, and leases", _ => StatusAsync()),
                    new TestCaseDescriptor(_SuiteId, "DrainRouting", p + ": a drained node gets no new data-plane requests and readiness reports degraded; undrain restores both", _ => DrainRoutingAsync()),
                    new TestCaseDescriptor(_SuiteId, "Replicas", p + ": a second replica lists both, applies a drain made on the first, and leaves the list when it stops", _ => ReplicasAsync()),
                    new TestCaseDescriptor(_SuiteId, "StaleReplicas", p + ": a replica that stops heartbeating is listed as expired, with its version, until StaleAfter, then its rows are removed", _ => StaleReplicasAsync()),
                    new TestCaseDescriptor(_SuiteId, "Permissions", p + ": only system administrators read proxy status or drain; unknown nodes are 404; without a data plane the list is empty and drain is 503", _ => PermissionsAsync())
                });
        }

        private static Task NodeIdsAsync()
        {
            Check.Equal("10.0.0.7", ProxyControl.NodeAddress("10.0.0.7"), "an address");
            Check.Equal("10.0.0.7", ProxyControl.NodeAddress("node-rest@10.0.0.7"), "an instance identifier");
            Check.Equal("::1", ProxyControl.NodeAddress("node-ws@::1"), "an IPv6 instance");
            Check.True(ProxyControl.NodeAddress("node-rest") == null, "an origin is not a node");
            Check.True(ProxyControl.NodeAddress("missing_nodeId") == null, "a name is not a node");
            Check.True(ProxyControl.NodeAddress(" ") == null, "blank");
            string a = ProxyControl.InstanceLeaseName("host-0011aabb");
            Check.True(a.StartsWith(ProxyControl.InstanceLeasePrefix, StringComparison.Ordinal) && a.Length <= 64, "heartbeat lease names fit the lease table");
            Check.Equal(a, ProxyControl.InstanceLeaseName("host-0011aabb"), "stable");
            Check.False(String.Equals(a, ProxyControl.InstanceLeaseName("host-0011aabc"), StringComparison.Ordinal), "distinct per replica");
            string version = ProxyControl.VersionLeaseName("host-0011aabb", "0.2.0-beta.1+abc");
            Check.True(version.StartsWith(ProxyControl.VersionLeasePrefix, StringComparison.Ordinal) && version.EndsWith(":0.2.0-beta.1+abc", StringComparison.Ordinal), "the version lease carries the version: " + version);
            Check.False(version.StartsWith(ProxyControl.InstanceLeasePrefix, StringComparison.Ordinal), "a version row is not a heartbeat row");
            Check.True(ProxyControl.VersionLeaseName("host-0011aabb", "1.0 (x:y)%_").EndsWith(":1.0xy", StringComparison.Ordinal), "only letters, digits, and .+- are kept");
            Check.Equal(64, ProxyControl.VersionLeaseName("host-0011aabb", new string('9', 100)).Length, "a long version is cut to fit the lease table");
            return Task.CompletedTask;
        }

        private static async Task StatusAsync()
        {
            await using (WardenManagementFixture f = await StartAsync(null).ConfigureAwait(false))
            {
                await WaitHealthyAsync(f).ConfigureAwait(false);
                ManagementAnswer nodes = await f.ExpectAsync(HttpMethod.Get, "/v1.0/proxy/nodes", f.AdminKeyHeaders, null, 200, "nodes listed").ConfigureAwait(false);
                JsonElement json = nodes.Json;
                Check.Equal(1L, json.GetProperty("totalRecords").GetInt64(), "one node");
                JsonElement node = json.GetProperty("objects")[0];
                int restPort = new Uri(f.Node.BaseUrl).Port;
                Check.Equal("127.0.0.1", node.GetProperty("id").GetString(), "the node ID is its address");
                Check.Equal("127.0.0.1", node.GetProperty("hostname").GetString(), "hostname");
                Check.Equal(restPort, node.GetProperty("port").GetInt32(), "the REST port");
                Check.True(node.GetProperty("present").GetBoolean(), "present");
                Check.True(node.GetProperty("healthy").GetBoolean(), "healthy");
                Check.False(node.GetProperty("draining").GetBoolean(), "not draining");
                Check.False(node.GetProperty("drainRequested").GetBoolean(), "no drain recorded");
                Check.True(node.GetProperty("lastCheckUtc").ValueKind == JsonValueKind.String, "last check time");
                Check.Equal(0L, node.GetProperty("inFlightRequests").GetInt64(), "nothing in flight");
                Check.Equal(0L, node.GetProperty("tcpConnections").GetInt64(), "no TCP sessions");
                Check.Equal(0L, node.GetProperty("webSocketConnections").GetInt64(), "no WebSockets");
                Check.True(node.GetProperty("idle").GetBoolean(), "idle");
                Check.Equal(f.Server.Proxy!.InstanceId, node.GetProperty("reportedBy").GetString(), "the answering replica");
                JsonElement surface = node.GetProperty("surfaces")[0];
                Check.Equal(DataPlaneIds.RestOrigin, surface.GetProperty("origin").GetString(), "the REST surface");
                Check.Equal(DataPlaneIds.RestOrigin + "@127.0.0.1", surface.GetProperty("instance").GetString(), "the instance identifier");
                Check.True(surface.GetProperty("healthy").GetBoolean(), "the surface is healthy");

                ManagementAnswer read = await f.ExpectAsync(HttpMethod.Post, "/v1.0/proxy/nodes/" + Uri.EscapeDataString(DataPlaneIds.RestOrigin + "@127.0.0.1") + "/undrain", f.AdminKeyHeaders, null, 200, "an instance identifier names the node").ConfigureAwait(false);
                Check.Equal("127.0.0.1", read.Get("id"), "the same node");

                ManagementAnswer instances = await WaitInstancesAsync(f, 1).ConfigureAwait(false);
                JsonElement self = instances.Json.GetProperty("objects")[0];
                Check.Equal(f.Server.Proxy.InstanceId, self.GetProperty("id").GetString(), "the replica's ID");
                Check.True(f.Server.Proxy.InstanceId.StartsWith(self.GetProperty("hostname").GetString()!, StringComparison.Ordinal), "the host name is the ID's prefix");
                Check.True(self.GetProperty("self").GetBoolean(), "self");
                Check.True(self.GetProperty("alive").GetBoolean(), "alive");
                Check.False(self.GetProperty("draining").GetBoolean(), "not draining");
                Check.True(!String.IsNullOrEmpty(self.GetProperty("version").GetString()), "version");
                Check.True(self.GetProperty("startedUtc").ValueKind == JsonValueKind.String, "started");
                Check.True(self.GetProperty("lastHeartbeatUtc").ValueKind == JsonValueKind.String, "heartbeat");
                Check.True(Contains(self.GetProperty("leases"), "maintenance"), "the single replica holds the maintenance lease: " + instances);
            }
        }

        private static async Task DrainRoutingAsync()
        {
            await using (WardenManagementFixture f = await StartAsync(null).ConfigureAwait(false))
            {
                await WaitHealthyAsync(f).ConfigureAwait(false);
                string tenant = await f.CreateTenantAsync("drain-routing").ConfigureAwait(false);
                string user = await f.CreateUserAsync(tenant, "editor@drain.test").ConfigureAwait(false);
                await f.AssignAsync(tenant, user, BuiltInRoles.TenantAdmin).ConfigureAwait(false);
                Dictionary<string, string> bearer = await f.LoginAsync(tenant, "editor@drain.test").ConfigureAwait(false);
                await f.CreateContainerAsync(tenant, "drained").ConfigureAwait(false);
                string objectUrl = "http://127.0.0.1:" + f.Settings.DataPlane.Rest.Port + "/v1.0/containers/drained/object?key=k.txt";

                int status = await PutAsync(f, objectUrl, bearer, "before").ConfigureAwait(false);
                Check.True(status == 200 || status == 201, "a write reaches the node before the drain (" + status + ")");
                Check.False(await DegradedAsync(f).ConfigureAwait(false), "readiness is not degraded with the node in rotation");

                ManagementAnswer drained = await f.ExpectAsync(HttpMethod.Post, "/v1.0/proxy/nodes/127.0.0.1/drain", f.AdminKeyHeaders, null, 200, "drain").ConfigureAwait(false);
                JsonElement node = drained.Json;
                Check.True(node.GetProperty("draining").GetBoolean(), "the answer shows the drain");
                Check.True(node.GetProperty("drainRequested").GetBoolean(), "the drain is recorded");
                Check.True(node.GetProperty("drainStartedUtc").ValueKind == JsonValueKind.String, "drain start");
                Check.True(node.GetProperty("drainDeadlineUtc").ValueKind == JsonValueKind.String, "drain deadline");
                foreach (JsonElement surface in node.GetProperty("surfaces").EnumerateArray()) Check.True(surface.GetProperty("draining").GetBoolean(), "every surface drains: " + surface.GetProperty("origin").GetString());
                Lease? row = await f.Server.Database!.Leases.ReadAsync(ProxyControl.DrainLeasePrefix + "127.0.0.1").ConfigureAwait(false);
                Check.True(row != null && row.Holder == ProxyControl.DrainHolder, "the drain is in the database for the other replicas");
                await f.ExpectAsync(HttpMethod.Post, "/v1.0/proxy/nodes/127.0.0.1/drain", f.AdminKeyHeaders, null, 200, "draining again changes nothing").ConfigureAwait(false);
                Lease? again = await f.Server.Database.Leases.ReadAsync(ProxyControl.DrainLeasePrefix + "127.0.0.1").ConfigureAwait(false);
                Check.True(again != null && again.CreatedUtc == row!.CreatedUtc, "a second drain keeps the start time");

                status = await PutAsync(f, objectUrl, bearer, "during").ConfigureAwait(false);
                Check.True(status >= 500, "a drained node gets no new request (" + status + ")");
                Check.True(await DegradedAsync(f).ConfigureAwait(false), "readiness reports degraded with no node in rotation");
                ManagementAnswer ready = await f.SendAsync(HttpMethod.Get, "/v1.0/api/ready", null).ConfigureAwait(false);
                Check.Equal(200, ready.Status, "a degraded replica stays ready (every replica sees the same nodes): " + ready);

                ManagementAnswer audit = await f.ExpectAsync(HttpMethod.Get, "/v1.0/audit?eventType=NodeDrained", f.AdminKeyHeaders, null, 200, "audit").ConfigureAwait(false);
                Check.True(audit.Json.GetProperty("totalRecords").GetInt64() >= 1, "the drain is audited");

                ManagementAnswer undrained = await f.ExpectAsync(HttpMethod.Post, "/v1.0/proxy/nodes/127.0.0.1/undrain", f.AdminKeyHeaders, null, 200, "undrain").ConfigureAwait(false);
                Check.False(undrained.Json.GetProperty("draining").GetBoolean(), "the answer shows the node back");
                Check.False(undrained.Json.GetProperty("drainRequested").GetBoolean(), "the record is gone");
                Check.True(await f.Server.Database.Leases.ReadAsync(ProxyControl.DrainLeasePrefix + "127.0.0.1").ConfigureAwait(false) == null, "no drain row");
                status = await PutAsync(f, objectUrl, bearer, "after").ConfigureAwait(false);
                Check.True(status == 200 || status == 201, "writes reach the node again after undrain (" + status + ")");
                Check.False(await DegradedAsync(f).ConfigureAwait(false), "readiness is not degraded again");
                ManagementAnswer undrainAudit = await f.ExpectAsync(HttpMethod.Get, "/v1.0/audit?eventType=NodeUndrained", f.AdminKeyHeaders, null, 200, "audit").ConfigureAwait(false);
                Check.True(undrainAudit.Json.GetProperty("totalRecords").GetInt64() >= 1, "the undrain is audited");
            }
        }

        private static async Task ReplicasAsync()
        {
            await using (WardenManagementFixture a = await StartAsync(null).ConfigureAwait(false))
            {
                WardenManagementFixture b = await StartAsync(a).ConfigureAwait(false);
                bool bStopped = false;
                try
                {
                    await WaitHealthyAsync(a).ConfigureAwait(false);
                    await WaitHealthyAsync(b).ConfigureAwait(false);
                    ManagementAnswer listed = await WaitInstancesAsync(a, 2).ConfigureAwait(false);
                    int selfCount = 0;
                    int maintenance = 0;
                    bool sawB = false;
                    foreach (JsonElement instance in listed.Json.GetProperty("objects").EnumerateArray())
                    {
                        if (instance.GetProperty("self").GetBoolean()) selfCount++;
                        if (instance.GetProperty("id").GetString() == b.Server.Proxy!.InstanceId)
                        {
                            sawB = true;
                            Check.False(instance.GetProperty("self").GetBoolean(), "the other replica is not self");
                            Check.True(instance.GetProperty("alive").GetBoolean(), "the other replica is alive");
                        }

                        if (Contains(instance.GetProperty("leases"), "maintenance")) maintenance++;
                    }

                    Check.True(sawB, "the first replica lists the second: " + listed);
                    Check.Equal(1, selfCount, "one self");
                    Check.Equal(1, maintenance, "exactly one replica holds the maintenance lease: " + listed);

                    // Every replica publishes its version with its heartbeat, so each lists the other's version, and
                    // the two lists differ only in which row is self.
                    string expectedVersion = PepperX.Warden.Core.Constants.ProductVersion;
                    Dictionary<string, string?> fromA = await WaitVersionsAsync(a, 2).ConfigureAwait(false);
                    Dictionary<string, string?> fromB = await WaitVersionsAsync(b, 2).ConfigureAwait(false);
                    foreach (WardenManagementFixture replica in new WardenManagementFixture[] { a, b })
                    {
                        string id = replica.Server.Proxy!.InstanceId;
                        Check.True(fromA.ContainsKey(id) && fromB.ContainsKey(id), "both replicas list " + id);
                        Check.Equal(expectedVersion, fromA[id], "the first replica knows the version of " + id);
                        Check.Equal(expectedVersion, fromB[id], "the second replica knows the version of " + id);
                    }

                    ManagementAnswer bNodes = await b.ExpectAsync(HttpMethod.Get, "/v1.0/proxy/nodes", b.AdminKeyHeaders, null, 200, "nodes on the second replica").ConfigureAwait(false);
                    Check.Equal(b.Server.Proxy!.InstanceId, bNodes.Json.GetProperty("objects")[0].GetProperty("reportedBy").GetString(), "a node names the replica that answered, which every replica lists");

                    await a.ExpectAsync(HttpMethod.Post, "/v1.0/proxy/nodes/127.0.0.1/drain", a.AdminKeyHeaders, null, 200, "drain on the first replica").ConfigureAwait(false);
                    Check.True(await WaitDrainingAsync(b, true).ConfigureAwait(false), "the second replica applies the drain on its own data plane");
                    await b.ExpectAsync(HttpMethod.Post, "/v1.0/proxy/nodes/127.0.0.1/undrain", b.AdminKeyHeaders, null, 200, "undrain on the second replica").ConfigureAwait(false);
                    Check.True(await WaitDrainingAsync(a, false).ConfigureAwait(false), "the first replica applies the undrain");

                    await b.StopKeepingStateAsync().ConfigureAwait(false);
                    bStopped = true;
                    ManagementAnswer after = await a.ExpectAsync(HttpMethod.Get, "/v1.0/proxy/instances", a.AdminKeyHeaders, null, 200, "instances after the stop").ConfigureAwait(false);
                    foreach (JsonElement instance in after.Json.GetProperty("objects").EnumerateArray())
                    {
                        Check.False(instance.GetProperty("id").GetString() == b.Server.Proxy!.InstanceId, "a replica that stopped gracefully leaves the list: " + after);
                    }

                    Lease? draining = await a.Server.Database!.Leases.ReadAsync(ProxyControl.DrainingLeasePrefix + ProxyControl.InstanceLeaseName(b.Server.Proxy!.InstanceId).Substring(ProxyControl.InstanceLeasePrefix.Length)).ConfigureAwait(false);
                    Check.True(draining != null && draining.Holder == b.Server.Proxy.InstanceId, "the stopping replica recorded its drain");
                    Check.True(await a.Server.Database.Leases.ReadAsync(ProxyControl.VersionLeaseName(b.Server.Proxy.InstanceId, expectedVersion)).ConfigureAwait(false) == null, "a replica that stops gracefully releases its version row");
                }
                finally
                {
                    if (!bStopped) await b.StopKeepingStateAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task StaleReplicasAsync()
        {
            await using (WardenManagementFixture f = await StartAsync(null).ConfigureAwait(false))
            {
                Check.Equal(TimeSpan.FromSeconds(60), ProxyControl.StaleAfter, "expired replicas leave the list a minute after their heartbeat expires");
                DateTime now = DateTime.UtcNow;
                string expired = "recreated-host-0000aaaa";
                string gone = "recreated-host-0000bbbb";
                DatabaseDriverBase database = f.Server.Database!;

                // A replica killed 40 seconds ago: its 30-second heartbeat expired 10 seconds ago.
                DateTime expiredBeat = now.AddSeconds(-40);
                Check.True(await database.Leases.TryAcquireAsync(ProxyControl.InstanceLeaseName(expired), expired, expiredBeat, expiredBeat.AddSeconds(30)).ConfigureAwait(false), "expired heartbeat row");
                Check.True(await database.Leases.TryAcquireAsync(ProxyControl.VersionLeaseName(expired, "0.1.9"), expired, expiredBeat, expiredBeat.AddSeconds(30)).ConfigureAwait(false), "expired version row");

                // A replica killed two minutes ago: past StaleAfter.
                DateTime goneBeat = now.AddMinutes(-2);
                Check.True(await database.Leases.TryAcquireAsync(ProxyControl.InstanceLeaseName(gone), gone, goneBeat, goneBeat.AddSeconds(30)).ConfigureAwait(false), "stale heartbeat row");
                Check.True(await database.Leases.TryAcquireAsync(ProxyControl.VersionLeaseName(gone, "0.1.9"), gone, goneBeat, goneBeat.AddSeconds(30)).ConfigureAwait(false), "stale version row");
                Check.True(await database.Leases.TryAcquireAsync(ProxyControl.DrainingLeasePrefix + ProxyControl.InstanceLeaseName(gone).Substring(ProxyControl.InstanceLeasePrefix.Length), gone, goneBeat, goneBeat.AddSeconds(30)).ConfigureAwait(false), "stale shutdown row");

                ManagementAnswer listed = await f.ExpectAsync(HttpMethod.Get, "/v1.0/proxy/instances", f.AdminKeyHeaders, null, 200, "instances").ConfigureAwait(false);
                bool sawExpired = false;
                foreach (JsonElement instance in listed.Json.GetProperty("objects").EnumerateArray())
                {
                    string? id = instance.GetProperty("id").GetString();
                    Check.False(id == gone, "a replica expired longer than StaleAfter ago is not listed: " + listed);
                    if (id != expired) continue;
                    sawExpired = true;
                    Check.False(instance.GetProperty("alive").GetBoolean(), "an expired replica is not alive");
                    Check.False(instance.GetProperty("self").GetBoolean(), "an expired replica is not self");
                    Check.Equal("0.1.9", instance.GetProperty("version").GetString(), "an expired replica still shows the version it ran");
                    Check.Equal(0, instance.GetProperty("leases").GetArrayLength(), "the version row is not a singleton lease");
                }

                Check.True(sawExpired, "a replica expired within StaleAfter is listed: " + listed);
                foreach (Lease lease in await database.Leases.ListAsync(String.Empty).ConfigureAwait(false))
                {
                    Check.False(lease.Holder == gone, "every row of the stale replica is removed: " + lease.Name);
                }
            }
        }

        private static async Task PermissionsAsync()
        {
            await using (WardenManagementFixture f = await StartAsync(null).ConfigureAwait(false))
            {
                await WaitHealthyAsync(f).ConfigureAwait(false);
                string tenant = await f.CreateTenantAsync("proxy-perms").ConfigureAwait(false);
                string tenantAdmin = await f.CreateUserAsync(tenant, "flag@proxy.test", false, true).ConfigureAwait(false);
                string roleAdmin = await f.CreateUserAsync(tenant, "role@proxy.test").ConfigureAwait(false);
                await f.AssignAsync(tenant, roleAdmin, BuiltInRoles.TenantAdmin).ConfigureAwait(false);
                string sysUser = await f.CreateUserAsync(tenant, "sys@proxy.test", true, false).ConfigureAwait(false);
                Check.True(tenantAdmin.Length > 0 && sysUser.Length > 0, "users created");
                List<Dictionary<string, string>> refused = new List<Dictionary<string, string>>
                {
                    await f.LoginAsync(tenant, "flag@proxy.test").ConfigureAwait(false),
                    await f.LoginAsync(tenant, "role@proxy.test").ConfigureAwait(false)
                };
                List<Dictionary<string, string>> allowed = new List<Dictionary<string, string>>
                {
                    f.AdminKeyHeaders,
                    await f.LoginAsync(null, WardenManagementFixture.BootstrapEmail, WardenManagementFixture.BootstrapPassword).ConfigureAwait(false),
                    await f.LoginAsync(tenant, "sys@proxy.test").ConfigureAwait(false)
                };
                string[][] routes = new string[][]
                {
                    new string[] { "GET", "/v1.0/proxy/nodes" },
                    new string[] { "GET", "/v1.0/proxy/instances" },
                    new string[] { "POST", "/v1.0/proxy/nodes/127.0.0.1/drain" },
                    new string[] { "POST", "/v1.0/proxy/nodes/127.0.0.1/undrain" }
                };

                foreach (string[] route in routes)
                {
                    await f.ExpectAsync(new HttpMethod(route[0]), route[1], null, null, 401, "anonymous " + route[1]).ConfigureAwait(false);
                    foreach (Dictionary<string, string> headers in refused)
                    {
                        await f.ExpectAsync(new HttpMethod(route[0]), route[1], headers, null, 403, "tenant administrators are refused " + route[1]).ConfigureAwait(false);
                    }

                    foreach (Dictionary<string, string> headers in allowed)
                    {
                        await f.ExpectAsync(new HttpMethod(route[0]), route[1], headers, null, 200, "system administrators are allowed " + route[1]).ConfigureAwait(false);
                    }
                }

                Check.True(await WaitDrainingAsync(f, false).ConfigureAwait(false), "the node ends undrained");
                await f.ExpectAsync(HttpMethod.Post, "/v1.0/proxy/nodes/10.255.255.1/drain", f.AdminKeyHeaders, null, 404, "an unknown node").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Post, "/v1.0/proxy/nodes/not-a-node/drain", f.AdminKeyHeaders, null, 404, "not an address").ConfigureAwait(false);
                Check.True(await f.Server.Database!.Leases.ReadAsync(ProxyControl.DrainLeasePrefix + "10.255.255.1").ConfigureAwait(false) == null, "nothing recorded for an unknown node");
            }

            await using (WardenManagementFixture plain = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                ManagementAnswer nodes = await plain.ExpectAsync(HttpMethod.Get, "/v1.0/proxy/nodes", plain.AdminKeyHeaders, null, 200, "nodes without a data plane").ConfigureAwait(false);
                Check.Equal(0L, nodes.Json.GetProperty("totalRecords").GetInt64(), "no nodes without a data plane");
                ManagementAnswer drain = await plain.ExpectAsync(HttpMethod.Post, "/v1.0/proxy/nodes/127.0.0.1/drain", plain.AdminKeyHeaders, null, 503, "drain without a data plane").ConfigureAwait(false);
                Check.Equal("DataPlaneUnavailable", drain.ErrorCode, "error code");
                ManagementAnswer instances = await plain.ExpectAsync(HttpMethod.Get, "/v1.0/proxy/instances", plain.AdminKeyHeaders, null, 200, "instances without a data plane").ConfigureAwait(false);
                Check.True(instances.Json.GetProperty("totalRecords").GetInt64() >= 1, "the replica lists itself");
            }
        }

        private static Task<WardenManagementFixture> StartAsync(WardenManagementFixture? first)
        {
            Action<WardenSettings> configure = s =>
            {
                s.DataPlane.Rest.Enabled = true;
                s.DataPlane.Rest.Port = WardenTestPorts.Free();
                s.Backend.HealthCheckIntervalMs = 1000;
                if (first != null)
                {
                    s.Auth.TokenEncryptionKey = first.Settings.Auth.TokenEncryptionKey;
                    s.Auth.SecretEncryptionKey = first.Settings.Auth.SecretEncryptionKey;
                }
            };
            return first == null ? WardenManagementFixture.StartAsync(configure) : WardenManagementFixture.StartAsync(configure, first.DatabaseSettings, first.Node);
        }

        private static async Task WaitHealthyAsync(WardenManagementFixture f)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                foreach (OriginStatus status in f.Server.DataPlane!.Daemon!.Origins.List())
                {
                    if (status.Identifier == DataPlaneIds.RestOrigin && status.Health.HealthyInstanceCount > 0) return;
                }

                await Task.Delay(100).ConfigureAwait(false);
            }

            throw new Exception("Assertion failed: the REST origin never became healthy");
        }

        private static async Task<ManagementAnswer> WaitInstancesAsync(WardenManagementFixture f, int count)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            ManagementAnswer answer;
            while (true)
            {
                answer = await f.ExpectAsync(HttpMethod.Get, "/v1.0/proxy/instances", f.AdminKeyHeaders, null, 200, "instances listed").ConfigureAwait(false);
                int maintenance = 0;
                int alive = 0;
                foreach (JsonElement instance in answer.Json.GetProperty("objects").EnumerateArray())
                {
                    if (instance.GetProperty("alive").GetBoolean() && instance.GetProperty("startedUtc").ValueKind == JsonValueKind.String) alive++;
                    if (Contains(instance.GetProperty("leases"), "maintenance")) maintenance++;
                }

                if ((alive >= count && maintenance == 1) || DateTime.UtcNow > deadline) return answer;
                await Task.Delay(200).ConfigureAwait(false);
            }
        }

        private static async Task<Dictionary<string, string?>> WaitVersionsAsync(WardenManagementFixture f, int count)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                ManagementAnswer answer = await f.ExpectAsync(HttpMethod.Get, "/v1.0/proxy/instances", f.AdminKeyHeaders, null, 200, "instances listed").ConfigureAwait(false);
                Dictionary<string, string?> versions = new Dictionary<string, string?>(StringComparer.Ordinal);
                int known = 0;
                foreach (JsonElement instance in answer.Json.GetProperty("objects").EnumerateArray())
                {
                    JsonElement version;
                    string? value = instance.TryGetProperty("version", out version) && version.ValueKind == JsonValueKind.String ? version.GetString() : null;
                    versions[instance.GetProperty("id").GetString()!] = value;
                    if (value != null) known++;
                }

                if (known >= count || DateTime.UtcNow > deadline) return versions;
                await Task.Delay(200).ConfigureAwait(false);
            }
        }

        private static async Task<bool> WaitDrainingAsync(WardenManagementFixture f, bool draining)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                ManagementAnswer nodes = await f.ExpectAsync(HttpMethod.Get, "/v1.0/proxy/nodes", f.AdminKeyHeaders, null, 200, "nodes").ConfigureAwait(false);
                JsonElement node = nodes.Json.GetProperty("objects")[0];
                if (node.GetProperty("draining").GetBoolean() == draining) return true;
                await Task.Delay(250).ConfigureAwait(false);
            }

            return false;
        }

        private static async Task<bool> DegradedAsync(WardenManagementFixture f)
        {
            ManagementAnswer ready = await f.SendAsync(HttpMethod.Get, "/v1.0/api/ready", null).ConfigureAwait(false);
            foreach (JsonElement check in ready.Json.GetProperty("checks").EnumerateArray())
            {
                if (check.GetProperty("name").GetString() == "proxy") return check.GetProperty("degraded").GetBoolean();
            }

            throw new Exception("Assertion failed: readiness has no proxy check: " + ready);
        }

        private static async Task<int> PutAsync(WardenManagementFixture f, string url, Dictionary<string, string> headers, string body)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url))
            {
                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                request.Content = new StringContent(body, Encoding.UTF8, "text/plain");
                using (HttpResponseMessage response = await f.Http.SendAsync(request).ConfigureAwait(false))
                {
                    return (int)response.StatusCode;
                }
            }
        }

        private static bool Contains(JsonElement array, string value)
        {
            foreach (JsonElement item in array.EnumerateArray())
            {
                if (item.GetString() == value) return true;
            }

            return false;
        }
    }
}
