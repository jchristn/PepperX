namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Telemetry;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Finds the shards of extents and opens them, best storage node first.
    /// </summary>
    internal sealed class ExtentShardReader
    {
        /// <summary>
        /// Finds an extent that this controller wrote and has not confirmed yet. Its own transaction may read it before it commits.
        /// </summary>
        internal Func<string, StoredExtent?>? Unflushed { get; set; } = null;

        private const int _CacheHalf = 65536;
        private readonly StorageCluster _Cluster;
        private readonly IExtentShardMethods _Shards;
        private readonly LoggingModule? _Logging;

        // Two halves: entries that are used move to the young one, and the old one goes as a whole. Cheaper than a list in use order.
        private ConcurrentDictionary<string, StoredExtent> _Young = new ConcurrentDictionary<string, StoredExtent>(StringComparer.Ordinal);
        private ConcurrentDictionary<string, StoredExtent> _Old = new ConcurrentDictionary<string, StoredExtent>(StringComparer.Ordinal);
        private int _YoungCount = 0;
        private const int _MaxLoggedUnreadable = 10000;
        private const int _LogAgainMs = 60000;
        private readonly ConcurrentDictionary<string, long> _LoggedUnreadable = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);

        internal ExtentShardReader(StorageCluster cluster, IExtentShardMethods shards, LoggingModule? logging)
        {
            _Cluster = cluster;
            _Shards = shards;
            _Logging = logging;
        }

        internal void Remember(StoredExtent extent)
        {
            if (!_Young.TryAdd(extent.ExtentId, extent))
            {
                _Young[extent.ExtentId] = extent;
                return;
            }
            if (Interlocked.Increment(ref _YoungCount) < _CacheHalf) return;
            lock (_Shards)
            {
                if (_YoungCount < _CacheHalf) return;
                _Old = _Young;
                _Young = new ConcurrentDictionary<string, StoredExtent>(StringComparer.Ordinal);
                _YoungCount = 0;
            }
        }

        internal void Forget(string extentId)
        {
            if (_Young.TryRemove(extentId, out _)) Interlocked.Decrement(ref _YoungCount);
            _Old.TryRemove(extentId, out _);
        }

        /// <summary>
        /// Load the current shards of an extent.
        /// </summary>
        /// <returns>Extent, or null when the database knows no confirmed shard of it.</returns>
        internal async Task<StoredExtent?> LoadAsync(string extentId, bool fresh, CancellationToken token)
        {
            if (!fresh)
            {
                if (_Young.TryGetValue(extentId, out StoredExtent? cached)) return cached;
                if (_Old.TryGetValue(extentId, out cached))
                {
                    Remember(cached);
                    return cached;
                }
            }
            StoredExtent? unflushed = Unflushed?.Invoke(extentId);
            if (unflushed != null) return unflushed;
            StoredExtent? loaded = StoredExtent.FromRows(await _Shards.ReadAsync(new string[] { extentId }, token).ConfigureAwait(false));
            if (loaded == null) Forget(extentId);
            else Remember(loaded);
            return loaded;
        }

        internal async Task<StoredExtent> RequireAsync(string extentId, CancellationToken token)
        {
            return await LoadAsync(extentId, false, token).ConfigureAwait(false) ?? throw new FileNotFoundException("Extent '" + extentId + "' has no shards.", extentId);
        }

        /// <summary>
        /// The shards that may be asked, the best first. Shards on storage nodes that are down come last: nothing is lost by trying.
        /// </summary>
        internal List<ExtentShard> Rank(StoredExtent extent)
        {
            StorageTopology topology = _Cluster.Topology;
            List<KeyValuePair<double, ExtentShard>> ranked = new List<KeyValuePair<double, ExtentShard>>();
            foreach (ExtentShard? shard in extent.Shards)
            {
                if (shard == null || shard.State != ShardStateEnum.Durable || shard.VolumeId == null) continue;
                if (!topology.Volumes.TryGetValue(shard.VolumeId, out TopologyVolume? volume) || volume.Node.Link == null || volume.Node.Row.AdminState == "Retired") continue;
                StorageNodeLink link = volume.Node.Link;
                // A little chance spreads reads over storage nodes that are equally fast.
                double cost = link.IsInProcess ? 0 : (link.LatencyMicroseconds + 50) * (0.75 + Random.Shared.NextDouble() / 2);
                if (link.IsAvoided) cost += 1e9;
                if (!volume.IsReadable) cost += 1e12;
                ranked.Add(new KeyValuePair<double, ExtentShard>(cost, shard));
            }
            ranked.Sort((a, b) => a.Key.CompareTo(b.Key));
            return ranked.ConvertAll(item => item.Value);
        }

        internal async Task<ShardContent> OpenAsync(ExtentShard shard, int firstChunk, int chunkCount, bool includeTrailer, CancellationToken token)
        {
            if (!_Cluster.Topology.Volumes.TryGetValue(shard.VolumeId ?? String.Empty, out TopologyVolume? volume) || volume.Node.Link == null)
                throw new StorageNodeException(StorageNodeErrorEnum.Unavailable, "Storage node " + shard.StorageNodeId + " is not known to this controller.");
            StorageNodeLink link = volume.Node.Link;
            long started = Stopwatch.GetTimestamp();
            try
            {
                ShardContent content = await link.Client.OpenReadAsync(new ShardId(shard.ExtentId, shard.ShardIndex, shard.Generation), firstChunk, chunkCount, includeTrailer, token).ConfigureAwait(false);
                link.Succeeded(Stopwatch.GetElapsedTime(started));
                return content;
            }
            catch (StorageNodeException ex) when (ex.Error == StorageNodeErrorEnum.Unavailable)
            {
                link.Failed();
                throw;
            }
        }

        /// <summary>
        /// Open a replica. With hedging on, a second storage node is asked when the first is slow, and the faster answer is used.
        /// </summary>
        internal async Task<KeyValuePair<ExtentShard, ShardContent>> OpenHedgedAsync(ExtentShard first, ExtentShard? second, int firstChunk, int chunkCount, bool includeTrailer, CancellationToken token)
        {
            int hedgeAfter = _Cluster.Settings.HedgeAfterMs;
            if (hedgeAfter == 0 || second == null) return new KeyValuePair<ExtentShard, ShardContent>(first, await OpenAsync(first, firstChunk, chunkCount, includeTrailer, token).ConfigureAwait(false));

            Task<ShardContent> one = OpenAsync(first, firstChunk, chunkCount, includeTrailer, token);
            if (await Task.WhenAny(one, Task.Delay(hedgeAfter, token)).ConfigureAwait(false) == one) return new KeyValuePair<ExtentShard, ShardContent>(first, await one.ConfigureAwait(false));
            Task<ShardContent> two = OpenAsync(second, firstChunk, chunkCount, includeTrailer, token);
            Task<ShardContent> winner = await Task.WhenAny(one, two).ConfigureAwait(false);
            Task<ShardContent> other = winner == one ? two : one;
            if (!winner.IsCompletedSuccessfully)
            {
                Task<ShardContent> swap = winner;
                winner = other;
                other = swap;
            }
            _ = other.ContinueWith(late =>
            {
                if (late.IsCompletedSuccessfully) late.Result.Dispose();
                else _Logging?.Debug("[ExtentShardReader] the other storage node of a hedged read failed: " + late.Exception?.InnerException?.Message);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            DistributedStorageTelemetry.CountHedge(winner == two);
            return new KeyValuePair<ExtentShard, ShardContent>(winner == one ? first : second, await winner.ConfigureAwait(false));
        }

        /// <summary>
        /// Take note of a shard that could not be read, so that it is repaired. A storage node that does not answer says nothing
        /// about its shards.
        /// </summary>
        internal async Task ReportAsync(ExtentShard shard, Exception failure)
        {
            if (!(failure is StorageNodeException error)) return;
            ShardStateEnum state;
            DistributedStorageTelemetry.CountReadFailover(error.Error == StorageNodeErrorEnum.ShardCorrupt || error.Error == StorageNodeErrorEnum.InvalidFrame ? "corrupt" : error.Error == StorageNodeErrorEnum.NotFound ? "missing" : "unavailable");
            if (error.Error == StorageNodeErrorEnum.ShardCorrupt || error.Error == StorageNodeErrorEnum.InvalidFrame) state = ShardStateEnum.Corrupt;
            else if (error.Error == StorageNodeErrorEnum.NotFound) state = ShardStateEnum.Missing;
            else return;
            try
            {
                if (await _Shards.MarkDamagedAsync(shard.ExtentId, shard.ShardIndex, shard.Generation, state, error.Message, CancellationToken.None).ConfigureAwait(false))
                    _Logging?.Warn("[ExtentShardReader] shard " + shard.ExtentId + "/" + shard.ShardIndex + "/" + shard.Generation + " on storage node " + shard.StorageNodeId + " is " + state + " and will be repaired: " + error.Message);
            }
            catch (Exception ex)
            {
                _Logging?.Debug("[ExtentShardReader] could not report a damaged shard: " + ex.Message);
            }
        }

        /// <summary>
        /// The error for an extent that too few shards are left of. It names the object, and the log names the extent.
        /// </summary>
        internal async Task<StorageUnavailableException> TooFewAsync(StoredExtent extent, int readable, Exception? failure, CancellationToken token)
        {
            string reason = readable + " of the " + StripeMath.ShardsToRead(extent.Layout)
                + " shards it needs are readable. Retry when storage nodes return; GET /v1.0/admin/storage/nodes?state=Down lists the ones that are down.";
            KeyValuePair<string, string>? name = null;
            try
            {
                name = await _Shards.ReadObjectNameAsync(extent.ExtentId, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                _Logging?.Debug("[ExtentShardReader] could not read which object extent " + extent.ExtentId + " belongs to: " + ex.Message);
            }
            LogUnreadable(extent.ExtentId, name, reason, failure);
            // The last failure names shards and addresses, which are for the log, unless there is no object to name.
            if (name == null) return new StorageUnavailableException("Cannot read extent '" + extent.ExtentId + "': " + reason + (failure == null ? String.Empty : " Last failure: " + failure.Message), failure);
            return new StorageUnavailableException(name.Value.Key, name.Value.Value, reason, failure);
        }

        private void LogUnreadable(string extentId, KeyValuePair<string, string>? name, string reason, Exception? failure)
        {
            // Clients try again, so one line for each extent in a while is enough.
            long now = Environment.TickCount64;
            if (_LoggedUnreadable.Count > _MaxLoggedUnreadable) _LoggedUnreadable.Clear();
            if (_LoggedUnreadable.TryGetValue(extentId, out long logged) && now - logged < _LogAgainMs) return;
            _LoggedUnreadable[extentId] = now;
            _Logging?.Warn("[ExtentShardReader] cannot read extent " + extentId + (name == null ? String.Empty : " (object '" + name.Value.Value + "' in container '" + name.Value.Key + "')") + ": " + reason + (failure == null ? String.Empty : " Last failure: " + failure.Message));
        }

        /// <summary>
        /// Whether two views name the same shards.
        /// </summary>
        internal static bool IsSame(StoredExtent a, StoredExtent b)
        {
            if (a.Layout.LayoutVersion != b.Layout.LayoutVersion || a.Shards.Count != b.Shards.Count) return false;
            return !a.Shards.Where((shard, i) => shard?.Generation != b.Shards[i]?.Generation || (shard?.State == ShardStateEnum.Durable) != (b.Shards[i]?.State == ShardStateEnum.Durable)).Any();
        }
    }
}
