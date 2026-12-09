namespace PepperX.Core.Memory
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Geo;

    /// <summary>
    /// A read-only list over a <see cref="SkipList"/> in rank order that materializes only the entries it is asked
    /// for. A geo search binary-searches its boxes over this view instead of copying the whole sorted set (M21: a
    /// GEOSEARCH on a 100k-member set copied every member per call).
    /// </summary>
    internal sealed class SkipListEntryView : IReadOnlyList<SortedSetEntry>, IScoreRangeSource
    {
        #region Public-Members

        /// <summary>
        /// Number of entries.
        /// </summary>
        public int Count
        {
            get
            {
                return checked((int)_List.Count);
            }
        }

        /// <summary>
        /// The entry at a 0-based index.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>Entry.</returns>
        public SortedSetEntry this[int index]
        {
            get
            {
                return Entry(Load(index));
            }
        }

        #endregion

        #region Private-Members

        private readonly SkipList _List;
        private readonly List<SkipListEntry> _Chunk = new List<SkipListEntry>();
        private readonly List<SortedSetEntry?> _Converted = new List<SortedSetEntry?>();
        private int _ChunkStart = 0;
        private readonly int _SequentialRun = 256;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a view.
        /// </summary>
        /// <param name="list">Skip list.</param>
        public SkipListEntryView(SkipList list)
        {
            _List = list ?? throw new ArgumentNullException(nameof(list));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public void Scan(double min, ScoreRangeVisitor visitor)
        {
            if (visitor == null) throw new ArgumentNullException(nameof(visitor));
            _List.Scan(min, (score, member) => visitor(score, member.Bytes));
        }

        /// <summary>
        /// Enumerate entries in rank order.
        /// </summary>
        /// <returns>Enumerator.</returns>
        public IEnumerator<SortedSetEntry> GetEnumerator()
        {
            int count = Count;
            for (int i = 0; i < count; i++) yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        /// <inheritdoc/>
        public int FirstIndexAtOrAbove(double min)
        {
            long rank = _List.FirstRankInScoreRange(min, false, Double.PositiveInfinity, false);
            return rank == 0 ? Count : checked((int)(rank - 1));
        }

        /// <inheritdoc/>
        public double ScoreAt(int index)
        {
            return _Chunk[Load(index)].Score;
        }

        #endregion

        #region Private-Methods

        private int Load(int index)
        {
            if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
            int offset = index - _ChunkStart;
            if (offset >= 0 && offset < _Chunk.Count) return offset;
            // A read just past the cached run (a range walk) copies the next run in one skip-list walk; any
            // other read (a binary-search probe) copies one entry.
            bool sequential = offset == _Chunk.Count && _Chunk.Count > 0;
            _Chunk.Clear();
            _Converted.Clear();
            _ChunkStart = index;
            _List.CopyRange(index + 1L, sequential ? _SequentialRun : 1, false, _Chunk);
            return 0;
        }

        private SortedSetEntry Entry(int offset)
        {
            while (_Converted.Count <= offset) _Converted.Add(null);
            SortedSetEntry? e = _Converted[offset];
            if (e == null)
            {
                SkipListEntry raw = _Chunk[offset];
                e = new SortedSetEntry(raw.Member.Bytes, raw.Score);
                _Converted[offset] = e;
            }
            return e;
        }

        #endregion
    }
}
