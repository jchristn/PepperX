namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A port of Redis's <c>zskiplist</c>: elements ordered by (score, member) with span-annotated levels, so
    /// insert, delete, score update, rank, and rank or score or lex range lookups are O(log n) expected.
    /// Ranks are 1-based, as in Redis. Up to 32 levels with p = 0.25. Not thread-safe; the owning entry's
    /// stripe serializes access.
    /// </summary>
    public sealed class SkipList
    {
        #region Public-Members

        /// <summary>
        /// Element count.
        /// </summary>
        public long Count
        {
            get
            {
                return _Length;
            }
        }

        /// <summary>
        /// Maximum levels (Redis <c>ZSKIPLIST_MAXLEVEL</c>).
        /// </summary>
        public static int MaxLevel
        {
            get
            {
                return _MaxLevel;
            }
        }

        #endregion

        #region Private-Members

        private static readonly int _MaxLevel = 32;
        private static readonly double _Probability = 0.25;

        private readonly Node _Header;
        private Node? _Tail = null;
        private long _Length = 0;
        private int _Level = 1;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty skip list.
        /// </summary>
        public SkipList()
        {
            _Header = new Node(_MaxLevel, 0, default(ByteKey));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Insert an element. The caller guarantees the member is not already present.
        /// </summary>
        /// <param name="score">Score (not NaN).</param>
        /// <param name="member">Member.</param>
        public void Insert(double score, ByteKey member)
        {
            if (Double.IsNaN(score)) throw new ArgumentException("Score is NaN.", nameof(score));
            Node[] update = new Node[_MaxLevel];
            long[] rank = new long[_MaxLevel];
            Node x = _Header;
            for (int i = _Level - 1; i >= 0; i--)
            {
                rank[i] = i == _Level - 1 ? 0 : rank[i + 1];
                while (x.Levels[i].Forward != null && Less(x.Levels[i].Forward!, score, member))
                {
                    rank[i] += x.Levels[i].Span;
                    x = x.Levels[i].Forward!;
                }
                update[i] = x;
            }

            int level = RandomLevel();
            if (level > _Level)
            {
                for (int i = _Level; i < level; i++)
                {
                    rank[i] = 0;
                    update[i] = _Header;
                    update[i].Levels[i].Span = _Length;
                }
                _Level = level;
            }

            Node node = new Node(level, score, member);
            for (int i = 0; i < level; i++)
            {
                node.Levels[i].Forward = update[i].Levels[i].Forward;
                update[i].Levels[i].Forward = node;
                node.Levels[i].Span = update[i].Levels[i].Span - (rank[0] - rank[i]);
                update[i].Levels[i].Span = (rank[0] - rank[i]) + 1;
            }

            for (int i = level; i < _Level; i++) update[i].Levels[i].Span++;

            node.Backward = update[0] == _Header ? null : update[0];
            if (node.Levels[0].Forward != null) node.Levels[0].Forward!.Backward = node;
            else _Tail = node;
            _Length++;
        }

        /// <summary>
        /// Delete an element.
        /// </summary>
        /// <param name="score">Its current score.</param>
        /// <param name="member">Member.</param>
        /// <returns>True when found and deleted.</returns>
        public bool Delete(double score, ByteKey member)
        {
            Node[] update = new Node[_MaxLevel];
            Node x = _Header;
            for (int i = _Level - 1; i >= 0; i--)
            {
                while (x.Levels[i].Forward != null && Less(x.Levels[i].Forward!, score, member)) x = x.Levels[i].Forward!;
                update[i] = x;
            }

            Node? target = x.Levels[0].Forward;
            if (target == null || target.Score != score || !target.Member.Equals(member)) return false;
            DeleteNode(target, update);
            return true;
        }

        /// <summary>
        /// Change an element's score, moving it only when its position changes (Redis <c>zslUpdateScore</c>).
        /// </summary>
        /// <param name="currentScore">Current score.</param>
        /// <param name="member">Member.</param>
        /// <param name="newScore">New score.</param>
        /// <exception cref="InvalidOperationException">The element is not present.</exception>
        public void UpdateScore(double currentScore, ByteKey member, double newScore)
        {
            Node[] update = new Node[_MaxLevel];
            Node x = _Header;
            for (int i = _Level - 1; i >= 0; i--)
            {
                while (x.Levels[i].Forward != null && Less(x.Levels[i].Forward!, currentScore, member)) x = x.Levels[i].Forward!;
                update[i] = x;
            }

            Node? target = x.Levels[0].Forward;
            if (target == null || target.Score != currentScore || !target.Member.Equals(member))
                throw new InvalidOperationException("The element is not in the skip list.");

            bool stays = (target.Backward == null || target.Backward.Score < newScore || (target.Backward.Score == newScore && target.Backward.Member.CompareTo(member) < 0))
                && (target.Levels[0].Forward == null || target.Levels[0].Forward!.Score > newScore || (target.Levels[0].Forward!.Score == newScore && target.Levels[0].Forward!.Member.CompareTo(member) > 0));
            if (stays)
            {
                target.Score = newScore;
                return;
            }

            DeleteNode(target, update);
            Insert(newScore, member);
        }

        /// <summary>
        /// The 1-based rank of an element, or 0 when it is not present.
        /// </summary>
        /// <param name="score">Its score.</param>
        /// <param name="member">Member.</param>
        /// <returns>Rank.</returns>
        public long GetRank(double score, ByteKey member)
        {
            long rank = 0;
            Node x = _Header;
            for (int i = _Level - 1; i >= 0; i--)
            {
                while (x.Levels[i].Forward != null && LessOrEqual(x.Levels[i].Forward!, score, member))
                {
                    rank += x.Levels[i].Span;
                    x = x.Levels[i].Forward!;
                }

                if (x != _Header && x.Score == score && x.Member.Equals(member)) return rank;
            }

            return 0;
        }

        /// <summary>
        /// The element at a 1-based rank.
        /// </summary>
        /// <param name="rank">Rank, 1 to <see cref="Count"/>.</param>
        /// <param name="entry">The element when found.</param>
        /// <returns>True when the rank is in range.</returns>
        public bool TryGetByRank(long rank, out SkipListEntry entry)
        {
            Node? node = NodeByRank(rank);
            entry = node == null ? default(SkipListEntry) : new SkipListEntry(node.Score, node.Member);
            return node != null;
        }

        /// <summary>
        /// Copy up to <paramref name="count"/> elements starting at a 1-based rank, walking forward (or backward
        /// when <paramref name="reverse"/> is set, in which case <paramref name="startRank"/> counts from the
        /// tail). O(log n + count).
        /// </summary>
        /// <param name="startRank">1-based starting rank.</param>
        /// <param name="count">Maximum elements.</param>
        /// <param name="reverse">Walk from the tail.</param>
        /// <param name="output">Destination.</param>
        /// <returns>Elements copied.</returns>
        public int CopyRange(long startRank, long count, bool reverse, List<SkipListEntry> output)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));
            if (startRank < 1 || startRank > _Length || count <= 0) return 0;
            Node? node = NodeByRank(reverse ? _Length - startRank + 1 : startRank);
            int copied = 0;
            while (node != null && copied < count)
            {
                output.Add(new SkipListEntry(node.Score, node.Member));
                copied++;
                node = reverse ? node.Backward : node.Levels[0].Forward;
            }

            return copied;
        }

        /// <summary>
        /// Visit, in order, each element from the first whose score is at least <paramref name="min"/>, until the
        /// visitor returns false: one descent, then a walk along level 0.
        /// </summary>
        /// <param name="min">Minimum score (inclusive).</param>
        /// <param name="visitor">Called with each element's score and member; return false to stop.</param>
        public void Scan(double min, Func<double, ByteKey, bool> visitor)
        {
            if (visitor == null) throw new ArgumentNullException(nameof(visitor));
            Node x = _Header;
            for (int i = _Level - 1; i >= 0; i--)
            {
                while (x.Levels[i].Forward != null && x.Levels[i].Forward!.Score < min) x = x.Levels[i].Forward!;
            }
            for (Node? node = x.Levels[0].Forward; node != null; node = node.Levels[0].Forward)
            {
                if (!visitor(node.Score, node.Member)) return;
            }
        }

        /// <summary>
        /// The 1-based rank of the first element whose score is in a range, or 0 when none is.
        /// </summary>
        /// <param name="min">Minimum score.</param>
        /// <param name="minExclusive">Whether the minimum is excluded.</param>
        /// <param name="max">Maximum score.</param>
        /// <param name="maxExclusive">Whether the maximum is excluded.</param>
        /// <returns>Rank.</returns>
        public long FirstRankInScoreRange(double min, bool minExclusive, double max, bool maxExclusive)
        {
            if (!ScoreRangeNonEmpty(min, minExclusive, max, maxExclusive)) return 0;
            long rank = 0;
            Node x = _Header;
            for (int i = _Level - 1; i >= 0; i--)
            {
                while (x.Levels[i].Forward != null && !ScoreGteMin(x.Levels[i].Forward!.Score, min, minExclusive))
                {
                    rank += x.Levels[i].Span;
                    x = x.Levels[i].Forward!;
                }
            }

            Node? first = x.Levels[0].Forward;
            if (first == null || !ScoreLteMax(first.Score, max, maxExclusive)) return 0;
            return rank + 1;
        }

        /// <summary>
        /// The 1-based rank of the last element whose score is in a range, or 0 when none is.
        /// </summary>
        /// <param name="min">Minimum score.</param>
        /// <param name="minExclusive">Whether the minimum is excluded.</param>
        /// <param name="max">Maximum score.</param>
        /// <param name="maxExclusive">Whether the maximum is excluded.</param>
        /// <returns>Rank.</returns>
        public long LastRankInScoreRange(double min, bool minExclusive, double max, bool maxExclusive)
        {
            if (!ScoreRangeNonEmpty(min, minExclusive, max, maxExclusive)) return 0;
            long rank = 0;
            Node x = _Header;
            for (int i = _Level - 1; i >= 0; i--)
            {
                while (x.Levels[i].Forward != null && ScoreLteMax(x.Levels[i].Forward!.Score, max, maxExclusive))
                {
                    rank += x.Levels[i].Span;
                    x = x.Levels[i].Forward!;
                }
            }

            if (x == _Header || !ScoreGteMin(x.Score, min, minExclusive)) return 0;
            return rank;
        }

        /// <summary>
        /// The 1-based rank of the first element whose member is in a lex range (all scores assumed equal), or 0.
        /// A null bound is unbounded.
        /// </summary>
        /// <param name="min">Minimum member, or null for negative infinity.</param>
        /// <param name="minExclusive">Whether the minimum is excluded.</param>
        /// <param name="max">Maximum member, or null for positive infinity.</param>
        /// <param name="maxExclusive">Whether the maximum is excluded.</param>
        /// <returns>Rank.</returns>
        public long FirstRankInLexRange(byte[]? min, bool minExclusive, byte[]? max, bool maxExclusive)
        {
            long rank = 0;
            Node x = _Header;
            for (int i = _Level - 1; i >= 0; i--)
            {
                while (x.Levels[i].Forward != null && !LexGteMin(x.Levels[i].Forward!.Member, min, minExclusive))
                {
                    rank += x.Levels[i].Span;
                    x = x.Levels[i].Forward!;
                }
            }

            Node? first = x.Levels[0].Forward;
            if (first == null || !LexLteMax(first.Member, max, maxExclusive)) return 0;
            return rank + 1;
        }

        /// <summary>
        /// The 1-based rank of the last element whose member is in a lex range, or 0.
        /// </summary>
        /// <param name="min">Minimum member, or null for negative infinity.</param>
        /// <param name="minExclusive">Whether the minimum is excluded.</param>
        /// <param name="max">Maximum member, or null for positive infinity.</param>
        /// <param name="maxExclusive">Whether the maximum is excluded.</param>
        /// <returns>Rank.</returns>
        public long LastRankInLexRange(byte[]? min, bool minExclusive, byte[]? max, bool maxExclusive)
        {
            long rank = 0;
            Node x = _Header;
            for (int i = _Level - 1; i >= 0; i--)
            {
                while (x.Levels[i].Forward != null && LexLteMax(x.Levels[i].Forward!.Member, max, maxExclusive))
                {
                    rank += x.Levels[i].Span;
                    x = x.Levels[i].Forward!;
                }
            }

            if (x == _Header || !LexGteMin(x.Member, min, minExclusive)) return 0;
            return rank;
        }

        /// <summary>
        /// Remove every element.
        /// </summary>
        public void Clear()
        {
            for (int i = 0; i < _MaxLevel; i++)
            {
                _Header.Levels[i].Forward = null;
                _Header.Levels[i].Span = 0;
            }

            _Tail = null;
            _Length = 0;
            _Level = 1;
        }

        #endregion

        #region Private-Methods

        private static bool Less(Node node, double score, ByteKey member)
        {
            return node.Score < score || (node.Score == score && node.Member.CompareTo(member) < 0);
        }

        private static bool LessOrEqual(Node node, double score, ByteKey member)
        {
            return node.Score < score || (node.Score == score && node.Member.CompareTo(member) <= 0);
        }

        private static bool ScoreGteMin(double value, double min, bool exclusive)
        {
            return exclusive ? value > min : value >= min;
        }

        private static bool ScoreLteMax(double value, double max, bool exclusive)
        {
            return exclusive ? value < max : value <= max;
        }

        private static bool ScoreRangeNonEmpty(double min, bool minExclusive, double max, bool maxExclusive)
        {
            if (min > max || (min == max && (minExclusive || maxExclusive))) return false;
            return true;
        }

        private static bool LexGteMin(ByteKey value, byte[]? min, bool exclusive)
        {
            if (min == null) return true;
            int c = value.Span.SequenceCompareTo(min);
            return exclusive ? c > 0 : c >= 0;
        }

        private static bool LexLteMax(ByteKey value, byte[]? max, bool exclusive)
        {
            if (max == null) return true;
            int c = value.Span.SequenceCompareTo(max);
            return exclusive ? c < 0 : c <= 0;
        }

        private static int RandomLevel()
        {
            int level = 1;
            while (level < _MaxLevel && Random.Shared.NextDouble() < _Probability) level++;
            return level;
        }

        private Node? NodeByRank(long rank)
        {
            if (rank < 1 || rank > _Length) return null;
            if (rank == _Length) return _Tail;
            long traversed = 0;
            Node x = _Header;
            for (int i = _Level - 1; i >= 0; i--)
            {
                while (x.Levels[i].Forward != null && traversed + x.Levels[i].Span <= rank)
                {
                    traversed += x.Levels[i].Span;
                    x = x.Levels[i].Forward!;
                }

                if (traversed == rank) return x;
            }

            return null;
        }

        private void DeleteNode(Node node, Node[] update)
        {
            for (int i = 0; i < _Level; i++)
            {
                if (update[i].Levels[i].Forward == node)
                {
                    update[i].Levels[i].Span += node.Levels[i].Span - 1;
                    update[i].Levels[i].Forward = node.Levels[i].Forward;
                }
                else
                {
                    update[i].Levels[i].Span -= 1;
                }
            }

            if (node.Levels[0].Forward != null) node.Levels[0].Forward!.Backward = node.Backward;
            else _Tail = node.Backward;

            while (_Level > 1 && _Header.Levels[_Level - 1].Forward == null) _Level--;
            _Length--;
        }

        #endregion

        #region Private-Classes

        private sealed class Node
        {
            public double Score;
            public readonly ByteKey Member;
            public Node? Backward;
            public readonly Level[] Levels;

            public Node(int level, double score, ByteKey member)
            {
                Score = score;
                Member = member;
                Levels = new Level[level];
                for (int i = 0; i < level; i++) Levels[i] = new Level();
            }
        }

        private sealed class Level
        {
            public Node? Forward;
            public long Span;
        }

        #endregion
    }
}
