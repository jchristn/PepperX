namespace PepperX.Core.Memory.Engine
{
    using System.Collections.Generic;

    /// <summary>
    /// One input of <c>ZUNION</c>, <c>ZINTER</c>, <c>ZDIFF</c>, their store forms, and <c>ZINTERCARD</c>: a sorted
    /// set, a plain set (every member scores 1, as Redis reads it), or a missing key (empty).
    /// </summary>
    internal sealed class MemorySortedSetCombineInput
    {
        #region Public-Members

        /// <summary>
        /// Members in the input.
        /// </summary>
        internal long Count
        {
            get
            {
                if (_SortedSet != null) return _SortedSet.MemberCount;
                if (_Set != null) return _Set.MemberCount;
                return 0;
            }
        }

        /// <summary>
        /// The input's weight (1 when no <c>WEIGHTS</c>).
        /// </summary>
        internal double Weight
        {
            get
            {
                return _Weight;
            }
        }

        #endregion

        #region Private-Members

        private readonly MemorySortedSetValue? _SortedSet;
        private readonly MemorySetValue? _Set;
        private readonly double _Weight;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="sortedSet">Sorted set, or null.</param>
        /// <param name="set">Plain set, or null.</param>
        /// <param name="weight">Weight.</param>
        internal MemorySortedSetCombineInput(MemorySortedSetValue? sortedSet, MemorySetValue? set, double weight)
        {
            _SortedSet = sortedSet;
            _Set = set;
            _Weight = weight;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a member is present.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <returns>True when present.</returns>
        internal bool Contains(ByteKey member)
        {
            double ignored;
            return TryGetScore(member, out ignored);
        }

        /// <summary>
        /// A member's unweighted score.
        /// </summary>
        /// <param name="member">Member.</param>
        /// <param name="score">Score (1 for a plain set).</param>
        /// <returns>True when present.</returns>
        internal bool TryGetScore(ByteKey member, out double score)
        {
            score = 0;
            if (_SortedSet != null) return _SortedSet.TryGetScore(member, out score);
            if (_Set != null && _Set.Contains(member))
            {
                score = 1;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Every member.
        /// </summary>
        /// <returns>Members.</returns>
        internal IEnumerable<ByteKey> Members()
        {
            if (_SortedSet != null)
            {
                foreach (KeyValuePair<ByteKey, double> pair in _SortedSet.Scores) yield return pair.Key;
            }
            else if (_Set != null)
            {
                foreach (ByteKey member in _Set.Members) yield return member;
            }
        }

        /// <summary>
        /// Every member with its unweighted score.
        /// </summary>
        /// <returns>Pairs.</returns>
        internal IEnumerable<KeyValuePair<ByteKey, double>> Pairs()
        {
            if (_SortedSet != null)
            {
                foreach (KeyValuePair<ByteKey, double> pair in _SortedSet.Scores) yield return pair;
            }
            else if (_Set != null)
            {
                foreach (ByteKey member in _Set.Members) yield return new KeyValuePair<ByteKey, double>(member, 1);
            }
        }

        #endregion
    }
}
