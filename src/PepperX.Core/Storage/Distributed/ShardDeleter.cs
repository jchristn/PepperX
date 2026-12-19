namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Removes shards from their storage nodes once their rows say Deleting. The row goes after the file, so nothing is forgotten: a
    /// storage node that is down gets its deletes when it returns.
    /// </summary>
    internal sealed class ShardDeleter : IAsyncDisposable
    {
        private const int _BatchSize = 512;
        private const int _PerStorageNode = 16;
        private static readonly TimeSpan _IdleInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(30);
        private readonly StorageCluster _Cluster;
        private readonly IExtentShardMethods _Shards;
        private readonly LoggingModule? _Logging;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly SemaphoreSlim _Wake = new SemaphoreSlim(0, 1);
        private Task _Loop = Task.CompletedTask;

        internal ShardDeleter(StorageCluster cluster, IExtentShardMethods shards, LoggingModule? logging)
        {
            _Cluster = cluster;
            _Shards = shards;
            _Logging = logging;
        }

        internal void Start()
        {
            _Loop = Task.Run(() => RunAsync(_Stop.Token));
        }

        internal void Wake()
        {
            if (_Wake.CurrentCount > 0) return;
            try
            {
                _Wake.Release();
            }
            catch (SemaphoreFullException)
            {
                // Another thread woke it.
            }
        }

        /// <summary>
        /// Delete one batch of shards.
        /// </summary>
        /// <returns>Shards that were due.</returns>
        internal async Task<int> DeleteBatchAsync(CancellationToken token)
        {
            StorageTopology topology = _Cluster.Topology;
            List<string> unreachable = topology.StorageNodes.Values.Where(node => node.Row.AdminState != "Retired" && !node.IsReadable).Select(node => node.Id).ToList();
            List<ExtentShard> due = await _Shards.ClaimDeletesAsync(_BatchSize, unreachable, token).ConfigureAwait(false);
            if (due.Count == 0) return 0;

            ConcurrentBag<ExtentShard> done = new ConcurrentBag<ExtentShard>();
            await Task.WhenAll(due.GroupBy(shard => shard.StorageNodeId ?? String.Empty).Select(group => DeleteOnAsync(topology, group.Key, group.ToList(), done, token))).ConfigureAwait(false);
            await _Shards.FinishDeletesAsync(done.ToList(), token).ConfigureAwait(false);
            return due.Count;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (_Stop.IsCancellationRequested) return;
            await _Stop.CancelAsync().ConfigureAwait(false);
            await _Loop.ConfigureAwait(false);
            _Stop.Dispose();
            _Wake.Dispose();
        }

        private async Task RunAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    int count = _Cluster.Settings.RunBackgroundJobs ? await DeleteBatchAsync(token).ConfigureAwait(false) : 0;
                    if (count < _BatchSize) await _Wake.WaitAsync(_IdleInterval, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _Logging?.Warn("[ShardDeleter] could not delete shards, trying again: " + ex.Message);
                    await Task.Delay(_IdleInterval, token).ContinueWith(ignored => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).ConfigureAwait(false);
                }
            }
        }

        private async Task DeleteOnAsync(StorageTopology topology, string storageNodeId, List<ExtentShard> shards, ConcurrentBag<ExtentShard> done, CancellationToken token)
        {
            topology.StorageNodes.TryGetValue(storageNodeId, out TopologyNode? node);
            if (storageNodeId.Length == 0 || node == null || node.Row.AdminState == "Retired")
            {
                // A shard that never had a place, or whose storage node is gone for good.
                foreach (ExtentShard shard in shards) done.Add(shard);
                return;
            }
            ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _PerStorageNode, CancellationToken = token };
            await Parallel.ForEachAsync(shards, options, async (shard, ct) =>
            {
                using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    limit.CancelAfter(_Timeout);
                    try
                    {
                        await node.Link!.Client.DeleteAsync(new ShardId(shard.ExtentId, shard.ShardIndex, shard.Generation), limit.Token).ConfigureAwait(false);
                        done.Add(shard);
                    }
                    catch (StorageNodeException ex) when (ex.Error == StorageNodeErrorEnum.NotFound)
                    {
                        done.Add(shard);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        if (ex is OperationCanceledException || (ex is StorageNodeException error && error.Error == StorageNodeErrorEnum.Unavailable)) node.Link!.Failed();
                        await _Shards.FailDeleteAsync(shard, ex.Message, ct).ConfigureAwait(false);
                        if (shard.Attempts == 5) _Logging?.Warn("[ShardDeleter] shard " + shard.ExtentId + "/" + shard.ShardIndex + "/" + shard.Generation + " on storage node " + storageNodeId + " cannot be deleted, and is tried again later: " + ex.Message);
                    }
                }
            }).ConfigureAwait(false);
        }
    }
}
