namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// A binary-safe member, field, or element name: a struct over a byte array with ordinal equality, a
    /// cached hash, and unsigned byte-wise ordering (memcmp), so members are never converted to strings. The
    /// array is owned by the key and must not be changed after construction.
    /// </summary>
    public readonly struct ByteKey : IEquatable<ByteKey>, IComparable<ByteKey>
    {
        #region Public-Members

        /// <summary>
        /// The bytes.
        /// </summary>
        public byte[] Bytes
        {
            get
            {
                return _Bytes ?? Array.Empty<byte>();
            }
        }

        /// <summary>
        /// Length in bytes.
        /// </summary>
        public int Length
        {
            get
            {
                return _Bytes == null ? 0 : _Bytes.Length;
            }
        }

        /// <summary>
        /// The bytes as a span.
        /// </summary>
        public ReadOnlySpan<byte> Span
        {
            get
            {
                return _Bytes;
            }
        }

        #endregion

        #region Private-Members

        private readonly byte[] _Bytes;
        private readonly int _Hash;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Wrap a byte array. The key takes ownership; the caller must not change the array afterwards.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <exception cref="ArgumentNullException"><paramref name="bytes"/> is null.</exception>
        public ByteKey(byte[] bytes)
        {
            _Bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
            _Hash = ComputeHash(bytes);
        }

        /// <summary>
        /// Copy a span into a new key.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <returns>The key.</returns>
        public static ByteKey Copy(ReadOnlySpan<byte> bytes)
        {
            return new ByteKey(bytes.ToArray());
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Ordinal equality.
        /// </summary>
        /// <param name="other">Other key.</param>
        /// <returns>True when the bytes are equal.</returns>
        public bool Equals(ByteKey other)
        {
            if (_Hash != other._Hash) return false;
            return Span.SequenceEqual(other.Span);
        }

        /// <summary>
        /// Ordinal equality.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <returns>True when equal.</returns>
        public override bool Equals(object? obj)
        {
            return obj is ByteKey other && Equals(other);
        }

        /// <summary>
        /// The cached hash.
        /// </summary>
        /// <returns>Hash.</returns>
        public override int GetHashCode()
        {
            return _Hash;
        }

        /// <summary>
        /// Unsigned byte-wise comparison, shorter first on a common prefix (Redis's memcmp order).
        /// </summary>
        /// <param name="other">Other key.</param>
        /// <returns>Comparison.</returns>
        public int CompareTo(ByteKey other)
        {
            return Span.SequenceCompareTo(other.Span);
        }

        /// <summary>
        /// The bytes as Latin-1 text, for diagnostics only.
        /// </summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            return System.Text.Encoding.Latin1.GetString(Span);
        }

        /// <summary>
        /// Equality operator.
        /// </summary>
        /// <param name="a">Left.</param>
        /// <param name="b">Right.</param>
        /// <returns>True when equal.</returns>
        public static bool operator ==(ByteKey a, ByteKey b)
        {
            return a.Equals(b);
        }

        /// <summary>
        /// Inequality operator.
        /// </summary>
        /// <param name="a">Left.</param>
        /// <param name="b">Right.</param>
        /// <returns>True when not equal.</returns>
        public static bool operator !=(ByteKey a, ByteKey b)
        {
            return !a.Equals(b);
        }

        #endregion

        #region Private-Methods

        private static int ComputeHash(ReadOnlySpan<byte> bytes)
        {
            HashCode hash = new HashCode();
            hash.AddBytes(bytes);
            return hash.ToHashCode();
        }

        #endregion
    }
}
