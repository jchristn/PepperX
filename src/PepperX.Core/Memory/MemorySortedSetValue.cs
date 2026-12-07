namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A sorted set: a <see cref="SkipList"/> ordered by (score, member) plus a member-to-score map, with Redis's
    /// complexity for insert, rank, and range. Accounted bytes: the sum of member length plus 96.
    /// </summary>
    public sealed class MemorySortedSetValue : MemoryValue
    {
        #region Public-Members

        /// <summary>
        /// The value type.
        /// </summary>
        public override ValueTypeEnum ValueType => ValueTypeEnum.SortedSet;

        /// <summary>
        /// Accounted bytes.
        /// </summary>
        public override long ValueBytes
        {
            get
            {
                return _ValueBytes;
            }
        }

        /// <summary>
        /// Member count.
        /// </summary>
        public override long MemberCount
        {
            get
            {
                return _Scores.Count;
            }
        }

        /// <summary>
        /// The ordered index (read-only use).
        /// </summary>
        public SkipList Index
        {
            get
            {
                return _Index;
            }
        }

        /// <summary>
        /// Member to score (read-only use).
        /// </summary>
        public IReadOnlyDictionary<ByteKey, double> Scores
        {
            get
            {
                return _Scores;
            }
        }

        #endregion

        /// <summary>
        /// Whether the sorted set has held the <c>btree</c> encoding (past the listpack limits). Redis never converts
        /// it back to <c>listpack</c>, so <c>OBJECT ENCODING</c> keeps reporting <c>btree</c> (M10-06).
        /// </summary>
        public bool IsBtree { get; set; } = false;

        #region Private-Members

        private readonly SkipList _Index = new SkipList();
        private readonly Dictionary<ByteKey, double> _Scores = new Dictionary<ByteKey, double>();
        private long _ValueBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty sorted set.
        /// </summary>
        public MemorySortedSetValue()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a member or change its score.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <param name="score">Score (not NaN).</param>
        /// <returns>True when the member is new.</returns>
        public bool Set(ByteKey member, double score)
        {
            if (Double.IsNaN(score)) throw new ArgumentException("Score is NaN.", nameof(score));
            double current;
            if (_Scores.TryGetValue(member, out current))
            {
                if (current != score)
                {
                    _Index.UpdateScore(current, member, score);
                    _Scores[member] = score;
                }
                return false;
            }

            _Index.Insert(score, member);
            _Scores[member] = score;
            _ValueBytes += MemoryAccountant.SortedSetMemberBytes(member.Length);
            return true;
        }

        /// <summary>
        /// Remove a member.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <returns>True when removed.</returns>
        public bool Remove(ByteKey member)
        {
            double current;
            if (!_Scores.TryGetValue(member, out current)) return false;
            _Index.Delete(current, member);
            _Scores.Remove(member);
            _ValueBytes -= MemoryAccountant.SortedSetMemberBytes(member.Length);
            return true;
        }

        /// <summary>
        /// Read a member's score.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <param name="score">Score when present.</param>
        /// <returns>True when present.</returns>
        public bool TryGetScore(ByteKey member, out double score)
        {
            return _Scores.TryGetValue(member, out score);
        }

        /// <summary>
        /// The 0-based rank of a member, or -1 when it is not present.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <param name="reverse">Rank from the highest score.</param>
        /// <returns>Rank.</returns>
        public long Rank(ByteKey member, bool reverse)
        {
            double score;
            if (!_Scores.TryGetValue(member, out score)) return -1;
            long rank = _Index.GetRank(score, member);
            if (rank == 0) return -1;
            return reverse ? _Index.Count - rank : rank - 1;
        }

        #endregion
    }
}
