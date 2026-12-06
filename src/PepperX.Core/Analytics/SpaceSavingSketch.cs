namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Space-Saving top-K sketch over byte keys (Metwally, Agrawal, and El Abbadi), with the mergeable form of
    /// Agarwal et al. At most <see cref="Capacity"/> keys are tracked. Every estimate is at least the true count
    /// and exceeds it by at most its error bound, which is at most <c>TotalCount / Capacity</c>. Thread safe; the
    /// sampled key path it serves may allocate (the key copy and the entry).
    /// </summary>
    public sealed class SpaceSavingSketch
    {
        #region Public-Members

        /// <summary>
        /// Most keys tracked. Fixed at construction, 1 to 1,000,000.
        /// </summary>
        public int Capacity { get; }

        /// <summary>
        /// Number of keys tracked now.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_Lock)
                {
                    return _Entries.Count;
                }
            }
        }

        /// <summary>
        /// Sum of every count offered, including merges.
        /// </summary>
        public long TotalCount
        {
            get
            {
                lock (_Lock)
                {
                    return _TotalCount;
                }
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Lock = new object();
        private readonly Dictionary<byte[], Counter> _Entries;
        private long _TotalCount = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty sketch.
        /// </summary>
        /// <param name="capacity">Most keys tracked, 1 to 1,000,000.</param>
        public SpaceSavingSketch(int capacity)
        {
            if (capacity < 1 || capacity > 1000000) throw new ArgumentOutOfRangeException(nameof(capacity));
            Capacity = capacity;
            _Entries = new Dictionary<byte[], Counter>(capacity, ByteOrder.Instance);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Count occurrences of a key. The sketch keeps its own copy of the key.
        /// </summary>
        /// <param name="key">Key bytes.</param>
        /// <param name="count">Occurrences, positive.</param>
        public void Offer(ReadOnlySpan<byte> key, long count = 1)
        {
            if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
            byte[] copy = key.ToArray();
            lock (_Lock)
            {
                _TotalCount += count;
                Counter? existing;
                if (_Entries.TryGetValue(copy, out existing))
                {
                    existing.Count += count;
                    return;
                }
                if (_Entries.Count < Capacity)
                {
                    _Entries.Add(copy, new Counter(copy, count, 0));
                    return;
                }
                Counter min = FindMin();
                _Entries.Remove(min.Key);
                _Entries.Add(copy, new Counter(copy, min.Count + count, min.Count));
            }
        }

        /// <summary>
        /// Put back a counter read from storage with its estimate and error bound (the durable store's read
        /// path). A key already tracked has the values added; a full sketch ignores further keys.
        /// </summary>
        /// <param name="key">Key bytes.</param>
        /// <param name="count">Estimated count, positive.</param>
        /// <param name="error">Most the estimate can overcount, zero or more.</param>
        public void Restore(ReadOnlySpan<byte> key, long count, long error)
        {
            if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
            if (error < 0) throw new ArgumentOutOfRangeException(nameof(error));
            byte[] copy = key.ToArray();
            lock (_Lock)
            {
                Counter? existing;
                if (_Entries.TryGetValue(copy, out existing))
                {
                    existing.Count += count;
                    existing.Error += error;
                    _TotalCount += count;
                    return;
                }
                if (_Entries.Count >= Capacity) return;
                _Entries.Add(copy, new Counter(copy, count, error));
                _TotalCount += count;
            }
        }

        /// <summary>
        /// Merge another sketch into this one. Keys missing from one side are charged that side's smallest
        /// count (when that side is full) as both estimate and error, so every estimate stays an upper bound and
        /// every error bound stays valid; the <see cref="Capacity"/> largest estimates are kept.
        /// </summary>
        /// <param name="other">Sketch to merge; unchanged.</param>
        public void Merge(SpaceSavingSketch other)
        {
            ArgumentNullException.ThrowIfNull(other);
            if (ReferenceEquals(other, this)) throw new ArgumentException("A sketch cannot be merged into itself.", nameof(other));

            List<Counter> theirs;
            long theirTotal;
            long theirMin;
            lock (other._Lock)
            {
                theirs = new List<Counter>(other._Entries.Count);
                foreach (Counter c in other._Entries.Values) theirs.Add(new Counter(c.Key, c.Count, c.Error));
                theirTotal = other._TotalCount;
                theirMin = other._Entries.Count >= other.Capacity ? other.FindMin().Count : 0;
            }

            lock (_Lock)
            {
                long myMin = _Entries.Count >= Capacity ? FindMin().Count : 0;
                Dictionary<byte[], Counter> combined = new Dictionary<byte[], Counter>(_Entries.Count + theirs.Count, ByteOrder.Instance);
                foreach (Counter mine in _Entries.Values)
                {
                    combined[mine.Key] = new Counter(mine.Key, mine.Count + theirMin, mine.Error + theirMin);
                }
                foreach (Counter t in theirs)
                {
                    Counter? found;
                    if (combined.TryGetValue(t.Key, out found))
                    {
                        found.Count += t.Count - theirMin;
                        found.Error += t.Error - theirMin;
                    }
                    else
                    {
                        combined[t.Key] = new Counter(t.Key, t.Count + myMin, t.Error + myMin);
                    }
                }

                List<Counter> ordered = new List<Counter>(combined.Values);
                ordered.Sort(CompareDescending);
                _Entries.Clear();
                for (int i = 0; i < ordered.Count && i < Capacity; i++) _Entries.Add(ordered[i].Key, ordered[i]);
                _TotalCount += theirTotal;
            }
        }

        /// <summary>
        /// The tracked keys with the largest estimates, largest first (ties by key bytes).
        /// </summary>
        /// <param name="limit">Most entries returned.</param>
        /// <returns>Entries; the keys are copies.</returns>
        public List<SpaceSavingEntry> GetTop(int limit)
        {
            if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
            List<Counter> ordered;
            lock (_Lock)
            {
                ordered = new List<Counter>(_Entries.Values);
            }
            ordered.Sort(CompareDescending);
            List<SpaceSavingEntry> result = new List<SpaceSavingEntry>(Math.Min(limit, ordered.Count));
            for (int i = 0; i < ordered.Count && i < limit; i++)
            {
                result.Add(new SpaceSavingEntry((byte[])ordered[i].Key.Clone(), ordered[i].Count, ordered[i].Error));
            }
            return result;
        }

        /// <summary>
        /// Remove every key and reset the total.
        /// </summary>
        public void Clear()
        {
            lock (_Lock)
            {
                _Entries.Clear();
                _TotalCount = 0;
            }
        }

        #endregion

        #region Private-Methods

        private Counter FindMin()
        {
            Counter? min = null;
            foreach (Counter c in _Entries.Values)
            {
                if (min == null || c.Count < min.Count) min = c;
            }
            return min!;
        }

        private static int CompareDescending(Counter a, Counter b)
        {
            int byCount = b.Count.CompareTo(a.Count);
            if (byCount != 0) return byCount;
            return ByteOrder.CompareBytes(a.Key, b.Key);
        }

        #endregion

        #region Private-Classes

        private sealed class Counter
        {
            public readonly byte[] Key;
            public long Count;
            public long Error;

            public Counter(byte[] key, long count, long error)
            {
                Key = key;
                Count = count;
                Error = error;
            }
        }

        #endregion
    }
}
