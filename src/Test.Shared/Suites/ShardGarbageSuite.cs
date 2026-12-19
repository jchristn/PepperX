namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// What is left behind: files without a row, rows without a file, and writes that never ended (STORAGE_BACKEND_PLAN.md, ST8).
    /// </summary>
    public static class ShardGarbageSuite
    {
        private const string _Suite = "ShardGarbage";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("Orphans", "Files without a row are listed after the grace period and kept, until an operator purges them", OrphansAsync),
                Case("MissingFiles", "A shard whose file is gone is found by the comparison and repaired", MissingFilesAsync),
                Case("Abandoned", "Shards of a write that never ended are removed, and those of one that goes on are not", AbandonedAsync),
                Case("Flapping", "After overwrites and deletes with a storage node coming and going, files and rows match exactly", FlappingAsync)
            };
            return new TestSuiteDescriptor(_Suite, "Shards left behind (ST8)", cases);
        }

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> run)
        {
            return new TestCaseDescriptor(_Suite, id, name, run);
        }

        private static ProtectionPolicy Copies(int copies)
        {
            return new ProtectionPolicy { Copies = copies, MinWriteShards = copies / 2 + 1, ChunkBytes = 65536 };
        }

        private static async Task OrphansAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 2, ct, Copies(2)).ConfigureAwait(false))
            {
                List<string> locations = new List<string>();
                for (int i = 0; i < 6; i++) locations.Add(await cluster.WriteAsync(RandomNumberGenerator.GetBytes(500 + i), ct).ConfigureAwait(false));
                // As after a restore of an older database: the rows of four are gone, and the files of three of them are old.
                foreach (string location in locations.Take(4))
                {
                    await DurableTestHelper.ExecAsync(cluster.Db, "DELETE FROM extent_shards WHERE extent_id = @p0;", ct, cluster.Driver.ExtentIdOf(location)).ConfigureAwait(false);
                }
                foreach (StorageNodeHarness node in cluster.Nodes)
                {
                    foreach (string location in locations.Take(3))
                    {
                        foreach (string file in Directory.GetFiles(node.Root, cluster.Driver.ExtentIdOf(location) + ".*", SearchOption.AllDirectories)) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-3));
                    }
                }
                foreach (StorageNodeHarness node in cluster.Nodes)
                {
                    node.Stop();
                    await node.StartAsync(ct).ConfigureAwait(false);
                }
                foreach (StorageNodeHarness node in cluster.Nodes) await cluster.Maintenance.CompareAsync(node.Service.StorageNodeId, ct).ConfigureAwait(false);

                OrphanShardTotals totals = await cluster.Db.StorageAudit!.CountOrphansAsync(null, null, ct).ConfigureAwait(false);
                Check.Equal(6L, totals.Count, "old files without a row");
                Check.True(totals.Bytes > 3000, "their bytes");
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                OrphanShardQuery query = new OrphanShardQuery();
                query.Page.MaxResults = 4;
                for (int page = 0; page < 2; page++)
                {
                    PepperX.Core.Enumeration.EnumerationResult<OrphanShard> result = await cluster.Db.StorageAudit.EnumerateOrphansAsync(query, ct).ConfigureAwait(false);
                    Check.Equal(6L, result.TotalRecords, "records");
                    Check.Equal(page == 1, result.EndOfResults, "end of page " + page);
                    foreach (OrphanShard orphan in result.Objects) Check.True(seen.Add(orphan.StorageNodeId + orphan.ExtentId), "listed once");
                    query.Page.ContinuationToken = result.ContinuationToken;
                }
                Check.Equal(6, seen.Count, "listed");
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                foreach (string location in locations) Check.Equal(2, Count(cluster, location), "files are kept");

                // One of them gets its row back before the purge, as a rebuild of the database would do.
                string saved = cluster.Driver.ExtentIdOf(locations[0]);
                await DurableTestHelper.ExecAsync(cluster.Db, "INSERT INTO extent_shards (extent_id, shard_index, generation, state, storage_node_id, volume_id, policy_id, scheme, shard_count, min_write_shards, chunk_bytes) " +
                    "SELECT extent_id, shard_index, generation, 'Durable', storage_node_id, volume_id, 'pol_default', 'Replication', 2, 2, 65536 FROM orphan_shards WHERE extent_id = @p0;", ct, saved).ConfigureAwait(false);
                StorageJobRow job = await cluster.Db.StorageJobs!.CreateAsync(new StorageJobRow { Job = new StorageJob { Kind = StorageJobKindEnum.OrphanPurge }, OlderThanUtc = DateTime.UtcNow.AddDays(-1), IsPlanned = true }, ct).ConfigureAwait(false);
                await cluster.Maintenance.PlanOnceAsync(ct).ConfigureAwait(false);
                StorageJob done = (await cluster.Db.StorageJobs.ReadAsync(job.Job.Id, ct).ConfigureAwait(false))!.Job;
                Check.Equal(StorageJobStateEnum.Completed, done.State, "state of the purge: " + done.Error);
                Check.Equal(6L, done.CompletedExtents, "files of the purge");
                Check.Equal(2, Count(cluster, locations[0]), "files that have rows again");
                Check.Equal(0, Count(cluster, locations[1]) + Count(cluster, locations[2]), "purged files");
                Check.Equal(2, Count(cluster, locations[3]), "young files");
                Check.Equal(0L, (await cluster.Db.StorageAudit.CountOrphansAsync(null, null, ct).ConfigureAwait(false)).Count, "orphans left");
            }
        }

        private static int Count(StorageClusterHarness cluster, string location)
        {
            return cluster.Nodes.Sum(node => Directory.GetFiles(node.Root, cluster.Driver.ExtentIdOf(location) + ".*", SearchOption.AllDirectories).Length);
        }

        private static async Task MissingFilesAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, Copies(3)).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                for (int i = 0; i < 20; i++)
                {
                    byte[] body = RandomNumberGenerator.GetBytes(100 + i);
                    extents[await cluster.WriteAsync(body, ct).ConfigureAwait(false)] = body;
                }
                await DurableTestHelper.ExecAsync(cluster.Db, "UPDATE extent_shards SET last_update_utc = now() - interval '1 hour';", ct).ConfigureAwait(false);
                StorageNodeHarness node = cluster.Nodes[0];
                string[] files = Directory.GetFiles(node.Root, "*" + PepperX.StorageNode.Core.StorageNodeConstants.ShardExtension, SearchOption.AllDirectories);
                Check.True(files.Length > 4, "files to lose");
                foreach (string file in files.Take(4)) File.Delete(file);
                // A storage node that starts again is compared at once.
                node.Stop();
                await node.StartAsync(ct).ConfigureAwait(false);
                await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                StorageJob job = (await cluster.Db.StorageJobs!.EnumerateAsync(new StorageJobQuery(), ct).ConfigureAwait(false)).Objects.Single();
                Check.Equal(StorageJobReasonEnum.MissingShard, job.Reason, "reason");
                Check.Equal(4L, job.CompletedExtents, "extents repaired");
                foreach (KeyValuePair<string, byte[]> extent in extents) await cluster.CheckWholeAsync(extent.Key, extent.Value, 3, ct).ConfigureAwait(false);
            }
        }

        private static async Task AbandonedAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 2, ct, Copies(2)).ConfigureAwait(false))
            {
                string gone = await cluster.WriteAsync(RandomNumberGenerator.GetBytes(100), ct, true).ConfigureAwait(false);
                string open = await cluster.WriteAsync(RandomNumberGenerator.GetBytes(100), ct, true).ConfigureAwait(false);
                await DurableTestHelper.ExecAsync(cluster.Db, "UPDATE extent_shards SET last_update_utc = now() - interval '2 days';", ct).ConfigureAwait(false);
                await DurableTestHelper.ExecAsync(cluster.Db, "INSERT INTO containers (id, name) VALUES (@p0, 'test');", ct, StorageClusterHarness.ContainerId).ConfigureAwait(false);
                await DurableTestHelper.ExecAsync(cluster.Db, "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location) VALUES (@p0, @p1, 'k'::bytea, 'Pending', 0, '', 'Distributed', @p2);", ct,
                    cluster.Driver.ExtentIdOf(open), StorageClusterHarness.ContainerId, open).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                await cluster.DeleteOldShardsAsync(ct).ConfigureAwait(false);
                Check.Equal(0, Count(cluster, gone), "files of the write that never ended");
                Check.Equal(2, Count(cluster, open), "files of the write that goes on");
                await cluster.Driver.FlushAsync(new string[] { open }, ct).ConfigureAwait(false);
                Check.Equal(100, (await cluster.ReadAsync(open, ct).ConfigureAwait(false)).Length, "it can still be confirmed");
            }
        }

        private static async Task FlappingAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, Copies(3)).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                for (int round = 0; round < 6; round++)
                {
                    StorageNodeHarness node = cluster.Nodes[round % 2];
                    if (round % 2 == 0) node.Stop();
                    await Parallel.ForEachAsync(Enumerable.Range(0, 60), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (i, token) =>
                    {
                        byte[] body = RandomNumberGenerator.GetBytes(50 + i);
                        string location = await cluster.WriteAsync(body, token).ConfigureAwait(false);
                        if (i % 3 != 0) await cluster.Driver.DeleteAsync(location, token).ConfigureAwait(false);
                        else
                        {
                            lock (extents) extents[location] = body;
                        }
                    }).ConfigureAwait(false);
                    await cluster.Driver.DeleteDueShardsAsync(ct).ConfigureAwait(false);
                    if (round % 2 == 0) await node.StartAsync(ct).ConfigureAwait(false);
                    await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                }
                await DurableTestHelper.ExecAsync(cluster.Db, "UPDATE extent_shards SET next_attempt_utc = now() WHERE state = 'Deleting'; UPDATE extent_shards SET last_update_utc = now() - interval '1 day' WHERE state = 'Pending';", ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                await DurableTestHelper.ExecAsync(cluster.Db, "UPDATE extent_shards SET next_attempt_utc = now() WHERE state = 'Deleting';", ct).ConfigureAwait(false);
                await cluster.DeleteOldShardsAsync(ct).ConfigureAwait(false);

                foreach (KeyValuePair<string, byte[]> extent in extents) await cluster.CheckWholeAsync(extent.Key, extent.Value, 3, ct).ConfigureAwait(false);
                foreach (StorageNodeHarness node in cluster.Nodes)
                {
                    ShardInventoryPage files = await node.Client.ListInventoryAsync(new ShardInventoryQuery(), ct).ConfigureAwait(false);
                    object? rows = await DurableTestHelper.ScalarAsync(cluster.Db, "SELECT count(*) FROM extent_shards WHERE storage_node_id = @p0;", ct, node.Service.StorageNodeId).ConfigureAwait(false);
                    Check.Equal(Convert.ToInt64(rows), files.TotalRecords, "files and rows of " + node.Service.StorageNodeId);
                    Check.Equal(0, (await cluster.Db.StorageAudit!.FindUnknownAsync(node.Service.StorageNodeId, files.Objects, ct).ConfigureAwait(false)).Count, "files without a row");
                }
            }
        }
    }
}
