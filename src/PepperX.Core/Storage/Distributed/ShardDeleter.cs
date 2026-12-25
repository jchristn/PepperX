namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Removes shards from their storage nodes once their rows say Deleting. The row goes after the file, so nothing is forgotten: a
    /// storage node that is down gets its deletes when it returns. The work is a <c>ShardDelete</c> job, one for the cluster at a time.
    /// </summary>
    internal sealed class ShardDeleter : IAsyncDisposable
    {
        private const int _BatchSize = 512;
        private const int _PerStorageNode = 16;
        private const string _Purpose = "shards";
        private const int _ScheduleSeconds = 60;
        private static readonly TimeSpan _IdleInterval = TimeSpan.FromSeconds(5);
        // How often a job that found nothing looks again, and after how long without work it ends: deletes come in a stream, and
        // one job for each would only fill the table of jobs.
        private static readonly TimeSpan _LookInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan _Linger = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan _Timeout = TimeSpan.FromSeconds(30);
        private readonly StorageCluster _Cluster;
        private readonly IExtentShardMethods _Shards;
        private readonly LoggingModule? _Logging;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly SemaphoreSlim _Wake = new SemaphoreSlim(0, 1);
        private readonly object _JobsLock = new object();
        private JobHostService? _Jobs = null;
        private Task _Loop = Task.CompletedTask;

        internal ShardDeleter(StorageCluster cluster, IExtentShardMethods shards, LoggingModule? logging)
        {
            _Cluster = cluster;
            _Shards = shards;
            _Logging = logging;
            Handler = new ServiceJobHandler(
                new JobKindInfo { Kind = JobKinds.ShardDelete, Description = "Deletes the shards of destroyed extents from their storage nodes.", Unit = "shards" },
                _ => _Cluster.Settings.RunBackgroundJobs ? 1 : 0, RunStepAsync, null, _ => new JobScheduleDefinition[]
                {
                    new JobScheduleDefinition { Name = "shard-delete", Kind = JobKinds.ShardDelete, Description = "Deletes the shards that are still due: after a controller stopped, or when a storage node is back.", IntervalSeconds = _ScheduleSeconds }
                });
        }

        /// <summary>
        /// The handler of <c>ShardDelete</c> jobs. One job works for the whole cluster at a time.
        /// </summary>
        internal ServiceJobHandler Handler { get; }

        /// <summary>
        /// Run the jobs on a controller's job host, and register the kind with it.
        /// </summary>
        internal void UseJobs(JobHostService jobs)
        {
            lock (_JobsLock) _Jobs = jobs;
            jobs.RegisterOnce(Handler);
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
            using LivenessHandle? live = _Cluster.Liveness?.RegisterWaiting("storage.shard-delete", "Starts a ShardDelete job when this controller releases shards.");
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await _Wake.WaitAsync(token).ConfigureAwait(false);
                    if (!_Cluster.Settings.RunBackgroundJobs) continue;
                    // Waits when another controller has the job: that one looks for what this one released.
                    (await Host().RunHereAsync(new JobCreate { Kind = JobKinds.ShardDelete, PurposeKey = _Purpose, Unit = "shards" }, Handler, token).ConfigureAwait(false)).ThrowUnlessCompleted();
                    live?.Tick();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is ObjectDisposedException || ex is OperationCanceledException)
                {
                    // The controller is stopping, and its job host went first.
                    return;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Warn("[ShardDeleter] could not delete shards, trying again: " + ex.Message);
                    Wake();
                    await Task.Delay(_IdleInterval, token).ContinueWith(ignored => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).ConfigureAwait(false);
                }
            }
        }

        private JobHostService Host()
        {
            lock (_JobsLock)
            {
                if (_Jobs == null)
                {
                    _Jobs = new JobHostService(_Cluster.Db, new PepperXSettings(), _Cluster.ControllerId, null, _Logging);
                    _Jobs.RegisterOnce(Handler);
                }
                return _Jobs;
            }
        }

        // Every batch is claimed in the shards' own rows, which also say when a shard that could not be deleted is tried again. So a
        // storage node that is away holds up no other, and a batch whose controller died is due again after a minute.
        private async Task<JobStepResult> RunStepAsync(JobStepContext context, CancellationToken token)
        {
            await context.CheckpointAsync("shards-started").ConfigureAwait(false);
            long idleSince = Stopwatch.GetTimestamp();
            while (true)
            {
                int count = await DeleteBatchAsync(token).ConfigureAwait(false);
                if (count > 0)
                {
                    await context.ReportAsync(count, null, 0, token).ConfigureAwait(false);
                    await context.CheckpointAsync("shards-batch").ConfigureAwait(false);
                    idleSince = Stopwatch.GetTimestamp();
                }
                if (count == _BatchSize) continue;
                if (Stopwatch.GetElapsedTime(idleSince) > _Linger || context.Job.ScheduleId != null) return JobStepResult.Done(0);
                await _Wake.WaitAsync(_LookInterval, token).ConfigureAwait(false);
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
