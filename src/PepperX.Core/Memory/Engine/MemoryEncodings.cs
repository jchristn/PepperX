namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// The encodings Redis 8.12 holds for sets, sorted sets, and lists (M10-06). Redis converts a set up from
    /// <c>intset</c> to <c>listpack</c> to <c>hashtable</c> and a sorted set from <c>listpack</c> to <c>btree</c>, and
    /// never back; a list becomes a <c>quicklist</c> past one 8 KiB listpack node and returns to <c>listpack</c> only
    /// when a shrinking command (<c>LPOP</c>, <c>RPOP</c>, <c>LREM</c>, <c>LTRIM</c>, <c>LSET</c>) leaves it under half a
    /// node. <see cref="Observe"/> runs after each write and keeps that state on the value; <c>OBJECT ENCODING</c>
    /// reports the larger of the state and the content.
    /// </summary>
    internal static class MemoryEncodings
    {
        #region Internal-Members

        /// <summary>
        /// <c>set-max-listpack-entries</c> and <c>zset-max-listpack-entries</c>.
        /// </summary>
        internal static int ListpackEntries { get; set; } = 128;

        /// <summary>
        /// <c>set-max-listpack-value</c> and <c>zset-max-listpack-value</c>.
        /// </summary>
        internal static int ListpackValueBytes { get; set; } = 64;

        /// <summary>
        /// <c>set-max-intset-entries</c>.
        /// </summary>
        internal static int IntsetEntries { get; set; } = 512;

        /// <summary>
        /// Bytes of one list listpack node (<c>list-max-listpack-size -2</c>).
        /// </summary>
        internal static int ListNodeBytes { get; set; } = 8192;

        /// <summary>
        /// Redis's <c>SPOP_MOVE_STRATEGY_MUL</c>: <c>SPOP</c> with a count builds a new set from the remaining members
        /// when fewer than the count divided by this remain.
        /// </summary>
        internal static int SpopMoveStrategyMultiplier { get; set; } = 5;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Update a value's encoding state after a write.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="command">Lowercase event name of the write.</param>
        internal static void Observe(MemoryValue value, string command)
        {
            MemorySetValue? set = value as MemorySetValue;
            if (set != null)
            {
                if (set.EncodingFloor < 2) set.EncodingFloor = Math.Max(set.EncodingFloor, SetLevel(set));
                return;
            }

            MemorySortedSetValue? zset = value as MemorySortedSetValue;
            if (zset != null)
            {
                if (!zset.IsBtree) zset.IsBtree = SortedSetOverListpack(zset);
                return;
            }

            MemoryListValue? list = value as MemoryListValue;
            if (list != null)
            {
                long bytes = ListBytes(list, ListNodeBytes);
                if (bytes > ListNodeBytes) list.IsQuicklist = true;
                else if (list.IsQuicklist && IsShrinking(command) && bytes <= ListNodeBytes / 2) list.IsQuicklist = false;
            }
        }

        /// <summary>
        /// <c>OBJECT ENCODING</c> of a set.
        /// </summary>
        internal static string SetEncoding(MemorySetValue set)
        {
            int level = Math.Max(set.EncodingFloor, SetLevel(set));
            if (set.ExpiryEncoding) return level >= 2 ? "hashtable" : "listpackex";
            if (level == 0) return "intset";
            return level == 1 ? "listpack" : "hashtable";
        }

        /// <summary>
        /// <c>OBJECT ENCODING</c> of a sorted set (Redis 8.12 keeps one past the listpack limits as a B+ tree).
        /// </summary>
        internal static string SortedSetEncoding(MemorySortedSetValue zset)
        {
            return zset.IsBtree || SortedSetOverListpack(zset) ? "btree" : "listpack";
        }

        /// <summary>
        /// <c>OBJECT ENCODING</c> of a list.
        /// </summary>
        internal static string ListEncoding(MemoryListValue list)
        {
            return list.IsQuicklist || ListBytes(list, ListNodeBytes) > ListNodeBytes ? "quicklist" : "listpack";
        }

        #endregion

        #region Private-Methods

        private static int SetLevel(MemorySetValue set)
        {
            // 0: every member an integer and at most set-max-intset-entries; 1: within the listpack limits; 2: past them.
            if (set.Members.Count > IntsetEntries) return 2;
            bool integers = !set.ExpiryEncoding;
            bool small = set.Members.Count <= ListpackEntries;
            foreach (ByteKey member in set.Members)
            {
                long ignored;
                if (integers && !MemoryKeyOperations.TryParseInteger(member.Bytes, out ignored)) integers = false;
                if (member.Length > ListpackValueBytes) small = false;
                if (!integers && !small) break;
            }
            if (integers) return 0;
            return small ? 1 : 2;
        }

        private static bool SortedSetOverListpack(MemorySortedSetValue zset)
        {
            if (zset.Scores.Count > ListpackEntries) return true;
            foreach (KeyValuePair<ByteKey, double> pair in zset.Scores)
            {
                if (pair.Key.Length > ListpackValueBytes) return true;
            }
            return false;
        }

        private static long ListBytes(MemoryListValue list, long stopAbove)
        {
            // A listpack node: a 6-byte header and about two bytes of overhead per entry. The count stops once it
            // passes the limit, so the cost is bounded by one node's worth of entries.
            long total = 6;
            for (int i = 0; i < list.Count; i++)
            {
                total += list.Get(i).Length + 2;
                if (total > stopAbove) return total;
            }
            return total;
        }

        private static bool IsShrinking(string command)
        {
            return command == "lpop" || command == "rpop" || command == "lrem" || command == "ltrim" || command == "lset";
        }

        #endregion
    }
}
