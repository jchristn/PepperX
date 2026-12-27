namespace PepperX.Core.Database
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;

    /// <summary>
    /// The per-controller entry cache (archive/FILE_PROTOCOLS_PLAN.md FP3.2, MULTIPROTOCOL_STORAGE_LAYOUT.md 4.8): container and key to
    /// the object the key resolved to, with the container's namespace generation at that moment. The database trusts an entry
    /// only while the generation is unchanged (renames and the removal of a live object's name raise it, on any controller) and
    /// the object is still current, and otherwise resolves the path again; so a stale entry costs a lookup, never a wrong
    /// answer. Object events drop entries early. When it holds more than its capacity it starts over. This type is thread-safe.
    /// </summary>
    public sealed class EntryCache
    {
        #region Public-Members

        /// <summary>
        /// Most entries kept; read on every insert, so it can follow a live setting. 0 turns the cache off.
        /// </summary>
        public Func<int> Capacity
        {
            get
            {
                return _Capacity;
            }
            set
            {
                _Capacity = value ?? throw new ArgumentNullException(nameof(value));
            }
        }

        /// <summary>
        /// Entries held.
        /// </summary>
        public long Count => Interlocked.Read(ref _Count);

        /// <summary>
        /// Lookups that found an entry.
        /// </summary>
        public long Hits => Interlocked.Read(ref _Hits);

        /// <summary>
        /// Lookups that found none.
        /// </summary>
        public long Misses => Interlocked.Read(ref _Misses);

        #endregion

        #region Private-Members

        private const int _DefaultCapacity = 100000;
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, EntryCacheItem>> _Containers = new ConcurrentDictionary<string, ConcurrentDictionary<string, EntryCacheItem>>(StringComparer.Ordinal);
        private Func<int> _Capacity = () => _DefaultCapacity;
        private long _Count = 0;
        private long _Hits = 0;
        private long _Misses = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The entry for a key, if held.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="key">Key.</param>
        /// <returns>The entry, or null.</returns>
        public EntryCacheItem? Get(string containerId, string key)
        {
            if (containerId == null || key == null) return null;
            ConcurrentDictionary<string, EntryCacheItem>? keys;
            EntryCacheItem? item;
            if (_Containers.TryGetValue(containerId, out keys) && keys.TryGetValue(key, out item))
            {
                Interlocked.Increment(ref _Hits);
                return item;
            }
            Interlocked.Increment(ref _Misses);
            return null;
        }

        /// <summary>
        /// Remember what a key resolved to.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="key">Key.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="generation">The container's namespace generation read in the same statement.</param>
        public void Put(string containerId, string key, long objectId, long generation)
        {
            if (containerId == null || key == null || objectId <= 0) return;
            int capacity = _Capacity();
            if (capacity <= 0)
            {
                if (Count > 0) Clear();
                return;
            }
            if (Count >= capacity) Clear();
            ConcurrentDictionary<string, EntryCacheItem> keys = _Containers.GetOrAdd(containerId, _ => new ConcurrentDictionary<string, EntryCacheItem>(StringComparer.Ordinal));
            EntryCacheItem item = new EntryCacheItem(objectId, generation);
            bool added = false;
            keys.AddOrUpdate(key, _ => { added = true; return item; }, (_, _) => item);
            if (added) Interlocked.Increment(ref _Count);
        }

        /// <summary>
        /// Drop a key.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="key">Key.</param>
        public void Forget(string containerId, string key)
        {
            if (containerId == null || key == null) return;
            ConcurrentDictionary<string, EntryCacheItem>? keys;
            if (_Containers.TryGetValue(containerId, out keys) && keys.TryRemove(key, out _)) Interlocked.Decrement(ref _Count);
        }

        /// <summary>
        /// Drop every key of a container.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        public void ForgetContainer(string containerId)
        {
            if (containerId == null) return;
            ConcurrentDictionary<string, EntryCacheItem>? keys;
            if (_Containers.TryRemove(containerId, out keys)) Interlocked.Add(ref _Count, -keys.Count);
        }

        /// <summary>
        /// Drop everything.
        /// </summary>
        public void Clear()
        {
            _Containers.Clear();
            Interlocked.Exchange(ref _Count, 0);
        }

        /// <summary>
        /// An object event from this or another controller: a key that went away, or a container whose names changed together,
        /// is dropped. Fast, never throws; suitable for <see cref="ObjectEventBus.AddObserver"/>.
        /// </summary>
        /// <param name="evt">The event.</param>
        public void Observe(ObjectEvent evt)
        {
            if (evt == null) return;
            switch (evt.EventType)
            {
                case ObjectEventTypeEnum.Deleted:
                case ObjectEventTypeEnum.Expired:
                    Forget(evt.ContainerId, evt.Key);
                    break;
                case ObjectEventTypeEnum.SnapshotRolledBack:
                case ObjectEventTypeEnum.BackupRestored:
                case ObjectEventTypeEnum.Renamed:
                    ForgetContainer(evt.ContainerId);
                    break;
            }
        }

        #endregion
    }
}
