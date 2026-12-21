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
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// Repair of lost and damaged shards (archive/STORAGE_BACKEND_PLAN.md, ST9 and ST10).
    /// </summary>
    public static class RepairSuite
    {
        private const string _Suite = "Repair";
        private const int _Chunk = 65536;

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("LostCopies", "A storage node that stays down is repaired after the delay, and not before", ct => LostNodesAsync(5, 1, Copies(3), 3, ct)),
                Case("LostCoded", "Two lost storage nodes of an erasure-coded cluster are rebuilt", ct => LostNodesAsync(8, 2, StorageClusterHarness.ErasureCoding(4, 2), 6, ct)),
                Case("Returned", "A storage node that returns during repair ends it, and no shard is in two places", ReturnedAsync),
                Case("Degraded", "A write that could not place every shard is completed later", DegradedAsync),
                Case("Corrupt", "A shard found corrupt by a read or a scrub is replaced, and the old file goes", CorruptAsync),
                Case("Paused", "Repair waits while more than half of the storage nodes are down", PausedAsync),
                Case("Blocked", "Repair without a free host says why, goes on trying, and succeeds when there is one", BlockedAsync),
                Case("LoweredPolicy", "A lowered policy frees extents whose repair finds no host, when they are protected again", LoweredPolicyAsync),
                Case("Lost", "Extents on a retired volume are lost, those on a volume that may return are not", LostAsync),
                Case("LostJob", "The repair of extents that turn out to be lost ends and says so, and the others are repaired", LostJobAsync),
                Case("Reader", "A reader of a shard that is replaced meanwhile gets every byte", ReaderAsync),
                Case("Deleted", "An extent deleted while its repair is queued leaves nothing", DeletedAsync)
            };
            return new TestSuiteDescriptor(_Suite, "Repair of stored data (ST9, ST10)", cases);
        }

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> run)
        {
            return new TestCaseDescriptor(_Suite, id, name, run);
        }

        private static ProtectionPolicy Copies(int copies)
        {
            return new ProtectionPolicy { Copies = copies, MinWriteShards = copies / 2 + 1, ChunkBytes = _Chunk };
        }

        private static async Task<Dictionary<string, byte[]>> FillAsync(StorageClusterHarness cluster, int count, CancellationToken ct)
        {
            Dictionary<string, byte[]> extents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            int[] sizes = new int[] { 0, 1, _Chunk, 4 * _Chunk + 7, 9 * _Chunk - 1 };
            for (int i = 0; i < count; i++)
            {
                byte[] body = RandomNumberGenerator.GetBytes(sizes[i % sizes.Length]);
                extents[await cluster.WriteAsync(body, ct).ConfigureAwait(false)] = body;
            }
            return extents;
        }

        private static async Task<StorageJob> JobAsync(StorageClusterHarness cluster, CancellationToken ct)
        {
            List<StorageJob> jobs = (await cluster.Db.StorageJobs!.EnumerateAsync(new StorageJobQuery(), ct).ConfigureAwait(false)).Objects;
            Check.Equal(1, jobs.Count, "one job without a parent");
            return jobs[0];
        }

        private static async Task LostNodesAsync(int nodes, int lost, ProtectionPolicy policy, int shards, CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", nodes, ct, policy).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = await FillAsync(cluster, 30, ct).ConfigureAwait(false);
                for (int i = 0; i < lost; i++) await cluster.LoseAsync(cluster.Nodes[i], ct).ConfigureAwait(false);

                await cluster.Maintenance.PlanOnceAsync(ct).ConfigureAwait(false);
                Check.Equal(0, await cluster.Maintenance.WorkOnceAsync(ct).ConfigureAwait(false), "nothing is repaired before the delay");
                await cluster.ExpireRepairDelayAsync(ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);

                foreach (KeyValuePair<string, byte[]> extent in extents) await cluster.CheckWholeAsync(extent.Key, extent.Value, shards, ct).ConfigureAwait(false);
                List<StorageJob> jobs = (await cluster.Db.StorageJobs!.EnumerateAsync(new StorageJobQuery { Kind = StorageJobKindEnum.Repair }, ct).ConfigureAwait(false)).Objects;
                Check.Equal(lost, jobs.Count, "one job for each lost storage node");
                foreach (StorageJob job in jobs)
                {
                    Check.Equal(StorageJobStateEnum.Completed, job.State, "state of the job: " + job.Error);
                    Check.Equal(StorageJobReasonEnum.StorageNodeDown, job.Reason, "reason");
                    Check.Equal(100.0, job.Progress, "progress");
                    Check.Equal(job.TotalExtents, job.CompletedExtents, "extents");
                    Check.Equal(job.TotalBytes, job.CompletedBytes, "bytes");
                }
                Check.True(jobs.Sum(job => job.TotalExtents) > 0, "extents were repaired");
                Check.True(cluster.Maintenance.BytesWritten > 0, "bytes were counted");
                StorageHealthExtents health = await cluster.Db.StorageAudit!.CountExtentsAsync(cluster.Cluster.Topology.Volumes.Values.Where(volume => !volume.IsReadable).Select(volume => volume.Id).ToList(), Array.Empty<string>(), ct).ConfigureAwait(false);
                Check.Equal(30L, health.Total, "extents");
                Check.Equal(30L, health.FullyProtected, "fully protected");
            }
        }

        private static async Task ReturnedAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 5, ct, Copies(3), settings => settings.RepairConcurrency = 4).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = await FillAsync(cluster, 30, ct).ConfigureAwait(false);
                StorageNodeHarness node = cluster.Nodes[0];
                await cluster.LoseAsync(node, ct).ConfigureAwait(false);
                await cluster.ExpireRepairDelayAsync(ct).ConfigureAwait(false);
                await cluster.Maintenance.PlanOnceAsync(ct).ConfigureAwait(false);
                await node.StartAsync(ct).ConfigureAwait(false);
                await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                Check.Equal("Healthy", cluster.Cluster.Topology.StorageNodes[node.Service.StorageNodeId].Row.Health, "it is back");
                await cluster.SettleAsync(ct).ConfigureAwait(false);

                foreach (KeyValuePair<string, byte[]> extent in extents) await cluster.CheckWholeAsync(extent.Key, extent.Value, 3, ct).ConfigureAwait(false);
                Check.Equal(StorageJobStateEnum.Completed, (await JobAsync(cluster, ct).ConfigureAwait(false)).State, "state of the job");
                Check.Equal(0L, cluster.Maintenance.BytesWritten, "nothing had to be written");
            }
        }

        private static async Task DegradedAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                cluster.Nodes[1].Stop();
                Dictionary<string, byte[]> extents = await FillAsync(cluster, 10, ct).ConfigureAwait(false);
                Check.Equal(2, (await cluster.ShardsAsync(extents.Keys.First(), ct).ConfigureAwait(false)).Count(shard => shard.State == ShardStateEnum.Durable), "two copies were enough");
                await cluster.Nodes[1].StartAsync(ct).ConfigureAwait(false);
                await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                foreach (KeyValuePair<string, byte[]> extent in extents) await cluster.CheckWholeAsync(extent.Key, extent.Value, 3, ct).ConfigureAwait(false);
                StorageJob job = await JobAsync(cluster, ct).ConfigureAwait(false);
                Check.Equal(StorageJobReasonEnum.DegradedWrite, job.Reason, "reason");
                Check.Equal(10L, job.CompletedExtents, "extents");
            }
        }

        private static async Task CorruptAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, Copies(3)).ConfigureAwait(false))
            {
                byte[] body = RandomNumberGenerator.GetBytes(3 * _Chunk);
                string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                ExtentShard shard = (await cluster.ShardsAsync(location, ct).ConfigureAwait(false))[1];
                StorageNodeHarness node = cluster.NodeOf(shard);
                ShardId id = new ShardId(shard.ExtentId, shard.ShardIndex, shard.Generation);
                Damage(node.FileOf(id)!);

                // What a scrub tells reaches the row with the next look at the storage node.
                await node.Service.ScrubAsync(ct).ConfigureAwait(false);
                await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                Check.Equal(ShardStateEnum.Corrupt, (await cluster.ShardsAsync(location, ct).ConfigureAwait(false)).Single(row => row.ShardIndex == 1).State, "state after the scrub");
                Check.Equal(0, (await node.Client.GetStatusAsync(ct).ConfigureAwait(false)).Findings.Count, "the finding is acknowledged");
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                await cluster.CheckWholeAsync(location, body, 3, ct).ConfigureAwait(false);
                Check.Equal(2, (await cluster.ShardsAsync(location, ct).ConfigureAwait(false)).Single(row => row.ShardIndex == 1).Generation, "generation");
                Check.Equal(null, node.FileOf(id), "the bad file");
                Check.Equal(StorageJobReasonEnum.CorruptShard, (await JobAsync(cluster, ct).ConfigureAwait(false)).Reason, "reason");
            }
        }

        private static void Damage(string path)
        {
            using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                file.Position = file.Length / 2;
                int value = file.ReadByte();
                file.Position--;
                file.WriteByte((byte)(value ^ 0xFF));
            }
        }

        private static async Task PausedAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 5, ct, Copies(3)).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = await FillAsync(cluster, 10, ct).ConfigureAwait(false);
                for (int i = 0; i < 3; i++) await cluster.LoseAsync(cluster.Nodes[i], ct).ConfigureAwait(false);
                await cluster.ExpireRepairDelayAsync(ct).ConfigureAwait(false);
                await cluster.Maintenance.PlanOnceAsync(ct).ConfigureAwait(false);
                Check.True(cluster.Maintenance.PausedReason != null && cluster.Maintenance.PausedReason.Contains("3 of 5", StringComparison.Ordinal), "reason: " + cluster.Maintenance.PausedReason);
                Check.Equal(0, await cluster.Maintenance.WorkOnceAsync(ct).ConfigureAwait(false), "nothing is repaired");
                Check.Equal(0, (await cluster.Db.StorageJobs!.ListOpenAsync(ct).ConfigureAwait(false)).Count, "no job");

                await cluster.Nodes[0].StartAsync(ct).ConfigureAwait(false);
                await cluster.Nodes[1].StartAsync(ct).ConfigureAwait(false);
                await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                Check.Equal(null, cluster.Maintenance.PausedReason, "reason with one storage node down");
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                foreach (KeyValuePair<string, byte[]> extent in extents) await cluster.CheckWholeAsync(extent.Key, extent.Value, 3, ct).ConfigureAwait(false);
            }
        }

        private static async Task BlockedAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(3)).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = await FillAsync(cluster, 5, ct).ConfigureAwait(false);
                await cluster.LoseAsync(cluster.Nodes[0], ct).ConfigureAwait(false);
                await cluster.ExpireRepairDelayAsync(ct).ConfigureAwait(false);
                await cluster.Maintenance.PlanOnceAsync(ct).ConfigureAwait(false);
                Check.Equal(5, await cluster.Maintenance.WorkOnceAsync(ct).ConfigureAwait(false), "extents tried");
                StorageHealthRepair repair = await cluster.Db.StorageAudit!.ReadRepairAsync(ct).ConfigureAwait(false);
                Check.Equal(5L, repair.ExtentsRemaining, "extents left");
                Check.Equal("PolicyUnsatisfiable", repair.BlockedReason, "reason");
                Check.Equal("3", repair.BlockedContext?["RequiredDomains"].ToString(), "hosts needed");
                Check.Equal("2", repair.BlockedContext?["AvailableDomains"].ToString(), "hosts there");
                string? error = (await JobAsync(cluster, ct).ConfigureAwait(false)).Error;
                Check.True(error != null && error.Contains("Add 1 storage node(s) on other hosts", StringComparison.Ordinal), "error of the job: " + error);

                // One extent fails for another reason. The job goes on showing the one that an operator can act on.
                StorageJob parent = await JobAsync(cluster, ct).ConfigureAwait(false);
                Check.Equal(1, parent.Attempts, "attempts of the job");
                string child = (await cluster.Db.StorageJobs!.EnumerateAsync(new StorageJobQuery { ParentJobId = parent.Id }, ct).ConfigureAwait(false)).Objects[0].Id;
                await DurableTestHelper.ExecAsync(cluster.Db, "UPDATE storage_jobs SET state = 'Running', node_id = 'node_other', attempts = 7 WHERE id = @p0;", ct, child).ConfigureAwait(false);
                await cluster.Db.StorageJobs.FailAsync(child, "node_other", new StorageWorkError("SourceUnavailable", "No good copy."), 0, ct).ConfigureAwait(false);
                parent = await JobAsync(cluster, ct).ConfigureAwait(false);
                Check.Equal("PolicyUnsatisfiable 7", parent.ErrorCode + " " + parent.Attempts, "reason and attempts of the job");

                StorageNodeHarness added = await cluster.AddNodeAsync("Http", ct).ConfigureAwait(false);
                await DurableTestHelper.ExecAsync(cluster.Db, "UPDATE storage_jobs SET next_attempt_utc = now() WHERE extent_id IS NOT NULL;", ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                foreach (KeyValuePair<string, byte[]> extent in extents) await cluster.CheckWholeAsync(extent.Key, extent.Value, 3, ct).ConfigureAwait(false);
                StorageJob job = await JobAsync(cluster, ct).ConfigureAwait(false);
                Check.Equal(StorageJobStateEnum.Completed, job.State, "state of the job");
                Check.Equal(null, job.Error, "a job that succeeded in the end shows no error");
                Check.Equal(5L, (await added.Client.GetStatusAsync(ct).ConfigureAwait(false)).Volumes.Sum(volume => volume.ShardCount), "shards on the new storage node");
            }
        }

        private static async Task LoweredPolicyAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, Copies(4)).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = await FillAsync(cluster, 5, ct).ConfigureAwait(false);
                await DurableTestHelper.ExecAsync(cluster.Db, "INSERT INTO containers (id, name) VALUES (@p0, 'test') ON CONFLICT DO NOTHING;", ct, StorageClusterHarness.ContainerId).ConfigureAwait(false);
                foreach (string location in extents.Keys)
                    await DurableTestHelper.ExecAsync(cluster.Db, "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, storage_driver, storage_location) VALUES (@p0, @p1, convert_to(@p0, 'UTF8'), 'Active', 0, '', 'Distributed', @p2);", ct,
                        cluster.Driver.ExtentIdOf(location), StorageClusterHarness.ContainerId, location).ConfigureAwait(false);
                await cluster.LoseAsync(cluster.Nodes[0], ct).ConfigureAwait(false);
                await cluster.ExpireRepairDelayAsync(ct).ConfigureAwait(false);
                await cluster.Maintenance.PlanOnceAsync(ct).ConfigureAwait(false);
                Check.Equal(5, await cluster.Maintenance.WorkOnceAsync(ct).ConfigureAwait(false), "extents tried in vain");

                ProtectionPolicy lower = Copies(2);
                lower.Id = PepperX.Core.Constants.DefaultProtectionPolicyId;
                lower.Name = "default";
                lower.IsDefault = true;
                Check.True(await cluster.Db.StorageCluster!.UpdatePolicyAsync(lower, ct).ConfigureAwait(false), "policy changed");
                await cluster.Cluster.RefreshAsync(ct).ConfigureAwait(false);
                await cluster.Db.StorageJobs!.CreateAsync(new StorageJobRow { Job = new StorageJob { Kind = StorageJobKindEnum.Reprotect, Priority = 60, PolicyId = lower.Id } }, ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);

                foreach (KeyValuePair<string, byte[]> extent in extents) await cluster.CheckWholeAsync(extent.Key, extent.Value, 2, ct).ConfigureAwait(false);
                foreach (StorageJob job in (await cluster.Db.StorageJobs.EnumerateAsync(new StorageJobQuery(), ct).ConfigureAwait(false)).Objects)
                {
                    Check.Equal(StorageJobStateEnum.Completed, job.State, job.Kind + ": " + job.Error);
                    Check.Equal(job.TotalExtents, job.CompletedExtents, "extents of " + job.Kind);
                    Check.Equal(null, job.Error, "error of " + job.Kind);
                }
            }
        }

        private static async Task LostAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 3, ct, Copies(1)).ConfigureAwait(false))
            {
                await FillAsync(cluster, 30, ct).ConfigureAwait(false);
                List<string> volumes = cluster.Cluster.Topology.Volumes.Values.Take(2).Select(volume => volume.Id).ToList();
                StorageHealthExtents down = await cluster.Db.StorageAudit!.CountExtentsAsync(volumes, Array.Empty<string>(), ct).ConfigureAwait(false);
                Check.True(down.Unavailable > 0 && down.Unavailable < 30, "extents that cannot be read: " + down.Unavailable);
                Check.Equal(0L, down.Lost, "they can return");
                StorageHealthExtents one = await cluster.Db.StorageAudit.CountExtentsAsync(volumes, new List<string> { volumes[0] }, ct).ConfigureAwait(false);
                Check.Equal(down.Unavailable, one.Unavailable, "still unavailable");
                Check.True(one.Lost > 0 && one.Lost < one.Unavailable, "only those on the retired volume are lost: " + one.Lost);
                StorageHealthExtents both = await cluster.Db.StorageAudit.CountExtentsAsync(volumes, volumes, ct).ConfigureAwait(false);
                Check.Equal(both.Unavailable + " " + both.UnavailableBytes, both.Lost + " " + both.LostBytes, "all of them");
            }
        }

        private static async Task LostJobAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 5, ct, Copies(2)).ConfigureAwait(false))
            {
                await FillAsync(cluster, 30, ct).ConfigureAwait(false);
                await cluster.LoseAsync(cluster.Nodes[0], ct).ConfigureAwait(false);
                await cluster.ExpireRepairDelayAsync(ct).ConfigureAwait(false);
                await cluster.Maintenance.PlanOnceAsync(ct).ConfigureAwait(false);
                // The second one goes while the repair is planned, and neither comes back.
                string[] gone = new string[] { cluster.Nodes[0].Service.StorageNodeId, cluster.Nodes[1].Service.StorageNodeId };
                await cluster.LoseAsync(cluster.Nodes[1], ct).ConfigureAwait(false);
                List<string> volumes = cluster.Cluster.Topology.Volumes.Values.Where(volume => gone.Contains(volume.Node.Row.Record.Id)).Select(volume => volume.Id).ToList();
                await DurableTestHelper.ExecAsync(cluster.Db, "UPDATE storage_nodes SET admin_state = 'Retired' WHERE id = @p0 OR id = @p1;", ct, gone[0], gone[1]).ConfigureAwait(false);
                await cluster.Cluster.ProbeAsync(ct).ConfigureAwait(false);
                long lost = (await cluster.Db.StorageAudit!.CountExtentsAsync(volumes, volumes, ct).ConfigureAwait(false)).Lost;
                Check.True(lost > 0 && lost < 30, "lost extents: " + lost);
                await cluster.SettleAsync(ct).ConfigureAwait(false);

                StorageHealthExtents after = await cluster.Db.StorageAudit.CountExtentsAsync(volumes, volumes, ct).ConfigureAwait(false);
                Check.Equal(lost + " 0 0", after.Lost + " " + after.AtRisk + " " + after.Degraded, "only the lost ones are left");
                List<StorageJob> jobs = (await cluster.Db.StorageJobs!.EnumerateAsync(new StorageJobQuery(), ct).ConfigureAwait(false)).Objects;
                Check.True(jobs.TrueForAll(job => job.State == StorageJobStateEnum.Completed || job.State == StorageJobStateEnum.Failed), "every job has ended");
                StorageJob failed = jobs.Single(job => job.State == StorageJobStateEnum.Failed);
                Check.Equal("ExtentLost " + lost, failed.ErrorCode + " " + failed.FailedExtents, "the job says what was lost");
                int count = jobs.Count;
                await cluster.Maintenance.PlanOnceAsync(ct).ConfigureAwait(false);
                Check.Equal(count, (await cluster.Db.StorageJobs.EnumerateAsync(new StorageJobQuery(), ct).ConfigureAwait(false)).Objects.Count, "no new job for them");
            }
        }

        private static async Task ReaderAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, StorageClusterHarness.ErasureCoding(2, 1)).ConfigureAwait(false))
            {
                byte[] body = RandomNumberGenerator.GetBytes(150 * _Chunk + 5);
                string location = await cluster.WriteAsync(body, ct).ConfigureAwait(false);
                using (MemoryStream copy = new MemoryStream())
                using (Stream reader = await cluster.Driver.OpenReadAsync(location, false, ct).ConfigureAwait(false))
                {
                    byte[] start = new byte[_Chunk];
                    await reader.ReadExactlyAsync(start, ct).ConfigureAwait(false);
                    copy.Write(start);
                    ExtentShard shard = (await cluster.ShardsAsync(location, ct).ConfigureAwait(false))[0];
                    await cluster.LoseAsync(cluster.NodeOf(shard), ct).ConfigureAwait(false);
                    await cluster.ExpireRepairDelayAsync(ct).ConfigureAwait(false);
                    await cluster.SettleAsync(ct).ConfigureAwait(false);
                    await reader.CopyToAsync(copy, ct).ConfigureAwait(false);
                    Check.True(body.AsSpan().SequenceEqual(copy.ToArray()), "bytes of the open reader");
                }
                await cluster.CheckWholeAsync(location, body, 3, ct).ConfigureAwait(false);
            }
        }

        private static async Task DeletedAsync(CancellationToken ct)
        {
            await using (StorageClusterHarness cluster = await StorageClusterHarness.StartAsync("Http", 4, ct, Copies(3)).ConfigureAwait(false))
            {
                Dictionary<string, byte[]> extents = await FillAsync(cluster, 8, ct).ConfigureAwait(false);
                await cluster.LoseAsync(cluster.Nodes[0], ct).ConfigureAwait(false);
                await cluster.ExpireRepairDelayAsync(ct).ConfigureAwait(false);
                await cluster.Maintenance.PlanOnceAsync(ct).ConfigureAwait(false);
                foreach (string location in extents.Keys) await cluster.Driver.DeleteAsync(location, ct).ConfigureAwait(false);
                await cluster.SettleAsync(ct).ConfigureAwait(false);
                Check.Equal(StorageJobStateEnum.Completed, (await JobAsync(cluster, ct).ConfigureAwait(false)).State, "state of the job");
                foreach (StorageNodeHarness node in cluster.Nodes.Skip(1))
                    Check.Equal(0, Directory.GetFiles(node.Root, "*" + PepperX.StorageNode.Core.StorageNodeConstants.ShardExtension, SearchOption.AllDirectories).Length, "files on " + node.Service.StorageNodeId);
            }
        }
    }
}
