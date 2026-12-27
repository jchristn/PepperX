namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Models;

    /// <summary>
    /// Memory-mode implementation of <see cref="IDeferredDeleteMethods"/> (archive/FILE_PROTOCOLS_PLAN.md F26) over
    /// <see cref="MemoryStore.Unlinked"/>. Thread-safe.
    /// </summary>
    public sealed class MemoryDeferredDeleteMethods : IDeferredDeleteMethods
    {
        #region Private-Members

        private readonly MemoryStore _Store;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Memory store.</param>
        public MemoryDeferredDeleteMethods(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public Task RegisterHandleAsync(FsOpenHandle handle, TimeSpan lease, DateTimeOffset now, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(handle);
            if (String.IsNullOrEmpty(handle.HandleKey)) throw new ArgumentException("A handle needs a key.", nameof(handle));
            if (String.IsNullOrEmpty(handle.NodeId)) throw new ArgumentException("A handle needs a node.", nameof(handle));
            if (lease <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lease));
            _Store.Unlinked.AddHandle(handle, lease, now);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<bool> ReleaseHandleAsync(string handleKey, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(handleKey)) throw new ArgumentNullException(nameof(handleKey));
            return Task.FromResult(_Store.Unlinked.RemoveHandle(handleKey));
        }

        /// <inheritdoc />
        public Task<bool> RenewAsync(string nodeId, TimeSpan lease, DateTimeOffset now, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            return Task.FromResult(_Store.Unlinked.Renew(nodeId, lease, now));
        }

        /// <inheritdoc />
        public Task<bool> IsOpenAsync(string containerId, long objectId, DateTimeOffset now, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            return Task.FromResult(_Store.Unlinked.IsOpen(containerId, objectId, now));
        }

        /// <inheritdoc />
        public async Task<bool> DeferIfOpenAsync(string containerId, long objectId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (!_Store.Unlinked.HasHandles(containerId, objectId)) return false;
            if (_Store.Unlinked.GetRow(objectId) != null) return true;
            MemoryContainer? container = _Store.GetContainer(containerId);
            MemoryObjectLocation? location = _Store.LocateObject(objectId);
            if (container == null || location == null || container.IsVersioned()) return false;
            using (MemoryKeyLock held = await _Store.LockKeyAsync(container, location.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Store.GetEntryIncludingExpired(container, location.Key);
                if (entry == null || entry.Metadata.ObjectId != objectId || entry.ValueType != ValueTypeEnum.String) return false;
                return _Store.UnlinkEntry(container, entry) != null;
            }
        }

        /// <inheritdoc />
        public Task<int> ExpireHandlesAsync(DateTimeOffset now, CancellationToken token = default)
        {
            return Task.FromResult(_Store.Unlinked.ExpireHandles(now));
        }

        /// <inheritdoc />
        public Task<DeferredDeleteReap> ReapAsync(DateTimeOffset now, int limit, string? containerId, long? objectId, bool force, CancellationToken token = default)
        {
            if (limit < 1) limit = 1;
            DeferredDeleteReap result = new DeferredDeleteReap();
            int expired;
            List<Extent> taken = _Store.Unlinked.Take(now, limit, containerId, objectId, force, out expired);
            result.HandlesExpired = expired;
            foreach (Extent row in taken) result.Tombstoned.Add(_Store.TombstoneUnlinked(row));
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<FsDeferredDelete>> ListAsync(string? containerId, int limit, CancellationToken token = default)
        {
            if (limit < 1) limit = 1;
            return Task.FromResult<IReadOnlyList<FsDeferredDelete>>(_Store.Unlinked.List(containerId, limit));
        }

        /// <inheritdoc />
        public Task<FsDeferredDeleteStatistics> ReadStatisticsAsync(CancellationToken token = default)
        {
            return Task.FromResult(_Store.Unlinked.Statistics());
        }

        #endregion
    }
}
