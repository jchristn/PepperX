namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// Redis's eviction pool (<c>evictionPoolPopulate</c>): a small array of candidate entries kept in
    /// ascending order of an idle score (higher is a better victim), refilled from random samples and drained
    /// from the best end. Keeping the best candidates across samples is what makes sampled LRU, LFU, and TTL
    /// eviction approximate the exact orders well. Not thread-safe; the evictor serializes access.
    /// </summary>
    public sealed class EvictionPool
    {
        #region Public-Members

        /// <summary>
        /// Default capacity (Redis <c>EVPOOL_SIZE</c>).
        /// </summary>
        public static int DefaultCapacity
        {
            get
            {
                return _DefaultCapacity;
            }
        }

        /// <summary>
        /// Capacity.
        /// </summary>
        public int Capacity
        {
            get
            {
                return _Entries.Length;
            }
        }

        /// <summary>
        /// Candidates held.
        /// </summary>
        public int Count
        {
            get
            {
                return _Count;
            }
        }

        #endregion

        #region Private-Members

        private static readonly int _DefaultCapacity = 16;
        private readonly MemoryEntry?[] _Entries;
        private readonly long[] _Scores;
        private int _Count = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty pool.
        /// </summary>
        /// <param name="capacity">Capacity; at least 1. Default 16.</param>
        public EvictionPool(int capacity = 16)
        {
            if (capacity < 1) capacity = 1;
            _Entries = new MemoryEntry?[capacity];
            _Scores = new long[capacity];
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Offer a candidate. An entry already in the pool has its score refreshed. When the pool is full, a
        /// candidate scoring below every held candidate is dropped; otherwise the lowest-scoring candidate makes
        /// room.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="score">Idle score; higher is evicted first.</param>
        /// <returns>True when the candidate is in the pool afterwards.</returns>
        public bool Offer(MemoryEntry entry, long score)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            for (int i = 0; i < _Count; i++)
            {
                if (ReferenceEquals(_Entries[i], entry))
                {
                    RemoveAt(i);
                    break;
                }
            }

            int position = 0;
            while (position < _Count && _Scores[position] < score) position++;

            if (_Count == _Entries.Length)
            {
                if (position == 0) return false;
                // Drop the worst candidate (index 0) and shift left to open the slot below position.
                Array.Copy(_Entries, 1, _Entries, 0, position - 1);
                Array.Copy(_Scores, 1, _Scores, 0, position - 1);
                position--;
            }
            else
            {
                Array.Copy(_Entries, position, _Entries, position + 1, _Count - position);
                Array.Copy(_Scores, position, _Scores, position + 1, _Count - position);
                _Count++;
            }

            _Entries[position] = entry;
            _Scores[position] = score;
            return true;
        }

        /// <summary>
        /// Take the best candidate (highest score) out of the pool.
        /// </summary>
        /// <returns>The candidate, or null when the pool is empty.</returns>
        public MemoryEntry? TakeBest()
        {
            if (_Count == 0) return null;
            _Count--;
            MemoryEntry? entry = _Entries[_Count];
            _Entries[_Count] = null;
            return entry;
        }

        /// <summary>
        /// The best candidate's score without taking it.
        /// </summary>
        /// <returns>The score, or <see cref="long.MinValue"/> when the pool is empty.</returns>
        public long PeekBestScore()
        {
            return _Count == 0 ? Int64.MinValue : _Scores[_Count - 1];
        }

        /// <summary>
        /// Drop every candidate (on a policy change, whose scores are not comparable).
        /// </summary>
        public void Clear()
        {
            Array.Clear(_Entries, 0, _Entries.Length);
            _Count = 0;
        }

        #endregion

        #region Private-Methods

        private void RemoveAt(int index)
        {
            Array.Copy(_Entries, index + 1, _Entries, index, _Count - index - 1);
            Array.Copy(_Scores, index + 1, _Scores, index, _Count - index - 1);
            _Count--;
            _Entries[_Count] = null;
        }

        #endregion
    }
}
