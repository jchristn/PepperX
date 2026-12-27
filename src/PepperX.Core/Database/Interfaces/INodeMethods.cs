namespace PepperX.Core.Database.Interfaces
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;

    /// <summary>
    /// Data access for cluster node registration and heartbeats.
    /// </summary>
    public interface INodeMethods
    {
        /// <summary>
        /// Insert or update a node's record and heartbeat.
        /// </summary>
        /// <param name="node">Node record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task UpsertHeartbeatAsync(NodeRecord node, CancellationToken token = default);

        /// <summary>
        /// List all registered nodes.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>All node records.</returns>
        Task<IReadOnlyList<NodeRecord>> ListAsync(CancellationToken token = default);

        /// <summary>
        /// List nodes whose last heartbeat is older than the given threshold.
        /// </summary>
        /// <param name="deadAfterSeconds">Threshold in seconds.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Dead node records.</returns>
        Task<IReadOnlyList<NodeRecord>> ListDeadAsync(int deadAfterSeconds, CancellationToken token = default);

        /// <summary>
        /// Delete a node record.
        /// </summary>
        /// <param name="nodeId">Node identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task DeleteAsync(string nodeId, CancellationToken token = default);

        /// <summary>
        /// Whether a cluster feature was turned on (archive/FILE_PROTOCOLS_PLAN.md FP1.7). Added in 0.7.0 with a default that says yes
        /// (a single-process deployment has no older peers).
        /// </summary>
        /// <param name="name">Feature name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when on.</returns>
        Task<bool> IsFeatureEnabledAsync(string name, CancellationToken token = default)
        {
            return Task.FromResult(true);
        }

        /// <summary>
        /// Turn a cluster feature on, for good. Added in 0.7.0 with a default that does nothing.
        /// </summary>
        /// <param name="name">Feature name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task EnableFeatureAsync(string name, CancellationToken token = default)
        {
            return Task.CompletedTask;
        }
    }
}
