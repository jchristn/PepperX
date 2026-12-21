namespace PepperX.Warden.Core.Backend
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Reads which snapshots and backups a node holds for a container (S10 in <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>), so
    /// Warden can record their owner before it deletes the container. Implementations are thread-safe.
    /// </summary>
    public interface IBackendOwnershipReader
    {
        /// <summary>
        /// The IDs of every snapshot the node holds of a container, by its backend name.
        /// </summary>
        /// <param name="backendName">Backend container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The snapshot IDs; empty when there are none or the node keeps no snapshots. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="backendName"/> is null or empty.</exception>
        /// <exception cref="BackendUnavailableException">The node did not answer, or answered something unreadable.</exception>
        Task<List<string>> ListSnapshotIdsAsync(string backendName, CancellationToken token = default);

        /// <summary>
        /// The IDs of every backup the node holds of a container, by its backend name.
        /// </summary>
        /// <param name="backendName">Backend container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The backup IDs; empty when there are none or the node keeps no backups. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="backendName"/> is null or empty.</exception>
        /// <exception cref="BackendUnavailableException">The node did not answer, or answered something unreadable.</exception>
        Task<List<string>> ListBackupIdsAsync(string backendName, CancellationToken token = default);
    }
}
