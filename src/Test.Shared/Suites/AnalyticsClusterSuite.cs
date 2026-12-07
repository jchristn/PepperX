namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Reflection;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Analytics;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Server;
    using Touchstone.Core;

    /// <summary>
    /// T-ANL-43 to T-ANL-50 (M25-16), two Durable nodes on one database: node sums, the node filter, the
    /// cluster-scope sampler and its failover, stopped and lagging nodes, clock skew, merged percentiles, and
    /// concurrent flushes.
    /// </summary>
    public static class AnalyticsClusterSuite
    {
        #region Private-Members

        private const string SuiteId = "AnalyticsCluster";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-ANL-43", "Different loads on two nodes sum exactly", skip, async ct =>
            {
                await using (TwoNodeCluster cluster = await StartAsync(ct))
                {
                    await LoadAsync(cluster, 0, "SET", 5, ct);
                    await LoadAsync(cluster, 1, "SET", 7, ct);
                    await FlushBothAsync(cluster, ct);
                    foreach (int node in new int[] { 0, 1 })
                    {
                        JsonElement b = await ViewAsync(cluster, node, "breakdown?range=hour&protocol=resp", ct);
                        Check.Equal(12L, AnalyticsTestApi.RowCount(b, "SET"), "both nodes' SETs, read on node " + node);
                        JsonElement s = await ViewAsync(cluster, node, "series?range=hour&protocol=resp&operation=SET", ct);
                        Check.Equal(12L, AnalyticsTestApi.TotalCount(s), "series totals on node " + node);
                        Check.Equal(2, s.GetProperty("Nodes").GetArrayLength(), "both nodes listed");
                    }
                }
            }));

            cases.Add(Case("T-ANL-44", "The node filter isolates one node", skip, async ct =>
            {
                await using (TwoNodeCluster cluster = await StartAsync(ct))
                {
                    await LoadAsync(cluster, 0, "SET", 5, ct);
                    await LoadAsync(cluster, 1, "SET", 7, ct);
                    await FlushBothAsync(cluster, ct);
                    JsonElement a = await ViewAsync(cluster, 1, "breakdown?range=hour&protocol=resp&node=node-a", ct);
                    JsonElement b = await ViewAsync(cluster, 0, "breakdown?range=hour&protocol=resp&node=node-b", ct);
                    Check.Equal(5L, AnalyticsTestApi.RowCount(a, "SET"), "node-a alone");
                    Check.Equal(7L, AnalyticsTestApi.RowCount(b, "SET"), "node-b alone");
                    JsonElement byNode = await ViewAsync(cluster, 0, "breakdown?range=hour&protocol=resp&groupBy=node", ct);
                    Check.Equal(5L + 1, AnalyticsTestApi.RowCount(byNode, "node-a"), "grouped by node: node-a (SETs and the CLIENT call)");
                }
            }));

            cases.Add(Case("T-ANL-45", "Cluster-scope gauges are written once per interval with two nodes", skip, async ct =>
            {
                await using (TwoNodeCluster cluster = await StartAsync(ct))
                {
                    await cluster.NodeB.Analytics!.SampleNowAsync(ct);
                    JsonElement onlyB = await ViewAsync(cluster, 1, "gauges?range=hour&metric=ContainerCount", ct);
                    Check.Equal(0L, SampleCount(onlyB, "ContainerCount"), "node-b writes no cluster-scope sample");
                    await cluster.NodeA.Analytics!.SampleNowAsync(ct);
                    JsonElement g = await ViewAsync(cluster, 1, "gauges?range=hour&metric=ContainerCount,Connections&groupBy=node", ct);
                    Check.Equal(1L, SampleCount(g, "ContainerCount"), "one cluster-scope sample, from node-a");
                    Check.Equal(2L, SampleCount(g, "Connections"), "a node-scope sample from each node");
                }
            }));

            cases.Add(Case("T-ANL-46", "The cluster sampler moves to the other node when the first stops", skip, async ct =>
            {
                await using (TwoNodeCluster cluster = await StartAsync(ct))
                {
                    await cluster.NodeB.Analytics!.SampleNowAsync(ct);
                    JsonElement before = await ViewAsync(cluster, 1, "gauges?range=hour&metric=ContainerCount", ct);
                    Check.Equal(0L, SampleCount(before, "ContainerCount"), "node-b is not the sampler while node-a lives");
                    await cluster.NodeA.StopAsync();
                    await Db(cluster.NodeB).Nodes.DeleteAsync("node-a", ct);
                    await cluster.NodeB.Analytics.SampleNowAsync(ct);
                    JsonElement after = await ViewAsync(cluster, 1, "gauges?range=hour&metric=ContainerCount", ct);
                    Check.Equal(1L, SampleCount(after, "ContainerCount"), "node-b samples once node-a is gone");
                }
            }));

            cases.Add(Case("T-ANL-47", "A stopped node's rows still count, and a lagging live node sets Partial", skip, async ct =>
            {
                await using (TwoNodeCluster cluster = await StartAsync(ct))
                {
                    await LoadAsync(cluster, 0, "SET", 5, ct);
                    await LoadAsync(cluster, 1, "SET", 7, ct);
                    await FlushBothAsync(cluster, ct);
                    await cluster.NodeA.StopAsync();
                    JsonElement b = await ViewAsync(cluster, 1, "breakdown?range=hour&protocol=resp", ct);
                    Check.Equal(12L, AnalyticsTestApi.RowCount(b, "SET"), "node-a's rows still count");
                    Check.False(b.GetProperty("Partial").GetBoolean(), "not partial yet");

                    // A third node that is alive (fresh heartbeat) but last flushed ten minutes ago.
                    IMetadataDatabaseDriver db = Db(cluster.NodeB);
                    await db.Nodes.UpsertHeartbeatAsync(new NodeRecord { Id = "node-z", Hostname = "z", StartedUtc = DateTime.UtcNow.AddHours(-1), LastHeartbeatUtc = DateTime.UtcNow }, ct);
                    AnalyticsMinuteRollup old = AnalyticsRollupSuite.BuildMinute(AnalyticsTiers.Floor(DateTime.UtcNow.AddMinutes(-10), 1), 3);
                    await new AnalyticsRollupWriter(cluster.NodeB.Analytics!.Store, "node-z", null).WriteMinuteAsync(old, ct);
                    JsonElement lagging = await ViewAsync(cluster, 1, "breakdown?range=hour&protocol=resp", ct);
                    Check.True(lagging.GetProperty("Partial").GetBoolean(), "a live node behind on its flushes sets Partial");
                }
            }));

            cases.Add(Case("T-ANL-48", "Two seconds of clock skew stays within one bucket", skip, async ct =>
            {
                await using (TwoNodeCluster cluster = await StartAsync(ct))
                {
                    IAnalyticsStore store = cluster.NodeA.Analytics!.Store;
                    DateTime minute = AnalyticsTiers.Floor(DateTime.UtcNow.AddMinutes(-5), 1);
                    // Mid-minute: node-b's clock two seconds ahead lands in the same bucket.
                    await WriteAtAsync(store, "node-x", minute.AddSeconds(30), 4, ct);
                    await WriteAtAsync(store, "node-y", minute.AddSeconds(32), 6, ct);
                    // At a boundary: the skewed node lands in the next bucket, never further.
                    await WriteAtAsync(store, "node-x", minute.AddMinutes(-2).AddSeconds(59), 3, ct);
                    await WriteAtAsync(store, "node-y", minute.AddMinutes(-2).AddSeconds(61), 2, ct);
                    JsonElement s = await ViewAsync(cluster, 0, "series?range=hour&protocol=resp&operation=SKEW", ct);
                    Dictionary<DateTime, long> counts = new Dictionary<DateTime, long>();
                    foreach (JsonElement series in s.GetProperty("Series").EnumerateArray())
                    {
                        foreach (JsonElement p in series.GetProperty("Points").EnumerateArray())
                        {
                            long c = p.GetProperty("Count").GetInt64();
                            if (c == 0) continue;
                            DateTime at = p.GetProperty("BucketStartUtc").GetDateTime().ToUniversalTime();
                            long existing;
                            counts.TryGetValue(at, out existing);
                            counts[at] = existing + c;
                        }
                    }
                    Check.Equal(10L, counts.ContainsKey(minute) ? counts[minute] : 0, "skewed writes in one bucket");
                    Check.Equal(3L, counts.ContainsKey(minute.AddMinutes(-2)) ? counts[minute.AddMinutes(-2)] : 0, "boundary: the first node's bucket");
                    Check.Equal(2L, counts.ContainsKey(minute.AddMinutes(-1)) ? counts[minute.AddMinutes(-1)] : 0, "boundary: the skewed node one bucket on");
                }
            }));

            cases.Add(Case("T-ANL-49", "Percentiles of the merged nodes equal those of the union", skip, async ct =>
            {
                await using (TwoNodeCluster cluster = await StartAsync(ct))
                {
                    await LoadAsync(cluster, 0, "PING", 40, ct);
                    using (RawResp resp = await RawResp.ConnectAsync("127.0.0.1:" + cluster.RespPort(1), ct))
                    {
                        string big = new string('x', 256 * 1024);
                        for (int i = 0; i < 20; i++) await resp.CommandAsync("SET", "big" + i, big);
                        for (int i = 0; i < 20; i++) await resp.CommandAsync("PING");
                    }
                    await FlushBothAsync(cluster, ct);
                    JsonElement merged = await ViewAsync(cluster, 0, "histogram?range=hour&protocol=resp&measure=total", ct);
                    JsonElement a = await ViewAsync(cluster, 0, "histogram?range=hour&protocol=resp&measure=total&node=node-a", ct);
                    JsonElement b = await ViewAsync(cluster, 0, "histogram?range=hour&protocol=resp&measure=total&node=node-b", ct);
                    Check.Equal(a.GetProperty("Count").GetInt64() + b.GetProperty("Count").GetInt64(), merged.GetProperty("Count").GetInt64(), "counts add");
                    Dictionary<string, long> union = new Dictionary<string, long>();
                    foreach (JsonElement h in new JsonElement[] { a, b })
                    {
                        foreach (JsonElement bin in h.GetProperty("Bins").EnumerateArray())
                        {
                            string key = bin.GetProperty("LowerBound").GetDouble().ToString("R");
                            long existing;
                            union.TryGetValue(key, out existing);
                            union[key] = existing + bin.GetProperty("Count").GetInt64();
                        }
                    }
                    foreach (JsonElement bin in merged.GetProperty("Bins").EnumerateArray())
                    {
                        string key = bin.GetProperty("LowerBound").GetDouble().ToString("R");
                        long expected;
                        union.TryGetValue(key, out expected);
                        Check.Equal(expected, bin.GetProperty("Count").GetInt64(), "bin at " + key);
                    }
                    JsonElement ping = AnalyticsTestApi.Row(await ViewAsync(cluster, 0, "breakdown?range=hour&protocol=resp", ct), "PING")!.Value;
                    Check.Equal(60L, ping.GetProperty("Count").GetInt64(), "PINGs of both nodes");
                    Check.True(ping.GetProperty("Total").GetProperty("P99Ms").GetDouble() >= ping.GetProperty("Total").GetProperty("P50Ms").GetDouble(), "ordered percentiles");
                }
            }));

            cases.Add(Case("T-ANL-50", "Concurrent flushes from both nodes raise no conflict", skip, async ct =>
            {
                await using (TwoNodeCluster cluster = await StartAsync(ct))
                {
                    long failedBefore = cluster.NodeA.Analytics!.Flush.FailedFlushes + cluster.NodeB.Analytics!.Flush.FailedFlushes;
                    Task load = Task.WhenAll(LoadAsync(cluster, 0, "SET", 300, ct), LoadAsync(cluster, 1, "SET", 300, ct));
                    List<Task<bool>> flushes = new List<Task<bool>>();
                    for (int i = 0; i < 20; i++)
                    {
                        flushes.Add(cluster.NodeA.Analytics.Flush.FlushNowAsync(ct));
                        flushes.Add(cluster.NodeB.Analytics.Flush.FlushNowAsync(ct));
                        await Task.Delay(5, ct);
                    }
                    await load;
                    await Task.WhenAll(flushes);
                    await FlushBothAsync(cluster, ct);
                    long failed = cluster.NodeA.Analytics.Flush.FailedFlushes + cluster.NodeB.Analytics.Flush.FailedFlushes - failedBefore;
                    Check.Equal(0L, failed, "no failed flush");
                    JsonElement b = await ViewAsync(cluster, 0, "breakdown?range=hour&protocol=resp", ct);
                    Check.Equal(600L, AnalyticsTestApi.RowCount(b, "SET"), "every SET counted exactly once");
                }
            }));

            return new TestSuiteDescriptor(SuiteId, "Analytics on two Durable nodes (T-ANL-43 to 50)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(SuiteId, id, id + " " + name, body, skipReason: skip);
        }

        private static Task<TwoNodeCluster> StartAsync(CancellationToken ct)
        {
            return TwoNodeCluster.StartAsync(s => s.Analytics.KeySampleRate = 1, ct);
        }

        private static async Task LoadAsync(TwoNodeCluster cluster, int node, string command, int count, CancellationToken ct)
        {
            using (RawResp resp = await RawResp.ConnectAsync("127.0.0.1:" + cluster.RespPort(node), ct))
            {
                await resp.CommandAsync("CLIENT", "SETINFO", "LIB-NAME", "touchstone");
                for (int i = 0; i < count; i++)
                {
                    if (command == "SET") await resp.CommandAsync("SET", "k" + node + "-" + i, "v");
                    else await resp.CommandAsync(command);
                }
            }
        }

        private static async Task FlushBothAsync(TwoNodeCluster cluster, CancellationToken ct)
        {
            await cluster.NodeA.Analytics!.Flush.FlushNowAsync(ct);
            await cluster.NodeB.Analytics!.Flush.FlushNowAsync(ct);
        }

        private static async Task<JsonElement> ViewAsync(TwoNodeCluster cluster, int node, string view, CancellationToken ct)
        {
            int port = node == 0 ? cluster.SettingsA.Rest.Port : cluster.SettingsB.Rest.Port;
            using (HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = TimeSpan.FromSeconds(30) })
            using (HttpResponseMessage response = await http.GetAsync(AnalyticsTestApi.Prefix + view, ct))
            {
                string text = await response.Content.ReadAsStringAsync(ct);
                Check.Equal(200, (int)response.StatusCode, view + ": " + text);
                using (JsonDocument doc = JsonDocument.Parse(text))
                {
                    return doc.RootElement.Clone();
                }
            }
        }

        private static long SampleCount(JsonElement gauges, string metric)
        {
            long n = 0;
            foreach (JsonElement s in gauges.GetProperty("Series").EnumerateArray())
            {
                if (s.GetProperty("Metric").GetString() != metric) continue;
                foreach (JsonElement p in s.GetProperty("Points").EnumerateArray()) n += p.GetProperty("SampleCount").GetInt64();
            }
            return n;
        }

        private static IMetadataDatabaseDriver Db(PepperXServer server)
        {
            return (IMetadataDatabaseDriver)typeof(PepperXServer).GetField("_Db", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(server)!;
        }

        private static async Task WriteAtAsync(IAnalyticsStore store, string node, DateTime clock, int count, CancellationToken ct)
        {
            // What a node with this clock records: the minute is the floor of its own time.
            AnalyticsMinuteRollup m = new AnalyticsMinuteRollup(AnalyticsTiers.Floor(clock, 1));
            m.IsComplete = true;
            AnalyticsRollupSuite.AddSeries(m, AnalyticsProtocolEnum.Resp, "SKEW", AnalyticsStatusClassEnum.Success, count, count);
            await new AnalyticsRollupWriter(store, node, null).WriteMinuteAsync(m, ct);
        }

        #endregion
    }
}
