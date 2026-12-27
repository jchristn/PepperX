namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;

    /// <summary>
    /// The OpenNFS state store a PepperX controller gives its NFS servers (archive/FILE_PROTOCOLS_PLAN.md F11, FP5): everything
    /// <see cref="INfsStateStore"/> requires, plus the instance lease a controller renews, so that the janitor can tell a
    /// failed controller and hand its state to a grace period. In Durable mode the state is in PostgreSQL and every controller
    /// sees it; in Memory mode it is in process memory on the one node.
    /// </summary>
    /// <remarks>
    /// Thread safety: every member may be called concurrently from many threads and, in Durable mode, many controllers.
    /// A host registers each NFS server instance (normally one per controller, named by the controller's node ID) before it
    /// accepts traffic. After a restart with the same instance ID, the host first reports the restart through
    /// <see cref="NfsClusterGraceCoordinator.ReportInstanceRestartedAsync"/> and then registers.
    /// </remarks>
    public interface IClusterNfsStateStore : INfsStateStore, IAsyncDisposable
    {
        /// <summary>
        /// The controller this store object writes for. Rows it records name this node as their owner.
        /// </summary>
        string NodeId { get; }

        /// <summary>
        /// Resolves an NFS file key (<see cref="NfsStateFileKeys"/>) to the object it names, so state rows carry the container
        /// and object ID. Null, or a resolver that returns null, leaves them unset. Set by the NFS frontend (FP7).
        /// </summary>
        Func<string, FileStateObjectReference?>? FileKeyResolver { get; set; }

        /// <summary>
        /// Asked before state is given that a delegation of another client is in the way of. Null when nothing changes files but NFS.
        /// </summary>
        NfsCachingGrantHolder? Delegations { get; set; }

        /// <summary>
        /// Whether a client of this controller has a delegation of an object. Answers from memory; it may say yes when the delegation
        /// has just gone.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <returns>True if so.</returns>
        bool HasDelegationHere(long objectId);

        /// <summary>
        /// Ask for the delegations of an object, on every controller, and drop those that nobody can return any more: their client or
        /// instance is gone, or they were asked for long ago (<see cref="NfsCachingGrantHolder.RevokeAfter"/>). Asking again is harmless.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="sparedInstance">Instance whose delegations stay, or null.</param>
        /// <param name="sparedClient">Client whose delegations stay, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Those still held, without the spared ones.</returns>
        Task<IReadOnlyList<NfsStateDelegation>> RecallDelegationsAsync(string containerId, long objectId, string? sparedInstance, string? sparedClient, CancellationToken token);

        /// <summary>
        /// Register an NFS server instance owned by <see cref="NodeId"/> and start its lease, or restart the lease of one already
        /// registered.
        /// </summary>
        /// <param name="instanceId">Instance identifier, 1 to 256 characters.</param>
        /// <param name="leaseDuration">How long the registration lasts without renewal. Positive.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="instanceId"/> is null or empty.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="leaseDuration"/> is not positive or the identifier is too long.</exception>
        Task RegisterInstanceAsync(string instanceId, TimeSpan leaseDuration, CancellationToken token);

        /// <summary>
        /// Renew one instance's lease.
        /// </summary>
        /// <param name="instanceId">Instance identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the instance was live and is renewed; false when it is unknown or its lease already lapsed.</returns>
        Task<bool> RenewInstanceAsync(string instanceId, CancellationToken token);

        /// <summary>
        /// Renew the lease of every live instance <see cref="NodeId"/> owns. A lapsed instance is not revived.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Instances renewed.</returns>
        Task<int> RenewNodeAsync(CancellationToken token);

        /// <summary>
        /// Whether the store still holds NFS state (clients, opens, or locks) recorded by an instance, which a controller
        /// that restarts under the same instance ID must hand to a grace period before it serves (FP7). The default answers
        /// false, for a store that does not outlive the process.
        /// </summary>
        /// <param name="instanceId">Instance identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when state is held.</returns>
        Task<bool> HasInstanceStateAsync(string instanceId, CancellationToken token)
        {
            return Task.FromResult(false);
        }

        /// <summary>
        /// Unregister an instance that is shutting down cleanly and remove every client record, open, lock, lock owner, and
        /// delegation it holds. Its clients start over elsewhere; no grace period is begun.
        /// </summary>
        /// <param name="instanceId">Instance identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task UnregisterInstanceAsync(string instanceId, CancellationToken token);

        /// <summary>
        /// The registered instances whose lease has lapsed at <paramref name="now"/> and whose state is still held. Until the
        /// janitor hands that state to a grace period, it keeps conflicting, whatever the clients' own leases say.
        /// </summary>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Instance identifiers.</returns>
        Task<IReadOnlyList<string>> ListLapsedInstancesAsync(DateTimeOffset now, CancellationToken token);

        /// <summary>
        /// An open of the file by another client whose share mode does not allow an access, or null.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="fileKey">The file's NFS state key.</param>
        /// <param name="access">What is wanted.</param>
        /// <param name="clientId">The client that asks, whose own opens do not count; empty for none.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The open that refuses, or null. In Durable mode SMB opens count too; in Memory mode the SMB store knows those.</returns>
        Task<FileShareHolder?> FindShareHolderAsync(string containerId, long objectId, string fileKey, FileShareAccessEnum access, string clientId, DateTimeOffset now, CancellationToken token);

        /// <summary>
        /// The delegations held on the files of a container, oldest first.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="clientKey">Only this client's, or null.</param>
        /// <param name="maxResults">Most delegations.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The delegations.</returns>
        Task<IReadOnlyList<NfsStateDelegation>> ListDelegationsAsync(string containerId, string? clientKey, int maxResults, CancellationToken token);

        /// <summary>
        /// Count the state held.
        /// </summary>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Counts.</returns>
        Task<FileStateStatistics> ReadStatisticsAsync(DateTimeOffset now, CancellationToken token);

        /// <summary>
        /// Take a byte-range lock for a server outside the cluster.
        /// </summary>
        /// <param name="lockRequest">The lock.</param>
        /// <param name="identity">Who may reclaim an NLM lock after a failure; null for a client with a record.</param>
        /// <param name="reclaimKey">The NFSv4 lock owner to record with the lock, so it can be reclaimed; null for NLM.</param>
        /// <param name="now">Current time.</param>
        /// <param name="guard">What must hold.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        /// <exception cref="FileStateRefusedException">When the guard does not hold.</exception>
        Task<NfsStateLockResult> TryAcquireLockAsync(NfsStateLock lockRequest, string? identity, string? reclaimKey, DateTimeOffset now, FileStateGuard guard, CancellationToken token);

        /// <summary>
        /// Set the ranges a lock owner of a server outside the cluster holds on a file: after an unlock, and after a lock whose
        /// answer was lost. When another owner holds any of them by now, the owner is left with none.
        /// </summary>
        /// <param name="owner">A lock that names the file, the client, and the owner; its range is not used.</param>
        /// <param name="identity">Who may reclaim an NLM lock after a failure; null for a client with a record.</param>
        /// <param name="ranges">All the owner holds; empty releases everything.</param>
        /// <param name="reclaimKey">The NFSv4 lock owner recorded with the locks; null for NLM.</param>
        /// <param name="now">Current time.</param>
        /// <param name="guard">What must hold.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the ranges were lost to another owner.</returns>
        /// <exception cref="FileStateRefusedException">When the guard does not hold.</exception>
        Task<bool> SetLocksAsync(NfsStateLock owner, string? identity, IReadOnlyList<NfsStateLock> ranges, string? reclaimKey, DateTimeOffset now, FileStateGuard guard, CancellationToken token);

        /// <summary>
        /// Add an open for a server outside the cluster.
        /// </summary>
        /// <param name="open">The open.</param>
        /// <param name="scope">Which opens may conflict.</param>
        /// <param name="now">Current time.</param>
        /// <param name="guard">What must hold.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        /// <exception cref="FileStateRefusedException">When the guard does not hold.</exception>
        Task<NfsStateOpenResult> TryAddOpenAsync(NfsStateOpen open, NfsStateConflictScope scope, DateTimeOffset now, FileStateGuard guard, CancellationToken token);

        /// <summary>
        /// Change the share modes of an open of a server outside the cluster.
        /// </summary>
        /// <param name="openKey">The open.</param>
        /// <param name="shareAccess">Access: 1 read, 2 write, 3 both.</param>
        /// <param name="shareDeny">Denied to others: 0 none to 3 both.</param>
        /// <param name="guard">What must hold.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="FileStateRefusedException">When the guard does not hold.</exception>
        Task UpdateOpenAsync(string openKey, uint shareAccess, uint shareDeny, FileStateGuard guard, CancellationToken token);

        /// <summary>
        /// Remove an open of a server outside the cluster.
        /// </summary>
        /// <param name="openKey">The open.</param>
        /// <param name="guard">What must hold.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="FileStateRefusedException">When the guard does not hold.</exception>
        Task RemoveOpenAsync(string openKey, FileStateGuard guard, CancellationToken token);

        /// <summary>
        /// Register or renew a client of a server outside the cluster.
        /// </summary>
        /// <param name="client">The client.</param>
        /// <param name="guard">What must hold.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="FileStateRefusedException">When the guard does not hold.</exception>
        Task UpsertClientAsync(NfsStateClient client, FileStateGuard guard, CancellationToken token);

        /// <summary>
        /// Remove a client of a server outside the cluster, with its state.
        /// </summary>
        /// <param name="clientKey">The client.</param>
        /// <param name="guard">What must hold.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="FileStateRefusedException">When the guard does not hold.</exception>
        Task RemoveClientAsync(string clientKey, FileStateGuard guard, CancellationToken token);

        /// <summary>
        /// Everything clients hold: each open, and the locks of each lock owner on each file.
        /// </summary>
        /// <param name="filter">Which ones.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records, in no order.</returns>
        Task<List<FileHoldRecord>> ListHoldsAsync(FileHoldFilter filter, DateTimeOffset now, CancellationToken token);

        /// <summary>
        /// Take pending notifications to send, so that no other server sends them. Those whose clients locked through a server
        /// outside the cluster are for such servers to send: they are what those clients can reach, and know.
        /// </summary>
        /// <param name="claimant">Who sends: a node ID or an instance ID.</param>
        /// <param name="sending">Whether the claimant still sends what it claimed: those stay its own and are not returned.
        /// Otherwise it stopped before it was done, and they are returned again.</param>
        /// <param name="remote">Whether the claimant is a server outside the cluster.</param>
        /// <param name="duration">How long the claim lasts without another call.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What to send now.</returns>
        Task<IReadOnlyList<NfsStateClientNotification>> ClaimClientNotificationsAsync(string claimant, bool sending, bool remote, TimeSpan duration, DateTimeOffset now, CancellationToken token);
    }
}
