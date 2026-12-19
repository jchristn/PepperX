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
    /// Rebalance plans and their moves.
    /// </summary>
    public interface IRebalanceMethods
    {
        /// <summary>
        /// Create a plan that is yet to be computed.
        /// </summary>
        /// <param name="plan">Plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored plan.</returns>
        Task<RebalancePlan> CreateAsync(RebalancePlan plan, CancellationToken token = default);

        /// <summary>
        /// Read a plan.
        /// </summary>
        /// <param name="id">Plan identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Plan, or null.</returns>
        Task<RebalancePlan?> ReadAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Read the plans in some states, oldest first.
        /// </summary>
        /// <param name="states">States.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Plans.</returns>
        Task<List<RebalancePlan>> ListAsync(IReadOnlyCollection<RebalancePlanStateEnum> states, CancellationToken token = default);

        /// <summary>
        /// List plans.
        /// </summary>
        /// <param name="query">Page.</param>
        /// <param name="state">State. Null: any.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        Task<EnumerationResult<RebalancePlan>> EnumerateAsync(EnumerationQuery query, RebalancePlanStateEnum? state, CancellationToken token = default);

        /// <summary>
        /// List the moves of a plan.
        /// </summary>
        /// <param name="planId">Plan.</param>
        /// <param name="query">Page.</param>
        /// <param name="state">State. Null: any.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        Task<EnumerationResult<RebalanceMove>> EnumerateMovesAsync(string planId, EnumerationQuery query, RebalanceMoveStateEnum? state, CancellationToken token = default);

        /// <summary>
        /// List the durable shards of a volume, ordered by extent.
        /// </summary>
        /// <param name="storageNodeId">Storage node of the volume.</param>
        /// <param name="volumeId">Volume.</param>
        /// <param name="after">Only extents after this one, ordered by bytes. Null: from the start.</param>
        /// <param name="limit">Most results.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Shards.</returns>
        Task<List<ExtentShard>> ListShardsAsync(string storageNodeId, string volumeId, string? after, int limit, CancellationToken token = default);

        /// <summary>
        /// Add moves to a plan that is being computed.
        /// </summary>
        /// <param name="planId">Plan.</param>
        /// <param name="moves">Moves.</param>
        /// <param name="generations">Generation of the shard that each one moves.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the plan is no longer being computed.</returns>
        Task<bool> AddMovesAsync(string planId, IReadOnlyList<RebalanceMove> moves, IReadOnlyList<int> generations, CancellationToken token = default);

        /// <summary>
        /// Change the state of a plan.
        /// </summary>
        /// <param name="plan">Plan, with its new state, fill levels, error, and job.</param>
        /// <param name="from">States that it may be in now.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when it was in another state, or another plan is running.</returns>
        Task<bool> SetStateAsync(RebalancePlan plan, IReadOnlyCollection<RebalancePlanStateEnum> from, CancellationToken token = default);

        /// <summary>
        /// Take moves of the running plan.
        /// </summary>
        /// <param name="controllerId">Controller that takes them.</param>
        /// <param name="limit">Most results.</param>
        /// <param name="lease">How long they are taken for, unless renewed.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Moves.</returns>
        Task<List<RebalanceMove>> ClaimAsync(string controllerId, int limit, TimeSpan lease, CancellationToken token = default);

        /// <summary>
        /// Say how a move ended.
        /// </summary>
        /// <param name="id">Move.</param>
        /// <param name="controllerId">Controller that took it.</param>
        /// <param name="state">Completed, Skipped, or Failed.</param>
        /// <param name="error">Reason, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task FinishMoveAsync(string id, string controllerId, RebalanceMoveStateEnum state, StorageWorkError? error, CancellationToken token = default);

        /// <summary>
        /// Queue the failed moves of a plan again.
        /// </summary>
        /// <param name="planId">Plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of moves.</returns>
        Task<int> RetryMovesAsync(string planId, CancellationToken token = default);

        /// <summary>
        /// Count the moves of a plan that are not finished.
        /// </summary>
        /// <param name="planId">Plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of moves.</returns>
        Task<long> CountOpenAsync(string planId, CancellationToken token = default);
    }
}
