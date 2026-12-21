namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Distributed;
    using PepperX.StorageNode.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// Finding extents again from the storage nodes alone (archive/STORAGE_BACKEND_PLAN.md, ST13).
    /// </summary>
    public static class DistributedRehydrationSuite
    {
        private const string _Suite = "DistributedRehydration";
        private const int _Chunk = 65536;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(_Suite, "Rebuilding metadata from storage nodes (ST13)", new List<TestCaseDescriptor>
            {
                Case("LostCopies", "A lost database is rebuilt from copies with a storage node down, and repaired after that", ct => LostAsync(new ProtectionPolicy { Copies = 3, MinWriteShards = 2, ChunkBytes = _Chunk }, 5, 3, ct)),
                Case("LostCoded", "A lost database is rebuilt from erasure-coded shards with a storage node down", ct => LostAsync(StorageClusterHarness.ErasureCoding(3, 2, _Chunk, 1000), 6, 5, ct)),
                Case("OlderRows", "An older copy of the database learns where shards moved since, and extents that were protected anew", OlderRowsAsync),
                Case("Incomplete", "An extent with too few shards is reported and not restored, and its files stay", IncompleteAsync),
                Case("Vanished", "An extent deleted while it is looked at is no drift, and one that a live row names is", VanishedAsync)
            });
        }

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> run)
        {
            return new TestCaseDescriptor(_Suite, id, name, run);
        }

        private static async Task ForgetAsync(StorageClusterHarness cluster, CancellationToken ct)
        {
            await DurableTestHelper.ExecAsync(cluster.Db, "BEGIN; SET LOCAL session_replication_role = replica; DELETE FROM extents; DELETE FROM containers; DELETE FROM system_extents; DELETE FROM extent_shards; " +
                "DELETE FROM storage_jobs; COMMIT; ALTER SEQUENCE system_extents_version_seq RESTART;", ct).ConfigureAwait(false);
        }

        private static async Task LostAsync(ProtectionPolicy policy, int nodes, int shards, CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", nodes, ct, policy).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                for (int i = 0; i < 40; i++)
                {
                    byte[] body = RandomNumberGenerator.GetBytes(i % 5 == 0 ? i : _Chunk * (i % 7) + i);
                    extents[await cluster.WriteAsync(body, ct).ConfigureAwait(false)] = body;
                }
                for (int i = 0; i < 4; i++) await cluster.Driver.WriteContainerManifestAsync(new ContainerManifest { Id = StorageClusterHarness.ContainerId, Name = "name" + i }, ct).ConfigureAwait(false);
                await cluster.Driver.DeleteDueShardsAsync(ct).ConfigureAwait(false);
                await ForgetAsync(cluster, ct).ConfigureAwait(false);
                await cluster.LoseAsync(cluster.Nodes[1], ct).ConfigureAwait(false);

                StorageRebuildResult seen = await cluster.Driver.RebuildAsync(false, ct).ConfigureAwait(false);
                Check.Equal(40, seen.Found.Count, "extents found");
                Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(cluster.Db, "SELECT count(*) FROM extent_shards;", ct).ConfigureAwait(false)), "a look writes nothing");

                RehydrationReport report = await new RehydrationService(cluster.Db, cluster.Driver).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                Check.True(report.Drift.Exists(line => line.Contains("does not answer", StringComparison.Ordinal)), "the storage node that is down is named");
                Check.Equal(40L, report.ExtentsDiscovered, "extents");
                Check.Equal("name3", (await cluster.Db.Containers.ReadByIdAsync(StorageClusterHarness.ContainerId, ct).ConfigureAwait(false))!.Name, "the newest manifest");
                foreach (KeyValuePair<string, byte[]> extent in extents)
                {
                    byte[] read = await cluster.ReadAsync(extent.Key, ct).ConfigureAwait(false);
                    Check.True(extent.Value.AsSpan().SequenceEqual(read), "bytes of " + extent.Key);
                }
                await cluster.Driver.WriteContainerManifestAsync(new ContainerManifest { Id = StorageClusterHarness.ContainerId, Name = "later" }, ct).ConfigureAwait(false);
                Check.Equal("later", (await cluster.Driver.ReadContainerManifestAsync(StorageClusterHarness.ContainerId, ct).ConfigureAwait(false))!.Name, "a manifest written after the rebuild is the newest");
                Check.Equal(0L, (await cluster.Driver.RebuildAsync(true, ct).ConfigureAwait(false)).Extents, "a second rebuild finds nothing");

                await cluster.SettleAsync(ct).ConfigureAwait(false);
                foreach (KeyValuePair<string, byte[]> extent in extents)
                    await cluster.CheckWholeAsync(extent.Key, extent.Value, extent.Value.Length < 1000 ? 3 : shards, ct).ConfigureAwait(false);
            }
        }

        private static async Task VanishedAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Memory", 3, ct, new ProtectionPolicy { Copies = 3, MinWriteShards = 2, ChunkBytes = _Chunk }).ConfigureAwait(false))
            {
                List<string> ids = new List<string>();
                for (int i = 0; i < 6; i++) ids.Add(cluster.Driver.ExtentIdOf(await cluster.WriteAsync(RandomNumberGenerator.GetBytes(100), ct).ConfigureAwait(false)));
                ids.Sort(StringComparer.Ordinal);
                string live = ids[5];
                await DurableTestHelper.ExecAsync(cluster.Db, "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location) VALUES (@p0, @p1, convert_to(@p0, 'UTF8'), 'Active', 100, '', 'Distributed', @p2);", ct, live, StorageClusterHarness.ContainerId, StorageClusterHarness.ContainerId + "/" + live).ConfigureAwait(false);

                // The first header that is read finds all of them listed, and the others are gone before their turn.
                int reads = 0;
                List<SlowStorageNodeClient> clients = cluster.Nodes.ConvertAll(node => new SlowStorageNodeClient(node.Client));
                foreach (SlowStorageNodeClient client in clients)
                {
                    client.BeforeRead = async token =>
                    {
                        if (Interlocked.Increment(ref reads) == 1) await DurableTestHelper.ExecAsync(cluster.Db, "DELETE FROM extent_shards WHERE extent_id <> @p0;", token, ids[0]).ConfigureAwait(false);
                    };
                }
                DistributedExtentStorageDriver driver = new DistributedExtentStorageDriver(new StorageCluster(cluster.Db, cluster.Settings, "node2", null, clients), cluster.Db.Shards!);
                await using (driver.ConfigureAwait(false))
                {
                    await driver.InitializeAsync(ct).ConfigureAwait(false);
                    RehydrationReport report = await new RehydrationService(cluster.Db, driver).RehydrateAsync(RehydrationModeEnum.Verify, ct).ConfigureAwait(false);
                    List<string> unreadable = report.Drift.FindAll(line => line.StartsWith("Unreadable", StringComparison.Ordinal));
                    Check.Equal(1, unreadable.Count, "extents that cannot be read: " + String.Join("; ", unreadable));
                    Check.True(unreadable[0].Contains(live, StringComparison.Ordinal), "the one with a live row: " + unreadable[0]);
                }
            }
        }

        private static async Task OlderRowsAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 5, ct, new ProtectionPolicy { Copies = 2, MinWriteShards = 2, ChunkBytes = _Chunk }).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                for (int i = 0; i < 20; i++)
                {
                    byte[] body = RandomNumberGenerator.GetBytes(3 * _Chunk + i);
                    string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                    extents[location] = body;
                }
                await DurableTestHelper.ExecAsync(cluster.Db, "CREATE TABLE older AS SELECT * FROM extent_shards;", ct).ConfigureAwait(false);

                // Half of the extents move off a storage node, the others are protected in another way. Then the old rows come back.
                await cluster.LoseAsync(cluster.Nodes[0], ct).ConfigureAwait(false);
                await cluster.ExpireRepairDelayAsync(ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                ProtectionPolicy policy = cluster.Cluster.Topology.DefaultPolicy;
                policy.Copies = 3;
                await cluster.Db.StorageCluster!.UpdatePolicyAsync(policy, ct).ConfigureAwait(false);
                await cluster.Cluster.RefreshAsync(ct).ConfigureAwait(false);
                foreach (string location in extents.Keys.Take(10)) await cluster.Driver.ReprotectAsync(cluster.Driver.ExtentIdOf(location), new ByteRateLimiter(() => 1000000000), ct).ConfigureAwait(false);
                await cluster.DeleteOldShardsAsync(ct).ConfigureAwait(false);
                await DurableTestHelper.ExecAsync(cluster.Db, "DELETE FROM extent_shards; INSERT INTO extent_shards SELECT * FROM older;", ct).ConfigureAwait(false);

                StorageRebuildResult result = await cluster.Driver.RebuildAsync(true, ct).ConfigureAwait(false);
                Check.True(result.Extents >= 10, "extents with newer shards: " + result.Extents);
                foreach (StorageNodeHarness node in cluster.Nodes.Skip(1)) await cluster.Maintenance.CompareAsync(node.Service.StorageNodeId, ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                int count = 0;
                foreach (KeyValuePair<string, byte[]> extent in extents)
                    await cluster.CheckWholeAsync(extent.Key, extent.Value, count++ < 10 ? 3 : 2, ct).ConfigureAwait(false);
            }
        }

        private static async Task IncompleteAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 5, ct, StorageClusterHarness.ErasureCoding(3, 2, _Chunk)).ConfigureAwait(false))
            {
                string location = await cluster.WriteAsync(RandomNumberGenerator.GetBytes(5 * _Chunk), ct).ConfigureAwait(false);
                await ForgetAsync(cluster, ct).ConfigureAwait(false);
                await cluster.LoseAsync(cluster.Nodes[0], ct).ConfigureAwait(false);
                await cluster.LoseAsync(cluster.Nodes[1], ct).ConfigureAwait(false);
                StorageRebuildResult result = await cluster.Driver.RebuildAsync(true, ct).ConfigureAwait(false);
                Check.Equal(1L, result.Incomplete, "incomplete extents");
                Check.True(result.Problems.Exists(line => line.Contains("has 3 of the 4 shards", StringComparison.Ordinal)), String.Join("; ", result.Problems));
                await cluster.Nodes[0].StartAsync(ct).ConfigureAwait(false);
                await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                Check.Equal(1L, (await cluster.Driver.RebuildAsync(true, ct).ConfigureAwait(false)).Extents, "restored once enough of them answer");
                Check.Equal(5 * _Chunk, (await cluster.ReadAsync(location, ct).ConfigureAwait(false)).Length, "bytes");
            }
        }
    }
}
