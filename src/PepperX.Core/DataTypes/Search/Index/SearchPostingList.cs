namespace PepperX.Core.DataTypes.Search.Index
{
    using System;

    /// <summary>
    /// The postings of one text term: a contiguous array of slots sorted by document id. A query walks it in id order
    /// without the pointer chasing and per-node objects of a tree (comparison P2-2, PF6.1).
    /// <para>
    /// Updates: a document always gets a new id higher than any before it (<see cref="MemorySearchIndex.Upsert"/>,
    /// as in Redis), so adding a posting is an append (amortized O(1), the array doubles when full). Removing one
    /// binary-searches its id and clears the slot's posting (a tombstone, O(log n)); readers skip cleared slots. When
    /// cleared slots outnumber live ones the list is compacted in one pass, so a removal costs amortized O(1) moves
    /// and a scan never visits more than twice the live postings. Removing the last slot trims it at once.
    /// </para>
    /// <para>
    /// Concurrency: the list is not thread-safe. <see cref="MemorySearchIndex"/> changes it only under its owner's
    /// write lock (<c>SearchIndexHandle.Apply</c>), and queries read it under the read lock without letting it escape
    /// the lock, so a reader never sees a list mid-change and no copy-on-write is needed.
    /// </para>
    /// </summary>
    internal sealed class SearchPostingList
    {
        #region Internal-Members

        /// <summary>
        /// The term. Documents keep this instance rather than their own copy of the text.
        /// </summary>
        internal string Term { get; }

        /// <summary>
        /// Live postings: the term's document frequency.
        /// </summary>
        internal int Count => _Count;

        /// <summary>
        /// Slots in use, cleared ones included.
        /// </summary>
        internal int Length => _Length;

        /// <summary>
        /// Allocated slots.
        /// </summary>
        internal int Capacity => _Slots.Length;

        /// <summary>
        /// The slots in use, in ascending document id order; a slot with a null posting was removed.
        /// </summary>
        internal ReadOnlySpan<SearchPostingSlot> Slots => new ReadOnlySpan<SearchPostingSlot>(_Slots, 0, _Length);

        #endregion

        #region Private-Members

        // Cleared slots tolerated before a compaction is considered, so small lists do not compact on every removal.
        private const int _MinimumCompaction = 8;

        private SearchPostingSlot[] _Slots = new SearchPostingSlot[1];
        private int _Length = 0;
        private int _Count = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="term">Term.</param>
        internal SearchPostingList(string term)
        {
            Term = term ?? throw new ArgumentNullException(nameof(term));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Append a posting whose document id is higher than every id in the list.
        /// </summary>
        /// <param name="posting">Posting.</param>
        internal void Append(SearchTermPosting posting)
        {
            if (posting == null) throw new ArgumentNullException(nameof(posting));
            if (_Length > 0 && _Slots[_Length - 1].DocId >= posting.DocId)
            {
                throw new InvalidOperationException("Postings must be appended in ascending document id order.");
            }
            if (_Length == _Slots.Length) Array.Resize(ref _Slots, _Slots.Length * 2);
            _Slots[_Length].DocId = posting.DocId;
            _Slots[_Length].Posting = posting;
            _Length++;
            _Count++;
        }

        /// <summary>
        /// Remove a document's posting.
        /// </summary>
        /// <param name="docId">Document id.</param>
        /// <returns>True when the list held a live posting for the document.</returns>
        internal bool Remove(long docId)
        {
            int slot = Find(docId);
            if (slot < 0 || _Slots[slot].Posting == null) return false;
            _Slots[slot].Posting = null;
            _Count--;
            while (_Length > 0 && _Slots[_Length - 1].Posting == null)
            {
                _Slots[_Length - 1] = default;
                _Length--;
            }
            int cleared = _Length - _Count;
            if (cleared >= _MinimumCompaction && cleared > _Count) Compact();
            return true;
        }

        /// <summary>
        /// A document's posting, or null.
        /// </summary>
        /// <param name="docId">Document id.</param>
        /// <returns>Posting or null.</returns>
        internal SearchTermPosting? Get(long docId)
        {
            int slot = Find(docId);
            return slot < 0 ? null : _Slots[slot].Posting;
        }

        #endregion

        #region Private-Methods

        private int Find(long docId)
        {
            int lo = 0;
            int hi = _Length - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                long id = _Slots[mid].DocId;
                if (id == docId) return mid;
                if (id < docId) lo = mid + 1;
                else hi = mid - 1;
            }
            return -1;
        }

        private void Compact()
        {
            int write = 0;
            for (int read = 0; read < _Length; read++)
            {
                if (_Slots[read].Posting == null) continue;
                if (write != read) _Slots[write] = _Slots[read];
                write++;
            }
            Array.Clear(_Slots, write, _Length - write);
            _Length = write;
            if (_Slots.Length > 16 && _Length < _Slots.Length / 4) Array.Resize(ref _Slots, Math.Max(1, _Length * 2));
        }

        #endregion
    }
}
