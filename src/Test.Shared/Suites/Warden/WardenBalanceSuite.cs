namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using Switchboard.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// Two in-process PepperX nodes behind one Warden at the same time, through a static node list
    /// (<c>Backend.Nodes</c>): both on 127.0.0.1, each with its own ports (<see cref="WardenHarnessOptions.Balanced"/>).
    /// Covers the setting itself (origins it builds, validation, the hostname default left alone), balancing across
    /// both nodes (counted in each node's own request history), a container written through Warden being readable
    /// whichever node serves it, a node stopped mid-run (failover and degraded readiness), and a drain through the
    /// proxy API.
    /// </summary>
    /// <remarks>
    /// The nodes run in Memory mode and share nothing, while Warden is built for Durable nodes that share PostgreSQL and
    /// the extent store (docs/HIGH_AVAILABILITY.md, "Behind Warden"): Warden promises no placement or affinity for a
    /// container or object, only that any node can serve any request. So the harness creates and deletes each
    /// container on every node (<see cref="MirroredBackendClient"/>), as a shared cluster would, and these cases
    /// assert what Warden itself controls: every node sees the same backend name for a frontend container, writes and
    /// reads through Warden work whichever node serves them, and an object read through Warden comes back from either
    /// node once it is on both. They never assert that a write on one node is visible on the other.
    /// </remarks>
    public static class WardenBalanceSuite
    {
        private const string _SuiteId = "WardenBalance";
        private const string _Body = "balanced";
        private const int _Requests = 20;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden balancing two nodes on one host through Backend.Nodes",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Configuration", "Backend.Nodes builds one origin per node and surface with per-node ports and health; an empty list keeps the DNS hostname; invalid lists are refused", ct => ConfigurationAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Balance", "Requests through Warden are balanced across both nodes, by each node's own request count", ct => BalanceAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "TcpLeastConnections", "RESP and MCP over TCP sessions go to the node with the fewest open ones: after one node's sessions close, the next ones go there", ct => TcpLeastConnectionsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "FileCalls", "NFS and SMB calls to a node host name with several addresses stay on one of them, so a file's writes and commit meet; they move when it cannot be reached", ct => FileCallsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "AnyNode", "A container written through Warden is readable whichever node serves the read", ct => AnyNodeAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "NodeStops", "A node stopped mid-run: traffic fails over to the other node and readiness reports degraded", ct => NodeStopsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Drain", "Draining a node through the proxy API moves new traffic to the other node; undrain brings it back", ct => DrainAsync(ct))
                });
        }

        private static Task ConfigurationAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            // The default: one hostname, one expanded origin per surface, unchanged.
            WardenSettings hostname = new WardenSettings();
            Check.False(hostname.Backend.HasNodeList(), "no node list by default");
            SwitchboardConfiguration byName = SwitchboardSettingsBuilder.Configuration(hostname);
            OriginServer rest = Find(byName, DataPlaneIds.RestOrigin);
            Check.Equal("node", rest.Hostname, "the default hostname");
            Check.True(rest.Connection.ExpandAddresses, "the hostname is expanded from DNS");
            Check.Equal(DataPlaneIds.RestOrigin, Find(byName, DataPlaneIds.S3Origin).HealthFrom, "S3 follows the REST origin");
            Check.Equal(6, byName.Origins.Count, "one origin per surface");
            Check.Equal("node", hostname.Backend.RestEndpoints().Current.Host, "direct calls go to the hostname");
            CheckTcpBalancing(byName);

            // A list: one origin per node and surface, each node on its own ports.
            WardenSettings listed = new WardenSettings();
            listed.Backend.RestPort = 18100;
            listed.Backend.RespPort = 16400;
            BackendNode a = new BackendNode { Name = "node-a", Hostname = "10.0.0.7" };
            BackendNode b = new BackendNode { Name = "node-b", Hostname = "127.0.0.1", RestPort = 18200, S3Port = 18201, RespPort = 16401 };
            listed.Backend.Nodes = new List<BackendNode> { a, b };
            Check.True(listed.Backend.HasNodeList(), "a node list");
            SwitchboardConfiguration byList = SwitchboardSettingsBuilder.Configuration(listed);
            Check.Equal(12, byList.Origins.Count, "two nodes times six surfaces");
            CheckTcpBalancing(byList);
            OriginServer restA = Find(byList, DataPlaneIds.NodeOrigin(DataPlaneIds.RestOrigin, "node-a"));
            OriginServer restB = Find(byList, DataPlaneIds.NodeOrigin(DataPlaneIds.RestOrigin, "node-b"));
            Check.Equal("10.0.0.7", restA.Hostname, "node-a's host");
            Check.Equal(18100, restA.Port, "a port left at 0 takes the Backend default");
            Check.Equal(18200, restB.Port, "node-b's own REST port");
            Check.False(restA.Connection.ExpandAddresses, "a listed node is not expanded");
            Check.True(restA.HealthFrom == null, "the REST origin checks itself");
            OriginServer s3B = Find(byList, DataPlaneIds.NodeOrigin(DataPlaneIds.S3Origin, "node-b"));
            Check.Equal(18201, s3B.Port, "node-b's own S3 port");
            Check.Equal(DataPlaneIds.NodeOrigin(DataPlaneIds.RestOrigin, "node-b"), s3B.HealthFrom, "node-b's S3 follows node-b's REST origin");
            Check.Equal(16401, Find(byList, DataPlaneIds.NodeOrigin(DataPlaneIds.RespOrigin, "node-b")).Port, "node-b's own RESP port");
            Check.Equal(16400, Find(byList, DataPlaneIds.NodeOrigin(DataPlaneIds.RespOrigin, "node-a")).Port, "node-a's RESP port from the default");
            foreach (ApiEndpoint endpoint in byList.Endpoints) Check.Equal(2, endpoint.OriginServers.Count, "endpoint " + endpoint.Identifier + " balances both nodes");
            foreach (TcpEndpoint endpoint in byList.TcpEndpoints) Check.Equal(2, endpoint.OriginServers.Count, "TCP endpoint " + endpoint.Identifier + " balances both nodes");
            Check.Equal(DataPlaneIds.RestOrigin, DataPlaneIds.SurfaceOriginOf(DataPlaneIds.NodeOrigin(DataPlaneIds.RestOrigin, "node-a")), "a listed node's origin belongs to its surface");
            Check.True(DataPlaneIds.SurfaceOriginOf("elsewhere@node-a") == null, "an unknown origin belongs to no surface");
            Check.Equal(2, listed.Backend.RestEndpoints().Endpoints.Count, "direct calls can go to either node");
            Check.Equal("http://10.0.0.7:18100", listed.Backend.RestEndpoints().Current.HttpBaseUrl, "direct calls start at the first node");
            Check.Equal(16401, listed.Backend.RespEndpoints().Endpoints[1].Port, "the shared store can use node-b's RESP port");

            // Validation.
            Check.Throws<ArgumentException>(() => new BackendNode().Name = "Node_A", "names are lowercase letters, digits, and hyphens");
            Check.Throws<ArgumentException>(() => new BackendNode().Name = "-a", "names start with a letter or digit");
            Check.Throws<ArgumentException>(() => new BackendNode().Name = new string('a', BackendNode.MaxNameLength + 1), "names are at most 32 characters");
            Check.Throws<ArgumentException>(() => new BackendNode().Hostname = " ", "a hostname is required");
            Check.Throws<ArgumentException>(() => new BackendNode().RestPort = 70000, "ports are at most 65535");
            Check.Throws<ArgumentException>(() => listed.Backend.Nodes = new List<BackendNode> { a, new BackendNode { Name = "node-a", Hostname = "10.0.0.8" } }, "names are unique");
            Check.Throws<ArgumentException>(() => listed.Backend.Nodes = new List<BackendNode> { a, new BackendNode { Name = "node-c", Hostname = "10.0.0.7" } }, "two nodes on one REST endpoint are refused");
            Check.Throws<ArgumentException>(() => listed.Backend.Nodes = new List<BackendNode> { new BackendNode { Hostname = "10.0.0.9" } }, "a node needs a name");
            Check.Equal(2, listed.Backend.Nodes.Count, "refused lists leave the old value");
            listed.Backend.Nodes.Add(new BackendNode { Name = "node-c", Hostname = "10.0.0.7", RestPort = 18100 });
            Check.Throws<WardenConfigurationException>(() => listed.Backend.ResolvedNodes(), "an explicit port equal to the default collides too");
            listed.Backend.Nodes = null!;
            Check.False(listed.Backend.HasNodeList(), "null clears the list");

            // The settings file.
            string path = Path.Combine(Path.GetTempPath(), "warden-balance-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(path, "{ \"backend\": { \"nodes\": [ { \"name\": \"node-1\", \"hostname\": \"10.0.0.7\" }, { \"name\": \"node-2\", \"hostname\": \"10.0.0.8\", \"restPort\": 18300 } ] } }");
                WardenSettings loaded = WardenSettingsManager.Load(path);
                Check.Equal(2, loaded.Backend.Nodes.Count, "the list loads from the settings file");
                Check.Equal("node-2", loaded.Backend.Nodes[1].Name, "names load");
                Check.Equal(18300, loaded.Backend.Nodes[1].RestPort, "ports load");
                Check.Equal(0, loaded.Backend.Nodes[0].RestPort, "an omitted port stays 0 (the default)");
                File.WriteAllText(path, "{ \"backend\": { \"nodes\": [ { \"hostname\": \"10.0.0.7\" } ] } }");
                Check.Throws<WardenConfigurationException>(() => WardenSettingsManager.Load(path), "a node without a name stops startup");
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }

            return Task.CompletedTask;
        }

        private static async Task BalanceAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                BalanceScope s = await ScopeAsync(h, "balance", ct).ConfigureAwait(false);
                await SeedEverywhereAsync(h, s, ct).ConfigureAwait(false);

                for (int i = 0; i < _Requests; i++) await ExpectReadAsync(h, s, "read " + i, ct).ConfigureAwait(false);
                long[] counts = await WaitReadsAsync(h, s, _Requests, ct).ConfigureAwait(false);
                Check.Equal((long)_Requests, counts[0] + counts[1], "every read reached exactly one node: " + counts[0] + " + " + counts[1]);
                Check.True(counts[0] >= _Requests / 4 && counts[1] >= _Requests / 4, "both nodes served a fair share of the reads: " + counts[0] + " and " + counts[1]);

                JsonElement nodes = await ProxyNodesAsync(h, ct).ConfigureAwait(false);
                Check.Equal(2L, nodes.GetProperty("totalRecords").GetInt64(), "the proxy API lists both nodes");
                for (int i = 0; i < 2; i++)
                {
                    JsonElement node = Node(nodes, WardenHarness.NodeName(i));
                    Check.Equal("127.0.0.1", node.GetProperty("hostname").GetString(), "node " + i + " host");
                    Check.Equal(new Uri(h.Nodes[i].BaseUrl).Port, node.GetProperty("port").GetInt32(), "node " + i + " REST port");
                    Check.True(node.GetProperty("healthy").GetBoolean(), "node " + i + " healthy");
                    Check.Equal(6, node.GetProperty("surfaces").GetArrayLength(), "node " + i + " has every surface");
                }

                Check.False(await DegradedAsync(h, ct).ConfigureAwait(false), "readiness is not degraded with both nodes in rotation");
            }
        }

        /// <summary>
        /// Both TCP surfaces, one after the other: four sessions leave two on each node, the two on one node close, and the
        /// next two both go to that node. Round robin would send one of them to each.
        /// </summary>
        private static async Task TcpLeastConnectionsAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                BalanceScope s = await ScopeAsync(h, "tcpleast", ct).ConfigureAwait(false);
                await TcpLeastAsync(h, DataPlaneIds.RespOrigin, () => RespSessionAsync(h, s, ct), ct).ConfigureAwait(false);
                await TcpLeastAsync(h, DataPlaneIds.McpTcpOrigin, () => McpTcpSessionAsync(h, s, ct), ct).ConfigureAwait(false);
            }
        }

        private static async Task TcpLeastAsync(WardenHarness h, string surface, Func<Task<IDisposable>> open, CancellationToken ct)
        {
            List<IDisposable>[] sessions = new List<IDisposable>[] { new List<IDisposable>(), new List<IDisposable>() };
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    long[] before = await TcpCountsAsync(h, surface, ct).ConfigureAwait(false);
                    IDisposable session = await open().ConfigureAwait(false);
                    long[] after = await TcpCountsAsync(h, surface, ct).ConfigureAwait(false);
                    Check.Equal(before[0] + before[1] + 1, after[0] + after[1], surface + ": session " + i + " has one connection to a node");
                    sessions[after[0] > before[0] ? 0 : 1].Add(session);
                }

                Check.Equal(2, sessions[0].Count, surface + ": four sessions leave two on each node");
                foreach (IDisposable session in sessions[1]) session.Dispose();
                sessions[1].Clear();
                await WaitTcpAsync(h, surface, 2, 0, ct).ConfigureAwait(false);

                sessions[1].Add(await open().ConfigureAwait(false));
                sessions[1].Add(await open().ConfigureAwait(false));
                await WaitTcpAsync(h, surface, 2, 2, ct).ConfigureAwait(false);
            }
            finally
            {
                foreach (List<IDisposable> list in sessions)
                {
                    foreach (IDisposable session in list) session.Dispose();
                }
            }
        }

        private static async Task<IDisposable> RespSessionAsync(WardenHarness h, BalanceScope s, CancellationToken ct)
        {
            RespPushClient client = await h.RespAsync(ct).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await client.CommandAsync("AUTH", s.Secret.Credential.AccessKey, s.Secret.SecretKey).ConfigureAwait(false), "RESP sign-in");
            Check.Equal("+PONG\r\n", await client.CommandAsync("PING").ConfigureAwait(false), "RESP ping");
            return client;
        }

        private static async Task<IDisposable> McpTcpSessionAsync(WardenHarness h, BalanceScope s, CancellationToken ct)
        {
            McpTcpTestClient client = await h.McpTcpAsync(false, ct).ConfigureAwait(false);
            string auth = await client.CallAsync(WardenMcpHttpClient.Request(1, "warden/authenticate", "{\"accessKey\":\"" + s.Secret.Credential.AccessKey + "\",\"secretKey\":\"" + s.Secret.SecretKey + "\"}"), "1", ct).ConfigureAwait(false);
            Check.True(auth.Contains("\"authenticated\":true", StringComparison.Ordinal), "MCP over TCP sign-in: " + auth);
            string init = await client.CallAsync(WardenMcpHttpClient.Request(2, "initialize", "{\"protocolVersion\":\"" + WardenMcpHttpClient.ProtocolVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"balance\",\"version\":\"1\"}}"), "2", ct).ConfigureAwait(false);
            Check.True(init.Contains("\"result\"", StringComparison.Ordinal), "MCP over TCP initializes: " + init);
            return client;
        }

        private static async Task<long[]> TcpCountsAsync(WardenHarness h, string surface, CancellationToken ct)
        {
            JsonElement nodes = await ProxyNodesAsync(h, ct).ConfigureAwait(false);
            long[] counts = new long[h.Nodes.Count];
            for (int i = 0; i < counts.Length; i++)
            {
                string origin = DataPlaneIds.NodeOrigin(surface, WardenHarness.NodeName(i));
                bool found = false;
                foreach (JsonElement entry in Node(nodes, WardenHarness.NodeName(i)).GetProperty("surfaces").EnumerateArray())
                {
                    if (entry.GetProperty("origin").GetString() != origin && entry.GetProperty("instance").GetString() != origin) continue;
                    counts[i] = entry.GetProperty("tcpConnections").GetInt64();
                    found = true;
                }

                Check.True(found, "the proxy API lists " + origin + ": " + nodes);
            }

            return counts;
        }

        private static async Task WaitTcpAsync(WardenHarness h, string surface, long first, long second, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                long[] counts = await TcpCountsAsync(h, surface, ct).ConfigureAwait(false);
                if (counts[0] == first && counts[1] == second) return;
                if (DateTime.UtcNow > deadline) throw new Exception("Assertion failed: " + surface + " has " + counts[0] + " and " + counts[1] + " sessions, expected " + first + " and " + second);
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }

        private static void CheckTcpBalancing(SwitchboardConfiguration config)
        {
            Check.Equal(2, config.TcpEndpoints.Count, "RESP and MCP over TCP");
            foreach (TcpEndpoint endpoint in config.TcpEndpoints) Check.Equal(LoadBalancingMode.LeastConnections, endpoint.LoadBalancing, "TCP endpoint " + endpoint.Identifier + " balances by open connections");
        }

        private static async Task FileCallsAsync(CancellationToken ct)
        {
            // Two nodes behind one name, on one port: DNS answers their addresses in another order each time.
            if (!Socket.OSSupportsIPv6) return;
            int port = WardenTestPorts.Free();
            IPAddress[] both = new[] { IPAddress.Loopback, IPAddress.IPv6Loopback };
            int lookups = 0;
            Task<IPAddress[]> Rotating(string host, CancellationToken token)
            {
                return Task.FromResult(Interlocked.Increment(ref lookups) % 2 == 1 ? new[] { both[0], both[1] } : new[] { both[1], both[0] });
            }

            using (FakeFileNode first = new FakeFileNode(both[0], port, "first"))
            using (FakeFileNode second = new FakeFileNode(both[1], port, "second"))
            using (NfsNodeClient client = new NfsNodeClient(NodeEndpointList.Single("nodes.test", port), 64, TimeSpan.FromSeconds(10), resolve: Rotating))
            {
                List<Task<FileWriteResult>> writes = new List<Task<FileWriteResult>>();
                for (int i = 0; i < 40; i++) writes.Add(client.WriteAsync("c", 1, i, new byte[] { 1 }, false, ct));
                HashSet<string?> verifiers = new HashSet<string?>();
                foreach (FileWriteResult written in await Task.WhenAll(writes).ConfigureAwait(false)) verifiers.Add(written.WriteVerifier);
                Check.Equal(1, verifiers.Count, "parallel writes reach one node");
                string? used = (await client.CommitAsync("c", 1, ct).ConfigureAwait(false)).WriteVerifier;
                Check.True(verifiers.Contains(used), "and the commit reaches the same one");
                Check.Equal("nodes.test:" + port, used == "first" ? first.LastHost : second.LastHost, "the node sees the configured name");

                (used == "first" ? first : second).Dispose();
                string? next = null;
                for (int i = 0; i < 50 && next == null; i++)
                {
                    try
                    {
                        next = (await client.CommitAsync("c", 1, ct).ConfigureAwait(false)).WriteVerifier;
                    }
                    catch (System.IO.IOException)
                    {
                        // A connection that was open when the node stopped.
                    }
                }

                Check.Equal(used == "first" ? "second" : "first", next, "calls move to the other node when the first is gone");
            }

            // A node that came back on another address is found by a new lookup, within the call that missed it.
            IPAddress[] answer = new[] { both[1] };
            using (FakeFileNode moved = new FakeFileNode(both[0], port, "moved"))
            using (NfsNodeClient client = new NfsNodeClient(NodeEndpointList.Single("nodes.test", port), 4, TimeSpan.FromSeconds(10), connectTimeoutMs: 500, resolve: (host, token) =>
            {
                IPAddress[] now = answer;
                answer = new[] { both[0] };
                return Task.FromResult(now);
            }))
            {
                Check.Equal("moved", (await client.CommitAsync("c", 1, ct).ConfigureAwait(false)).WriteVerifier, "a node that moved");
            }

            // An address nothing answers on (RFC 5737) is passed over after the connect timeout, not after the call's own.
            using (FakeFileNode live = new FakeFileNode(both[0], port, "live"))
            using (NfsNodeClient client = new NfsNodeClient(NodeEndpointList.Single("nodes.test", port), 4, TimeSpan.FromSeconds(30), connectTimeoutMs: 500, resolve: (host, token) => Task.FromResult(new[] { IPAddress.Parse("192.0.2.1"), both[0] })))
            {
                Stopwatch watch = Stopwatch.StartNew();
                Check.Equal("live", (await client.CommitAsync("c", 1, ct).ConfigureAwait(false)).WriteVerifier, "the node that answers");
                Check.True(watch.Elapsed < TimeSpan.FromSeconds(10), "within the connect timeout, not " + watch.Elapsed);
            }
        }

        private static async Task AnyNodeAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                BalanceScope s = await ScopeAsync(h, "anynode", ct).ConfigureAwait(false);

                // The container exists on both nodes under the one backend name Warden chose, as it would on a cluster.
                for (int i = 0; i < 2; i++)
                {
                    WardenRestReply direct = await h.HttpAsync(HttpMethod.Head, h.Nodes[i].BaseUrl.TrimEnd('/') + "/v1.0/containers/" + s.BackendName, null, null, ct).ConfigureAwait(false);
                    Check.Equal(200, direct.Status, "node " + i + " holds the backend container " + s.BackendName);
                }

                // Container reads through Warden: every one succeeds, and both nodes answer some, so the frontend name
                // resolves to the same backend container whichever node serves it.
                for (int i = 0; i < 10; i++)
                {
                    WardenRestReply read = await h.RestAsync(HttpMethod.Get, "/v1.0/containers/" + s.Name, s.Headers, null, ct).ConfigureAwait(false);
                    Check.Equal(200, read.Status, "container read " + i + " through Warden: " + read);
                    Check.True(read.Body.Contains(s.Name, StringComparison.Ordinal) && !read.Body.Contains(s.BackendName, StringComparison.Ordinal), "the answer names the frontend container only: " + read.Body);
                }

                long[] containerReads = await WaitCountsAsync(h, "GET", "/v1.0/containers/" + s.BackendName, 10, ct).ConfigureAwait(false);
                Check.True(containerReads[0] > 0 && containerReads[1] > 0, "both nodes served container reads: " + containerReads[0] + " and " + containerReads[1]);

                // Objects: written through Warden until each node has served a write. Each write lands under the same
                // backend container whichever node takes it; reads through Warden then succeed from either node.
                await SeedEverywhereAsync(h, s, ct).ConfigureAwait(false);
                for (int i = 0; i < 10; i++) await ExpectReadAsync(h, s, "object read " + i, ct).ConfigureAwait(false);
                long[] objectReads = await WaitReadsAsync(h, s, 10, ct).ConfigureAwait(false);
                Check.True(objectReads[0] > 0 && objectReads[1] > 0, "both nodes served object reads: " + objectReads[0] + " and " + objectReads[1]);

                // An S3 read of the same object through Warden works too, whichever node the S3 surface picks.
                using (Amazon.S3.AmazonS3Client s3 = h.S3Client(s.Secret))
                {
                    for (int i = 0; i < 4; i++)
                    {
                        using (Amazon.S3.Model.GetObjectResponse get = await s3.GetObjectAsync(s.Name, s.Key, ct).ConfigureAwait(false))
                        using (StreamReader body = new StreamReader(get.ResponseStream))
                        {
                            Check.Equal(_Body, await body.ReadToEndAsync(ct).ConfigureAwait(false), "S3 read " + i + " through Warden");
                        }
                    }
                }
            }
        }

        private static async Task NodeStopsAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                BalanceScope s = await ScopeAsync(h, "nodestops", ct).ConfigureAwait(false);
                await SeedEverywhereAsync(h, s, ct).ConfigureAwait(false);
                Check.False(await DegradedAsync(h, ct).ConfigureAwait(false), "not degraded before the stop");

                await h.StopNodeAsync(1, ct).ConfigureAwait(false);

                // At once, before any health check notices: a read sent to the stopped node cannot connect, and Warden's
                // Switchboard retries it on the other node.
                for (int i = 0; i < _Requests; i++) await ExpectReadAsync(h, s, "read " + i + " right after the stop", ct).ConfigureAwait(false);

                // Readiness: still ready (a node serves), but degraded, naming the node that is down.
                DateTime deadline = DateTime.UtcNow.AddSeconds(20);
                bool degraded = false;
                while (DateTime.UtcNow < deadline && !degraded)
                {
                    degraded = await DegradedAsync(h, ct).ConfigureAwait(false);
                    if (!degraded) await Task.Delay(200, ct).ConfigureAwait(false);
                }

                Check.True(degraded, "readiness reports degraded once the stopped node fails its health checks");
                JsonElement ready = await ReadyAsync(h, ct).ConfigureAwait(false);
                Check.True(ready.GetProperty("ready").GetBoolean(), "the replica stays ready with one node: " + ready);
                Check.True(ReadinessCheck(ready, "proxy").GetProperty("detail").GetString()!.Contains(WardenHarness.NodeName(1), StringComparison.Ordinal), "the proxy check names the stopped node: " + ready);
                JsonElement nodes = await ProxyNodesAsync(h, ct).ConfigureAwait(false);
                Check.False(Node(nodes, WardenHarness.NodeName(1)).GetProperty("healthy").GetBoolean(), "the proxy API shows the stopped node unhealthy");
                Check.True(Node(nodes, WardenHarness.NodeName(0)).GetProperty("healthy").GetBoolean(), "and the other one healthy");

                // Every later read is served by the remaining node.
                for (int i = 0; i < 10; i++) await ExpectReadAsync(h, s, "read " + i + " after the failover", ct).ConfigureAwait(false);
                long total = _Requests + 10;
                long served = await WaitNodeAsync(h, 0, "GET", s.ObjectPath, total, ct).ConfigureAwait(false);
                Check.Equal(total, served, "the remaining node served every read after the stop");

                // New writes and container creates still work.
                WardenRestReply write = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/" + s.Name + "/object?key=after.txt", s.Headers, new StringContent("after", Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                Check.True(write.Status == 200 || write.Status == 201, "a write after the stop: " + write);
                WardenRestReply create = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", s.Headers, "{\"Name\":\"created-after\"}", ct).ConfigureAwait(false);
                Check.Equal(201, create.Status, "a container create after the stop reaches the remaining node: " + create);
            }
        }

        private static async Task DrainAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(ct).ConfigureAwait(false))
            {
                BalanceScope s = await ScopeAsync(h, "drain", ct).ConfigureAwait(false);
                await SeedEverywhereAsync(h, s, ct).ConfigureAwait(false);
                Dictionary<string, string> admin = WardenHarness.Bearer(await h.AdminTokenAsync(ct).ConfigureAwait(false), null);
                string drained = WardenHarness.NodeName(1);

                WardenRestReply drain = await h.HttpAsync(HttpMethod.Post, h.ManagementUrl + "/v1.0/proxy/nodes/" + drained + "/drain", admin, null, ct).ConfigureAwait(false);
                Check.Equal(200, drain.Status, "drain by node name: " + drain);
                using (JsonDocument doc = drain.Json())
                {
                    Check.Equal(drained, doc.RootElement.GetProperty("id").GetString(), "the answer names the node");
                    Check.True(doc.RootElement.GetProperty("draining").GetBoolean(), "the node is draining");
                    foreach (JsonElement surface in doc.RootElement.GetProperty("surfaces").EnumerateArray())
                    {
                        Check.True(surface.GetProperty("draining").GetBoolean(), "every surface of the node drains: " + surface.GetProperty("origin").GetString());
                    }
                }

                Lease? row = await h.Server.Database!.Leases.ReadAsync(PepperX.Warden.Server.DataPlane.ProxyControl.DrainLeasePrefix + drained, ct).ConfigureAwait(false);
                Check.True(row != null, "the drain is recorded under the node's name");
                Check.False(await DegradedAsync(h, ct).ConfigureAwait(false), "a drained node is out of rotation on purpose, so readiness is not degraded");

                for (int i = 0; i < _Requests; i++) await ExpectReadAsync(h, s, "read " + i + " during the drain", ct).ConfigureAwait(false);
                long served = await WaitNodeAsync(h, 0, "GET", s.ObjectPath, _Requests, ct).ConfigureAwait(false);
                Check.Equal((long)_Requests, served, "the other node served every read during the drain");
                Check.Equal(0L, await h.NodeRequestsAsync(1, "GET", s.ObjectPath, ct).ConfigureAwait(false), "the drained node served none");

                WardenRestReply undrain = await h.HttpAsync(HttpMethod.Post, h.ManagementUrl + "/v1.0/proxy/nodes/" + Uri.EscapeDataString(DataPlaneIds.NodeOrigin(DataPlaneIds.RestOrigin, drained)) + "/undrain", admin, null, ct).ConfigureAwait(false);
                Check.Equal(200, undrain.Status, "undrain by origin identifier: " + undrain);
                for (int i = 0; i < _Requests; i++) await ExpectReadAsync(h, s, "read " + i + " after the drain", ct).ConfigureAwait(false);
                long back = await WaitNodeAsync(h, 1, "GET", s.ObjectPath, 1, ct).ConfigureAwait(false);
                Check.True(back > 0, "the undrained node takes reads again");
            }
        }

        private static Task<WardenHarness> StartAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.Balanced = true;
            options.NodeCount = 2;
            return WardenHarness.StartAsync(options, ct);
        }

        private static async Task<BalanceScope> ScopeAsync(WardenHarness h, string name, CancellationToken ct)
        {
            Tenant tenant = await h.TenantAsync(name, ct).ConfigureAwait(false);
            CredentialSecret secret = await h.CredentialAsync(tenant.Id, "admin@" + name + ".example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false);
            BalanceScope s = new BalanceScope();
            s.Name = name;
            s.Secret = secret;
            s.Headers = WardenHarness.Headers(secret);
            WardenRestReply create = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", s.Headers, "{\"Name\":\"" + name + "\"}", ct).ConfigureAwait(false);
            Check.Equal(201, create.Status, "container created through Warden: " + create);
            FrontendContainer container = (await h.Server.Namespace!.ResolveAsync(tenant.Id, name, ct).ConfigureAwait(false))!;
            s.BackendName = container.BackendName;
            s.ObjectPath = "/v1.0/containers/" + s.BackendName + "/object";
            return s;
        }

        /// <summary>
        /// Write the object through Warden until each node has served one of the writes (checked on each node directly
        /// with HEAD, so no GET is counted). Memory nodes share nothing, so this puts the object where a shared cluster
        /// would already have it; every write goes to the same backend container whichever node takes it.
        /// </summary>
        private static async Task SeedEverywhereAsync(WardenHarness h, BalanceScope s, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                WardenRestReply write = await h.HttpAsync(HttpMethod.Put, h.RestUrl + "/v1.0/containers/" + s.Name + "/object?key=" + s.Key, s.Headers, new StringContent(_Body, Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                Check.True(write.Status == 200 || write.Status == 201, "write " + attempt + " through Warden: " + write);
                bool everywhere = true;
                for (int i = 0; i < h.Nodes.Count; i++)
                {
                    WardenRestReply head = await h.HttpAsync(HttpMethod.Head, h.Nodes[i].BaseUrl.TrimEnd('/') + s.ObjectPath + "?key=" + s.Key, null, null, ct).ConfigureAwait(false);
                    if (head.Status != 200) everywhere = false;
                }

                if (everywhere) return;
            }

            throw new Exception("Assertion failed: twenty writes through Warden never reached both nodes");
        }

        private static async Task ExpectReadAsync(WardenHarness h, BalanceScope s, string what, CancellationToken ct)
        {
            WardenRestReply read = await h.HttpAsync(HttpMethod.Get, h.RestUrl + "/v1.0/containers/" + s.Name + "/object?key=" + s.Key, s.Headers, null, ct).ConfigureAwait(false);
            Check.Equal(200, read.Status, what + ": " + read);
            Check.Equal(_Body, read.Body, what + " returns the object");
        }

        private static Task<long[]> WaitReadsAsync(WardenHarness h, BalanceScope s, long total, CancellationToken ct)
        {
            return WaitCountsAsync(h, "GET", s.ObjectPath, total, ct);
        }

        /// <summary>
        /// Each node's count of requests matching the method and path, read until together they reach
        /// <paramref name="total"/> (request history is written in the background) or 10 seconds pass.
        /// </summary>
        private static async Task<long[]> WaitCountsAsync(WardenHarness h, string method, string path, long total, CancellationToken ct)
        {
            long[] counts = new long[h.Nodes.Count];
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                long sum = 0;
                for (int i = 0; i < counts.Length; i++)
                {
                    counts[i] = await h.NodeRequestsAsync(i, method, path, ct).ConfigureAwait(false);
                    sum += counts[i];
                }

                if (sum >= total || DateTime.UtcNow > deadline) return counts;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }

        private static async Task<long> WaitNodeAsync(WardenHarness h, int index, string method, string path, long atLeast, CancellationToken ct)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                long count = await h.NodeRequestsAsync(index, method, path, ct).ConfigureAwait(false);
                if (count >= atLeast || DateTime.UtcNow > deadline) return count;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }

        private static async Task<JsonElement> ProxyNodesAsync(WardenHarness h, CancellationToken ct)
        {
            Dictionary<string, string> admin = WardenHarness.Bearer(await h.AdminTokenAsync(ct).ConfigureAwait(false), null);
            WardenRestReply reply = await h.HttpAsync(HttpMethod.Get, h.ManagementUrl + "/v1.0/proxy/nodes", admin, null, ct).ConfigureAwait(false);
            Check.Equal(200, reply.Status, "proxy nodes: " + reply);
            using (JsonDocument doc = reply.Json())
            {
                return doc.RootElement.Clone();
            }
        }

        private static JsonElement Node(JsonElement nodes, string id)
        {
            foreach (JsonElement node in nodes.GetProperty("objects").EnumerateArray())
            {
                if (node.GetProperty("id").GetString() == id) return node;
            }

            throw new Exception("Assertion failed: no node " + id + " in " + nodes);
        }

        private static async Task<JsonElement> ReadyAsync(WardenHarness h, CancellationToken ct)
        {
            WardenRestReply reply = await h.HttpAsync(HttpMethod.Get, h.ManagementUrl + "/v1.0/api/ready", null, null, ct).ConfigureAwait(false);
            using (JsonDocument doc = reply.Json())
            {
                return doc.RootElement.Clone();
            }
        }

        private static async Task<bool> DegradedAsync(WardenHarness h, CancellationToken ct)
        {
            JsonElement ready = await ReadyAsync(h, ct).ConfigureAwait(false);
            return ReadinessCheck(ready, "proxy").GetProperty("degraded").GetBoolean();
        }

        private static JsonElement ReadinessCheck(JsonElement ready, string name)
        {
            foreach (JsonElement check in ready.GetProperty("checks").EnumerateArray())
            {
                if (check.GetProperty("name").GetString() == name) return check;
            }

            throw new Exception("Assertion failed: readiness has no " + name + " check: " + ready);
        }

        private static OriginServer Find(SwitchboardConfiguration config, string id)
        {
            foreach (OriginServer origin in config.Origins)
            {
                if (origin.Identifier == id) return origin;
            }

            throw new Exception("Assertion failed: no origin " + id);
        }
    }
}
