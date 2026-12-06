namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Cursor paging for <c>SCAN</c>, <c>HSCAN</c>, <c>SSCAN</c>, and <c>ZSCAN</c> in Memory mode. Items are visited
    /// in the order of a stable 64-bit hash, and the cursor is the hash of the next item to return, so an item
    /// present for the whole iteration is returned at least once and an item never moves behind the cursor, which is
    /// Redis's guarantee. A cursor of 0 starts and ends an iteration. Collections at or under
    /// <see cref="SinglePageLimit"/> items come back in one page whatever the <c>COUNT</c>, as Redis does for its
    /// compact encodings.
    /// </summary>
    internal static class MemoryScanCursor
    {
        #region Public-Members

        /// <summary>
        /// Collections with at most this many items are returned in one page (Redis's listpack thresholds).
        /// </summary>
        internal static int SinglePageLimit
        {
            get
            {
                return _SinglePageLimit;
            }
        }

        #endregion

        #region Private-Members

        private static readonly int _SinglePageLimit = 128;
        private static readonly ulong _Offset = 14695981039346656037UL;
        private static readonly ulong _Prime = 1099511628211UL;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The scan hash of a key (never 0).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Hash.</returns>
        internal static ulong Hash(string key)
        {
            ulong h = _Offset;
            for (int i = 0; i < key.Length; i++)
            {
                h ^= key[i];
                h *= _Prime;
            }

            return Mix(h);
        }

        /// <summary>
        /// The scan hash of a member (never 0).
        /// </summary>
        /// <param name="bytes">Member bytes.</param>
        /// <returns>Hash.</returns>
        internal static ulong Hash(ReadOnlySpan<byte> bytes)
        {
            ulong h = _Offset;
            for (int i = 0; i < bytes.Length; i++)
            {
                h ^= bytes[i];
                h *= _Prime;
            }

            return Mix(h);
        }

        /// <summary>
        /// One page of items in hash order starting at a cursor.
        /// </summary>
        /// <typeparam name="T">Item type.</typeparam>
        /// <param name="items">Every item (any order; not changed).</param>
        /// <param name="hash">Hash of an item (see <see cref="Hash(string)"/>).</param>
        /// <param name="cursor">Cursor (0 to start).</param>
        /// <param name="count">Items to visit (Redis <c>COUNT</c>); at least 1.</param>
        /// <param name="next">The next cursor, 0 when the iteration is complete.</param>
        /// <returns>The items of the page.</returns>
        internal static List<T> Page<T>(List<T> items, Func<T, ulong> hash, ulong cursor, long count, out ulong next)
        {
            next = 0;
            if (items.Count <= _SinglePageLimit && cursor == 0) return new List<T>(items);

            List<KeyValuePair<ulong, T>> ordered = new List<KeyValuePair<ulong, T>>(items.Count);
            foreach (T item in items)
            {
                ulong h = hash(item);
                if (h >= cursor) ordered.Add(new KeyValuePair<ulong, T>(h, item));
            }

            ordered.Sort(CompareKeys);
            if (count < 1) count = 1;
            List<T> page = new List<T>();
            int i = 0;
            for (; i < ordered.Count && page.Count < count; i++) page.Add(ordered[i].Value);

            // Items that share the hash of the last one returned go in this page too, so the next cursor never
            // splits a hash.
            while (i < ordered.Count && i > 0 && ordered[i].Key == ordered[i - 1].Key)
            {
                page.Add(ordered[i].Value);
                i++;
            }

            if (i < ordered.Count) next = ordered[i].Key;
            return page;
        }

        #endregion

        #region Private-Methods

        private static int CompareKeys<T>(KeyValuePair<ulong, T> a, KeyValuePair<ulong, T> b)
        {
            return a.Key.CompareTo(b.Key);
        }

        private static ulong Mix(ulong h)
        {
            h ^= h >> 33;
            h *= 0xff51afd7ed558ccdUL;
            h ^= h >> 33;
            return h == 0 ? 1 : h;
        }

        #endregion
    }
}
