namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Distributed;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Clients;
    using PepperX.StorageNode.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// How controllers find storage nodes, agree on their health, and deal with slow and busy ones (archive/STORAGE_BACKEND_PLAN.md, ST3 and ST6).
    /// </summary>
    public static class StorageClusterSuite
    {
        private const string _Suite = "StorageCluster";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(_Suite, "Storage nodes and their health (ST3)", new List<TestCaseDescriptor>
            {
                Case("Health", "A storage node that stops is suspected, then down, on every controller within the configured times, and healthy again when it returns", HealthAsync),
                Case("OneBlind", "One controller that cannot reach a storage node does not declare it down for the others", OneBlindAsync),
                Case("StoppedControllers", "Controllers that were stopped do not vote against storage nodes", StoppedControllersAsync),
                Case("Seeds", "Controllers find storage nodes through seeds, and one that moves to another address is the same one", SeedsAsync),
                Case("Grow", "A storage node inside a controller becomes one of its own on the same volumes", GrowAsync),
                Case("WrongKey", "A storage node with another cluster key is not used, and the reason says what to do", WrongKeyAsync),
                Case("DefaultPolicy", "The first start keeps one copy on a single storage node and three on several", DefaultPolicyAsync),
                Case("Retired", "A retired storage node does not come back by itself", RetiredAsync),
                Case("Hedge", "A slow storage node does not slow a read down, and without hedging it does", HedgeAsync),
                Case("Busy", "A storage node that is too busy for a write is passed over, and not called down", BusyAsync)
            });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> run)
        {
            return new TestCaseDescriptor(_Suite, id, name, run, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        private static ProtectionPolicy Copies(int copies)
        {
            return new ProtectionPolicy { Copies = copies, MinWriteShards = Math.Min(2, copies) };
        }

        private static async Task<TimeSpan> WaitHealthAsync(IEnumerable<StorageCluster> clusters, string id, string health, CancellationToken ct)
        {
            Stopwatch clock = Stopwatch.StartNew();
            Check.True(await TestWait.UntilAsync(() => Task.FromResult(clusters.All(cluster => cluster.Topology.StorageNodes[id].Row.Health == health)), ct).ConfigureAwait(false), "every controller calls it " + health);
            return clock.Elapsed;
        }

        private static async Task HealthAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3), settings =>
            {
                settings.StorageNodeHealthIntervalSeconds = 1;
                settings.StorageNodeSuspectAfterSeconds = 3;
                settings.StorageNodeDownAfterSeconds = 10;
            }).ConfigureAwait(false))
            await using (DistributedExtentStorageDriver other = cluster.NewDriver("node2"))
            {
                await other.InitializeAsync(ct).ConfigureAwait(false);
                StorageCluster[] both = new StorageCluster[] { cluster.Cluster, other.Cluster };
                StorageNodeHarness lost = cluster.Nodes[1];
                string id = lost.Service.StorageNodeId;
                string location = await cluster.WriteAsync(RandomNumberGenerator.GetBytes(1000), ct).ConfigureAwait(false);
                lost.Stop();
                Stopwatch clock = Stopwatch.StartNew();
                await WaitHealthAsync(both, id, "Suspect", ct).ConfigureAwait(false);
                Check.True(clock.Elapsed < TimeSpan.FromSeconds(9), "suspected after " + clock.Elapsed);
                Check.Equal(1000, (await cluster.ReadAsync(location, ct).ConfigureAwait(false)).Length, "read while it is suspected");
                string degraded = await cluster.WriteAsync(RandomNumberGenerator.GetBytes(1000), ct).ConfigureAwait(false);
                await WaitHealthAsync(both, id, "Down", ct).ConfigureAwait(false);
                Check.True(clock.Elapsed > TimeSpan.FromSeconds(8) && clock.Elapsed < TimeSpan.FromSeconds(20), "down after " + clock.Elapsed);
                StorageNodeRow row = other.Cluster.Topology.StorageNodes[id].Row;
                Check.True(row.DownSinceUtc != null && row.Record.RepairStartsUtc > DateTime.UtcNow && !String.IsNullOrEmpty(row.Record.LastError), "when repair starts, and the reason");
                Check.True((await cluster.ShardsAsync(degraded, ct).ConfigureAwait(false)).TrueForAll(shard => shard.State != ShardStateEnum.Durable || shard.StorageNodeId != id), "the write went around it");

                // It answers again, but with another cluster key. It stays down, and the reason is the new one.
                lost.Settings.Auth.ClusterKey = new string('x', 32);
                await lost.StartAsync(ct).ConfigureAwait(false);
                Check.True(await TestWait.UntilAsync(() => Task.FromResult(both.All(view => (view.Topology.StorageNodes[id].Row.Record.LastError ?? String.Empty).Contains("ClusterKey", StringComparison.Ordinal))), ct).ConfigureAwait(false), "the latest reason: " + other.Cluster.Topology.StorageNodes[id].Row.Record.LastError);
                Check.Equal("Down", other.Cluster.Topology.StorageNodes[id].Row.Health, "still down");
                lost.Stop();
                lost.Settings.Auth.ClusterKey = StorageNodeHarness.ClusterKey;

                await lost.StartAsync(ct).ConfigureAwait(false);
                await WaitHealthAsync(both, id, "Healthy", ct).ConfigureAwait(false);
                Check.True(other.Cluster.Topology.StorageNodes[id].Row.DownSinceUtc == null, "no longer down");
            }
        }

        private static async Task OneBlindAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                StorageNodeHarness hidden = cluster.Nodes[2];
                string id = hidden.Service.StorageNodeId;
                // Two controllers see it. A third, whose network does not reach it, says it has been gone for an hour.
                await using (DistributedExtentStorageDriver second = cluster.NewDriver("node2"))
                {
                    await second.InitializeAsync(ct).ConfigureAwait(false);
                    await cluster.Db.StorageCluster!.ReportFailureAsync(id, "node3", "no route to host", StorageNodeErrorEnum.Unavailable, ct).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(cluster.Db, "UPDATE storage_node_observations SET last_success_utc = NULL, first_observed_utc = now() - interval '1 hour' WHERE storage_node_id = @p0 AND controller_id = 'node3';", ct, id).ConfigureAwait(false);
                    await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                    Check.Equal("Healthy", cluster.Cluster.Topology.StorageNodes[id].Row.Health, "one of three does not decide");
                }
            }
        }

        private static async Task StoppedControllersAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                // Two of three controllers last looked a minute ago, when all was well.
                foreach (string controller in new string[] { "node2", "node3" })
                {
                    await DurableTestHelper.ExecAsync(cluster.Db, "INSERT INTO storage_node_observations (storage_node_id, controller_id, last_success_utc, first_observed_utc, observed_utc) " +
                        "SELECT id, @p0, now() - interval '1 minute', now() - interval '1 hour', now() - interval '1 minute' FROM storage_nodes;", ct, controller).ConfigureAwait(false);
                }
                Check.True(cluster.Settings.StorageNodeSuspectAfterSeconds < 60, "their view is older than a suspicion takes");
                await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                foreach (TopologyNode node in cluster.Cluster.Topology.StorageNodes.Values) Check.Equal("Healthy", node.Row.Health, "health of " + node.Id);
                await cluster.WriteAsync(RandomNumberGenerator.GetBytes(1000), ct).ConfigureAwait(false);
            }
        }

        private static async Task SeedsAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                StorageNodeHarness moved = cluster.Nodes[0];
                string id = moved.Service.StorageNodeId;
                DistributedStorageSettings settings = new DistributedStorageSettings { ClusterKey = StorageNodeHarness.ClusterKey, Seeds = cluster.Nodes.Select(node => node.Client.Address).ToList() };
                string location = await cluster.WriteAsync(RandomNumberGenerator.GetBytes(5000), ct).ConfigureAwait(false);
                await using (DistributedExtentStorageDriver seeded = new DistributedExtentStorageDriver(new StorageCluster(cluster.Db, settings, "node2"), cluster.Db.Shards!))
                {
                    await seeded.InitializeAsync(ct).ConfigureAwait(false);
                    Check.Equal(3, seeded.Cluster.Topology.Writable.Count, "volumes found through seeds");
                    Check.Equal(5000, (await StorageTestHelper.ReadAllAsync(seeded, location, true, ct).ConfigureAwait(false)).Length, "read over HTTP");
                }

                moved.Stop();
                moved.Settings.Rest.Port = StorageNodeHarness.FreePort();
                await moved.StartAsync(ct).ConfigureAwait(false);
                Check.Equal(id, moved.Service.StorageNodeId, "its identity is on its volume");
                settings.Seeds = cluster.Nodes.Select(node => node.Client.Address).ToList();
                await using (DistributedExtentStorageDriver seeded = new DistributedExtentStorageDriver(new StorageCluster(cluster.Db, settings, "node2"), cluster.Db.Shards!))
                {
                    await seeded.InitializeAsync(ct).ConfigureAwait(false);
                    Check.Equal(3, seeded.Cluster.Topology.StorageNodes.Count, "no second entry for it");
                    Check.Equal(moved.Client.Address, seeded.Cluster.Topology.StorageNodes[id].Row.Record.Address, "its new address");
                }
            }
        }

        private static async Task GrowAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("InProcess", 1, ct).ConfigureAwait(false))
            {
                StorageNodeHarness inside = cluster.Nodes[0];
                string id = inside.Service.StorageNodeId;
                byte[] body = RandomNumberGenerator.GetBytes(200000);
                string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                await cluster.Driver.DisposeAsync().ConfigureAwait(false);
                inside.Stop();

                // The same volumes, now behind pepperx-storage, and two storage nodes that join it.
                List<StorageNodeHarness> outside = new List<StorageNodeHarness>();
                try
                {
                    for (int i = 0; i < 3; i++) outside.Add(await StorageNodeHarness.StartAsync("Http", ct, 1, "grown" + i).ConfigureAwait(false));
                    outside[0].Stop();
                    outside[0].Settings.Volumes = inside.Settings.Volumes;
                    await outside[0].StartAsync(ct).ConfigureAwait(false);
                    Check.Equal(id, outside[0].Service.StorageNodeId, "the storage node keeps its identity");

                    DistributedStorageSettings settings = new DistributedStorageSettings { ClusterKey = StorageNodeHarness.ClusterKey, Seeds = outside.Select(node => node.Client.Address).ToList(), RunBackgroundJobs = false, StorageNodeHealthIntervalSeconds = 60 };
                    await using (DistributedExtentStorageDriver grown = new DistributedExtentStorageDriver(new StorageCluster(cluster.Db, settings, "node1"), cluster.Db.Shards!))
                    {
                        await grown.InitializeAsync(ct).ConfigureAwait(false);
                        Check.Equal(3, grown.Cluster.Topology.StorageNodes.Count, "no second entry for the first one");
                        Check.Equal(3, grown.Cluster.Topology.Writable.Count, "volumes to write to");
                        StorageNodeRecord record = grown.Cluster.Topology.StorageNodes[id].Row.Record;
                        Check.True(!record.IsInProcess && record.Address == outside[0].Client.Address, "it is reached over the network now");
                        Check.True((await StorageTestHelper.ReadAllAsync(grown, location, true, ct).ConfigureAwait(false)).SequenceEqual(body), "what was stored is read without copying");
                    }
                }
                finally
                {
                    foreach (StorageNodeHarness node in outside) node.Dispose();
                }
            }
        }

        private static async Task WrongKeyAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 1, ct, Copies(1)).ConfigureAwait(false))
            {
                DistributedStorageSettings settings = new DistributedStorageSettings { ClusterKey = new string('x', 32), Seeds = new List<string> { cluster.Nodes[0].Client.Address } };
                await using (StorageCluster stranger = new StorageCluster(cluster.Db, settings, "node2"))
                {
                    await stranger.StartAsync(ct).ConfigureAwait(false);
                    await stranger.ProbeAsync(ct).ConfigureAwait(false);
                    string? error = (string?)await DurableTestHelper.ScalarAsync(cluster.Db, "SELECT last_error FROM storage_node_observations WHERE controller_id = 'node2' LIMIT 1;", ct).ConfigureAwait(false);
                    Check.True(error != null && error.Contains("ClusterKey", StringComparison.OrdinalIgnoreCase), "the reason: " + error);
                }
            }
        }

        private static async Task DefaultPolicyAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness one = await StorageClusterHarness.StartAsync("InProcess", 1, ct).ConfigureAwait(false))
            {
                ProtectionPolicy policy = one.Cluster.Topology.DefaultPolicy;
                Check.Equal("1/1", policy.Copies + "/" + policy.MinWriteShards, "copies and copies to wait for on one storage node");
            }
            await using (StorageClusterHarness three = await StorageClusterHarness.StartAsync("Http", 3, ct).ConfigureAwait(false))
            {
                ProtectionPolicy policy = three.Cluster.Topology.DefaultPolicy;
                Check.Equal("3/2", policy.Copies + "/" + policy.MinWriteShards, "copies and copies to wait for on three storage nodes");
            }
        }

        private static async Task RetiredAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, Copies(3)).ConfigureAwait(false))
            {
                string id = cluster.Nodes[3].Service.StorageNodeId;
                Check.True(await cluster.Db.StorageCluster!.SetStorageNodeStateAsync(id, "Retired", new string[] { "Active" }, null, ct).ConfigureAwait(false), "retired");
                await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                Check.Equal("Retired", cluster.Cluster.Topology.StorageNodes[id].Row.AdminState, "although it answers");
                Check.Equal(3, cluster.Cluster.Topology.Writable.Count, "volumes in use");
            }
        }

        private static async Task HedgeAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                byte[] body = RandomNumberGenerator.GetBytes(200000);
                string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                foreach (int hedgeAfter in new int[] { 50, 0 })
                {
                    int held = 0;
                    List<SlowStorageNodeClient> clients = cluster.Nodes.ConvertAll(node => new SlowStorageNodeClient(node.Client));
                    // Whichever is asked first is slow, once.
                    foreach (SlowStorageNodeClient client in clients) client.BeforeRead = token => Interlocked.Increment(ref held) == 1 ? Task.Delay(1500, token) : Task.CompletedTask;
                    DistributedStorageSettings settings = new DistributedStorageSettings { HedgeAfterMs = hedgeAfter };
                    await using (DistributedExtentStorageDriver driver = new DistributedExtentStorageDriver(new StorageCluster(cluster.Db, settings, "node2", null, clients), cluster.Db.Shards!))
                    {
                        await driver.InitializeAsync(ct).ConfigureAwait(false);
                        Stopwatch clock = Stopwatch.StartNew();
                        byte[] read = await StorageTestHelper.ReadAllAsync(driver, location, true, ct).ConfigureAwait(false);
                        TimeSpan took = clock.Elapsed;
                        Check.True(body.AsSpan().SequenceEqual(read), "bytes");
                        if (hedgeAfter > 0) Check.True(took < TimeSpan.FromMilliseconds(1200), "with hedging it took " + took);
                        else Check.True(took > TimeSpan.FromMilliseconds(1400), "without hedging it took " + took);
                    }
                }
            }
        }

        private static async Task BusyAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, Copies(3)).ConfigureAwait(false))
            {
                List<SlowStorageNodeClient> clients = cluster.Nodes.ConvertAll(node => new SlowStorageNodeClient(node.Client));
                clients[0].BeforeWrite = token => throw new StorageNodeException(StorageNodeErrorEnum.TooManyRequests, "128 requests are being served already.");
                await using (DistributedExtentStorageDriver driver = new DistributedExtentStorageDriver(new StorageCluster(cluster.Db, cluster.Settings, "node2", null, clients), cluster.Db.Shards!))
                {
                    await driver.InitializeAsync(ct).ConfigureAwait(false);
                    for (int i = 0; i < 20; i++)
                    {
                        ExtentWriteResult written = await StorageTestHelper.WriteBytesAsync(driver, StorageTestHelper.NewHeader(StorageClusterHarness.ContainerId, "test", "k" + i), RandomNumberGenerator.GetBytes(100), ct).ConfigureAwait(false);
                        List<ExtentShard> shards = (await cluster.ShardsAsync(written.Location, ct).ConfigureAwait(false)).FindAll(shard => shard.State == ShardStateEnum.Durable);
                        Check.Equal(3, shards.Count, "copies, all on the others");
                        Check.False(shards.Exists(shard => shard.StorageNodeId == cluster.Nodes[0].Service.StorageNodeId), "none on the busy one");
                    }
                    await driver.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                    Check.Equal("Healthy", driver.Cluster.Topology.StorageNodes[cluster.Nodes[0].Service.StorageNodeId].Row.Health, "busy is not down");
                }
            }
        }
    }
}
