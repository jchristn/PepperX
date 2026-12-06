namespace PepperX.Core.DataTypes.Sets
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Redis's compact-encoding rules for sets and sorted sets at default settings, which decide reply order and
    /// whether <c>SSCAN</c> and <c>ZSCAN</c> return everything in one call: an all-integer set of at most
    /// <c>set-max-intset-entries</c> members is an intset (sorted by value); a set or sorted set of at most 128
    /// members of at most 64 bytes is a listpack (a sorted set's listpack is in score order).
    /// </summary>
    public static class SetEncodingRules
    {
        #region Public-Members

        /// <summary>
        /// <c>set-max-intset-entries</c>.
        /// </summary>
        public static int IntsetEntries => 512;

        /// <summary>
        /// <c>set-max-listpack-entries</c> and <c>zset-max-listpack-entries</c>.
        /// </summary>
        public static int ListpackEntries => 128;

        /// <summary>
        /// <c>set-max-listpack-value</c> and <c>zset-max-listpack-value</c>.
        /// </summary>
        public static int ListpackValueBytes => 64;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether members make an intset: at most <see cref="IntsetEntries"/>, each a canonical 64-bit integer.
        /// </summary>
        /// <param name="members">Members.</param>
        /// <returns>True for an intset.</returns>
        public static bool IsIntset(IReadOnlyList<byte[]> members)
        {
            if (members == null) throw new ArgumentNullException(nameof(members));
            if (members.Count > IntsetEntries) return false;
            for (int i = 0; i < members.Count; i++)
            {
                if (!TryParseInteger(members[i], out long _)) return false;
            }
            return true;
        }

        /// <summary>
        /// Whether members fit a listpack: at most <see cref="ListpackEntries"/>, each at most
        /// <see cref="ListpackValueBytes"/> bytes.
        /// </summary>
        /// <param name="count">Member count.</param>
        /// <param name="longestMember">Length of the longest member.</param>
        /// <returns>True for a listpack.</returns>
        public static bool IsListpack(long count, long longestMember)
        {
            return count <= ListpackEntries && longestMember <= ListpackValueBytes;
        }

        /// <summary>
        /// Whether a set is in a compact encoding (intset or listpack), which <c>SSCAN</c> returns whole.
        /// </summary>
        /// <param name="members">Members.</param>
        /// <returns>True when compact.</returns>
        public static bool IsCompactSet(IReadOnlyList<byte[]> members)
        {
            if (members == null) throw new ArgumentNullException(nameof(members));
            if (IsIntset(members)) return true;
            if (members.Count > ListpackEntries) return false;
            long longest = 0;
            for (int i = 0; i < members.Count; i++) longest = Math.Max(longest, members[i].Length);
            return IsListpack(members.Count, longest);
        }

        /// <summary>
        /// Members in intset order (ascending by value) when they make an intset; otherwise the list unchanged.
        /// </summary>
        /// <param name="members">Members.</param>
        /// <returns>Ordered members.</returns>
        public static List<byte[]> IntsetOrder(List<byte[]> members)
        {
            if (members == null) throw new ArgumentNullException(nameof(members));
            if (members.Count < 2 || members.Count > IntsetEntries) return members;
            long[] values = new long[members.Count];
            for (int i = 0; i < members.Count; i++)
            {
                if (!TryParseInteger(members[i], out values[i])) return members;
            }
            byte[][] sorted = members.ToArray();
            Array.Sort(values, sorted);
            return new List<byte[]>(sorted);
        }

        /// <summary>
        /// Parse a member as Redis's <c>string2ll</c> does: an optional minus, no leading zeros, no plus or spaces,
        /// and within 64 bits.
        /// </summary>
        /// <param name="bytes">Member.</param>
        /// <param name="value">Value when parsed.</param>
        /// <returns>True when the member is a canonical integer.</returns>
        public static bool TryParseInteger(byte[] bytes, out long value)
        {
            value = 0;
            if (bytes == null || bytes.Length == 0 || bytes.Length > 20) return false;
            int i = 0;
            bool negative = bytes[0] == (byte)'-';
            if (negative)
            {
                if (bytes.Length == 1) return false;
                i = 1;
            }
            if (bytes[i] == (byte)'0') return bytes.Length == 1;
            ulong magnitude = 0;
            for (; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                if (b < (byte)'0' || b > (byte)'9') return false;
                if (magnitude > UInt64.MaxValue / 10) return false;
                ulong next = magnitude * 10 + (ulong)(b - (byte)'0');
                if (next < magnitude) return false;
                magnitude = next;
            }
            if (negative)
            {
                if (magnitude > 9223372036854775808UL) return false;
                value = magnitude == 9223372036854775808UL ? Int64.MinValue : -(long)magnitude;
                return true;
            }
            if (magnitude > Int64.MaxValue) return false;
            value = (long)magnitude;
            return true;
        }

        #endregion
    }
}
