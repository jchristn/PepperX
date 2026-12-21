namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Storage.Distributed;
    using PepperX.StorageNode.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// Emptying storage nodes and volumes, evening out volumes, and protecting extents anew (archive/STORAGE_BACKEND_PLAN.md, ST4 and ST11).
    /// </summary>
    public static class RebalanceSuite
    {
        private const string _Suite = "Rebalance";
        private const int _Chunk = 65536;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("DrainUnderLoad", "Draining a storage node under load loses no read or write, and leaves it empty", DrainUnderLoadAsync),
                Case("DrainVolume", "A volume drains to another volume of the same host", DrainVolumeAsync),
                Case("ErrorLimit", "A volume with too many errors is drained by itself", ErrorLimitAsync),
                Case("DrainBlocked", "A drain without a free host fails with the reason and loses nothing", DrainBlockedAsync),
                Case("Rebalance", "After two storage nodes join, a plan ends within the tolerance, and moves nothing until it is executed", RebalanceAsync),
                Case("Reprotect", "Extents are rewritten from copies to erasure coding and back, and stay readable", ReprotectAsync)
            };
            return new TestSuiteDescriptor(_Suite, "Drain, rebalance, and re-protection (ST4, ST11)", cases);
        }

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> run)
        {
            return new TestCaseDescriptor(_Suite, id, name, run);
        }

        private static ProtectionPolicy Copies(int copies)
        {
            return new ProtectionPolicy { Copies = copies, MinWriteShards = copies / 2 + 1, ChunkBytes = _Chunk };
        }

        private static async Task<StorageJobRow> DrainAsync(StorageClusterHarness cluster, string storageNodeId, string? volumeId, CancellationToken ct)
        {
            StorageJobRow job = await cluster.Db.StorageJobs!.CreateAsync(new StorageJobRow { Job = new StorageJob { Kind = StorageJobKindEnum.Drain, Priority = 50, StorageNodeId = storageNodeId, VolumeId = volumeId } }, ct).ConfigureAwait(false);
            if (volumeId == null) await cluster.Db.StorageCluster!.SetStorageNodeStateAsync(storageNodeId, "Draining", new string[] { "Active" }, job.Job.Id, ct).ConfigureAwait(false);
            else await cluster.Db.StorageCluster!.SetVolumeStateAsync(volumeId, StorageVolumeStateEnum.Draining, new StorageVolumeStateEnum[] { StorageVolumeStateEnum.Active }, job.Job.Id, false, ct).ConfigureAwait(false);
            await cluster.Cluster.RefreshAsync(ct).ConfigureAwait(false);
            return job;
        }

        private static async Task DrainUnderLoadAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 5, ct, Copies(3)).ConfigureAwait(false))
            {
                ConcurrentDictionary<string, byte[]> extents = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
                async Task WriteOneAsync()
                {
                    byte[] body = RandomNumberGenerator.GetBytes(RandomNumberGenerator.GetInt32(3 * _Chunk));
                    extents[await cluster.WriteAsync(body, ct).ConfigureAwait(false)] = body;
                }
                for (int i = 0; i < 40; i++) await WriteOneAsync().ConfigureAwait(false);

                string id = cluster.Nodes[0].Service.StorageNodeId;
                using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Task load = Task.WhenAll(Enumerable.Range(0, 4).Select(worker => Task.Run(async () =>
                    {
                        while (!stop.IsCancellationRequested)
                        {
                            await WriteOneAsync().ConfigureAwait(false);
                            KeyValuePair<string, byte[]> any = extents.ElementAt(RandomNumberGenerator.GetInt32(extents.Count));
                            byte[] read = await cluster.ReadAsync(any.Key, ct).ConfigureAwait(false);
                            Check.True(any.Value.AsSpan().SequenceEqual(read), "bytes during the drain");
                        }
                    }, ct)));
                    StorageJobRow job = await DrainAsync(cluster, id, null, ct).ConfigureAwait(false);
                    for (int i = 0; i < 50 && (await cluster.Db.StorageJobs!.ReadAsync(job.Job.Id, ct).ConfigureAwait(false))!.Job.State != StorageJobStateEnum.Completed; i++) await cluster.SettleAsync(ct).ConfigureAwait(false);
                    await stop.CancelAsync().ConfigureAwait(false);
                    await load.ConfigureAwait(false);
                    StorageJob done = (await cluster.Db.StorageJobs!.ReadAsync(job.Job.Id, ct).ConfigureAwait(false))!.Job;
                    Check.Equal(StorageJobStateEnum.Completed, done.State, "state of the job: " + done.Error);
                    Check.True(done.CompletedExtents > 0, "extents moved");
                }
                Check.Equal("Drained", cluster.Cluster.Topology.StorageNodes[id].Row.AdminState, "state of the storage node");
                Check.Equal(0L, (await cluster.Nodes[0].Client.GetStatusAsync(ct).ConfigureAwait(false)).Volumes.Sum(volume => volume.ShardCount), "shards left on it");
                foreach (KeyValuePair<string, byte[]> extent in extents) await cluster.CheckWholeAsync(extent.Key, extent.Value, 3, ct).ConfigureAwait(false);
            }
        }

        private static async Task DrainVolumeAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, StorageClusterHarness.ErasureCoding(2, 1), null, 2).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                for (int i = 0; i < 20; i++)
                {
                    byte[] body = RandomNumberGenerator.GetBytes(3 * _Chunk + i);
                    extents[await cluster.WriteAsync(body, ct).ConfigureAwait(false)] = body;
                }
                TopologyNode node = cluster.Cluster.Topology.StorageNodes[cluster.Nodes[0].Service.StorageNodeId];
                string volumeId = node.Volumes[0].Id;
                await DrainAsync(cluster, node.Id, volumeId, ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                Check.Equal(StorageVolumeStateEnum.Drained, cluster.Cluster.Topology.Volumes[volumeId].Record.State, "state of the volume");
                foreach (KeyValuePair<string, byte[]> extent in extents)
                {
                    await cluster.CheckWholeAsync(extent.Key, extent.Value, 3, ct).ConfigureAwait(false);
                    Check.False((await cluster.ShardsAsync(extent.Key, ct).ConfigureAwait(false)).Exists(shard => shard.VolumeId == volumeId), "a shard on the drained volume");
                }
            }
        }

        private static async Task ErrorLimitAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, Copies(3), settings => settings.VolumeErrorLimit = 3).ConfigureAwait(false))
            {
                byte[] body = RandomNumberGenerator.GetBytes(1000);
                string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                string volumeId = (await cluster.ShardsAsync(location, ct).ConfigureAwait(false))[0].VolumeId!;
                await DurableTestHelper.ExecAsync(cluster.Db, "UPDATE storage_volumes SET error_count = 3 WHERE id = @p0;", ct, volumeId).ConfigureAwait(false);
                await cluster.Cluster.RefreshAsync(ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                StorageVolumeRecord volume = cluster.Cluster.Topology.Volumes[volumeId].Record;
                Check.Equal(StorageVolumeStateEnum.Drained, volume.State, "state of the volume");
                Check.True(volume.DrainedByErrors, "why it was drained");
                await cluster.CheckWholeAsync(location, body, 3, ct).ConfigureAwait(false);
            }
        }

        private static async Task DrainBlockedAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                byte[] body = RandomNumberGenerator.GetBytes(1000);
                string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                StorageJobRow job = await DrainAsync(cluster, cluster.Nodes[0].Service.StorageNodeId, null, ct).ConfigureAwait(false);
                for (int i = 0; i < 6; i++)
                {
                    await cluster.Maintenance.PlanOnceAsync(ct).ConfigureAwait(false);
                    await cluster.Maintenance.WorkOnceAsync(ct).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(cluster.Db, "UPDATE storage_jobs SET next_attempt_utc = now() WHERE extent_id IS NOT NULL;", ct).ConfigureAwait(false);
                }
                StorageJob failed = (await cluster.Db.StorageJobs!.ReadAsync(job.Job.Id, ct).ConfigureAwait(false))!.Job;
                Check.Equal(StorageJobStateEnum.Failed, failed.State, "state of the job");
                Check.True(failed.Error!.Contains("other hosts", StringComparison.Ordinal), "reason: " + failed.Error);
                List<StorageJob> extents = (await cluster.Db.StorageJobs.EnumerateAsync(new StorageJobQuery { ParentJobId = failed.Id }, ct).ConfigureAwait(false)).Objects;
                Check.Equal(StorageJobStateEnum.Failed, extents.Single().State, "state of the extent's job");
                Check.Equal(Convert.ToHexString(body), Convert.ToHexString(await cluster.ReadAsync(location, ct).ConfigureAwait(false)), "bytes");

                await cluster.AddNodeAsync("Http", ct).ConfigureAwait(false);
                Check.True(await cluster.Db.StorageJobs.RetryAsync(failed.Id, ct).ConfigureAwait(false), "retry");
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                Check.Equal(StorageJobStateEnum.Completed, (await cluster.Db.StorageJobs.ReadAsync(failed.Id, ct).ConfigureAwait(false))!.Job.State, "state after the retry");
                await cluster.CheckWholeAsync(location, body, 3, ct).ConfigureAwait(false);
            }
        }

        private static async Task RebalanceAsync(CancellationToken ct)
        {
            // Storage nodes in RAM have a size of their own, and disks of one machine share theirs.
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Memory", 3, ct, Copies(2)).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                for (int i = 0; i < 160; i++)
                {
                    byte[] body = RandomNumberGenerator.GetBytes(4 * _Chunk);
                    extents[await cluster.WriteAsync(body, ct).ConfigureAwait(false)] = body;
                }
                await cluster.AddNodeAsync("Memory", ct).ConfigureAwait(false);
                await cluster.AddNodeAsync("Memory", ct).ConfigureAwait(false);

                RebalancePlan plan = await cluster.Db.Rebalance!.CreateAsync(new RebalancePlan { TolerancePercent = 8 }, ct).ConfigureAwait(false);
                await cluster.Maintenance.PlanOnceAsync(ct).ConfigureAwait(false);
                plan = (await cluster.Db.Rebalance.ReadAsync(plan.Id, ct).ConfigureAwait(false))!;
                Check.Equal(RebalancePlanStateEnum.Ready, plan.State, "state of the plan: " + plan.Error);
                Check.True(plan.TotalMoves > 0 && plan.TotalBytes > 0, "moves");
                Check.True(plan.FillBeforeMaxPercent - plan.FillBeforeMinPercent > 30, "before: " + plan.FillBeforeMinPercent + " to " + plan.FillBeforeMaxPercent);
                Check.True(plan.FillAfterMaxPercent - plan.FillAfterMinPercent <= 8, "after: " + plan.FillAfterMinPercent + " to " + plan.FillAfterMaxPercent);
                Check.Equal(0, await cluster.Maintenance.WorkOnceAsync(ct).ConfigureAwait(false), "a plan moves nothing by itself");
                Check.Equal(plan.TotalMoves, (await cluster.Db.Rebalance.EnumerateMovesAsync(plan.Id, new EnumerationQuery { MaxResults = 1 }, RebalanceMoveStateEnum.Pending, ct).ConfigureAwait(false)).TotalRecords, "moves listed");

                plan.JobId = (await cluster.Db.StorageJobs!.CreateAsync(new StorageJobRow { Job = new StorageJob { Kind = StorageJobKindEnum.Rebalance, RebalancePlanId = plan.Id }, IsPlanned = true }, ct).ConfigureAwait(false)).Job.Id;
                plan.State = RebalancePlanStateEnum.Running;
                Check.True(await cluster.Db.Rebalance.SetStateAsync(plan, new RebalancePlanStateEnum[] { RebalancePlanStateEnum.Ready }, ct).ConfigureAwait(false), "execute");
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                plan = (await cluster.Db.Rebalance.ReadAsync(plan.Id, ct).ConfigureAwait(false))!;
                Check.Equal(RebalancePlanStateEnum.Completed, plan.State, "state after it ran: " + plan.Error);
                Check.Equal(100.0, plan.Progress, "progress");
                Check.Equal(StorageJobStateEnum.Completed, (await cluster.Db.StorageJobs.ReadAsync(plan.JobId!, ct).ConfigureAwait(false))!.Job.State, "state of the job");

                await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                List<double> fills = cluster.Cluster.Topology.Volumes.Values.Select(volume => 100.0 * volume.Record.UsedBytes / volume.Record.TotalBytes).ToList();
                Check.True(fills.Max() - fills.Min() <= 10, "fill levels: " + String.Join(", ", fills.Select(fill => fill.ToString("F1"))));
                foreach (KeyValuePair<string, byte[]> extent in extents) await cluster.CheckWholeAsync(extent.Key, extent.Value, 2, ct).ConfigureAwait(false);
            }
        }

        private static async Task ReprotectAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 5, ct, Copies(2)).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                foreach (int size in new int[] { 0, 100, 3 * _Chunk, 7 * _Chunk + 1 })
                {
                    byte[] body = RandomNumberGenerator.GetBytes(size);
                    string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                    extents[location] = body;
                    await DurableTestHelper.ExecAsync(cluster.Db, "INSERT INTO containers (id, name) VALUES (@p0, 'test') ON CONFLICT DO NOTHING;", ct, StorageClusterHarness.ContainerId).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(cluster.Db, "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location) VALUES (@p0, @p1, convert_to(@p0, 'UTF8'), 'Active', 0, '', 'Distributed', @p2);", ct,
                        cluster.Driver.ExtentIdOf(location), StorageClusterHarness.ContainerId, location).ConfigureAwait(false);
                }
                await cluster.Driver.WriteContainerManifestAsync(new PepperX.Core.Storage.ContainerManifest { Id = StorageClusterHarness.ContainerId, Name = "test" }, ct).ConfigureAwait(false);

                ProtectionPolicy coded = StorageClusterHarness.ErasureCoding(3, 2, _Chunk, 1000);
                await ApplyAsync(cluster, coded, ct).ConfigureAwait(false);
                foreach (KeyValuePair<string, byte[]> extent in extents)
                {
                    int shards = extent.Value.Length < 1000 ? 3 : 5;
                    await cluster.CheckWholeAsync(extent.Key, extent.Value, shards, ct).ConfigureAwait(false);
                    List<ExtentShard> rows = await cluster.ShardsAsync(extent.Key, ct).ConfigureAwait(false);
                    Check.Equal(shards == 5 ? ShardSchemeEnum.ErasureCoding : ShardSchemeEnum.Replication, rows[0].Layout.Scheme, "scheme of " + extent.Value.Length);
                    Check.Equal("text/plain", (await cluster.Driver.ReadHeaderAsync(extent.Key, ct).ConfigureAwait(false)).ContentType, "header");
                }
                StorageHealthExtents health = await cluster.Db.StorageAudit!.CountExtentsAsync(Array.Empty<string>(), Array.Empty<string>(), ct).ConfigureAwait(false);
                Check.Equal(0L, health.OlderLayout, "extents with an older layout");
                Check.Equal("test", (await cluster.Driver.ReadAllContainerManifestsAsync(ct).ConfigureAwait(false)).Single().Name, "manifest");

                await ApplyAsync(cluster, Copies(3), ct).ConfigureAwait(false);
                foreach (KeyValuePair<string, byte[]> extent in extents)
                {
                    await cluster.CheckWholeAsync(extent.Key, extent.Value, 3, ct).ConfigureAwait(false);
                    Check.Equal(ShardSchemeEnum.Replication, (await cluster.ShardsAsync(extent.Key, ct).ConfigureAwait(false))[0].Layout.Scheme, "scheme after going back");
                }
                long files = 0;
                foreach (StorageNodeHarness node in cluster.Nodes) files += (await node.Client.GetStatusAsync(ct).ConfigureAwait(false)).Volumes.Sum(volume => volume.ShardCount);
                Check.Equal(15L, files, "files: three copies of four extents and a manifest");
            }
        }

        private static async Task ApplyAsync(StorageClusterHarness cluster, ProtectionPolicy policy, CancellationToken ct)
        {
            policy.Id = PepperX.Core.Constants.DefaultProtectionPolicyId;
            policy.Name = "default";
            policy.IsDefault = true;
            Check.True(await cluster.Db.StorageCluster!.UpdatePolicyAsync(policy, ct).ConfigureAwait(false), "policy changed");
            await cluster.Cluster.RefreshAsync(ct).ConfigureAwait(false);
            StorageJobRow job = await cluster.Db.StorageJobs!.CreateAsync(new StorageJobRow { Job = new StorageJob { Kind = StorageJobKindEnum.Reprotect, Priority = 60, PolicyId = policy.Id } }, ct).ConfigureAwait(false);
            await cluster.SettleAsync(ct).ConfigureAwait(false);
            StorageJob done = (await cluster.Db.StorageJobs.ReadAsync(job.Job.Id, ct).ConfigureAwait(false))!.Job;
            Check.Equal(StorageJobStateEnum.Completed, done.State, "state of the job: " + done.Error);
            Check.Equal(5L, done.TotalExtents, "extents of the job");
        }
    }
}
