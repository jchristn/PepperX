namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Durable-mode cache of rebuilt vector set graphs, per node, keyed by extent id and value version. A lookup
    /// with the version just read from PostgreSQL hits only when the cached graph reflects exactly that version, so
    /// a write on another node (which bumps the version) makes the next reader rebuild from rows
    /// (<see cref="VectorSetRowCodec.FromRows"/>). A local write updates the cached graph in place under the key
    /// lock and then moves it to the new version with <see cref="Advance"/>. Least recently used entries are
    /// evicted beyond <see cref="MaxEntries"/> or <see cref="MaxBytes"/> (accounted bytes).
    /// Thread-safe.
    /// </summary>
    public sealed class VectorSetGraphCache
    {
        #region Public-Members

        /// <summary>
        /// Most cached graphs (default 256, at least 1).
        /// </summary>
        public int MaxEntries
        {
            get
            {
                return _MaxEntries;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxEntries));
                _MaxEntries = value;
                lock (_Lock) Trim();
            }
        }

        /// <summary>
        /// Most accounted bytes across cached graphs (default 1 GiB, at least 1).
        /// </summary>
        public long MaxBytes
        {
            get
            {
                return _MaxBytes;
            }
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxBytes));
                _MaxBytes = value;
                lock (_Lock) Trim();
            }
        }

        /// <summary>
        /// Number of cached graphs.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_Lock) return _Entries.Count;
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Dictionary<string, LinkedListNode<Entry>> _Entries = new Dictionary<string, LinkedListNode<Entry>>(StringComparer.Ordinal);
        private readonly LinkedList<Entry> _Lru = new LinkedList<Entry>();
        private int _MaxEntries = 256;
        private long _MaxBytes = 1024L * 1024L * 1024L;
        private long _Bytes = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The cached graph of an extent at a version.
        /// </summary>
        /// <param name="extentId">Extent id.</param>
        /// <param name="version">Value version read with the rows.</param>
        /// <param name="set">The set, or null on a miss.</param>
        /// <returns>True on a hit.</returns>
        public bool TryGet(string extentId, long version, out VectorSet? set)
        {
            if (extentId == null) throw new ArgumentNullException(nameof(extentId));
            set = null;
            lock (_Lock)
            {
                LinkedListNode<Entry>? node;
                if (!_Entries.TryGetValue(extentId, out node)) return false;
                if (node.Value.Version != version)
                {
                    RemoveNode(node);
                    return false;
                }
                _Lru.Remove(node);
                _Lru.AddFirst(node);
                set = node.Value.Set;
                return true;
            }
        }

        /// <summary>
        /// Cache a graph for an extent at a version, replacing any other version.
        /// </summary>
        /// <param name="extentId">Extent id.</param>
        /// <param name="version">Version.</param>
        /// <param name="set">Set.</param>
        public void Put(string extentId, long version, VectorSet set)
        {
            if (extentId == null) throw new ArgumentNullException(nameof(extentId));
            if (set == null) throw new ArgumentNullException(nameof(set));
            lock (_Lock)
            {
                LinkedListNode<Entry>? existing;
                if (_Entries.TryGetValue(extentId, out existing)) RemoveNode(existing);
                Entry entry = new Entry(extentId, version, set, set.AccountedBytes);
                LinkedListNode<Entry> node = _Lru.AddFirst(entry);
                _Entries[extentId] = node;
                _Bytes += entry.Bytes;
                Trim();
            }
        }

        /// <summary>
        /// After a local write changed the cached graph in place, move it from the version it was read at to the
        /// version the write committed. Returns false (and drops the entry) when the cache held another version.
        /// </summary>
        /// <param name="extentId">Extent id.</param>
        /// <param name="fromVersion">Version before the write.</param>
        /// <param name="toVersion">Version after the write.</param>
        /// <returns>True when the entry moved.</returns>
        public bool Advance(string extentId, long fromVersion, long toVersion)
        {
            if (extentId == null) throw new ArgumentNullException(nameof(extentId));
            lock (_Lock)
            {
                LinkedListNode<Entry>? node;
                if (!_Entries.TryGetValue(extentId, out node)) return false;
                if (node.Value.Version != fromVersion)
                {
                    RemoveNode(node);
                    return false;
                }
                Entry moved = new Entry(extentId, toVersion, node.Value.Set, node.Value.Set.AccountedBytes);
                _Bytes += moved.Bytes - node.Value.Bytes;
                node.Value = moved;
                _Lru.Remove(node);
                _Lru.AddFirst(node);
                Trim();
                return true;
            }
        }

        /// <summary>
        /// Drop an extent's graph (key deleted, or a failed write left the cached graph ahead of the database).
        /// </summary>
        /// <param name="extentId">Extent id.</param>
        public void Remove(string extentId)
        {
            if (extentId == null) throw new ArgumentNullException(nameof(extentId));
            lock (_Lock)
            {
                LinkedListNode<Entry>? node;
                if (_Entries.TryGetValue(extentId, out node)) RemoveNode(node);
            }
        }

        /// <summary>
        /// Drop every graph.
        /// </summary>
        public void Clear()
        {
            lock (_Lock)
            {
                _Entries.Clear();
                _Lru.Clear();
                _Bytes = 0;
            }
        }

        #endregion

        #region Private-Methods

        private void RemoveNode(LinkedListNode<Entry> node)
        {
            _Entries.Remove(node.Value.ExtentId);
            _Lru.Remove(node);
            _Bytes -= node.Value.Bytes;
        }

        private void Trim()
        {
            while (_Lru.Count > 1 && (_Lru.Count > _MaxEntries || _Bytes > _MaxBytes)) RemoveNode(_Lru.Last!);
        }

        #endregion

        #region Private-Classes

        private sealed class Entry
        {
            internal string ExtentId { get; }

            internal long Version { get; }

            internal VectorSet Set { get; }

            internal long Bytes { get; }

            internal Entry(string extentId, long version, VectorSet set, long bytes)
            {
                ExtentId = extentId;
                Version = version;
                Set = set;
                Bytes = bytes;
            }
        }

        #endregion
    }
}
