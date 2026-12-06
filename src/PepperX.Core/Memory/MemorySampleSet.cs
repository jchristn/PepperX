namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A set of entries with O(1) add, remove, and uniform random sampling, the way Redis samples its key and
    /// expires dictionaries. Each entry remembers its slot, so removal swaps the last element into the hole.
    /// The store keeps two: every live key (for <c>allkeys-*</c> eviction) and every key with an expiry (for
    /// <c>volatile-*</c> eviction and active expiry). Thread-safe; the lock is held only for the O(1) step or
    /// the sample copy.
    /// </summary>
    public sealed class MemorySampleSet
    {
        #region Public-Members

        /// <summary>
        /// Entries in the set.
        /// </summary>
        public int Count
        {
            get
            {
                lock (_Sync)
                {
                    return _Items.Count;
                }
            }
        }

        #endregion

        #region Private-Members

        private readonly object _Sync = new object();
        private readonly List<MemoryEntry> _Items = new List<MemoryEntry>();
        private readonly int _Slot;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty set.
        /// </summary>
        /// <param name="expirySlot">True for the expiry set (uses the entry's expiry slot), false for the key
        /// set.</param>
        public MemorySampleSet(bool expirySlot) : this(expirySlot ? 1 : 0)
        {
        }

        /// <summary>
        /// Instantiate an empty set over one of the entry's slots: 0 for keys, 1 for key expiry, 2 for hash
        /// field expiry.
        /// </summary>
        /// <param name="slot">Slot index.</param>
        internal MemorySampleSet(int slot)
        {
            _Slot = slot;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add an entry; a no-op when it is already present.
        /// </summary>
        /// <param name="entry">Entry.</param>
        public void Add(MemoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            lock (_Sync)
            {
                if (GetSlot(entry) >= 0) return;
                SetSlot(entry, _Items.Count);
                _Items.Add(entry);
            }
        }

        /// <summary>
        /// Remove an entry; a no-op when it is absent.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <returns>True when removed.</returns>
        public bool Remove(MemoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            lock (_Sync)
            {
                int slot = GetSlot(entry);
                if (slot < 0 || slot >= _Items.Count || !ReferenceEquals(_Items[slot], entry)) return false;
                int last = _Items.Count - 1;
                if (slot != last)
                {
                    MemoryEntry moved = _Items[last];
                    _Items[slot] = moved;
                    SetSlot(moved, slot);
                }

                _Items.RemoveAt(last);
                SetSlot(entry, -1);
                return true;
            }
        }

        /// <summary>
        /// Whether an entry is present.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <returns>True when present.</returns>
        public bool Contains(MemoryEntry entry)
        {
            lock (_Sync)
            {
                int slot = GetSlot(entry);
                return slot >= 0 && slot < _Items.Count && ReferenceEquals(_Items[slot], entry);
            }
        }

        /// <summary>
        /// Copy up to <paramref name="count"/> entries chosen uniformly at random (with replacement, as Redis's
        /// <c>dictGetSomeKeys</c> may repeat) into <paramref name="output"/>.
        /// </summary>
        /// <param name="random">Random source.</param>
        /// <param name="count">Entries wanted.</param>
        /// <param name="output">Destination.</param>
        /// <returns>Entries copied.</returns>
        public int Sample(Random random, int count, List<MemoryEntry> output)
        {
            if (random == null) throw new ArgumentNullException(nameof(random));
            if (output == null) throw new ArgumentNullException(nameof(output));
            lock (_Sync)
            {
                int n = _Items.Count;
                if (n == 0 || count <= 0) return 0;
                if (count >= n)
                {
                    output.AddRange(_Items);
                    return n;
                }

                for (int i = 0; i < count; i++) output.Add(_Items[random.Next(n)]);
                return count;
            }
        }

        /// <summary>
        /// Copy every entry into <paramref name="output"/>.
        /// </summary>
        /// <param name="output">Destination.</param>
        public void CopyTo(List<MemoryEntry> output)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            lock (_Sync)
            {
                output.AddRange(_Items);
            }
        }

        #endregion

        #region Private-Methods

        private int GetSlot(MemoryEntry entry)
        {
            if (_Slot == 1) return entry.ExpirySlot;
            if (_Slot == 2) return entry.FieldExpirySlot;
            return entry.KeySlot;
        }

        private void SetSlot(MemoryEntry entry, int slot)
        {
            if (_Slot == 1) entry.ExpirySlot = slot;
            else if (_Slot == 2) entry.FieldExpirySlot = slot;
            else entry.KeySlot = slot;
        }

        #endregion
    }
}
