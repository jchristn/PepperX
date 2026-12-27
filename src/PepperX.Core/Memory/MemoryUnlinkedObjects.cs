namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Unlink while open in a memory store (archive/FILE_PROTOCOLS_PLAN.md F26, FP3.11): the open handles file protocol hosts record by
    /// object ID, the lease of each controller that holds them, and the objects whose last name went while a handle was open.
    /// Memory mode has one controller, so only handles recorded here count (the Memory NFS and SMB state stores do not record
    /// object IDs). Thread-safe: one lock guards everything.
    /// </summary>
    public sealed class MemoryUnlinkedObjects
    {
        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Dictionary<string, FsOpenHandle> _Handles = new Dictionary<string, FsOpenHandle>(StringComparer.Ordinal);
        private readonly Dictionary<long, HashSet<string>> _HandlesOf = new Dictionary<long, HashSet<string>>();
        private readonly Dictionary<string, DateTimeOffset> _Leases = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        private readonly Dictionary<long, MemoryUnlinkedObject> _Objects = new Dictionary<long, MemoryUnlinkedObject>();
        private readonly Dictionary<string, long> _ByRowId = new Dictionary<string, long>(StringComparer.Ordinal);

        #endregion

        #region Public-Members

        /// <summary>
        /// Raised, outside the lock, when an object is unlinked while open (not when an unlinked object's row is replaced).
        /// </summary>
        public event Action<MemoryUnlinkedObject>? Unlinked;

        /// <summary>
        /// Raised, outside the lock, for each unlinked object taken to be freed.
        /// </summary>
        public event Action<Extent>? Taken;

        /// <summary>
        /// Called with the entry of an object that was freed, or whose content was replaced; it releases what the entry was charged.
        /// </summary>
        internal Action<MemoryEntry>? Freed { get; set; } = null;

        /// <summary>
        /// Whether a client has an object open over NFS or SMB, which holds it as a handle does; null when nothing serves them.
        /// </summary>
        internal Func<string, long, bool>? OpenElsewhere { get; set; } = null;

        /// <summary>
        /// Handles recorded.
        /// </summary>
        internal int HandleCount
        {
            get
            {
                lock (_Lock)
                {
                    return _Handles.Count;
                }
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty.
        /// </summary>
        public MemoryUnlinkedObjects()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a handle and start or renew its controller's lease.
        /// </summary>
        /// <param name="handle">Handle; its key must be new.</param>
        /// <param name="lease">Lease length.</param>
        /// <param name="now">Current time.</param>
        /// <exception cref="ArgumentException">The handle key is already recorded.</exception>
        public void AddHandle(FsOpenHandle handle, TimeSpan lease, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(handle);
            lock (_Lock)
            {
                if (_Handles.ContainsKey(handle.HandleKey)) throw new ArgumentException("Handle " + handle.HandleKey + " is already recorded.", nameof(handle));
                _Handles[handle.HandleKey] = handle;
                HashSet<string>? keys;
                if (!_HandlesOf.TryGetValue(handle.ObjectId, out keys)) _HandlesOf[handle.ObjectId] = keys = new HashSet<string>(StringComparer.Ordinal);
                keys.Add(handle.HandleKey);
                _Leases[handle.NodeId] = now + lease;
            }
        }

        /// <summary>
        /// Remove a handle.
        /// </summary>
        /// <param name="handleKey">Handle key.</param>
        /// <returns>True when it was recorded.</returns>
        public bool RemoveHandle(string handleKey)
        {
            lock (_Lock)
            {
                return RemoveHandleLocked(handleKey);
            }
        }

        /// <summary>
        /// Renew a controller's lease unless it lapsed.
        /// </summary>
        /// <param name="nodeId">Controller.</param>
        /// <param name="lease">Lease length.</param>
        /// <param name="now">Current time.</param>
        /// <returns>True when renewed.</returns>
        public bool Renew(string nodeId, TimeSpan lease, DateTimeOffset now)
        {
            lock (_Lock)
            {
                DateTimeOffset expires;
                if (!_Leases.TryGetValue(nodeId, out expires) || expires <= now) return false;
                _Leases[nodeId] = now + lease;
                return true;
            }
        }

        /// <summary>
        /// Whether any handle names the object, whatever its lease (the deferral decision).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="objectId">Object ID.</param>
        /// <returns>True when a handle names it.</returns>
        public bool HasHandles(string containerId, long objectId)
        {
            lock (_Lock)
            {
                return HasHandlesLocked(containerId, objectId, null);
            }
        }

        /// <summary>
        /// Whether a handle whose controller holds a lease at <paramref name="now"/> names the object.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="now">Current time.</param>
        /// <returns>True when open.</returns>
        public bool IsOpen(string containerId, long objectId, DateTimeOffset now)
        {
            lock (_Lock)
            {
                return HasHandlesLocked(containerId, objectId, now);
            }
        }

        /// <summary>
        /// Hold an object whose last name just went. Caller holds the key's stripe.
        /// </summary>
        /// <param name="item">The object.</param>
        public void Add(MemoryUnlinkedObject item)
        {
            ArgumentNullException.ThrowIfNull(item);
            bool added;
            lock (_Lock)
            {
                MemoryUnlinkedObject? previous;
                added = !_Objects.TryGetValue(item.Row.ObjectId, out previous);
                if (previous != null) _ByRowId.Remove(previous.Row.Id);
                _Objects[item.Row.ObjectId] = item;
                _ByRowId[item.Row.Id] = item.Row.ObjectId;
            }
            if (added) Unlinked?.Invoke(item);
        }

        /// <summary>
        /// A copy of an unlinked object's current row, or null.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <returns>Row copy, or null.</returns>
        public Extent? GetRow(long objectId)
        {
            lock (_Lock)
            {
                MemoryUnlinkedObject? item;
                return _Objects.TryGetValue(objectId, out item) ? MemoryStore.CopyExtent(item.Row) : null;
            }
        }

        /// <summary>
        /// A copy of an unlinked object's current row by its row ID, or null.
        /// </summary>
        /// <param name="rowId">Row (extent) ID.</param>
        /// <returns>Row copy, or null.</returns>
        public Extent? GetRowById(string rowId)
        {
            lock (_Lock)
            {
                long objectId;
                MemoryUnlinkedObject? item;
                if (!_ByRowId.TryGetValue(rowId, out objectId) || !_Objects.TryGetValue(objectId, out item)) return null;
                return MemoryStore.CopyExtent(item.Row);
            }
        }

        /// <summary>
        /// The removed entry an unlinked object's current row still reads its value from, by row ID, or null.
        /// </summary>
        /// <param name="rowId">Row (extent) ID.</param>
        /// <returns>Entry, or null.</returns>
        public MemoryEntry? GetEntryByRowId(string rowId)
        {
            lock (_Lock)
            {
                long objectId;
                MemoryUnlinkedObject? item;
                if (!_ByRowId.TryGetValue(rowId, out objectId) || !_Objects.TryGetValue(objectId, out item)) return null;
                return item.Entry != null && String.Equals(item.Entry.ExtentId, rowId, StringComparison.Ordinal) ? item.Entry : null;
            }
        }

        /// <summary>
        /// Replace an unlinked object's current row, if it is still <paramref name="currentId"/>.
        /// </summary>
        /// <param name="newRow">New row, state <c>Unlinked</c> (owned by the store afterwards).</param>
        /// <param name="currentId">Expected current row ID.</param>
        /// <param name="entry">Entry that holds the new content, its bytes pinned, or null.</param>
        /// <returns>The replaced row, or null when the object is gone or its row changed.</returns>
        public Extent? Replace(Extent newRow, string currentId, MemoryEntry? entry = null)
        {
            ArgumentNullException.ThrowIfNull(newRow);
            Extent old;
            MemoryEntry? freed;
            lock (_Lock)
            {
                MemoryUnlinkedObject? item;
                if (!_Objects.TryGetValue(newRow.ObjectId, out item) || !String.Equals(item.Row.Id, currentId, StringComparison.Ordinal)) return null;
                old = item.Row;
                freed = item.Entry;
                _ByRowId.Remove(old.Id);
                item.Row = newRow;
                item.Entry = entry;
                _ByRowId[newRow.Id] = newRow.ObjectId;
            }
            if (freed != null) Freed?.Invoke(freed);
            return old;
        }

        /// <summary>
        /// Remove the handles of controllers whose lease lapsed.
        /// </summary>
        /// <param name="now">Current time.</param>
        /// <returns>Handles removed.</returns>
        public int ExpireHandles(DateTimeOffset now)
        {
            lock (_Lock)
            {
                List<string> lapsed = new List<string>();
                foreach (KeyValuePair<string, FsOpenHandle> pair in _Handles)
                {
                    DateTimeOffset expires;
                    if (!_Leases.TryGetValue(pair.Value.NodeId, out expires) || expires <= now) lapsed.Add(pair.Key);
                }
                foreach (string key in lapsed) RemoveHandleLocked(key);
                return lapsed.Count;
            }
        }

        /// <summary>
        /// Take the unlinked objects to free, oldest first: those no live handle names (or all that match, with
        /// <paramref name="force"/>). An unscoped pass first removes the handles of controllers whose lease lapsed.
        /// </summary>
        /// <param name="now">Current time.</param>
        /// <param name="limit">Most objects.</param>
        /// <param name="containerId">Only this container, or null.</param>
        /// <param name="objectId">Only this object, or null.</param>
        /// <param name="force">Whatever handles remain.</param>
        /// <param name="handlesExpired">Handles removed.</param>
        /// <returns>The objects' rows, removed from the store's hold.</returns>
        public List<Extent> Take(DateTimeOffset now, int limit, string? containerId, long? objectId, bool force, out int handlesExpired)
        {
            List<Extent> taken = new List<Extent>();
            List<MemoryEntry> freed = new List<MemoryEntry>();
            lock (_Lock)
            {
                List<string> lapsed = new List<string>();
                if (containerId == null && !objectId.HasValue)
                {
                    foreach (KeyValuePair<string, FsOpenHandle> pair in _Handles)
                    {
                        DateTimeOffset expires;
                        if (!_Leases.TryGetValue(pair.Value.NodeId, out expires) || expires <= now) lapsed.Add(pair.Key);
                    }
                }
                foreach (string key in lapsed) RemoveHandleLocked(key);
                handlesExpired = lapsed.Count;

                List<MemoryUnlinkedObject> candidates = new List<MemoryUnlinkedObject>();
                foreach (MemoryUnlinkedObject item in _Objects.Values)
                {
                    if (containerId != null && !String.Equals(item.Row.ContainerId, containerId, StringComparison.Ordinal)) continue;
                    if (objectId.HasValue && item.Row.ObjectId != objectId.Value) continue;
                    if (!force && HasHandlesLocked(item.Row.ContainerId, item.Row.ObjectId, now)) continue;
                    candidates.Add(item);
                }
                candidates.Sort((a, b) => a.UnlinkedUtc != b.UnlinkedUtc ? a.UnlinkedUtc.CompareTo(b.UnlinkedUtc) : a.Row.ObjectId.CompareTo(b.Row.ObjectId));
                foreach (MemoryUnlinkedObject item in candidates)
                {
                    if (taken.Count >= limit) break;
                    _Objects.Remove(item.Row.ObjectId);
                    _ByRowId.Remove(item.Row.Id);
                    taken.Add(item.Row);
                    if (item.Entry != null) freed.Add(item.Entry);
                }
            }
            foreach (MemoryEntry entry in freed) Freed?.Invoke(entry);
            Action<Extent>? handler = Taken;
            if (handler != null)
            {
                foreach (Extent row in taken) handler(row);
            }
            return taken;
        }

        /// <summary>
        /// The unlinked objects, oldest first.
        /// </summary>
        /// <param name="containerId">Only this container, or null.</param>
        /// <param name="limit">Most objects.</param>
        /// <returns>Deferred deletes.</returns>
        public List<FsDeferredDelete> List(string? containerId, int limit)
        {
            List<FsDeferredDelete> all = new List<FsDeferredDelete>();
            lock (_Lock)
            {
                foreach (MemoryUnlinkedObject item in _Objects.Values)
                {
                    if (containerId != null && !String.Equals(item.Row.ContainerId, containerId, StringComparison.Ordinal)) continue;
                    all.Add(new FsDeferredDelete { ObjectId = item.Row.ObjectId, ContainerId = item.Row.ContainerId, Key = item.Key, SizeBytes = item.Row.SizeBytes, UnlinkedUtc = item.UnlinkedUtc });
                }
            }
            all.Sort((a, b) => a.UnlinkedUtc != b.UnlinkedUtc ? a.UnlinkedUtc.CompareTo(b.UnlinkedUtc) : a.ObjectId.CompareTo(b.ObjectId));
            if (all.Count > limit) all.RemoveRange(limit, all.Count - limit);
            return all;
        }

        /// <summary>
        /// Counts.
        /// </summary>
        /// <returns>Statistics.</returns>
        public FsDeferredDeleteStatistics Statistics()
        {
            FsDeferredDeleteStatistics stats = new FsDeferredDeleteStatistics();
            lock (_Lock)
            {
                stats.Pending = _Objects.Count;
                foreach (MemoryUnlinkedObject item in _Objects.Values) stats.PendingBytes += item.Row.SizeBytes;
                stats.Handles = _Handles.Count;
            }
            return stats;
        }

        #endregion

        #region Private-Methods

        private bool RemoveHandleLocked(string handleKey)
        {
            if (!_Handles.Remove(handleKey, out FsOpenHandle? handle)) return false;
            HashSet<string>? keys;
            if (_HandlesOf.TryGetValue(handle.ObjectId, out keys) && keys.Remove(handleKey) && keys.Count == 0) _HandlesOf.Remove(handle.ObjectId);
            return true;
        }

        private bool HasHandlesLocked(string containerId, long objectId, DateTimeOffset? now)
        {
            if (OpenElsewhere != null && OpenElsewhere(containerId, objectId)) return true;
            HashSet<string>? keys;
            if (!_HandlesOf.TryGetValue(objectId, out keys)) return false;
            foreach (string key in keys)
            {
                FsOpenHandle handle = _Handles[key];
                if (!String.Equals(handle.ContainerId, containerId, StringComparison.Ordinal)) continue;
                if (!now.HasValue) return true;
                DateTimeOffset expires;
                if (_Leases.TryGetValue(handle.NodeId, out expires) && expires > now.Value) return true;
            }
            return false;
        }

        #endregion
    }
}
