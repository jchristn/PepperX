namespace PepperX.Core.DataTypes
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;

    /// <summary>
    /// Orders key strings by the unsigned byte order of their encoded bytes (<see cref="RedisKeyCodec"/>), the
    /// order Redis and PostgreSQL <c>bytea</c> use (V020_PLAN.md M24.2 R3). It compares chars up to their
    /// vectorized common prefix and decides from the first differing char when neither side is a surrogate,
    /// because for BMP text UTF-16 order equals UTF-8 byte order; only when the first difference involves a
    /// surrogate (a supplementary character or an escaped byte) does it encode the two suffixes and compare
    /// bytes. Null sorts before every key. This type is thread-safe.
    /// </summary>
    public sealed class RedisKeyComparer : IComparer<string>
    {
        #region Public-Members

        /// <summary>
        /// The shared instance.
        /// </summary>
        public static RedisKeyComparer Instance => _Instance;

        #endregion

        #region Private-Members

        private static readonly RedisKeyComparer _Instance = new RedisKeyComparer();
        private static readonly int _StackLimitBytes = 512;

        #endregion

        #region Constructors-and-Factories

        private RedisKeyComparer()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compare two key strings by the unsigned byte order of their encoded bytes.
        /// </summary>
        /// <param name="x">First key.</param>
        /// <param name="y">Second key.</param>
        /// <returns>Negative, zero, or positive as <paramref name="x"/> sorts before, with, or after <paramref name="y"/>.</returns>
        /// <exception cref="ArgumentException">A key holds a lone surrogate outside U+DC80..U+DCFF.</exception>
        public int Compare(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x == null) return -1;
            if (y == null) return 1;

            ReadOnlySpan<char> a = x.AsSpan();
            ReadOnlySpan<char> b = y.AsSpan();
            int i = a.CommonPrefixLength(b);

            // Never split a surrogate pair: back up to its high half so the suffixes start on a scalar.
            if (i > 0 && Char.IsHighSurrogate(a[i - 1])) i--;

            if (i == a.Length) return i == b.Length ? 0 : -1;
            if (i == b.Length) return 1;

            char ca = a[i];
            char cb = b[i];
            if (!Char.IsSurrogate(ca) && !Char.IsSurrogate(cb)) return ca - cb;

            return CompareEncoded(a.Slice(i), b.Slice(i));
        }

        #endregion

        #region Private-Methods

        private static int CompareEncoded(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
        {
            int lengthA = a.Length * 3;
            int lengthB = b.Length * 3;
            int total = lengthA + lengthB;
            byte[]? rented = null;
            Span<byte> buffer = total <= _StackLimitBytes ? stackalloc byte[total] : (rented = ArrayPool<byte>.Shared.Rent(total)).AsSpan(0, total);
            try
            {
                Span<byte> bufferA = buffer.Slice(0, lengthA);
                Span<byte> bufferB = buffer.Slice(lengthA, lengthB);
                int writtenA = RedisKeyCodec.Encode(a, bufferA);
                int writtenB = RedisKeyCodec.Encode(b, bufferB);
                int result = bufferA.Slice(0, writtenA).SequenceCompareTo(bufferB.Slice(0, writtenB));
                return result < 0 ? -1 : (result > 0 ? 1 : 0);
            }
            finally
            {
                if (rented != null) ArrayPool<byte>.Shared.Return(rented);
            }
        }

        #endregion
    }
}
