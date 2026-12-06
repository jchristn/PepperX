namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using System.Text;

    /// <summary>
    /// The 8-bit HyperLogLog (256 registers) behind COUNT_DISTINCTISH, HLL, and HLL_SUM, with RediSearch's value
    /// hashing (Rust <c>DefaultHasher</c>, SipHash-1-3 with zero keys, over a seed, a type tag, and the value).
    /// </summary>
    public sealed class SearchHyperLogLog
    {
        #region Public-Members

        /// <summary>
        /// Register count.
        /// </summary>
        public const int RegisterCount = 256;

        /// <summary>
        /// Register bits (log2 of the register count).
        /// </summary>
        public const int Bits = 8;

        /// <summary>
        /// Registers.
        /// </summary>
        public byte[] Registers { get; } = new byte[RegisterCount];

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add a value.
        /// </summary>
        /// <param name="value">Value.</param>
        public void Add(SearchValue value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ulong h = HashValue(value);
            AddHash((uint)h ^ (uint)(h >> 32));
        }

        /// <summary>
        /// Add a 32-bit hash.
        /// </summary>
        /// <param name="hash">Hash.</param>
        public void AddHash(uint hash)
        {
            int index = (int)(hash >> (32 - Bits));
            uint rest = hash << Bits;
            int rank = rest == 0 ? (32 - Bits) + 1 : Math.Min(BitOperations.TrailingZeroCount(hash), 32 - Bits) + 1;
            if (rank > Registers[index]) Registers[index] = (byte)rank;
        }

        /// <summary>
        /// Merge registers from another sketch.
        /// </summary>
        /// <param name="registers">Registers.</param>
        public void Merge(byte[] registers)
        {
            if (registers == null) throw new ArgumentNullException(nameof(registers));
            for (int i = 0; i < RegisterCount && i < registers.Length; i++)
            {
                if (registers[i] > Registers[i]) Registers[i] = registers[i];
            }
        }

        /// <summary>
        /// The cardinality estimate.
        /// </summary>
        /// <returns>Estimate.</returns>
        public long Count()
        {
            double alpha = 0.7213 / (1.0 + 1.079 / RegisterCount);
            double sum = 0;
            int zeros = 0;
            for (int i = 0; i < RegisterCount; i++)
            {
                sum += 1.0 / (1UL << Registers[i]);
                if (Registers[i] == 0) zeros++;
            }
            double estimate = alpha * RegisterCount * RegisterCount / sum;
            if (estimate <= 2.5 * RegisterCount && zeros != 0)
            {
                estimate = RegisterCount * Math.Log((double)RegisterCount / zeros);
            }
            return (long)estimate;
        }

        /// <summary>
        /// The HLL reducer's serialized form: a u32 of 0, a byte holding the bit count, then the registers.
        /// </summary>
        /// <returns>Bytes.</returns>
        public byte[] Serialize()
        {
            byte[] b = new byte[5 + RegisterCount];
            b[4] = Bits;
            Array.Copy(Registers, 0, b, 5, RegisterCount);
            return b;
        }

        /// <summary>
        /// Parse a serialized sketch.
        /// </summary>
        /// <param name="data">Bytes.</param>
        /// <param name="registers">Registers.</param>
        /// <returns>True when valid.</returns>
        public static bool TryDeserialize(byte[] data, out byte[] registers)
        {
            registers = Array.Empty<byte>();
            if (data == null || data.Length != 5 + RegisterCount || data[4] != Bits) return false;
            registers = new byte[RegisterCount];
            Array.Copy(data, 5, registers, 0, RegisterCount);
            return true;
        }

        /// <summary>
        /// The 64-bit hash RediSearch computes for a value.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Hash.</returns>
        public static ulong HashValue(SearchValue value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            List<byte> buf = new List<byte>();
            WriteU64(buf, 0x5f61767aUL);
            WriteValue(buf, value);
            return SipHash13(buf.ToArray());
        }

        #endregion

        #region Private-Methods

        private static void WriteValue(List<byte> buf, SearchValue value)
        {
            switch (value.Kind)
            {
                case SearchValueKindEnum.Number:
                    WriteU64(buf, 2);
                    WriteU64(buf, 8);
                    WriteU64(buf, (ulong)BitConverter.DoubleToInt64Bits(value.Number));
                    break;
                case SearchValueKindEnum.String:
                    {
                        byte[] s = Encoding.UTF8.GetBytes(value.Text ?? "");
                        WriteU64(buf, 3);
                        WriteU64(buf, (ulong)s.Length);
                        buf.AddRange(s);
                        break;
                    }
                case SearchValueKindEnum.Array:
                    WriteU64(buf, 4);
                    WriteU64(buf, (ulong)value.Items!.Count);
                    foreach (SearchValue item in value.Items) WriteValue(buf, item);
                    break;
                case SearchValueKindEnum.Map:
                    WriteU64(buf, 5);
                    WriteU64(buf, (ulong)value.Entries!.Count);
                    foreach (KeyValuePair<SearchValue, SearchValue> kv in value.Entries)
                    {
                        WriteValue(buf, kv.Key);
                        WriteValue(buf, kv.Value);
                    }
                    break;
                case SearchValueKindEnum.Null:
                    WriteU64(buf, 1);
                    break;
                default:
                    WriteU64(buf, 0);
                    break;
            }
        }

        private static void WriteU64(List<byte> buf, ulong v)
        {
            for (int i = 0; i < 8; i++) buf.Add((byte)(v >> (8 * i)));
        }

        /// <summary>
        /// SipHash-1-3 with zero keys (Rust's <c>DefaultHasher::new()</c>).
        /// </summary>
        internal static ulong SipHash13(byte[] data)
        {
            ulong v0 = 0x736f6d6570736575UL;
            ulong v1 = 0x646f72616e646f6dUL;
            ulong v2 = 0x6c7967656e657261UL;
            ulong v3 = 0x7465646279746573UL;
            int len = data.Length;
            int end = len - (len % 8);
            for (int i = 0; i < end; i += 8)
            {
                ulong m = BitConverter.ToUInt64(data, i);
                v3 ^= m;
                Round(ref v0, ref v1, ref v2, ref v3);
                v0 ^= m;
            }
            ulong b = ((ulong)len) << 56;
            for (int i = end; i < len; i++) b |= ((ulong)data[i]) << (8 * (i - end));
            v3 ^= b;
            Round(ref v0, ref v1, ref v2, ref v3);
            v0 ^= b;
            v2 ^= 0xff;
            Round(ref v0, ref v1, ref v2, ref v3);
            Round(ref v0, ref v1, ref v2, ref v3);
            Round(ref v0, ref v1, ref v2, ref v3);
            return v0 ^ v1 ^ v2 ^ v3;
        }

        private static void Round(ref ulong v0, ref ulong v1, ref ulong v2, ref ulong v3)
        {
            v0 += v1;
            v1 = BitOperations.RotateLeft(v1, 13);
            v1 ^= v0;
            v0 = BitOperations.RotateLeft(v0, 32);
            v2 += v3;
            v3 = BitOperations.RotateLeft(v3, 16);
            v3 ^= v2;
            v0 += v3;
            v3 = BitOperations.RotateLeft(v3, 21);
            v3 ^= v0;
            v2 += v1;
            v1 = BitOperations.RotateLeft(v1, 17);
            v1 ^= v2;
            v2 = BitOperations.RotateLeft(v2, 32);
        }

        #endregion
    }
}
