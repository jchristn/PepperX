namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Enums;

    /// <summary>
    /// Storage nodes, their volumes, and protection policies.
    /// </summary>
    public interface IStorageClusterMethods
    {
        /// <summary>
        /// Record an answer of a storage node: what it is, what volumes it has, and that this controller reached it.
        /// </summary>
        /// <param name="report">Answer.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the storage node was retired and stays out of the cluster.</returns>
        Task<bool> ReportAsync(StorageNodeReport report, CancellationToken token = default);

        /// <summary>
        /// Record that this controller could not use a storage node.
        /// </summary>
        /// <param name="storageNodeId">Storage node.</param>
        /// <param name="controllerId">Controller.</param>
        /// <param name="error">Why.</param>
        /// <param name="code">Why, as a code.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task ReportFailureAsync(string storageNodeId, string controllerId, string error, StorageNodeErrorEnum code, CancellationToken token = default);

        /// <summary>
        /// Work out what most controllers see, and record what changed.
        /// </summary>
        /// <param name="suspectAfter">Time without an answer after which a controller finds a storage node suspect.</param>
        /// <param name="downAfter">Time without an answer after which it finds it down.</param>
        /// <param name="voteLifetime">Age from which the word of a controller no longer counts.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Changes that this call made.</returns>
        Task<List<StorageNodeTransition>> AgreeAsync(TimeSpan suspectAfter, TimeSpan downAfter, TimeSpan voteLifetime, CancellationToken token = default);

        /// <summary>
        /// Read storage nodes, volumes, policies, and containers with a policy of their own.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>State.</returns>
        Task<StorageClusterState> ReadStateAsync(CancellationToken token = default);

        /// <summary>
        /// Change what an operator wants of a storage node.
        /// </summary>
        /// <param name="id">Storage node.</param>
        /// <param name="state">Active, Draining, Drained, or Retired.</param>
        /// <param name="from">States that it may be in now.</param>
        /// <param name="drainJobId">Job that empties it, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when it was in another state.</returns>
        Task<bool> SetStorageNodeStateAsync(string id, string state, IReadOnlyCollection<string> from, string? drainJobId, CancellationToken token = default);

        /// <summary>
        /// Change what an operator wants of a volume.
        /// </summary>
        /// <param name="id">Volume.</param>
        /// <param name="state">State.</param>
        /// <param name="from">States that it may be in now.</param>
        /// <param name="drainJobId">Job that empties it, or null.</param>
        /// <param name="byErrors">Whether it is drained because of its errors.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when it was in another state.</returns>
        Task<bool> SetVolumeStateAsync(string id, StorageVolumeStateEnum state, IReadOnlyCollection<StorageVolumeStateEnum> from, string? drainJobId, bool byErrors, CancellationToken token = default);

        /// <summary>
        /// Record that the shards of a storage node that is down are being rebuilt.
        /// </summary>
        /// <param name="id">Storage node.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when that was recorded before, or it is no longer down.</returns>
        Task<bool> StartRepairAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Tell every controller that storage nodes, volumes, or policies changed.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task NotifyAsync(CancellationToken token = default);

        /// <summary>
        /// Create a policy, unless its identifier or name exists.
        /// </summary>
        /// <param name="policy">Policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when it exists.</returns>
        Task<bool> CreatePolicyAsync(ProtectionPolicy policy, CancellationToken token = default);

        /// <summary>
        /// Replace a policy. Making it the default takes that from the one that was.
        /// </summary>
        /// <param name="policy">Policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when it does not exist, or another one has its name.</returns>
        Task<bool> UpdatePolicyAsync(ProtectionPolicy policy, CancellationToken token = default);

        /// <summary>
        /// Delete a policy that no container names.
        /// </summary>
        /// <param name="id">Policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when it does not exist or is in use.</returns>
        Task<bool> DeletePolicyAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Count the containers and extents that use policies.
        /// </summary>
        /// <param name="policies">Policies. Their counts are set.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task CountPolicyUseAsync(IReadOnlyCollection<ProtectionPolicy> policies, CancellationToken token = default);

        /// <summary>
        /// Set the policy of a container.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="policyId">Policy, or null for the default one.</param>
        /// <param name="isVolatile">Whether its data may live in RAM alone.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the container does not exist.</returns>
        Task<bool> SetContainerProtectionAsync(string containerId, string? policyId, bool isVolatile, CancellationToken token = default);

        /// <summary>
        /// Count extents of every kind that the driver stores, and those of a legacy driver.
        /// </summary>
        /// <param name="driver">Driver.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents with a file of that driver.</returns>
        Task<long> CountExtentsAsync(StorageDriverTypeEnum driver, CancellationToken token = default);
    }
}
