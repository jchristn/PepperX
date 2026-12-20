namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// Works out which shards to move so that all volumes are about equally full. It moves nothing.
    /// </summary>
    internal sealed class RebalancePlanner
    {
        private const int _Page = 1000;
        private readonly StorageCluster _Cluster;
        private readonly IMetadataDatabaseDriver _Db;

        internal RebalancePlanner(StorageCluster cluster, IMetadataDatabaseDriver db)
        {
            _Cluster = cluster;
            _Db = db;
        }

        /// <summary>
        /// Compute a plan and store its moves.
        /// </summary>
        /// <returns>False when the plan was cancelled meanwhile.</returns>
        internal async Task<bool> PlanAsync(RebalancePlan plan, CancellationToken token)
        {
            StorageTopology topology = _Cluster.Topology;
            // Where shards will be once the moves so far are done. Two shards of an extent must not be sent to one place.
            Dictionary<string, Dictionary<int, string>> planned = new Dictionary<string, Dictionary<int, string>>(StringComparer.Ordinal);
            List<TopologyVolume> volumes = topology.Writable.Where(volume => volume.Record.TotalBytes > 0).ToList();
            Dictionary<string, long> used = volumes.ToDictionary(volume => volume.Id, volume => volume.Record.UsedBytes, StringComparer.Ordinal);
            if (volumes.Count > 0)
            {
                plan.FillBeforeMinPercent = Math.Round(volumes.Min(volume => FillOf(volume, used)), 1);
                plan.FillBeforeMaxPercent = Math.Round(volumes.Max(volume => FillOf(volume, used)), 1);
                double average = 100.0 * used.Values.Sum() / volumes.Sum(volume => (double)volume.Record.TotalBytes);
                // Half of the tolerance on each side of the average keeps the fullest and the emptiest within it.
                double high = average + plan.TolerancePercent / 2.0;
                foreach (TopologyVolume source in volumes.OrderByDescending(volume => FillOf(volume, used)))
                {
                    if (FillOf(source, used) > high && !await EmptyAsync(plan, topology, volumes, source, used, planned, average, token).ConfigureAwait(false)) return false;
                }
                // A volume far below the others is filled, also when none is far above.
                double low = average - plan.TolerancePercent / 2.0;
                foreach (TopologyVolume source in volumes.OrderByDescending(volume => FillOf(volume, used)))
                {
                    if (!volumes.Exists(volume => FillOf(volume, used) < low)) break;
                    if (FillOf(source, used) > average && !await EmptyAsync(plan, topology, volumes, source, used, planned, average, token).ConfigureAwait(false)) return false;
                }
                plan.FillAfterMinPercent = Math.Round(volumes.Min(volume => FillOf(volume, used)), 1);
                plan.FillAfterMaxPercent = Math.Round(volumes.Max(volume => FillOf(volume, used)), 1);
            }
            plan.State = RebalancePlanStateEnum.Ready;
            return await _Db.Rebalance!.SetStateAsync(plan, new RebalancePlanStateEnum[] { RebalancePlanStateEnum.Planning }, token).ConfigureAwait(false);
        }

        private async Task<bool> EmptyAsync(RebalancePlan plan, StorageTopology topology, List<TopologyVolume> volumes, TopologyVolume source, Dictionary<string, long> used, Dictionary<string, Dictionary<int, string>> planned, double average, CancellationToken token)
        {
            string? after = null;
            while (FillOf(source, used) > average)
            {
                List<ExtentShard> page = await _Db.Rebalance!.ListShardsAsync(source.Node.Id, source.Id, after, _Page, token).ConfigureAwait(false);
                if (page.Count == 0) return true;
                after = page[page.Count - 1].ExtentId;
                Dictionary<string, List<ExtentShard>> extents = (await _Db.Shards!.ReadAsync(page.ConvertAll(shard => shard.ExtentId), token).ConfigureAwait(false))
                    .GroupBy(shard => shard.ExtentId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

                List<RebalanceMove> moves = new List<RebalanceMove>();
                List<int> generations = new List<int>();
                foreach (ExtentShard shard in page)
                {
                    if (FillOf(source, used) <= average) break;
                    if (shard.SizeBytes == 0 || !extents.TryGetValue(shard.ExtentId, out List<ExtentShard>? rows)) continue;
                    FailureDomainLevelEnum level = ExtentRepairer.LevelOf(topology, shard.Layout);
                    if (!planned.TryGetValue(shard.ExtentId, out Dictionary<int, string>? moved)) moved = new Dictionary<int, string>();
                    if (moved.ContainsKey(shard.ShardIndex)) continue;
                    HashSet<string> taken = new HashSet<string>(StringComparer.Ordinal);
                    foreach (ExtentShard other in rows)
                    {
                        if (other.ShardIndex == shard.ShardIndex || other.State != ShardStateEnum.Durable) continue;
                        // Moves run in any order, so the old place counts as well as the new one.
                        if (topology.Volumes.TryGetValue(other.VolumeId ?? String.Empty, out TopologyVolume? place)) taken.Add(place.Node.DomainOf(level));
                        if (moved.TryGetValue(other.ShardIndex, out string? next)) taken.Add(topology.Volumes[next].Node.DomainOf(level));
                    }
                    TopologyVolume? best = null;
                    foreach (TopologyVolume volume in volumes)
                    {
                        if (volume.Id == source.Id || (volume.IsInRam && !source.IsInRam) || taken.Contains(volume.Node.DomainOf(level)) || volume.Record.TotalBytes - used[volume.Id] - volume.Record.ReservedBytes <= shard.SizeBytes) continue;
                        if (best == null || FillOf(volume, used) < FillOf(best, used)) best = volume;
                    }
                    if (best == null || FillOf(best, used) >= average) continue;
                    moved[shard.ShardIndex] = best.Id;
                    planned[shard.ExtentId] = moved;
                    used[source.Id] -= shard.SizeBytes;
                    used[best.Id] += shard.SizeBytes;
                    moves.Add(new RebalanceMove
                    {
                        Id = IdGenerator.GenerateRebalanceMoveId(),
                        PlanId = plan.Id,
                        ExtentId = shard.ExtentId,
                        ShardIndex = shard.ShardIndex,
                        SourceVolumeId = source.Id,
                        DestinationVolumeId = best.Id,
                        SizeBytes = shard.SizeBytes
                    });
                    generations.Add(shard.Generation);
                }
                if (moves.Count > 0 && !await _Db.Rebalance.AddMovesAsync(plan.Id, moves, generations, token).ConfigureAwait(false)) return false;
            }
            return true;
        }

        private static double FillOf(TopologyVolume volume, Dictionary<string, long> used)
        {
            return 100.0 * used[volume.Id] / volume.Record.TotalBytes;
        }
    }
}
