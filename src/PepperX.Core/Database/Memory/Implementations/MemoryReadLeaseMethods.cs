namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;

    /// <summary>
    /// Memory-mode read leases (D16): not needed, because a reader holds the immutable payload until it
    /// finishes, so deletes never wait. Acquisition still resolves the live extent (so callers learn which
    /// extent they read) and returns a fresh lease identifier; nothing is tracked, renewals succeed, counts are
    /// zero, and purges remove nothing.
    /// </summary>
    public sealed class MemoryReadLeaseMethods : IReadLeaseMethods
    {
        #region Private-Members

        private readonly MemoryStore _Store;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a store.
        /// </summary>
        /// <param name="store">Store.</param>
        public MemoryReadLeaseMethods(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Resolve the live extent for a key and return it with an untracked lease identifier.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="nodeId">Node identifier (unused).</param>
        /// <param name="ttlSeconds">Lease time-to-live (unused).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The acquisition, or null when there is no live extent.</returns>
        public async Task<LeaseAcquisition?> AcquireForActiveExtentAsync(string containerId, string key, string nodeId, int ttlSeconds, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            MemoryContainer? container = _Store.GetContainer(containerId);
            if (container == null) return null;
            MemoryEntry? entry = await _Store.GetLiveEntryAsync(container, key, token).ConfigureAwait(false);
            if (entry == null) return null;
            Extent extent = entry.ToExtent();
            return new LeaseAcquisition(extent, IdGenerator.GenerateLeaseId());
        }

        /// <summary>
        /// Always succeeds.
        /// </summary>
        /// <param name="leaseId">Lease identifier.</param>
        /// <param name="ttlSeconds">Lease time-to-live.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True.</returns>
        public Task<bool> RenewAsync(string leaseId, int ttlSeconds, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(leaseId)) throw new ArgumentNullException(nameof(leaseId));
            return Task.FromResult(true);
        }

        /// <summary>
        /// No-op.
        /// </summary>
        /// <param name="leaseId">Lease identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task ReleaseAsync(string leaseId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(leaseId)) throw new ArgumentNullException(nameof(leaseId));
            return Task.CompletedTask;
        }

        /// <summary>
        /// Always zero: nothing waits on readers in Memory mode.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Zero.</returns>
        public Task<long> CountActiveForExtentAsync(string extentId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            return Task.FromResult(0L);
        }

        /// <summary>
        /// Nothing to purge.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Zero.</returns>
        public Task<int> PurgeExpiredAsync(CancellationToken token = default)
        {
            return Task.FromResult(0);
        }

        /// <summary>
        /// Nothing to purge.
        /// </summary>
        /// <param name="nodeId">Node identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Zero.</returns>
        public Task<int> PurgeForNodeAsync(string nodeId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            return Task.FromResult(0);
        }

        #endregion
    }
}
