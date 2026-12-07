namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.Enums;

    /// <summary>
    /// Range selection and destination writes shared by the Memory sorted-set and geo operations: rank, score, and
    /// lex ranges over the skip list in O(log N + M), and the store-command pattern (replace the destination, or
    /// delete it when the result is empty).
    /// </summary>
    internal static class MemorySortedSetHelpers
    {
        #region Public-Methods

        /// <summary>
        /// The 1-based inclusive rank window of a score or lex range in ascending order.
        /// </summary>
        /// <param name="value">Sorted set.</param>
        /// <param name="query">Range query (score or lex).</param>
        /// <param name="first">First rank, 0 when empty.</param>
        /// <param name="last">Last rank, 0 when empty.</param>
        internal static void RankWindow(MemorySortedSetValue value, SortedSetRangeQuery query, out long first, out long last)
        {
            first = 0;
            last = 0;
            SkipList index = value.Index;
            if (query.Kind == SortedSetRangeKindEnum.Score)
            {
                if (ScoreBound.IsEmptyRange(query.MinScore, query.MaxScore)) return;
                first = index.FirstRankInScoreRange(query.MinScore.Value, query.MinScore.Exclusive, query.MaxScore.Value, query.MaxScore.Exclusive);
                if (first == 0) return;
                last = index.LastRankInScoreRange(query.MinScore.Value, query.MinScore.Exclusive, query.MaxScore.Value, query.MaxScore.Exclusive);
                if (last < first)
                {
                    first = 0;
                    last = 0;
                }
                return;
            }

            if (query.Kind == SortedSetRangeKindEnum.Lex)
            {
                LexBound? min = query.MinLex;
                LexBound? max = query.MaxLex;
                if (min == null || max == null || LexBound.IsEmptyRange(min, max)) return;
                byte[]? minBytes = min.IsNegativeInfinity ? null : min.Member;
                byte[]? maxBytes = max.IsPositiveInfinity ? null : max.Member;
                first = index.FirstRankInLexRange(minBytes, min.Exclusive, maxBytes, max.Exclusive);
                if (first == 0) return;
                last = index.LastRankInLexRange(minBytes, min.Exclusive, maxBytes, max.Exclusive);
                if (last < first)
                {
                    first = 0;
                    last = 0;
                }
                return;
            }

            long length = index.Count;
            long start = query.Start;
            long stop = query.Stop;
            if (start < 0) start += length;
            if (stop < 0) stop += length;
            if (start < 0) start = 0;
            if (start > stop || start >= length) return;
            if (stop >= length) stop = length - 1;
            if (query.Reverse)
            {
                // Rank ranges count from the tail when reversed.
                first = length - stop;
                last = length - start;
            }
            else
            {
                first = start + 1;
                last = stop + 1;
            }
        }

        /// <summary>
        /// The elements of a range in reply order, honoring <c>REV</c> and <c>LIMIT</c>.
        /// </summary>
        /// <param name="value">Sorted set.</param>
        /// <param name="query">Query.</param>
        /// <returns>Elements.</returns>
        internal static List<SkipListEntry> Collect(MemorySortedSetValue value, SortedSetRangeQuery query)
        {
            List<SkipListEntry> output = new List<SkipListEntry>();
            long first;
            long last;
            RankWindow(value, query, out first, out last);
            if (first == 0) return output;

            long available = last - first + 1;
            long offset = 0;
            long count = available;
            if (query.Kind != SortedSetRangeKindEnum.Rank)
            {
                offset = query.Offset;
                if (offset < 0) return output;
                if (query.Count >= 0) count = query.Count;
            }

            if (offset >= available) return output;
            long take = Math.Min(count, available - offset);
            if (take <= 0) return output;

            long length = value.Index.Count;
            if (query.Reverse)
            {
                // CopyRange in reverse counts its start from the tail.
                long tailStart = length - last + 1 + offset;
                value.Index.CopyRange(tailStart, take, true, output);
            }
            else
            {
                value.Index.CopyRange(first + offset, take, false, output);
            }

            return output;
        }

        /// <summary>
        /// Build a sorted set from entries (members are not copied).
        /// </summary>
        /// <param name="entries">Entries.</param>
        /// <returns>The value.</returns>
        internal static MemorySortedSetValue Build(List<SortedSetEntry> entries)
        {
            MemorySortedSetValue value = new MemorySortedSetValue();
            foreach (SortedSetEntry e in entries) value.Set(new ByteKey(e.Member), e.Score);
            return value;
        }

        /// <summary>
        /// Write a store command's result to its destination: replace whatever is there with the new value, or
        /// delete the destination when the result is empty. Caller holds the destination's stripe.
        /// </summary>
        /// <param name="core">Engine core.</param>
        /// <param name="container">Container.</param>
        /// <param name="destination">Destination key.</param>
        /// <param name="value">Result (may be empty).</param>
        /// <param name="command">Command name in lower case for the event.</param>
        /// <returns>The stored size.</returns>
        internal static long Store(MemoryEngineCore core, MemoryContainer container, string destination, MemorySortedSetValue value, string command)
        {
            MemoryEntry? old = core.Lookup(container, destination);
            if (value.MemberCount == 0)
            {
                if (old != null && core.Remove(container, old)) core.PublishDeleted(container, old, "del");
                return 0;
            }

            DateTime? expires = core.DefaultExpiry(container);
            MemoryEntry entry = old == null
                ? core.Insert(container, destination, value, expires)
                : core.Replace(container, old, destination, value, expires);
            core.PublishModified(container, entry, command);
            return value.MemberCount;
        }

        #endregion
    }
}
