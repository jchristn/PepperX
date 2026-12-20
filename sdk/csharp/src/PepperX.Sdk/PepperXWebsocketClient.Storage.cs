namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Storage administration: members of the cluster, storage nodes, volumes, protection policies, jobs, files without a
    /// database row, and rebalance plans. In Memory mode everything can be read and every change is refused. The results
    /// are those of the REST routes.
    /// </summary>
    public sealed partial class PepperXWebsocketClient
    {
        #region Public-Methods-Storage

        /// <summary>
        /// List controllers and storage nodes together, with version, liveness, and for storage nodes state and capacity
        /// (<c>AdminCluster</c>).
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed or does not apply (400).</exception>
        public async Task<EnumerationResult<ClusterMember>> EnumerateClusterAsync(ClusterQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.AdminCluster, null, null, query ?? new ClusterQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<ClusterMember>>(response);
        }

        /// <summary>
        /// Read whether stored data is safe (<c>StorageHealth</c>): <see cref="StorageHealth.Status"/> and <see cref="StorageHealth.Summary"/>,
        /// then the numbers behind them. A controller computes it at most once per health interval.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The health of the storage.</returns>
        public async Task<StorageHealth> StorageHealthAsync(CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageHealth, null, null, null, token).ConfigureAwait(false);
            return Require<StorageHealth>(response);
        }

        /// <summary>
        /// List the objects that cannot be read because too few of their shards are available (<c>UnreadableObjectList</c>).
        /// Those with <c>IsLost</c> do not come back by themselves: restore them from a copy, or delete them.
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed or does not apply (400).</exception>
        public async Task<EnumerationResult<UnreadableObject>> EnumerateUnreadableObjectsAsync(UnreadableObjectQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.UnreadableObjectList, null, null, query ?? new UnreadableObjectQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<UnreadableObject>>(response);
        }

        /// <summary>
        /// Enumerate every unreadable object that matches the query, across pages.
        /// </summary>
        /// <param name="query">Filters, order, and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records, in the order of the query.</returns>
        public IAsyncEnumerable<UnreadableObject> AllUnreadableObjectsAsync(UnreadableObjectQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<UnreadableObjectQuery, UnreadableObject>(EnumerateUnreadableObjectsAsync, query, token);
        }

        /// <summary>
        /// List files on storage nodes that no database row names (<c>OrphanShardList</c>). Nothing deletes them by
        /// itself: after the database was restored from a backup they may be data.
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed or does not apply (400).</exception>
        public async Task<EnumerationResult<OrphanShard>> EnumerateOrphanShardsAsync(OrphanShardQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.OrphanShardList, null, null, query ?? new OrphanShardQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<OrphanShard>>(response);
        }

        /// <summary>
        /// Enumerate every file without a database row that matches the query, across pages.
        /// </summary>
        /// <param name="query">Filters, order, and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records, in the order of the query.</returns>
        public IAsyncEnumerable<OrphanShard> AllOrphanShardsAsync(OrphanShardQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<OrphanShardQuery, OrphanShard>(EnumerateOrphanShardsAsync, query, token);
        }

        /// <summary>
        /// Delete files that no database row names (<c>OrphanShardPurge</c>). This cannot be undone. After a database
        /// restore, rehydrate with mode <c>Repair</c> first.
        /// </summary>
        /// <param name="request">Which files, how old, and the confirmation.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job that deletes them.</returns>
        /// <exception cref="DataLossConfirmationRequiredException"><see cref="OrphanPurgeRequest.Confirm"/> is not true;
        /// the message says how many files there are (409).</exception>
        /// <exception cref="PepperXException">The age is missing or out of range (400), there is no such storage node
        /// (404), or another purge runs (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<StorageJob> PurgeOrphanShardsAsync(OrphanPurgeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.OrphanShardPurge, null, null, request, token).ConfigureAwait(false);
            return Require<StorageJob>(response);
        }

        /// <summary>
        /// List storage nodes (<c>StorageNodeList</c>). Retired ones are left out unless the query asks for them.
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed or does not apply (400).</exception>
        public async Task<EnumerationResult<StorageNode>> EnumerateStorageNodesAsync(StorageNodeQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageNodeList, null, null, query ?? new StorageNodeQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<StorageNode>>(response);
        }

        /// <summary>
        /// Enumerate every storage node that matches the query, across pages.
        /// </summary>
        /// <param name="query">Filters, order, and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records, in the order of the query.</returns>
        public IAsyncEnumerable<StorageNode> AllStorageNodesAsync(StorageNodeQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<StorageNodeQuery, StorageNode>(EnumerateStorageNodesAsync, query, token);
        }

        /// <summary>
        /// Read a storage node (<c>StorageNodeRead</c>).
        /// </summary>
        /// <param name="id">Identifier of the storage node.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The storage node, or null when it does not exist.</returns>
        public async Task<StorageNode?> ReadStorageNodeAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageNodeRead, null, Id(id), null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<StorageNode>(response);
        }

        /// <summary>
        /// Stop placing data on a storage node and move what it has to others (<c>StorageNodeDrain</c>). Draining it
        /// again returns the job that runs. Pass the job to <see cref="WaitForStorageJobAsync"/>.
        /// </summary>
        /// <param name="id">Identifier of the storage node.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job that moves the data.</returns>
        /// <exception cref="PolicyUnsatisfiableException">The others could not hold the policies in use
        /// (409).</exception>
        /// <exception cref="PepperXException">There is no such storage node (404), or it is retired (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<StorageJob> DrainStorageNodeAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageNodeDrain, null, Id(id), null, token).ConfigureAwait(false);
            return Require<StorageJob>(response);
        }

        /// <summary>
        /// Take a storage node back into use and cancel its drain (<c>StorageNodeUndrain</c>). Data that moved stays
        /// where it is.
        /// </summary>
        /// <param name="id">Identifier of the storage node.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The storage node.</returns>
        /// <exception cref="PepperXException">There is no such storage node (404), or it is retired (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<StorageNode> UndrainStorageNodeAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageNodeUndrain, null, Id(id), null, token).ConfigureAwait(false);
            return Require<StorageNode>(response);
        }

        /// <summary>
        /// Remove a storage node from the cluster for good (<c>StorageNodeRetire</c>): one that is drained, or one that
        /// is down.
        /// </summary>
        /// <param name="id">Identifier of the storage node.</param>
        /// <param name="confirmDataLoss">True gives up what only it holds.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The storage node.</returns>
        /// <exception cref="DataLossConfirmationRequiredException">Data on it is not rebuilt elsewhere, and <paramref name="confirmDataLoss"/>
        /// is false (409).</exception>
        /// <exception cref="PepperXException">There is no such storage node (404), or it is in use (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<StorageNode> RetireStorageNodeAsync(string id, bool confirmDataLoss = false, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageNodeRetire, null, Id(id), new { ConfirmDataLoss = confirmDataLoss }, token).ConfigureAwait(false);
            return Require<StorageNode>(response);
        }

        /// <summary>
        /// List volumes (<c>StorageVolumeList</c>). Retired ones are left out unless the query asks for them.
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed or does not apply (400).</exception>
        public async Task<EnumerationResult<StorageVolume>> EnumerateStorageVolumesAsync(StorageVolumeQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageVolumeList, null, null, query ?? new StorageVolumeQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<StorageVolume>>(response);
        }

        /// <summary>
        /// Enumerate every volume that matches the query, across pages.
        /// </summary>
        /// <param name="query">Filters, order, and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records, in the order of the query.</returns>
        public IAsyncEnumerable<StorageVolume> AllStorageVolumesAsync(StorageVolumeQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<StorageVolumeQuery, StorageVolume>(EnumerateStorageVolumesAsync, query, token);
        }

        /// <summary>
        /// Read a volume (<c>StorageVolumeRead</c>).
        /// </summary>
        /// <param name="id">Identifier of the volume.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The volume, or null when it does not exist.</returns>
        public async Task<StorageVolume?> ReadStorageVolumeAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageVolumeRead, null, Id(id), null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<StorageVolume>(response);
        }

        /// <summary>
        /// Stop placing data on a volume and move what it has to others (<c>StorageVolumeDrain</c>). Draining it again
        /// returns the job that runs. Pass the job to <see cref="WaitForStorageJobAsync"/>.
        /// </summary>
        /// <param name="id">Identifier of the volume.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job that moves the data.</returns>
        /// <exception cref="PolicyUnsatisfiableException">The others could not hold the policies in use
        /// (409).</exception>
        /// <exception cref="PepperXException">There is no such volume (404), or it is retired (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<StorageJob> DrainStorageVolumeAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageVolumeDrain, null, Id(id), null, token).ConfigureAwait(false);
            return Require<StorageJob>(response);
        }

        /// <summary>
        /// Take a volume back into use and cancel its drain (<c>StorageVolumeUndrain</c>). Data that moved stays where it
        /// is.
        /// </summary>
        /// <param name="id">Identifier of the volume.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The volume.</returns>
        /// <exception cref="PepperXException">There is no such volume (404), or it is retired (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<StorageVolume> UndrainStorageVolumeAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageVolumeUndrain, null, Id(id), null, token).ConfigureAwait(false);
            return Require<StorageVolume>(response);
        }

        /// <summary>
        /// Remove a volume from the cluster for good (<c>StorageVolumeRetire</c>): one that is drained, or one that
        /// failed or whose storage node is down.
        /// </summary>
        /// <param name="id">Identifier of the volume.</param>
        /// <param name="confirmDataLoss">True gives up what only it holds.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The volume.</returns>
        /// <exception cref="DataLossConfirmationRequiredException">Data on it is not rebuilt elsewhere, and <paramref name="confirmDataLoss"/>
        /// is false (409).</exception>
        /// <exception cref="PepperXException">There is no such volume (404), or it is in use (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<StorageVolume> RetireStorageVolumeAsync(string id, bool confirmDataLoss = false, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageVolumeRetire, null, Id(id), new { ConfirmDataLoss = confirmDataLoss }, token).ConfigureAwait(false);
            return Require<StorageVolume>(response);
        }

        /// <summary>
        /// Create a protection policy (<c>ProtectionPolicyCreate</c>): copies, or erasure coding.
        /// </summary>
        /// <param name="request">The policy. <see cref="ProtectionPolicyRequest.Name"/> is required.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The policy.</returns>
        /// <exception cref="PolicyUnsatisfiableException">There are fewer failure domains than shards (409).</exception>
        /// <exception cref="PepperXException">A field is missing or out of range (400), or the name is taken
        /// (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<ProtectionPolicy> CreateProtectionPolicyAsync(ProtectionPolicyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ProtectionPolicyCreate, null, null, request, token).ConfigureAwait(false);
            return Require<ProtectionPolicy>(response);
        }

        /// <summary>
        /// List protection policies with what uses them (<c>ProtectionPolicyList</c>).
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed or does not apply (400).</exception>
        public async Task<EnumerationResult<ProtectionPolicy>> EnumerateProtectionPoliciesAsync(ProtectionPolicyQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ProtectionPolicyList, null, null, query ?? new ProtectionPolicyQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<ProtectionPolicy>>(response);
        }

        /// <summary>
        /// Read a protection policy (<c>ProtectionPolicyRead</c>).
        /// </summary>
        /// <param name="id">Identifier of the policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The policy, or null when it does not exist.</returns>
        public async Task<ProtectionPolicy?> ReadProtectionPolicyAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ProtectionPolicyRead, null, Id(id), null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<ProtectionPolicy>(response);
        }

        /// <summary>
        /// Change the given fields of a protection policy (<c>ProtectionPolicyUpdate</c>). New writes follow it at once.
        /// Data that is there keeps its protection unless <see cref="ProtectionPolicyRequest.Reprotect"/> is true.
        /// </summary>
        /// <param name="id">Identifier of the policy.</param>
        /// <param name="request">The fields to change; the others stay as they are.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The policy after the change.</returns>
        /// <exception cref="PolicyUnsatisfiableException">There are fewer failure domains than shards (409).</exception>
        /// <exception cref="PepperXException">A field is out of range (400), there is no such policy (404), or the name
        /// is taken (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<ProtectionPolicy> UpdateProtectionPolicyAsync(string id, ProtectionPolicyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ProtectionPolicyUpdate, null, Id(id), request, token).ConfigureAwait(false);
            return Require<ProtectionPolicy>(response);
        }

        /// <summary>
        /// Delete a protection policy that nothing uses (<c>ProtectionPolicyDelete</c>).
        /// </summary>
        /// <param name="id">Identifier of the policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted; false when it did not exist.</returns>
        /// <exception cref="PepperXException">It is the default policy or in use (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<bool> DeleteProtectionPolicyAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ProtectionPolicyDelete, null, Id(id), null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return false;
            Throw(response);
            return true;
        }

        /// <summary>
        /// Read which protection policy a container follows, and how much of it is stored that way
        /// (<c>ContainerProtectionRead</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The protection, or null when the container does not exist.</returns>
        public async Task<ContainerProtection?> ReadContainerProtectionAsync(string container, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ContainerProtectionRead, container, null, null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<ContainerProtection>(response);
        }

        /// <summary>
        /// Replace the protection of a container (<c>ContainerProtectionUpdate</c>). Objects that are there keep theirs
        /// unless <see cref="ContainerProtectionRequest.Reprotect"/> is true.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="request">The protection. It replaces what was set; a null policy returns the container to the
        /// default policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The protection after the change.</returns>
        /// <exception cref="PolicyUnsatisfiableException">The storage nodes cannot hold the policy (409).</exception>
        /// <exception cref="PepperXException">There is no such container or policy (404).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<ContainerProtection> SetContainerProtectionAsync(string container, ContainerProtectionRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ContainerProtectionUpdate, container, null, request, token).ConfigureAwait(false);
            return Require<ContainerProtection>(response);
        }

        /// <summary>
        /// List background work on stored data (<c>StorageJobList</c>). Without <see cref="StorageJobQuery.ParentJobId"/>
        /// it lists jobs that belong to no other one; with it, the single extents of that job.
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed or does not apply (400).</exception>
        public async Task<EnumerationResult<StorageJob>> EnumerateStorageJobsAsync(StorageJobQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageJobList, null, null, query ?? new StorageJobQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<StorageJob>>(response);
        }

        /// <summary>
        /// Enumerate every storage job that matches the query, across pages.
        /// </summary>
        /// <param name="query">Filters, order, and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records, in the order of the query.</returns>
        public IAsyncEnumerable<StorageJob> AllStorageJobsAsync(StorageJobQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<StorageJobQuery, StorageJob>(EnumerateStorageJobsAsync, query, token);
        }

        /// <summary>
        /// Read a storage job with its progress (<c>StorageJobRead</c>).
        /// </summary>
        /// <param name="id">Identifier of the job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job, or null when it does not exist.</returns>
        public async Task<StorageJob?> ReadStorageJobAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageJobRead, null, Id(id), null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<StorageJob>(response);
        }

        /// <summary>
        /// Queue what a failed or cancelled job did not finish (<c>StorageJobRetry</c>).
        /// </summary>
        /// <param name="id">Identifier of the job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job.</returns>
        /// <exception cref="PepperXException">There is no such job (404), or it cannot be retried (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<StorageJob> RetryStorageJobAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageJobRetry, null, Id(id), null, token).ConfigureAwait(false);
            return Require<StorageJob>(response);
        }

        /// <summary>
        /// Stop a job that re-protects data or purges files (<c>StorageJobCancel</c>). A drain is stopped by undraining,
        /// a rebalance through its plan, and a repair not at all.
        /// </summary>
        /// <param name="id">Identifier of the job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job.</returns>
        /// <exception cref="PepperXException">There is no such job (404), or it cannot be cancelled (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<StorageJob> CancelStorageJobAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.StorageJobCancel, null, Id(id), null, token).ConfigureAwait(false);
            return Require<StorageJob>(response);
        }

        /// <summary>
        /// Read a storage job until it has ended: <see cref="StorageJobStateEnum.Completed"/>, <see cref="StorageJobStateEnum.Failed"/>,
        /// or <see cref="StorageJobStateEnum.Cancelled"/>. It does not throw when the job failed: check <see cref="StorageJob.State"/>.
        /// </summary>
        /// <param name="id">Identifier of the job.</param>
        /// <param name="timeout">How long to wait, or null to wait as long as it takes.</param>
        /// <param name="pollInterval">Time between two reads. Default 2 seconds.</param>
        /// <param name="progress">Receives the job after every read.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job as it ended.</returns>
        /// <exception cref="TimeoutException">The job has not ended in time. It goes on.</exception>
        /// <exception cref="PepperXException">There is no such job (404).</exception>
        /// <exception cref="ArgumentOutOfRangeException">The poll interval is not positive, or the timeout is
        /// negative.</exception>
        public Task<StorageJob> WaitForStorageJobAsync(string id, TimeSpan? timeout = null, TimeSpan? pollInterval = null, IProgress<StorageJob>? progress = null, CancellationToken token = default)
        {
            return StorageHelper.WaitForJobAsync(ReadStorageJobAsync, id, timeout, pollInterval, progress, token);
        }

        /// <summary>
        /// Work out how to even out the volumes (<c>RebalancePlanCreate</c>). Nothing moves. Read the plan until it is
        /// <see cref="RebalancePlanStateEnum.Ready"/>, then execute it.
        /// </summary>
        /// <param name="tolerancePercent">Difference allowed between the fullest and the emptiest volume, 1 to 50. Null
        /// uses the setting of the node.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The plan, in state <see cref="RebalancePlanStateEnum.Planning"/>.</returns>
        /// <exception cref="PepperXException">The tolerance is out of range (400).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<RebalancePlan> CreateRebalancePlanAsync(int? tolerancePercent = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.RebalancePlanCreate, null, null, new { TolerancePercent = tolerancePercent }, token).ConfigureAwait(false);
            return Require<RebalancePlan>(response);
        }

        /// <summary>
        /// List rebalance plans (<c>RebalancePlanList</c>).
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed or does not apply (400).</exception>
        public async Task<EnumerationResult<RebalancePlan>> EnumerateRebalancePlansAsync(RebalancePlanQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.RebalancePlanList, null, null, query ?? new RebalancePlanQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<RebalancePlan>>(response);
        }

        /// <summary>
        /// Read a rebalance plan (<c>RebalancePlanRead</c>).
        /// </summary>
        /// <param name="id">Identifier of the plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The plan, or null when it does not exist.</returns>
        public async Task<RebalancePlan?> ReadRebalancePlanAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.RebalancePlanRead, null, Id(id), null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<RebalancePlan>(response);
        }

        /// <summary>
        /// Start the moves of a plan that is <see cref="RebalancePlanStateEnum.Ready"/> (<c>RebalancePlanExecute</c>).
        /// </summary>
        /// <param name="id">Identifier of the plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The plan.</returns>
        /// <exception cref="PepperXException">There is no such plan (404), or it is not ready, or another plan is active
        /// (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<RebalancePlan> ExecuteRebalancePlanAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.RebalancePlanExecute, null, Id(id), null, token).ConfigureAwait(false);
            return Require<RebalancePlan>(response);
        }

        /// <summary>
        /// Pause a running plan (<c>RebalancePlanPause</c>). Moves in progress finish.
        /// </summary>
        /// <param name="id">Identifier of the plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The plan.</returns>
        /// <exception cref="PepperXException">There is no such plan (404), or it does not run (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<RebalancePlan> PauseRebalancePlanAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.RebalancePlanPause, null, Id(id), null, token).ConfigureAwait(false);
            return Require<RebalancePlan>(response);
        }

        /// <summary>
        /// Go on with a paused plan (<c>RebalancePlanResume</c>).
        /// </summary>
        /// <param name="id">Identifier of the plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The plan.</returns>
        /// <exception cref="PepperXException">There is no such plan (404), or it is not paused (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<RebalancePlan> ResumeRebalancePlanAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.RebalancePlanResume, null, Id(id), null, token).ConfigureAwait(false);
            return Require<RebalancePlan>(response);
        }

        /// <summary>
        /// Give up a plan (<c>RebalancePlanCancel</c>). Completed moves stay.
        /// </summary>
        /// <param name="id">Identifier of the plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The plan.</returns>
        /// <exception cref="PepperXException">There is no such plan (404), or it has ended (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<RebalancePlan> CancelRebalancePlanAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.RebalancePlanCancel, null, Id(id), null, token).ConfigureAwait(false);
            return Require<RebalancePlan>(response);
        }

        /// <summary>
        /// Try the failed moves of a plan again (<c>RebalancePlanRetry</c>).
        /// </summary>
        /// <param name="id">Identifier of the plan.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The plan.</returns>
        /// <exception cref="PepperXException">There is no such plan (404), or it has none, or has not ended, or another
        /// plan is active (409).</exception>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode (409).</exception>
        public async Task<RebalancePlan> RetryRebalancePlanAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.RebalancePlanRetry, null, Id(id), null, token).ConfigureAwait(false);
            return Require<RebalancePlan>(response);
        }

        /// <summary>
        /// List the moves of a rebalance plan (<c>RebalanceMoveList</c>).
        /// </summary>
        /// <param name="planId">Identifier of the plan.</param>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">There is no such plan (404), or a filter or order is malformed or does not
        /// apply (400).</exception>
        public async Task<EnumerationResult<RebalanceMove>> EnumerateRebalanceMovesAsync(string planId, RebalanceMoveQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.RebalanceMoveList, null, Id(planId), query ?? new RebalanceMoveQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<RebalanceMove>>(response);
        }

        /// <summary>
        /// Enumerate every move of a rebalance plan that matches the query, across pages.
        /// </summary>
        /// <param name="planId">Identifier of the plan.</param>
        /// <param name="query">Filters, order, and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records, in the order of the query.</returns>
        public IAsyncEnumerable<RebalanceMove> AllRebalanceMovesAsync(string planId, RebalanceMoveQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<RebalanceMoveQuery, RebalanceMove>((page, cancel) => EnumerateRebalanceMovesAsync(planId, page, cancel), query, token);
        }

        #endregion

        #region Private-Methods

        private static string Id(string value)
        {
            if (String.IsNullOrEmpty(value)) throw new ArgumentException("An identifier is required.", nameof(value));
            return value;
        }

        #endregion
    }
}
