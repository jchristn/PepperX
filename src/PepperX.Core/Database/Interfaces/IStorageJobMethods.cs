namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Background work on stored data. A job without a parent describes the whole work; its children are one extent each, and
    /// any controller takes them. A child that succeeded is removed, and counted on its parent.
    /// </summary>
    public interface IStorageJobMethods
    {
        /// <summary>
        /// Create a job without a parent, or find the open one with the same purpose.
        /// </summary>
        /// <param name="row">Job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The open job.</returns>
        Task<StorageJobRow> CreateAsync(StorageJobRow row, CancellationToken token = default);

        /// <summary>
        /// Read a job.
        /// </summary>
        /// <param name="id">Job identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Job, or null.</returns>
        Task<StorageJobRow?> ReadAsync(string id, CancellationToken token = default);

        /// <summary>
        /// List jobs.
        /// </summary>
        /// <param name="query">Filters and page.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        Task<EnumerationResult<StorageJob>> EnumerateAsync(StorageJobQuery query, CancellationToken token = default);

        /// <summary>
        /// List the queued and running jobs that have no parent, oldest first.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Jobs.</returns>
        Task<List<StorageJobRow>> ListOpenAsync(CancellationToken token = default);

        /// <summary>
        /// List extents with a shard on some volumes, in order of their identifiers.
        /// </summary>
        /// <param name="volumeIds">Volumes.</param>
        /// <param name="after">Only extents after this one. Null: from the start.</param>
        /// <param name="limit">Most results.</param>
        /// <param name="withLost">Also extents of which too few shards are left for any repair.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extent identifiers.</returns>
        Task<List<string>> ListExtentsOnAsync(IReadOnlyCollection<string> volumeIds, string? after, int limit, bool withLost, CancellationToken token = default);

        /// <summary>
        /// List the extents of a container or a policy, in order of their identifiers.
        /// </summary>
        /// <param name="containerId">Container. Null: every container of the policy.</param>
        /// <param name="policyId">Policy. Null: any.</param>
        /// <param name="after">Only extents after this one. Null: from the start.</param>
        /// <param name="limit">Most results.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extent identifiers.</returns>
        Task<List<string>> ListExtentsOfAsync(string? containerId, string? policyId, string? after, int limit, CancellationToken token = default);

        /// <summary>
        /// List extents with a missing or corrupt shard that can be repaired and that no open job repairs, with the reason.
        /// </summary>
        /// <param name="limit">Most results.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reasons by extent.</returns>
        Task<Dictionary<string, StorageJobReasonEnum>> ListDamagedAsync(int limit, CancellationToken token = default);

        /// <summary>
        /// Add extents to a job. One that an open job works on already is left to that job.
        /// </summary>
        /// <param name="jobId">Job.</param>
        /// <param name="extentIds">Extents.</param>
        /// <param name="badVolumeIds">Volumes whose shards count as lost: what has least left is repaired first. Null: the size of all shards counts.</param>
        /// <param name="planAfter">Where planning goes on. Null: it is complete.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of extents added.</returns>
        Task<int> AddExtentsAsync(string jobId, IReadOnlyCollection<string> extentIds, IReadOnlyCollection<string>? badVolumeIds, string? planAfter, CancellationToken token = default);

        /// <summary>
        /// Take extents from repairs and drains that tried them in vain and wait to try again, so that another job can have them.
        /// </summary>
        /// <param name="extentIds">Extents.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of extents taken.</returns>
        Task<int> TakeFailedAsync(IReadOnlyCollection<string> extentIds, CancellationToken token = default);

        /// <summary>
        /// List those extents that a job did not get, because another job has them.
        /// </summary>
        /// <param name="jobId">Job that wants them.</param>
        /// <param name="extentIds">Extents.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents that are stored and that the job has no work for.</returns>
        Task<List<string>> ListLeftOutAsync(string jobId, IReadOnlyCollection<string> extentIds, CancellationToken token = default);

        /// <summary>
        /// Take single extents to work on, the most urgent first.
        /// </summary>
        /// <param name="controllerId">Controller that takes them.</param>
        /// <param name="kinds">Kinds to take.</param>
        /// <param name="limit">Most results.</param>
        /// <param name="lease">How long they are taken for, unless renewed.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Jobs.</returns>
        Task<List<StorageJobRow>> ClaimAsync(string controllerId, IReadOnlyCollection<StorageJobKindEnum> kinds, int limit, TimeSpan lease, CancellationToken token = default);

        /// <summary>
        /// Keep jobs taken for longer.
        /// </summary>
        /// <param name="controllerId">Controller that took them.</param>
        /// <param name="ids">Jobs.</param>
        /// <param name="lease">For how long from now.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task RenewAsync(string controllerId, IReadOnlyCollection<string> ids, TimeSpan lease, CancellationToken token = default);

        /// <summary>
        /// Say that the work on an extent succeeded.
        /// </summary>
        /// <param name="id">Job of the extent.</param>
        /// <param name="controllerId">Controller that took it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task CompleteAsync(string id, string controllerId, CancellationToken token = default);

        /// <summary>
        /// Say that the work on an extent failed. It is tried again later, up to a number of attempts.
        /// </summary>
        /// <param name="id">Job of the extent.</param>
        /// <param name="controllerId">Controller that took it.</param>
        /// <param name="error">What went wrong.</param>
        /// <param name="maxAttempts">Attempts before it is given up. Zero: never.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task FailAsync(string id, string controllerId, StorageWorkError error, int maxAttempts, CancellationToken token = default);

        /// <summary>
        /// Whether too few shards of an extent are left on storage that can return.
        /// </summary>
        /// <param name="extentId">Extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it is lost.</returns>
        Task<bool> IsLostAsync(string extentId, CancellationToken token = default);

        /// <summary>
        /// Let work that waits for its next attempt run now if its extent was deleted meanwhile, so that it ends.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        Task WakeDeletedAsync(CancellationToken token = default);

        /// <summary>
        /// Count the queued and running extents of a job.
        /// </summary>
        /// <param name="id">Job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of extents.</returns>
        Task<long> CountOpenAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Set the progress of a job that has no children.
        /// </summary>
        /// <param name="id">Job.</param>
        /// <param name="total">All items.</param>
        /// <param name="completed">Finished items.</param>
        /// <param name="failed">Failed items.</param>
        /// <param name="totalBytes">All bytes.</param>
        /// <param name="completedBytes">Finished bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the job is no longer open.</returns>
        Task<bool> ReportAsync(string id, long total, long completed, long failed, long totalBytes, long completedBytes, CancellationToken token = default);

        /// <summary>
        /// End an open job without a parent. Its queued children are removed.
        /// </summary>
        /// <param name="id">Job.</param>
        /// <param name="state">Completed, Failed, or Cancelled.</param>
        /// <param name="error">Reason, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when it is not open.</returns>
        Task<bool> FinishAsync(string id, StorageJobStateEnum state, string? error, CancellationToken token = default);

        /// <summary>
        /// Queue what a failed or cancelled job did not finish.
        /// </summary>
        /// <param name="id">Job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when it is neither failed nor cancelled, or an open one has its purpose.</returns>
        Task<bool> RetryAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Count the shard rows on volumes, in every state.
        /// </summary>
        /// <param name="volumeIds">Volumes.</param>
        /// <param name="limit">Stop counting here.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of rows.</returns>
        Task<long> CountShardsOnAsync(IReadOnlyCollection<string> volumeIds, int limit, CancellationToken token = default);

        /// <summary>
        /// Remove jobs and rebalance plans that ended long ago.
        /// </summary>
        /// <param name="age">How long ago.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of jobs and plans.</returns>
        Task<int> PruneAsync(TimeSpan age, CancellationToken token = default);
    }
}
