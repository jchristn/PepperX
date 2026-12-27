namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Server;
    using PepperX.Core.Enums;

    /// <summary>
    /// The OpenCIFS shared state store a PepperX controller gives its SMB servers (archive/FILE_PROTOCOLS_PLAN.md F11, FP5): share modes,
    /// delete-pending state, byte-range locks, oplocks, and file and directory leases, compared and swapped per file, with
    /// instance leases and break delivery between instances. In Durable mode the state is in PostgreSQL and breaks travel
    /// between controllers over PostgreSQL notifications; in Memory mode both are in process memory on the one node.
    /// </summary>
    /// <remarks>
    /// Thread safety: every member may be called concurrently from many threads and, in Durable mode, many controllers.
    /// </remarks>
    public interface IClusterCifsStateStore : IOpenCifsSharedStateStore, IAsyncDisposable
    {
        /// <summary>
        /// Takes NFSv4 delegations back before an open or lock that they are in the way of. Null when there are none.
        /// </summary>
        NfsCachingGrantHolder? Delegations { get; set; }

        /// <summary>
        /// The controller this store object writes for. Instances registered through it name this node as their owner.
        /// </summary>
        string NodeId { get; }

        /// <summary>
        /// Resolves an SMB file key to the object it names, so state rows carry the container and object ID. The default
        /// treats the volume identifier as the container ID and the file ID as the object ID, which is how the SMB frontend
        /// (FP8) builds keys. Null, or a resolver that returns null, leaves them unset.
        /// </summary>
        Func<OpenCifsSharedFileKey, FileStateObjectReference?>? FileKeyResolver { get; set; }

        /// <summary>
        /// Renew the lease of every live instance <see cref="NodeId"/> owns. A lapsed instance is not revived.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Instances renewed.</returns>
        Task<int> RenewNodeAsync(CancellationToken token);

        /// <summary>
        /// Remove break requests older than <paramref name="olderThan"/> that no instance answered (their requester gave up).
        /// </summary>
        /// <param name="olderThan">Age.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Requests removed.</returns>
        Task<int> PurgeBreakRequestsAsync(TimeSpan olderThan, CancellationToken token);

        /// <summary>
        /// An open of the file by another client whose share mode does not allow an access, or null.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="access">What is wanted.</param>
        /// <param name="clientId">The client that asks, whose own opens do not count; empty for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The open that refuses, or null. In Durable mode the NFS store answers for both protocols and this is null.</returns>
        Task<FileShareHolder?> FindShareHolderAsync(string containerId, long objectId, FileShareAccessEnum access, string clientId, CancellationToken token);

        /// <summary>
        /// Count the state held.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Counts.</returns>
        Task<FileStateStatistics> ReadStatisticsAsync(CancellationToken token);

        /// <summary>
        /// Read the state of a file for a server outside the cluster.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The state.</returns>
        Task<CifsFileView> ReadAsync(OpenCifsSharedFileKey file, CancellationToken token);

        /// <summary>
        /// Replace what a server outside the cluster holds on a file. What others hold stays, and an addition that conflicts with it
        /// is refused.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <param name="own">What the instance holds from now on.</param>
        /// <param name="guard">What must hold; names the instance.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Outcome.</returns>
        /// <exception cref="FileStateRefusedException">When the guard does not hold.</exception>
        Task<CifsReplaceOutcomeEnum> ReplaceOwnAsync(OpenCifsSharedFileKey file, CifsOwnState own, FileStateGuard guard, CancellationToken token);

        /// <summary>
        /// Release everything an instance holds and end its lease.
        /// </summary>
        /// <param name="instanceId">The instance.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task ReleaseAsync(string instanceId, CancellationToken token);

        /// <summary>
        /// Everything clients hold: each open, and the locks of each lock owner on each file.
        /// </summary>
        /// <param name="filter">Which ones.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records, in no order.</returns>
        Task<List<FileHoldRecord>> ListHoldsAsync(FileHoldFilter filter, DateTimeOffset now, CancellationToken token);

        /// <summary>
        /// Remove the byte-range locks taken through an open. The server that serves the client keeps none of its own, so this is all.
        /// </summary>
        /// <param name="file">File.</param>
        /// <param name="openId">Open.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when other changes of the file kept coming first.</returns>
        Task<bool> ReleaseLocksAsync(OpenCifsSharedFileKey file, string openId, CancellationToken token);
    }
}
