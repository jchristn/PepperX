namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.Data.Common;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Binds and reads keys against the <c>bytea</c> key columns (<c>extents.object_key</c>,
    /// <c>search_changes.object_key</c>, <c>ts_rules.destination_key</c>; V020_PLAN.md M24.3). A key is always
    /// bound as its <see cref="RedisKeyCodec"/> bytes and read back through the codec, so every byte string,
    /// NUL included, is stored exactly. Holds no SQL.
    /// </summary>
    internal static class PostgresqlKeys
    {
        #region Private-Members

        private static readonly int _PooledReadLimit = 4096;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A <c>bytea</c> parameter holding a key's bytes.
        /// </summary>
        /// <param name="name">Parameter name.</param>
        /// <param name="key">Key string.</param>
        /// <returns>Parameter.</returns>
        internal static NpgsqlParameter Param(string name, string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return new NpgsqlParameter(name, NpgsqlDbType.Bytea) { Value = RedisKeyCodec.Encode(key) };
        }

        /// <summary>
        /// A <c>bytea</c> parameter holding a key's bytes, or SQL null.
        /// </summary>
        /// <param name="name">Parameter name.</param>
        /// <param name="key">Key string or null.</param>
        /// <returns>Parameter.</returns>
        internal static NpgsqlParameter ParamOrNull(string name, string? key)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Bytea) { Value = key == null ? DBNull.Value : RedisKeyCodec.Encode(key) };
        }

        /// <summary>
        /// A <c>bytea</c> parameter holding raw bytes, or SQL null (a prefix bound or a <c>LIKE</c> pattern).
        /// </summary>
        /// <param name="name">Parameter name.</param>
        /// <param name="bytes">Bytes or null.</param>
        /// <returns>Parameter.</returns>
        internal static NpgsqlParameter Bytes(string name, byte[]? bytes)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Bytea) { Value = bytes == null ? DBNull.Value : bytes };
        }

        /// <summary>
        /// A <c>bytea[]</c> parameter holding the bytes of several keys. The array type is explicit, never
        /// inferred.
        /// </summary>
        /// <param name="name">Parameter name.</param>
        /// <param name="keys">Key strings.</param>
        /// <returns>Parameter.</returns>
        internal static NpgsqlParameter Array(string name, IReadOnlyList<string> keys)
        {
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            byte[][] values = new byte[keys.Count][];
            for (int i = 0; i < values.Length; i++) values[i] = RedisKeyCodec.Encode(keys[i]);
            return new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = values };
        }

        /// <summary>
        /// Read a key from a <c>bytea</c> column. A key up to 4 KiB is copied through a pooled buffer, so the
        /// read allocates only the key string.
        /// </summary>
        /// <param name="reader">Reader positioned on a row.</param>
        /// <param name="ordinal">Column ordinal.</param>
        /// <returns>Key string.</returns>
        internal static string Read(DbDataReader reader, int ordinal)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            long length = reader.GetBytes(ordinal, 0, null, 0, 0);
            if (length == 0) return String.Empty;
            if (length > _PooledReadLimit) return RedisKeyCodec.Decode(reader.GetFieldValue<byte[]>(ordinal));

            int size = (int)length;
            byte[] rented = ArrayPool<byte>.Shared.Rent(size);
            try
            {
                long read = reader.GetBytes(ordinal, 0, rented, 0, size);
                return RedisKeyCodec.Decode(rented.AsSpan(0, (int)read));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        /// <summary>
        /// Read a nullable key from a <c>bytea</c> column.
        /// </summary>
        /// <param name="reader">Reader positioned on a row.</param>
        /// <param name="ordinal">Column ordinal.</param>
        /// <returns>Key string, or null for SQL null.</returns>
        internal static string? ReadOrNull(DbDataReader reader, int ordinal)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            return reader.IsDBNull(ordinal) ? null : Read(reader, ordinal);
        }

        /// <summary>
        /// The bytes of a text prefix filter (the lower bound of a prefix range). A text prefix matches decoded
        /// keys and key bytes alike, because UTF-8 is self-synchronizing.
        /// </summary>
        /// <param name="prefix">Prefix text.</param>
        /// <returns>Prefix bytes.</returns>
        internal static byte[] PrefixLow(string prefix)
        {
            if (prefix == null) throw new ArgumentNullException(nameof(prefix));
            return RedisKeyCodec.Encode(prefix);
        }

        /// <summary>
        /// The byte successor of a prefix: the smallest byte string greater than every string that starts with the
        /// prefix. Trailing 0xFF bytes are dropped and the last remaining byte incremented; null when the prefix
        /// is empty or all 0xFF (no upper bound).
        /// </summary>
        /// <param name="prefix">Prefix bytes.</param>
        /// <returns>Exclusive upper bound, or null.</returns>
        internal static byte[]? PrefixHigh(byte[] prefix)
        {
            if (prefix == null) throw new ArgumentNullException(nameof(prefix));
            int end = prefix.Length;
            while (end > 0 && prefix[end - 1] == 0xFF) end--;
            if (end == 0) return null;
            byte[] high = new byte[end];
            Buffer.BlockCopy(prefix, 0, high, 0, end);
            high[end - 1]++;
            return high;
        }

        /// <summary>
        /// A <c>bytea</c> <c>LIKE</c> pattern for keys ending in a text suffix: <c>%</c> followed by the suffix's
        /// bytes with <c>\</c>, <c>%</c>, and <c>_</c> escaped by a backslash (the default <c>LIKE</c> escape).
        /// These are ASCII bytes, which never occur inside a multi-byte UTF-8 sequence, so escaping the text and
        /// then encoding it is exact.
        /// </summary>
        /// <param name="suffix">Suffix text.</param>
        /// <returns>Pattern bytes.</returns>
        internal static byte[] SuffixPattern(string suffix)
        {
            if (suffix == null) throw new ArgumentNullException(nameof(suffix));
            return RedisKeyCodec.Encode("%" + Converters.EscapeLike(suffix));
        }

        /// <summary>
        /// Append the bound pair of a prefix range (<c>@lo</c> and <c>@hi</c> named by the caller) for a text
        /// prefix.
        /// </summary>
        /// <param name="parameters">Parameter list.</param>
        /// <param name="lowName">Lower bound parameter name.</param>
        /// <param name="highName">Upper bound parameter name.</param>
        /// <param name="prefix">Prefix text.</param>
        internal static void AddPrefixRange(List<NpgsqlParameter> parameters, string lowName, string highName, string prefix)
        {
            if (parameters == null) throw new ArgumentNullException(nameof(parameters));
            byte[] low = PrefixLow(prefix);
            parameters.Add(Bytes(lowName, low));
            parameters.Add(Bytes(highName, PrefixHigh(low)));
        }

        #endregion
    }
}
