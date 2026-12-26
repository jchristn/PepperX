namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;

    /// <summary>
    /// The OpenNFS state store a PepperX controller gives its NFS servers (FILE_PROTOCOLS_PLAN.md F11, FP5): everything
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
        /// Record a recall request for every delegation another instance granted on the file that conflicts with a change about
        /// to be made through <paramref name="instanceId"/> or outside NFS (RFC 8881 10.2). The OpenNFS 0.4.0 store member
        /// (L8); declared here so PepperX calls it before the package that declares it ships.
        /// </summary>
        /// <param name="fileKey">File key.</param>
        /// <param name="instanceId">The instance making the change; its own delegations are not included.</param>
        /// <param name="kind">Whether the change reads or writes.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The conflicting delegations, each now with a recall request.</returns>
        Task<IReadOnlyList<NfsStateDelegation>> RequestDelegationRecallAsync(string fileKey, string instanceId, NfsStateIoKind kind, DateTimeOffset now, CancellationToken token);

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
    }
}
