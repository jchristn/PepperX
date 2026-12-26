namespace PepperX.Core.Storage.Distributed
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// Keeps stored data protected. One controller at a time plans the work: it notices storage nodes that stay down, damaged shards, drains, and
    /// plans. Every controller carries it out, one extent at a time.
    /// </summary>
    public sealed class StorageMaintenance : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Bytes that this controller has written for repairs, drains, and rebalances since it started.
        /// </summary>
        public long BytesWritten => _Limiter.TotalBytes;

        /// <summary>
        /// Why automatic repair waits. Null: it does not.
        /// </summary>
        public string? PausedReason
        {
            get
            {
                List<TopologyNode> nodes = _Cluster.Topology.StorageNodes.Values.Where(node => node.Row.AdminState != "Retired").ToList();
                int down = nodes.Count(node => node.Row.Health == "Down");
                return down * 2 > nodes.Count ? down + " of " + nodes.Count + " storage nodes are down. Repair continues when at least half of them answer, or the lost ones are retired." : null;
            }
        }

        /// <summary>
        /// Time between two passes of the planner.
        /// </summary>
        internal static readonly TimeSpan PassInterval = TimeSpan.FromSeconds(5);

        #endregion

        #region Private-Members

        private const int _PlanPage = 5000;
        private const int _PlanPagesPerPass = 20;
        private const int _MaxAttempts = 5;
        private const int _PurgeParallelism = 16;
        private static readonly TimeSpan _Lease = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan _RenewInterval = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan _IdleInterval = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan _CompareInterval = TimeSpan.FromHours(1);
        private static readonly TimeSpan _PruneInterval = TimeSpan.FromHours(1);
        private static readonly TimeSpan _JobLifetime = TimeSpan.FromDays(30);
        private readonly string _Header = "[StorageMaintenance] ";
        private readonly DistributedExtentStorageDriver _Driver;
        private readonly StorageCluster _Cluster;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly IStorageJobMethods _Jobs;
        private readonly IStorageAuditMethods _Audit;
        private readonly ClusterSettings _ClusterSettings;
        private readonly StorageSettings _StorageSettings;
        private readonly LoggingModule? _Logging;
        private readonly ByteRateLimiter _Limiter;
        private readonly RebalancePlanner _Planner;
        private readonly InventoryComparer _Comparer;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly List<Task> _Loops = new List<Task>();
        private readonly ConcurrentDictionary<string, Task> _Long = new ConcurrentDictionary<string, Task>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, bool> _Active = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, List<string>> _Busy = new ConcurrentDictionary<string, List<string>>(StringComparer.Ordinal);
        private readonly SemaphoreSlim _Wake = new SemaphoreSlim(0, 1);
        private DateTime _PrunedUtc = DateTime.MinValue;
        private bool _WasPaused = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="driver">Storage driver, initialized.</param>
        /// <param name="db">Database.</param>
        /// <param name="storageSettings">Storage settings.</param>
        /// <param name="clusterSettings">Cluster settings: how long a reader may hold an old shard.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        /// <exception cref="ArgumentException">The database keeps no storage jobs.</exception>
        public StorageMaintenance(DistributedExtentStorageDriver driver, IMetadataDatabaseDriver db, StorageSettings storageSettings, ClusterSettings clusterSettings, LoggingModule? logging = null)
        {
            _Driver = driver ?? throw new ArgumentNullException(nameof(driver));
            _Cluster = driver.Cluster;
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            if (db.StorageJobs == null || db.StorageAudit == null || db.Rebalance == null) throw new ArgumentException("The database keeps no storage jobs.", nameof(db));
            _Jobs = db.StorageJobs;
            _Audit = db.StorageAudit;
            _StorageSettings = storageSettings ?? throw new ArgumentNullException(nameof(storageSettings));
            _ClusterSettings = clusterSettings ?? throw new ArgumentNullException(nameof(clusterSettings));
            _Logging = logging;
            _Limiter = new ByteRateLimiter(() => _Cluster.Settings.RepairBytesPerSecond);
            _Planner = new RebalancePlanner(_Cluster, db);
            _Comparer = new InventoryComparer(db, () => TimeSpan.FromSeconds(_Cluster.Settings.OrphanGraceSeconds), TimeSpan.FromMinutes(1), logging);
            _Cluster.OnFindings = TakeFindingsAsync;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start planning and working in the background, for as long as the settings allow background jobs.
        /// </summary>
        public void Start()
        {
            if (_Loops.Count > 0) return;
            _Loops.Add(Task.Run(() => PlanLoopAsync(_Stop.Token)));
            _Loops.Add(Task.Run(() => WorkLoopAsync(_Stop.Token)));
            _Loops.Add(Task.Run(() => RenewLoopAsync(_Stop.Token)));
        }

        /// <summary>
        /// Work may be waiting.
        /// </summary>
        public void Wake()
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
        /// Plan once, whether or not this controller is the one that plans, and wait for what that started.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task PlanOnceAsync(CancellationToken token = default)
        {
            await PassAsync(token).ConfigureAwait(false);
            await Task.WhenAll(_Long.Values).ConfigureAwait(false);
        }

        /// <summary>
        /// Carry out what is planned and due now.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of extents and moves worked on.</returns>
        public async Task<int> WorkOnceAsync(CancellationToken token = default)
        {
            int total = 0;
            while (true)
            {
                List<Task> work = await TakeAsync(_Cluster.Settings.RepairConcurrency, token).ConfigureAwait(false);
                if (work.Count == 0) return total;
                total += work.Count;
                await Task.WhenAll(work).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Compare the files of one storage node with the rows now.
        /// </summary>
        /// <param name="storageNodeId">Storage node.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task CompareAsync(string storageNodeId, CancellationToken token = default)
        {
            return _Comparer.CompareAsync(_Cluster.Topology.StorageNodes[storageNodeId], token);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (_Stop.IsCancellationRequested) return;
            await _Stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(_Loops).ConfigureAwait(false);
            await Task.WhenAll(_Long.Values).ConfigureAwait(false);
            _Cluster.OnFindings = null;
            _Stop.Dispose();
            _Wake.Dispose();
        }

        #endregion

        #region Private-Methods

        private static Task PauseAsync(TimeSpan time, CancellationToken token)
        {
            return Task.Delay(time, token).ContinueWith(ignored => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        private async Task PlanLoopAsync(CancellationToken token)
        {
            using LivenessHandle? live = _Cluster.Liveness?.Register("storage.plan", "Plans repairs, drains, and rebalancing on the one controller that leads.", PassInterval);
            IStorageLeadership? leadership = null;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    bool mayRun = _Cluster.Settings.RunBackgroundJobs;
                    if (leadership != null && (!mayRun || !await leadership.IsHeldAsync(token).ConfigureAwait(false)))
                    {
                        await leadership.DisposeAsync().ConfigureAwait(false);
                        leadership = null;
                    }
                    if (mayRun) leadership ??= await _Audit.TryLeadAsync(token).ConfigureAwait(false);
                    if (leadership != null) await PassAsync(token).ConfigureAwait(false);
                    live?.Tick();
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "could not plan the storage work, trying again: " + ex.Message);
                }
                await PauseAsync(PassInterval, token).ConfigureAwait(false);
            }
            if (leadership != null) await leadership.DisposeAsync().ConfigureAwait(false);
        }

        private async Task PassAsync(CancellationToken token)
        {
            await ReleaseAsync(token).ConfigureAwait(false);
            string? paused = PausedReason;
            if ((paused != null) != _WasPaused)
            {
                _WasPaused = paused != null;
                if (paused != null) _Logging?.Warn(_Header + "automatic repair waits: " + paused);
                else _Logging?.Info(_Header + "automatic repair continues");
            }
            if (paused == null)
            {
                await RepairUnavailableAsync(token).ConfigureAwait(false);
                await RepairDamagedAsync(token).ConfigureAwait(false);
            }
            await DrainFailingVolumesAsync(token).ConfigureAwait(false);
            await _Jobs.WakeDeletedAsync(token).ConfigureAwait(false);
            foreach (StorageJobRow row in await _Jobs.ListOpenAsync(token).ConfigureAwait(false)) await AdvanceAsync(row, token).ConfigureAwait(false);
            foreach (RebalancePlan plan in await _Db.Rebalance!.ListAsync(new RebalancePlanStateEnum[] { RebalancePlanStateEnum.Planning }, token).ConfigureAwait(false))
                StartLong("plan:" + plan.Id, "compute rebalance plan " + plan.Id, () => _Planner.PlanAsync(plan, _Stop.Token));
            CompareInventories();
            if (DateTime.UtcNow - _PrunedUtc > _PruneInterval)
            {
                _PrunedUtc = DateTime.UtcNow;
                await _Jobs.PruneAsync(_JobLifetime, token).ConfigureAwait(false);
            }
            Wake();
        }

        private async Task ReleaseAsync(CancellationToken token)
        {
            int released = await _Db.Shards!.ReleaseSupersededAsync(TimeSpan.FromSeconds(_ClusterSettings.ReadLeaseTtlSeconds), token).ConfigureAwait(false);
            released += await _Db.Shards.ReleaseAbandonedAsync(TimeSpan.FromSeconds(_StorageSettings.PendingExtentTimeoutSeconds), token).ConfigureAwait(false);
            if (released > 0) _Driver.ExtentsDeleted();
        }

        private async Task RepairUnavailableAsync(CancellationToken token)
        {
            bool changed = false;
            foreach (TopologyNode node in _Cluster.Topology.StorageNodes.Values)
            {
                if (node.Row.AdminState == "Retired")
                {
                    // It was given up before everything on it was rebuilt.
                    await RepairVolumesAsync(node.Volumes.ConvertAll(volume => volume.Id), new StorageJob { StorageNodeId = node.Id }, token).ConfigureAwait(false);
                    continue;
                }
                if (node.Row.Health != "Down") continue;
                if (!node.Row.Record.RepairStartedUtc.HasValue)
                {
                    if (!node.Row.Record.RepairStartsUtc.HasValue || node.Row.Record.RepairStartsUtc > DateTime.UtcNow) continue;
                    if (!await _Db.StorageCluster!.StartRepairAsync(node.Id, token).ConfigureAwait(false)) continue;
                    _Logging?.Warn(_Header + "storage node " + node.Id + " (" + node.Row.Record.Hostname + ") is down for longer than " + _Cluster.Settings.RepairDelaySeconds + " seconds, and what it had is rebuilt elsewhere");
                    changed = true;
                }
                await RepairVolumesAsync(node.Volumes.ConvertAll(volume => volume.Id), new StorageJob { StorageNodeId = node.Id }, token).ConfigureAwait(false);
            }
            foreach (TopologyVolume volume in _Cluster.Topology.Volumes.Values)
            {
                if ((volume.Record.Health == VolumeHealthEnum.Failed || volume.Record.State == StorageVolumeStateEnum.Retired) && volume.Node.Row.AdminState != "Retired" && volume.Node.Row.Health != "Down")
                    await RepairVolumesAsync(new List<string> { volume.Id }, new StorageJob { StorageNodeId = volume.Node.Id, VolumeId = volume.Id }, token).ConfigureAwait(false);
            }
            if (changed) await _Cluster.ChangedAsync(token).ConfigureAwait(false);
        }

        private async Task RepairVolumesAsync(List<string> volumeIds, StorageJob job, CancellationToken token)
        {
            if (volumeIds.Count == 0 || (await _Jobs.ListExtentsOnAsync(volumeIds, null, 1, false, token).ConfigureAwait(false)).Count == 0) return;
            job.Kind = StorageJobKindEnum.Repair;
            job.Reason = StorageJobReasonEnum.StorageNodeDown;
            await _Jobs.CreateAsync(new StorageJobRow { Job = job }, token).ConfigureAwait(false);
        }

        private async Task RepairDamagedAsync(CancellationToken token)
        {
            Dictionary<string, StorageJobReasonEnum> damaged = await _Jobs.ListDamagedAsync(_PlanPage, token).ConfigureAwait(false);
            foreach (IGrouping<StorageJobReasonEnum, KeyValuePair<string, StorageJobReasonEnum>> group in damaged.GroupBy(item => item.Value))
            {
                StorageJobRow parent = await _Jobs.CreateAsync(new StorageJobRow { Job = new StorageJob { Kind = StorageJobKindEnum.Repair, Reason = group.Key }, IsPlanned = true }, token).ConfigureAwait(false);
                await _Jobs.AddExtentsAsync(parent.Job.Id, group.Select(item => item.Key).ToList(), Array.Empty<string>(), null, token).ConfigureAwait(false);
            }
        }

        // A disk that fails again and again is emptied before it fails for good.
        private async Task DrainFailingVolumesAsync(CancellationToken token)
        {
            int limit = _Cluster.Settings.VolumeErrorLimit;
            if (limit <= 0) return;
            foreach (TopologyVolume volume in _Cluster.Topology.Volumes.Values)
            {
                if (volume.Record.State != StorageVolumeStateEnum.Active || ErrorsOf(volume) < limit || volume.Node.Row.AdminState != "Active" || volume.Record.Health == VolumeHealthEnum.Failed) continue;
                StorageJobRow job = await _Jobs.CreateAsync(new StorageJobRow { Job = new StorageJob { Kind = StorageJobKindEnum.Drain, Reason = StorageJobReasonEnum.CorruptShard, Priority = 50, StorageNodeId = volume.Node.Id, VolumeId = volume.Id } }, token).ConfigureAwait(false);
                if (!await _Db.StorageCluster!.SetVolumeStateAsync(volume.Id, StorageVolumeStateEnum.Draining, new StorageVolumeStateEnum[] { StorageVolumeStateEnum.Active }, job.Job.Id, true, token).ConfigureAwait(false)) continue;
                _Logging?.Warn(_Header + "volume " + volume.Id + " (" + volume.Record.Path + ") of storage node " + volume.Node.Id + " had " + volume.Record.ErrorCount + " errors, which is the limit, and is drained");
                await _Cluster.ChangedAsync(token).ConfigureAwait(false);
            }
        }

        // The count starts over when the storage node restarts.
        private static long ErrorsOf(TopologyVolume volume)
        {
            return volume.Record.ErrorCount >= volume.Record.AcceptedErrors ? volume.Record.ErrorCount - volume.Record.AcceptedErrors : volume.Record.ErrorCount;
        }

        private List<string> VolumesOf(StorageJob job)
        {
            if (job.VolumeId != null) return new List<string> { job.VolumeId };
            return job.StorageNodeId != null && _Cluster.Topology.StorageNodes.TryGetValue(job.StorageNodeId, out TopologyNode? node) ? node.Volumes.ConvertAll(volume => volume.Id) : new List<string>();
        }

        // Plans more of a job, or ends it when all is done.
        private async Task AdvanceAsync(StorageJobRow row, CancellationToken token)
        {
            StorageJob job = row.Job;
            if (job.Kind == StorageJobKindEnum.OrphanPurge)
            {
                StartLong("purge:" + job.Id, "purge files without a row", () => PurgeAsync(row, _Stop.Token));
                return;
            }
            if (job.Kind == StorageJobKindEnum.Rebalance)
            {
                await AdvanceRebalanceAsync(job, token).ConfigureAwait(false);
                return;
            }

            List<string> volumes = job.Kind == StorageJobKindEnum.Reprotect ? new List<string>() : VolumesOf(job);
            string? after = row.PlanAfter;
            for (int page = 0; !row.IsPlanned && page < _PlanPagesPerPass; page++)
            {
                List<string> extents = job.Kind == StorageJobKindEnum.Reprotect
                    ? await _Jobs.ListExtentsOfAsync(row.ContainerId, job.PolicyId, after, _PlanPage, token).ConfigureAwait(false)
                    : await _Jobs.ListExtentsOnAsync(volumes, after, _PlanPage, job.Kind != StorageJobKindEnum.Repair, token).ConfigureAwait(false);
                row.IsPlanned = extents.Count < _PlanPage;
                after = row.IsPlanned ? null : extents[extents.Count - 1];
                int added = await _Jobs.AddExtentsAsync(job.Id, extents, job.Kind == StorageJobKindEnum.Reprotect ? null : volumes, after, token).ConfigureAwait(false);
                if (job.Kind == StorageJobKindEnum.Reprotect && added < extents.Count) _Busy.GetOrAdd(job.Id, id => new List<string>()).AddRange(await _Jobs.ListLeftOutAsync(job.Id, extents, token).ConfigureAwait(false));
            }
            if (!row.IsPlanned || await _Jobs.CountOpenAsync(job.Id, token).ConfigureAwait(false) > 0) return;

            StorageJobRow? now = await _Jobs.ReadAsync(job.Id, token).ConfigureAwait(false);
            if (now == null) return;
            if (now.Job.FailedExtents > 0)
            {
                await EndAsync(job, StorageJobStateEnum.Failed, now.Job.Error, token).ConfigureAwait(false);
                return;
            }
            if (_Busy.TryRemove(job.Id, out List<string>? busy) && busy.Count > 0)
            {
                // Another job had them. They still need the new policy, which may also be what a repair lacks that cannot place its shards.
                await _Jobs.TakeFailedAsync(busy, token).ConfigureAwait(false);
                int added = await _Jobs.AddExtentsAsync(job.Id, busy, null, null, token).ConfigureAwait(false);
                List<string> still = added < busy.Count ? await _Jobs.ListLeftOutAsync(job.Id, busy, token).ConfigureAwait(false) : new List<string>();
                if (still.Count > 0) _Busy[job.Id] = still;
                if (added > 0 || still.Count > 0) return;
            }
            // Extents that another job had, or that were written while this one was planned. A volume that is back needs nothing more.
            bool isNeeded = job.Kind == StorageJobKindEnum.Drain || (volumes.Count > 0 && volumes.Exists(IsGivenUp));
            if (isNeeded && volumes.Count > 0 && (await _Jobs.ListExtentsOnAsync(volumes, null, 1, job.Kind != StorageJobKindEnum.Repair, token).ConfigureAwait(false)).Count > 0)
            {
                await _Jobs.AddExtentsAsync(job.Id, await _Jobs.ListExtentsOnAsync(volumes, null, _PlanPage, job.Kind != StorageJobKindEnum.Repair, token).ConfigureAwait(false), volumes, null, token).ConfigureAwait(false);
                return;
            }
            if (job.Kind == StorageJobKindEnum.Drain)
            {
                // Old shards that a reader may still hold go last.
                if (await _Jobs.CountShardsOnAsync(volumes, 1, token).ConfigureAwait(false) > 0) return;
                if (job.VolumeId != null)
                    await _Db.StorageCluster!.SetVolumeStateAsync(job.VolumeId, StorageVolumeStateEnum.Drained, new StorageVolumeStateEnum[] { StorageVolumeStateEnum.Draining }, job.Id, _Cluster.Topology.Volumes[job.VolumeId].Record.DrainedByErrors, token).ConfigureAwait(false);
                else await _Db.StorageCluster!.SetStorageNodeStateAsync(job.StorageNodeId!, "Drained", new string[] { "Draining" }, job.Id, token).ConfigureAwait(false);
                await EndAsync(job, StorageJobStateEnum.Completed, null, token).ConfigureAwait(false);
                await _Cluster.ChangedAsync(token).ConfigureAwait(false);
                return;
            }
            await EndAsync(job, StorageJobStateEnum.Completed, null, token).ConfigureAwait(false);
        }

        private bool IsGivenUp(string volumeId)
        {
            return _Cluster.Topology.Volumes.TryGetValue(volumeId, out TopologyVolume? volume) && (volume.Record.Health == VolumeHealthEnum.Failed || volume.Record.State == StorageVolumeStateEnum.Retired || volume.Node.Row.AdminState == "Retired" || (volume.Node.Row.Health == "Down" && volume.Node.Row.Record.RepairStartedUtc.HasValue));
        }

        private async Task EndAsync(StorageJob job, StorageJobStateEnum state, string? error, CancellationToken token)
        {
            if (!await _Jobs.FinishAsync(job.Id, state, error, token).ConfigureAwait(false)) return;
            DistributedStorageTelemetry.CountJob(job.Kind, state);
            string text = _Header + job.Kind + " job " + job.Id + (job.VolumeId != null ? " of volume " + job.VolumeId : job.StorageNodeId != null ? " of storage node " + job.StorageNodeId : String.Empty) + " is " + state;
            if (state == StorageJobStateEnum.Failed) _Logging?.Warn(text + ": " + error);
            else _Logging?.Info(text);
        }

        private async Task AdvanceRebalanceAsync(StorageJob job, CancellationToken token)
        {
            RebalancePlan? plan = await _Db.Rebalance!.ReadAsync(job.RebalancePlanId!, token).ConfigureAwait(false);
            if (plan == null)
            {
                await EndAsync(job, StorageJobStateEnum.Cancelled, "The plan is gone.", token).ConfigureAwait(false);
                return;
            }
            await _Jobs.ReportAsync(job.Id, plan.TotalMoves, plan.CompletedMoves, plan.FailedMoves, plan.TotalBytes, plan.CompletedBytes, token).ConfigureAwait(false);
            if (plan.State != RebalancePlanStateEnum.Running || await _Db.Rebalance.CountOpenAsync(plan.Id, token).ConfigureAwait(false) > 0) return;
            plan.State = plan.FailedMoves > 0 ? RebalancePlanStateEnum.Failed : RebalancePlanStateEnum.Completed;
            plan.Error = plan.FailedMoves > 0 ? plan.FailedMoves + " move(s) failed. Retry the plan to try them again." : null;
            if (!await _Db.Rebalance.SetStateAsync(plan, new RebalancePlanStateEnum[] { RebalancePlanStateEnum.Running }, token).ConfigureAwait(false)) return;
            await EndAsync(job, plan.FailedMoves > 0 ? StorageJobStateEnum.Failed : StorageJobStateEnum.Completed, plan.Error, token).ConfigureAwait(false);
        }

        private void CompareInventories()
        {
            foreach (TopologyNode node in _Cluster.Topology.StorageNodes.Values)
            {
                if (!node.IsReadable || node.Row.Health != "Healthy") continue;
                if (node.Row.CheckedBootId == node.Row.BootId && node.Row.CheckedUtc > DateTime.UtcNow - _CompareInterval) continue;
                StartLong("compare:" + node.Id, "compare the inventory of storage node " + node.Id, async () =>
                {
                    StorageNodeStatus status = await node.Link!.Client.GetStatusAsync(_Stop.Token).ConfigureAwait(false);
                    // It is still looking through its volumes.
                    if (!status.InventoryReady) return;
                    await _Comparer.CompareAsync(node, _Stop.Token).ConfigureAwait(false);
                    await _Cluster.RefreshAsync(_Stop.Token).ConfigureAwait(false);
                });
            }
        }

        private async Task PurgeAsync(StorageJobRow row, CancellationToken token)
        {
            StorageJob job = row.Job;
            OrphanShardTotals all = await _Audit.CountOrphansAsync(job.StorageNodeId, row.OlderThanUtc, token).ConfigureAwait(false);
            long total = job.CompletedExtents + all.Count;
            long totalBytes = job.CompletedBytes + all.Bytes;
            long completed = job.CompletedExtents;
            long completedBytes = job.CompletedBytes;
            long failed = 0;
            string? error = null;
            OrphanShardQuery query = new OrphanShardQuery { StorageNodeId = job.StorageNodeId };
            query.MaxResults = 1000;
            query.Ordering = EnumerationOrderEnum.CreatedAscending;
            query.CreatedBeforeUtc = row.OlderThanUtc;
            while (true)
            {
                EnumerationResult<OrphanShard> page = await _Audit.EnumerateOrphansAsync(query, token).ConfigureAwait(false);
                await Parallel.ForEachAsync(page.Objects, new ParallelOptions { MaxDegreeOfParallelism = _PurgeParallelism, CancellationToken = token }, async (orphan, ct) =>
                {
                    string? failure = await PurgeOneAsync(orphan, ct).ConfigureAwait(false);
                    if (failure != null)
                    {
                        Interlocked.Increment(ref failed);
                        error = failure;
                        return;
                    }
                    Interlocked.Increment(ref completed);
                    Interlocked.Add(ref completedBytes, orphan.SizeBytes);
                }).ConfigureAwait(false);
                // Cancelled.
                if (!await _Jobs.ReportAsync(job.Id, total, completed, failed, totalBytes, completedBytes, token).ConfigureAwait(false)) return;
                if (page.EndOfResults) break;
                query.ContinuationToken = page.ContinuationToken;
            }
            await EndAsync(job, failed > 0 ? StorageJobStateEnum.Failed : StorageJobStateEnum.Completed, error, token).ConfigureAwait(false);
        }

        // A file may have got its row back since it was found, by a rebuild of the database.
        private async Task<string?> PurgeOneAsync(OrphanShard orphan, CancellationToken token)
        {
            ShardInventoryEntry file = new ShardInventoryEntry { ExtentId = orphan.ExtentId, ShardIndex = orphan.ShardIndex, Generation = orphan.Generation };
            if ((await _Audit.FindUnknownAsync(orphan.StorageNodeId, new ShardInventoryEntry[] { file }, token).ConfigureAwait(false)).Count > 0)
            {
                if (!_Cluster.Topology.StorageNodes.TryGetValue(orphan.StorageNodeId, out TopologyNode? node) || !node.IsReadable) return "Storage node " + orphan.StorageNodeId + " does not answer.";
                try
                {
                    await node.Link!.Client.DeleteAsync(new ShardId(orphan.ExtentId, orphan.ShardIndex, orphan.Generation), token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    if (!(ex is StorageNodeException error) || error.Error != StorageNodeErrorEnum.NotFound) return ex.Message;
                }
            }
            await _Audit.ForgetOrphanAsync(orphan, token).ConfigureAwait(false);
            return null;
        }

        private void StartLong(string key, string what, Func<Task> run)
        {
            // It starts once it is in the list, or it could leave the list before it was added.
            TaskCompletionSource listed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task task = Task.Run(async () =>
            {
                await listed.Task.ConfigureAwait(false);
                try
                {
                    await run().ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_Stop.IsCancellationRequested)
                {
                    // The controller stops. The next one that plans goes on.
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "could not " + what + ", trying again: " + ex.Message);
                }
                finally
                {
                    _Long.TryRemove(key, out _);
                }
            });
            if (_Long.TryAdd(key, task)) listed.SetResult();
        }

        private async Task TakeFindingsAsync(StorageNodeStatus status, CancellationToken token)
        {
            foreach (ShardFinding finding in status.Findings)
            {
                ShardStateEnum state = finding.Kind == FindingKindEnum.Missing ? ShardStateEnum.Missing : ShardStateEnum.Corrupt;
                if (await _Db.Shards!.MarkDamagedAsync(finding.ExtentId, finding.ShardIndex, finding.Generation, state, finding.Detail, token).ConfigureAwait(false))
                    _Logging?.Warn(_Header + "scrub found shard " + finding.ExtentId + "/" + finding.ShardIndex + "/" + finding.Generation + " on storage node " + status.StorageNodeId + " " + finding.Kind + ", and it will be repaired: " + finding.Detail);
            }
            if (!_Cluster.Topology.StorageNodes.TryGetValue(status.StorageNodeId, out TopologyNode? node) || node.Link == null) return;
            await node.Link.Client.AcknowledgeFindingsAsync(status.Findings.ConvertAll(finding => finding.Id), token).ConfigureAwait(false);
        }

        private async Task WorkLoopAsync(CancellationToken token)
        {
            using LivenessHandle? live = _Cluster.Liveness?.RegisterWaiting("storage.work", "Takes storage jobs and carries them out.");
            List<Task> working = new List<Task>();
            while (!token.IsCancellationRequested)
            {
                try
                {
                    working.RemoveAll(task => task.IsCompleted);
                    int free = _Cluster.Settings.RunBackgroundJobs ? _Cluster.Settings.RepairConcurrency - working.Count : 0;
                    List<Task> more = free > 0 ? await TakeAsync(free, token).ConfigureAwait(false) : new List<Task>();
                    working.AddRange(more);
                    live?.Tick();
                    if (working.Count > 0 && working.Count >= _Cluster.Settings.RepairConcurrency) await Task.WhenAny(working).ConfigureAwait(false);
                    else if (more.Count == 0) await _Wake.WaitAsync(_IdleInterval, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "could not take storage work, trying again: " + ex.Message);
                    await PauseAsync(_IdleInterval, token).ConfigureAwait(false);
                }
            }
            await Task.WhenAll(working).ConfigureAwait(false);
        }

        private async Task RenewLoopAsync(CancellationToken token)
        {
            using LivenessHandle? live = _Cluster.Liveness?.Register("storage.renew", "Renews the leases of the storage jobs this controller works on.", _RenewInterval);
            while (!token.IsCancellationRequested)
            {
                await PauseAsync(_RenewInterval, token).ConfigureAwait(false);
                List<string> ids = _Active.Keys.ToList();
                if (token.IsCancellationRequested) return;
                if (ids.Count == 0)
                {
                    live?.Tick();
                    continue;
                }
                try
                {
                    await _Jobs.RenewAsync(_Cluster.ControllerId, ids, _Lease, token).ConfigureAwait(false);
                    live?.Tick();
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    live?.Fail(ex.Message);
                    _Logging?.Debug(_Header + "could not renew storage work: " + ex.Message);
                }
            }
        }

        private async Task<List<Task>> TakeAsync(int limit, CancellationToken token)
        {
            List<StorageJobKindEnum> kinds = new List<StorageJobKindEnum> { StorageJobKindEnum.Drain, StorageJobKindEnum.Reprotect };
            if (PausedReason == null) kinds.Add(StorageJobKindEnum.Repair);
            List<Task> work = new List<Task>();
            foreach (StorageJobRow row in await _Jobs.ClaimAsync(_Cluster.ControllerId, kinds, limit, _Lease, token).ConfigureAwait(false)) work.Add(WorkAsync(row.Job.Id, () => RunJobAsync(row.Job, token)));
            if (work.Count < limit)
            {
                // Moving data for balance waits until nothing more urgent is left.
                foreach (RebalanceMove move in await _Db.Rebalance!.ClaimAsync(_Cluster.ControllerId, limit - work.Count, _Lease, token).ConfigureAwait(false)) work.Add(WorkAsync(move.Id, () => RunMoveAsync(move, token)));
            }
            return work;
        }

        private async Task WorkAsync(string id, Func<Task> run)
        {
            _Active[id] = true;
            try
            {
                await Task.Run(run).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The claim runs out, and the work is taken again.
                _Logging?.Debug(_Header + "storage work " + id + " ended early: " + ex.Message);
            }
            finally
            {
                _Active.TryRemove(id, out _);
            }
        }

        private async Task RunJobAsync(StorageJob job, CancellationToken token)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                if (job.Kind == StorageJobKindEnum.Reprotect) await _Driver.ReprotectAsync(job.ExtentId!, _Limiter, token).ConfigureAwait(false);
                else await _Driver.RestoreAsync(job.ExtentId!, _Limiter, token).ConfigureAwait(false);
                await _Jobs.CompleteAsync(job.Id, _Cluster.ControllerId, token).ConfigureAwait(false);
                DistributedStorageTelemetry.RecordJobExtent(job.Kind, Stopwatch.GetElapsedTime(started).TotalSeconds, true);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                _Logging?.Debug(_Header + job.Kind + " of extent " + job.ExtentId + " failed: " + ex.Message);
                DistributedStorageTelemetry.RecordJobExtent(job.Kind, Stopwatch.GetElapsedTime(started).TotalSeconds, false);
                if (job.Kind == StorageJobKindEnum.Repair && await _Jobs.IsLostAsync(job.ExtentId!, token).ConfigureAwait(false))
                {
                    _Logging?.Error(_Header + "extent " + job.ExtentId + " is lost: too few of its shards are left");
                    await _Jobs.FailAsync(job.Id, _Cluster.ControllerId, new StorageWorkError("ExtentLost", "Too few shards are left to rebuild some extents. GET /v1.0/admin/storage/unreadable?isLost=true lists the objects."), 1, token).ConfigureAwait(false);
                    return;
                }
                // Anything else is never given up: a storage node may come back, or a new one may join.
                await _Jobs.FailAsync(job.Id, _Cluster.ControllerId, StorageWorkError.Of(ex), job.Kind == StorageJobKindEnum.Repair ? 0 : _MaxAttempts, token).ConfigureAwait(false);
            }
        }

        private async Task RunMoveAsync(RebalanceMove move, CancellationToken token)
        {
            try
            {
                bool moved = await _Driver.MoveAsync(move.ExtentId, move.ShardIndex, move.SourceVolumeId, move.DestinationVolumeId, _Limiter, token).ConfigureAwait(false);
                await _Db.Rebalance!.FinishMoveAsync(move.Id, _Cluster.ControllerId, moved ? RebalanceMoveStateEnum.Completed : RebalanceMoveStateEnum.Skipped, null, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                await _Db.Rebalance!.FinishMoveAsync(move.Id, _Cluster.ControllerId, RebalanceMoveStateEnum.Failed, StorageWorkError.Of(ex), token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
