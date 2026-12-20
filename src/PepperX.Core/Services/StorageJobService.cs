namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Settings;

    /// <summary>
    /// Background work on stored data as administrators see and steer it: jobs, files without a database row, and rebalance plans.
    /// </summary>
    public sealed class StorageJobService
    {
        #region Private-Members

        private const int _MaxOlderThanHours = 87600;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly StorageTopologyService _Topology;
        private readonly PepperXSettings _Settings;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Database.</param>
        /// <param name="topology">Topology.</param>
        /// <param name="settings">Application settings.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public StorageJobService(IMetadataDatabaseDriver db, StorageTopologyService topology, PepperXSettings settings)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Topology = topology ?? throw new ArgumentNullException(nameof(topology));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// List jobs: those that belong to no other job, or the extents of one.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        /// <exception cref="ArgumentException">A filter or order does not apply.</exception>
        public async Task<EnumerationResult<StorageJob>> EnumerateAsync(StorageJobQuery query, CancellationToken token = default)
        {
            StorageListPage.Check(query, "storage jobs", false);
            return _Db.StorageJobs == null ? Empty<StorageJob>(query) : await _Db.StorageJobs.EnumerateAsync(query, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a job.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Job.</returns>
        /// <exception cref="StorageJobNotFoundException">There is no such job.</exception>
        public async Task<StorageJob> ReadAsync(string id, CancellationToken token = default)
        {
            StorageJobRow? row = _Db.StorageJobs == null ? null : await _Db.StorageJobs.ReadAsync(id, token).ConfigureAwait(false);
            return row?.Job ?? throw new StorageJobNotFoundException(id);
        }

        /// <summary>
        /// Queue what a failed or cancelled job did not finish.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Job.</returns>
        /// <exception cref="StorageJobNotFoundException">There is no such job.</exception>
        /// <exception cref="StorageStateConflictException">It cannot be retried.</exception>
        public async Task<StorageJob> RetryAsync(string id, CancellationToken token = default)
        {
            _Topology.RequireCluster();
            StorageJob job = await ReadAsync(id, token).ConfigureAwait(false);
            RequireTopLevel(job, "Retry");
            if (job.Kind == StorageJobKindEnum.Rebalance) throw new StorageStateConflictException("Job '" + id + "' belongs to rebalance plan '" + job.RebalancePlanId + "'. Retry the plan.");
            if (job.State != StorageJobStateEnum.Failed && job.State != StorageJobStateEnum.Cancelled) throw new StorageStateConflictException("Job '" + id + "' is " + job.State + "; only a Failed or Cancelled job can be retried.");
            if (job.Kind == StorageJobKindEnum.Drain) await RequireDrainingAsync(job, token).ConfigureAwait(false);
            if (!await _Db.StorageJobs!.RetryAsync(id, token).ConfigureAwait(false)) throw new StorageStateConflictException("Job '" + id + "' cannot be retried, because another job for the same purpose runs.");
            return await ReadAsync(id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Stop a job that re-protects data or deletes files without a row.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Job.</returns>
        /// <exception cref="StorageJobNotFoundException">There is no such job.</exception>
        /// <exception cref="StorageStateConflictException">It cannot be cancelled.</exception>
        public async Task<StorageJob> CancelAsync(string id, CancellationToken token = default)
        {
            _Topology.RequireCluster();
            StorageJob job = await ReadAsync(id, token).ConfigureAwait(false);
            if (job.Kind == StorageJobKindEnum.Repair) throw new StorageStateConflictException("Job '" + id + "' is a repair and cannot be cancelled.");
            RequireTopLevel(job, "Cancel");
            if (job.Kind == StorageJobKindEnum.Drain && (job.State == StorageJobStateEnum.Queued || job.State == StorageJobStateEnum.Running))
                throw new StorageStateConflictException("Job '" + id + "' is a drain. Stop it with POST /v1.0/admin/storage/" + (job.VolumeId != null ? "volumes/" + job.VolumeId : "nodes/" + job.StorageNodeId) + "/undrain.");
            if (job.Kind == StorageJobKindEnum.Rebalance) throw new StorageStateConflictException("Job '" + id + "' belongs to rebalance plan '" + job.RebalancePlanId + "'. Pause or cancel the plan.");
            if (!await _Db.StorageJobs!.FinishAsync(id, StorageJobStateEnum.Cancelled, null, token).ConfigureAwait(false))
                throw new StorageStateConflictException("Job '" + id + "' is already " + (await ReadAsync(id, token).ConfigureAwait(false)).State + ".");
            return await ReadAsync(id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// List files that no database row names.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        /// <exception cref="ArgumentException">A filter or order does not apply.</exception>
        public async Task<EnumerationResult<OrphanShard>> EnumerateOrphansAsync(OrphanShardQuery query, CancellationToken token = default)
        {
            StorageListPage.Check(query, "orphans", false);
            return _Db.StorageAudit == null ? Empty<OrphanShard>(query) : await _Db.StorageAudit.EnumerateOrphansAsync(query, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Delete files that no database row names.
        /// </summary>
        /// <param name="request">Which ones.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Job that deletes them.</returns>
        /// <exception cref="ArgumentException">The age is missing or out of range.</exception>
        /// <exception cref="StorageNodeNotFoundException">There is no such storage node.</exception>
        /// <exception cref="StorageStateConflictException">Files are being deleted already.</exception>
        /// <exception cref="DataLossConfirmationRequiredException">The request does not confirm it.</exception>
        public async Task<StorageJob> PurgeOrphansAsync(OrphanPurgeRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            _Topology.RequireCluster();
            int least = (_Settings.Storage.Distributed.OrphanGraceSeconds + 3599) / 3600;
            if (!request.OlderThanHours.HasValue) throw new ArgumentException("OlderThanHours is required; use " + least + " to " + _MaxOlderThanHours + ".");
            if (request.OlderThanHours < least || request.OlderThanHours > _MaxOlderThanHours) throw new ArgumentException("OlderThanHours: " + request.OlderThanHours + " is out of range; use " + least + " to " + _MaxOlderThanHours + ".");
            string? storageNodeId = String.IsNullOrEmpty(request.StorageNodeId) ? null : request.StorageNodeId;
            if (storageNodeId != null) await _Topology.ReadStorageNodeAsync(storageNodeId, token).ConfigureAwait(false);
            StorageJobRow? running = (await _Db.StorageJobs!.ListOpenAsync(token).ConfigureAwait(false)).Find(row => row.Job.Kind == StorageJobKindEnum.OrphanPurge);
            if (running != null) throw new StorageStateConflictException("Job '" + running.Job.Id + "' is already purging orphans. Wait for it or cancel it.");
            DateTime olderThan = (await _Db.StorageAudit!.ReadTimeAsync(token).ConfigureAwait(false)).AddHours(-request.OlderThanHours.Value);
            OrphanShardTotals totals = await _Db.StorageAudit.CountOrphansAsync(storageNodeId, olderThan, token).ConfigureAwait(false);
            if (!request.Confirm)
            {
                if (totals.Count == 0)
                    throw new DataLossConfirmationRequiredException("There is nothing to delete: no file without a database row is older than " + request.OlderThanHours + " hours.", new Dictionary<string, object> { ["Files"] = 0L, ["Bytes"] = 0L });
                throw new DataLossConfirmationRequiredException(totals.Count + " file(s) (" + totals.Bytes + " bytes) have no database row and would be deleted for good. If the database was restored from a backup, they may be data: " +
                    "run POST /v1.0/admin/rehydrate with Mode Repair first. Repeat with Confirm true to delete them.", new Dictionary<string, object> { ["Files"] = totals.Count, ["Bytes"] = totals.Bytes });
            }
            StorageJob job = new StorageJob { Kind = StorageJobKindEnum.OrphanPurge, Reason = StorageJobReasonEnum.OperatorRequest, StorageNodeId = storageNodeId, TotalExtents = totals.Count, TotalBytes = totals.Bytes };
            _Topology.Audit("deleting " + totals.Count + " file(s) without a database row" + (storageNodeId == null ? String.Empty : " on " + storageNodeId) + ", last written before " + olderThan.ToString("o"));
            return (await _Db.StorageJobs.CreateAsync(new StorageJobRow { Job = job, OlderThanUtc = olderThan }, token).ConfigureAwait(false)).Job;
        }

        /// <summary>
        /// Work out how to even out the volumes. Nothing moves until the plan is executed.
        /// </summary>
        /// <param name="request">How even.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Plan, in state Planning.</returns>
        /// <exception cref="ArgumentException">The tolerance is out of range.</exception>
        public async Task<RebalancePlan> CreatePlanAsync(RebalancePlanRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            _Topology.RequireCluster();
            int tolerance = request.TolerancePercent ?? _Settings.Storage.Distributed.RebalanceTolerancePercent;
            if (tolerance < 1 || tolerance > 50) throw new ArgumentException("TolerancePercent: " + tolerance + " is out of range; use 1 to 50.");
            RebalancePlan? planning = (await _Db.Rebalance!.ListAsync(new RebalancePlanStateEnum[] { RebalancePlanStateEnum.Planning }, token).ConfigureAwait(false)).Find(plan => plan.TolerancePercent == tolerance);
            return planning ?? await _Db.Rebalance.CreateAsync(new RebalancePlan { TolerancePercent = tolerance }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// List plans.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        /// <exception cref="ArgumentException">A filter or order does not apply.</exception>
        public async Task<EnumerationResult<RebalancePlan>> EnumeratePlansAsync(RebalancePlanQuery query, CancellationToken token = default)
        {
            StorageListPage.Check(query, "rebalance plans", false);
            return _Db.Rebalance == null ? Empty<RebalancePlan>(query) : await _Db.Rebalance.EnumerateAsync(query, query.State, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a plan.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Plan.</returns>
        /// <exception cref="RebalancePlanNotFoundException">There is no such plan.</exception>
        public async Task<RebalancePlan> ReadPlanAsync(string id, CancellationToken token = default)
        {
            RebalancePlan? plan = _Db.Rebalance == null ? null : await _Db.Rebalance.ReadAsync(id, token).ConfigureAwait(false);
            return plan ?? throw new RebalancePlanNotFoundException(id);
        }

        /// <summary>
        /// List the moves of a plan.
        /// </summary>
        /// <param name="id">Plan.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        /// <exception cref="RebalancePlanNotFoundException">There is no such plan.</exception>
        /// <exception cref="ArgumentException">A filter or order does not apply.</exception>
        public async Task<EnumerationResult<RebalanceMove>> EnumerateMovesAsync(string id, RebalanceMoveQuery query, CancellationToken token = default)
        {
            StorageListPage.Check(query, "rebalance moves", false);
            await ReadPlanAsync(id, token).ConfigureAwait(false);
            return await _Db.Rebalance!.EnumerateMovesAsync(id, query, query.State, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Start to move shards as a plan says.
        /// </summary>
        /// <param name="id">Plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Plan.</returns>
        /// <exception cref="RebalancePlanNotFoundException">There is no such plan.</exception>
        /// <exception cref="StorageStateConflictException">It is not ready, or another plan is active.</exception>
        public async Task<RebalancePlan> ExecutePlanAsync(string id, CancellationToken token = default)
        {
            RebalancePlan plan = await RequirePlanAsync(id, "execute", token, RebalancePlanStateEnum.Ready).ConfigureAwait(false);
            await RequireNoOtherAsync(id, token).ConfigureAwait(false);
            StorageJob job = new StorageJob { Kind = StorageJobKindEnum.Rebalance, Reason = StorageJobReasonEnum.OperatorRequest, RebalancePlanId = id, TotalExtents = plan.TotalMoves, TotalBytes = plan.TotalBytes };
            plan.JobId = (await _Db.StorageJobs!.CreateAsync(new StorageJobRow { Job = job, IsPlanned = true }, token).ConfigureAwait(false)).Job.Id;
            if (!await TrySetAsync(plan, RebalancePlanStateEnum.Running, token, RebalancePlanStateEnum.Ready).ConfigureAwait(false))
            {
                plan = await ReadPlanAsync(id, token).ConfigureAwait(false);
                // Unless the same request came twice, and the other one started it.
                if (plan.State == RebalancePlanStateEnum.Running) return plan;
                await _Db.StorageJobs.FinishAsync(job.Id, StorageJobStateEnum.Cancelled, null, token).ConfigureAwait(false);
                await RequireNoOtherAsync(id, token).ConfigureAwait(false);
                throw WrongState(plan, "execute", RebalancePlanStateEnum.Ready);
            }
            return await ReadPlanAsync(id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Pause a plan. Moves in progress finish.
        /// </summary>
        /// <param name="id">Plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Plan.</returns>
        /// <exception cref="RebalancePlanNotFoundException">There is no such plan.</exception>
        /// <exception cref="StorageStateConflictException">It does not run.</exception>
        public Task<RebalancePlan> PausePlanAsync(string id, CancellationToken token = default)
        {
            return SetAsync(id, "pause", RebalancePlanStateEnum.Paused, token, RebalancePlanStateEnum.Running);
        }

        /// <summary>
        /// Go on with a paused plan.
        /// </summary>
        /// <param name="id">Plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Plan.</returns>
        /// <exception cref="RebalancePlanNotFoundException">There is no such plan.</exception>
        /// <exception cref="StorageStateConflictException">It is not paused.</exception>
        public Task<RebalancePlan> ResumePlanAsync(string id, CancellationToken token = default)
        {
            return SetAsync(id, "resume", RebalancePlanStateEnum.Running, token, RebalancePlanStateEnum.Paused);
        }

        /// <summary>
        /// Give up a plan. What was moved stays where it is.
        /// </summary>
        /// <param name="id">Plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Plan.</returns>
        /// <exception cref="RebalancePlanNotFoundException">There is no such plan.</exception>
        /// <exception cref="StorageStateConflictException">It has ended.</exception>
        public async Task<RebalancePlan> CancelPlanAsync(string id, CancellationToken token = default)
        {
            RebalancePlan plan = await SetAsync(id, "cancel", RebalancePlanStateEnum.Cancelled, token, RebalancePlanStateEnum.Planning, RebalancePlanStateEnum.Ready, RebalancePlanStateEnum.Running, RebalancePlanStateEnum.Paused).ConfigureAwait(false);
            if (plan.JobId != null) await _Db.StorageJobs!.FinishAsync(plan.JobId, StorageJobStateEnum.Cancelled, null, token).ConfigureAwait(false);
            return plan;
        }

        /// <summary>
        /// Try the failed moves of a plan again.
        /// </summary>
        /// <param name="id">Plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Plan.</returns>
        /// <exception cref="RebalancePlanNotFoundException">There is no such plan.</exception>
        /// <exception cref="StorageStateConflictException">It has no failed moves, or has not ended, or another plan is active.</exception>
        public async Task<RebalancePlan> RetryPlanAsync(string id, CancellationToken token = default)
        {
            RebalancePlan plan = await RequirePlanAsync(id, "retry", token, RebalancePlanStateEnum.Completed, RebalancePlanStateEnum.Failed).ConfigureAwait(false);
            if (plan.FailedMoves == 0) throw new StorageStateConflictException("Rebalance plan '" + id + "' has no failed moves to retry.");
            await RequireNoOtherAsync(id, token).ConfigureAwait(false);
            // The moves first: a plan that runs without any open move is done.
            await _Db.Rebalance!.RetryMovesAsync(id, token).ConfigureAwait(false);
            plan.Error = null;
            if (!await TrySetAsync(plan, RebalancePlanStateEnum.Running, token, RebalancePlanStateEnum.Completed, RebalancePlanStateEnum.Failed).ConfigureAwait(false))
            {
                await RequireNoOtherAsync(id, token).ConfigureAwait(false);
                return await ReadPlanAsync(id, token).ConfigureAwait(false);
            }
            if (plan.JobId != null) await _Db.StorageJobs!.RetryAsync(plan.JobId, token).ConfigureAwait(false);
            return await ReadPlanAsync(id, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static EnumerationResult<T> Empty<T>(EnumerationQuery query)
        {
            return new EnumerationResult<T> { MaxResults = query.MaxResults };
        }

        private static void RequireTopLevel(StorageJob job, string action)
        {
            if (job.ParentJobId != null) throw new StorageStateConflictException("Job '" + job.Id + "' is one extent of job '" + job.ParentJobId + "'. " + action + " that one.");
        }

        private static StorageStateConflictException WrongState(RebalancePlan plan, string action, params RebalancePlanStateEnum[] from)
        {
            string states = from.Length == 1 ? from[0].ToString() : String.Join(", ", from.Take(from.Length - 1)) + " or " + from[from.Length - 1];
            return new StorageStateConflictException("Rebalance plan '" + plan.Id + "' is " + plan.State + "; " + action + " needs it to be " + states + ".");
        }

        private async Task RequireDrainingAsync(StorageJob job, CancellationToken token)
        {
            string kind = job.VolumeId != null ? "Volume '" + job.VolumeId : "Storage node '" + job.StorageNodeId;
            string state = job.VolumeId != null
                ? (await _Topology.ReadVolumeAsync(job.VolumeId, token).ConfigureAwait(false)).State.ToString()
                : _Topology.RequireCluster().Topology.StorageNodes.GetValueOrDefault(job.StorageNodeId ?? String.Empty)?.Row.AdminState ?? "gone";
            if (state != "Draining") throw new StorageStateConflictException(kind + "' is " + state + ". Drain it again instead of retrying job '" + job.Id + "'.");
        }

        private async Task<RebalancePlan> RequirePlanAsync(string id, string action, CancellationToken token, params RebalancePlanStateEnum[] from)
        {
            _Topology.RequireCluster();
            RebalancePlan plan = await ReadPlanAsync(id, token).ConfigureAwait(false);
            if (!from.Contains(plan.State)) throw WrongState(plan, action, from);
            return plan;
        }

        private async Task RequireNoOtherAsync(string id, CancellationToken token)
        {
            List<RebalancePlan> active = await _Db.Rebalance!.ListAsync(new RebalancePlanStateEnum[] { RebalancePlanStateEnum.Running, RebalancePlanStateEnum.Paused }, token).ConfigureAwait(false);
            RebalancePlan? other = active.Find(plan => plan.Id != id);
            if (other != null) throw new StorageStateConflictException("Rebalance plan '" + other.Id + "' is " + other.State + ". Finish or cancel it before executing another.");
        }

        private Task<bool> TrySetAsync(RebalancePlan plan, RebalancePlanStateEnum state, CancellationToken token, params RebalancePlanStateEnum[] from)
        {
            plan.State = state;
            return _Db.Rebalance!.SetStateAsync(plan, from, token);
        }

        private async Task<RebalancePlan> SetAsync(string id, string action, RebalancePlanStateEnum state, CancellationToken token, params RebalancePlanStateEnum[] from)
        {
            RebalancePlan plan = await RequirePlanAsync(id, action, token, from).ConfigureAwait(false);
            bool isSet = await TrySetAsync(plan, state, token, from).ConfigureAwait(false);
            if (isSet) _Topology.Audit("rebalance plan " + id + " is " + state);
            plan = await ReadPlanAsync(id, token).ConfigureAwait(false);
            return isSet ? plan : throw WrongState(plan, action, from);
        }

        #endregion
    }
}
