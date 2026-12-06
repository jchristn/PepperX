namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Stream entries ordered by identifier, with O(log n) insert, delete, point lookup, and range views.
    /// Backed by a red-black tree (<see cref="SortedSet{T}"/>), which gives the same complexity as the B+ tree
    /// the plan names. Not thread-safe; the owning entry's stripe serializes access.
    /// </summary>
    public sealed class StreamTree
    {
        #region Public-Members

        /// <summary>
        /// Entry count.
        /// </summary>
        public int Count
        {
            get
            {
                return _Entries.Count;
            }
        }

        /// <summary>
        /// The first entry, or null.
        /// </summary>
        public MemoryStreamEntry? First
        {
            get
            {
                return _Entries.Count == 0 ? null : _Entries.Min;
            }
        }

        /// <summary>
        /// The last entry, or null.
        /// </summary>
        public MemoryStreamEntry? Last
        {
            get
            {
                return _Entries.Count == 0 ? null : _Entries.Max;
            }
        }

        #endregion

        #region Private-Members

        private static readonly IdComparer _Comparer = new IdComparer();
        private readonly SortedSet<MemoryStreamEntry> _Entries = new SortedSet<MemoryStreamEntry>(_Comparer);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty tree.
        /// </summary>
        public StreamTree()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add an entry.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <returns>False when an entry with the same identifier exists.</returns>
        public bool Add(MemoryStreamEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            return _Entries.Add(entry);
        }

        /// <summary>
        /// Look up an entry.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="entry">Entry when found.</param>
        /// <returns>True when found.</returns>
        public bool TryGet(StreamId id, out MemoryStreamEntry entry)
        {
            MemoryStreamEntry? found;
            bool ok = _Entries.TryGetValue(Probe(id), out found);
            entry = found!;
            return ok;
        }

        /// <summary>
        /// Remove an entry.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="removed">The removed entry when found.</param>
        /// <returns>True when removed.</returns>
        public bool Remove(StreamId id, out MemoryStreamEntry removed)
        {
            if (!TryGet(id, out removed)) return false;
            _Entries.Remove(removed);
            return true;
        }

        /// <summary>
        /// Entries with identifiers in [start, end], ascending (or descending with <paramref name="reverse"/>).
        /// </summary>
        /// <param name="start">Inclusive start.</param>
        /// <param name="end">Inclusive end.</param>
        /// <param name="reverse">Descending order.</param>
        /// <returns>Entries, enumerated lazily over a live view.</returns>
        public IEnumerable<MemoryStreamEntry> Range(StreamId start, StreamId end, bool reverse)
        {
            if (_Entries.Count == 0 || start > end) return Array.Empty<MemoryStreamEntry>();
            SortedSet<MemoryStreamEntry> view = _Entries.GetViewBetween(Probe(start), Probe(end));
            return reverse ? view.Reverse() : view;
        }

        #endregion

        #region Private-Methods

        private static MemoryStreamEntry Probe(StreamId id)
        {
            return new MemoryStreamEntry(id, Array.Empty<byte[]>());
        }

        #endregion

        #region Private-Classes

        private sealed class IdComparer : IComparer<MemoryStreamEntry>
        {
            public int Compare(MemoryStreamEntry? x, MemoryStreamEntry? y)
            {
                if (x == null) return y == null ? 0 : -1;
                if (y == null) return 1;
                return x.Id.CompareTo(y.Id);
            }
        }

        #endregion
    }
}
