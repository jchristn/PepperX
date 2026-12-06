namespace PepperX.Core.DataTypes
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Redis byte-string order: unsigned bytes compared left to right, a proper prefix first (memcmp, then
    /// length). Used for hash fields, set members, lex ranges, and equal-score sorted set members.
    /// </summary>
    public sealed class ByteOrder : IComparer<byte[]>, IEqualityComparer<byte[]>
    {
        #region Public-Members

        /// <summary>
        /// Shared instance.
        /// </summary>
        public static readonly ByteOrder Instance = new ByteOrder();

        #endregion

        #region Constructors-and-Factories

        private ByteOrder()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compare two byte strings.
        /// </summary>
        /// <param name="x">First.</param>
        /// <param name="y">Second.</param>
        /// <returns>Negative, zero, or positive.</returns>
        public static int CompareBytes(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y)
        {
            return x.SequenceCompareTo(y);
        }

        /// <inheritdoc />
        public int Compare(byte[]? x, byte[]? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x == null) return -1;
            if (y == null) return 1;
            return x.AsSpan().SequenceCompareTo(y);
        }

        /// <inheritdoc />
        public bool Equals(byte[]? x, byte[]? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x == null || y == null) return false;
            return x.AsSpan().SequenceEqual(y);
        }

        /// <inheritdoc />
        public int GetHashCode(byte[] obj)
        {
            HashCode h = new HashCode();
            h.AddBytes(obj);
            return h.ToHashCode();
        }

        #endregion
    }
}
