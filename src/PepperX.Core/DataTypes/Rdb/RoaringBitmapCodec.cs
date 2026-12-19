namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Reads the bitmaps Redis 8.12 can keep as 64-bit Roaring bitmaps (<c>bitmap-default-roaring</c>, RDB type 33):
    /// CRoaring's portable 64-bit serialization (a 64-bit bucket count, then per bucket the high 32 bits and a
    /// portable 32-bit Roaring bitmap of array, bitset, and run containers). Set bit <c>n</c> is <c>SETBIT</c> offset
    /// <c>n</c>: byte <c>n / 8</c>, most significant bit first. PepperX stores bitmaps as strings, so the result is the
    /// string of the bitmap's logical byte length.
    /// </summary>
    public static class RoaringBitmapCodec
    {
        #region Public-Members

        /// <summary>
        /// Largest bitmap materialized, in bytes (Redis's default <c>proto-max-bulk-len</c>, 512 MiB).
        /// </summary>
        public static long MaxBytes { get; } = 512L * 1024 * 1024;

        #endregion

        #region Private-Members

        private static readonly int _SerialCookieNoRun = 12346;
        private static readonly int _SerialCookie = 12347;
        private static readonly int _NoOffsetThreshold = 4;
        private static readonly int _MaxArrayCardinality = 4096;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Decode a portable 64-bit Roaring bitmap into the bitmap string.
        /// </summary>
        /// <param name="payload">Serialized bitmap.</param>
        /// <param name="byteLength">The bitmap's logical byte length.</param>
        /// <returns>String bytes.</returns>
        /// <exception cref="RdbFormatException">Malformed bitmap, a set bit beyond the length, or a length over
        /// <see cref="MaxBytes"/>.</exception>
        public static byte[] DecodePortable64(byte[] payload, ulong byteLength)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (byteLength > (ulong)MaxBytes) throw new RdbFormatException("Bitmap too large to restore as a string.");
            CommandBudget.Hold((long)byteLength);
            byte[] result = new byte[byteLength];
            int p = 0;
            ulong buckets = ReadUInt64(payload, ref p);
            if (buckets > (ulong)payload.Length) throw new RdbFormatException("Invalid bitmap RDB payload.");
            long previousHigh = -1;
            for (ulong b = 0; b < buckets; b++)
            {
                uint high = ReadUInt32(payload, ref p);
                if (high <= previousHigh) throw new RdbFormatException("Invalid bitmap RDB payload.");
                previousHigh = high;
                DecodeBucket(payload, ref p, high, result);
            }
            if (p != payload.Length) throw new RdbFormatException("Invalid bitmap RDB payload.");
            return result;
        }

        #endregion

        #region Private-Methods

        private static void DecodeBucket(byte[] payload, ref int p, uint high, byte[] result)
        {
            uint cookie = ReadUInt32(payload, ref p);
            int size;
            byte[]? runFlags = null;
            if ((cookie & 0xFFFF) == _SerialCookie)
            {
                size = (int)(cookie >> 16) + 1;
                runFlags = ReadBytes(payload, ref p, (size + 7) / 8);
            }
            else if (cookie == _SerialCookieNoRun)
            {
                uint n = ReadUInt32(payload, ref p);
                if (n > 65536) throw new RdbFormatException("Invalid bitmap RDB payload.");
                size = (int)n;
            }
            else
            {
                throw new RdbFormatException("Invalid bitmap RDB payload.");
            }

            List<int> keys = new List<int>();
            List<int> cards = new List<int>();
            for (int i = 0; i < size; i++)
            {
                int key = ReadUInt16(payload, ref p);
                int card = ReadUInt16(payload, ref p) + 1;
                if (i > 0 && key <= keys[i - 1]) throw new RdbFormatException("Invalid bitmap RDB payload.");
                keys.Add(key);
                cards.Add(card);
            }
            if (runFlags == null || size >= _NoOffsetThreshold) ReadBytes(payload, ref p, size * 4);

            for (int i = 0; i < size; i++)
            {
                ulong baseBit = ((ulong)high << 32) | ((ulong)keys[i] << 16);
                bool isRun = runFlags != null && (runFlags[i / 8] & (1 << (i % 8))) != 0;
                if (isRun)
                {
                    int runs = ReadUInt16(payload, ref p);
                    int previousEnd = -1;
                    for (int r = 0; r < runs; r++)
                    {
                        int start = ReadUInt16(payload, ref p);
                        int length = ReadUInt16(payload, ref p);
                        if (start <= previousEnd || start + length > 65535) throw new RdbFormatException("Invalid bitmap RDB payload.");
                        previousEnd = start + length;
                        for (int v = start; v <= start + length; v++) SetBit(result, baseBit | (uint)v);
                    }
                }
                else if (cards[i] > _MaxArrayCardinality)
                {
                    for (int word = 0; word < 1024; word++)
                    {
                        ulong bits = ReadUInt64(payload, ref p);
                        while (bits != 0)
                        {
                            int bit = System.Numerics.BitOperations.TrailingZeroCount(bits);
                            SetBit(result, baseBit | (uint)(word * 64 + bit));
                            bits &= bits - 1;
                        }
                    }
                }
                else
                {
                    int previous = -1;
                    for (int k = 0; k < cards[i]; k++)
                    {
                        int v = ReadUInt16(payload, ref p);
                        if (v <= previous) throw new RdbFormatException("Invalid bitmap RDB payload.");
                        previous = v;
                        SetBit(result, baseBit | (uint)v);
                    }
                }
            }
        }

        private static void SetBit(byte[] result, ulong bit)
        {
            ulong index = bit >> 3;
            if (index >= (ulong)result.Length) throw new RdbFormatException("Invalid bitmap RDB payload.");
            result[index] |= (byte)(0x80 >> (int)(bit & 7));
        }

        private static byte[] ReadBytes(byte[] b, ref int p, int count)
        {
            if (count < 0 || p + count > b.Length) throw new RdbFormatException("Invalid bitmap RDB payload.");
            byte[] r = new byte[count];
            Buffer.BlockCopy(b, p, r, 0, count);
            p += count;
            return r;
        }

        private static int ReadUInt16(byte[] b, ref int p)
        {
            if (p + 2 > b.Length) throw new RdbFormatException("Invalid bitmap RDB payload.");
            int v = b[p] | (b[p + 1] << 8);
            p += 2;
            return v;
        }

        private static uint ReadUInt32(byte[] b, ref int p)
        {
            if (p + 4 > b.Length) throw new RdbFormatException("Invalid bitmap RDB payload.");
            uint v = (uint)(b[p] | (b[p + 1] << 8) | (b[p + 2] << 16) | (b[p + 3] << 24));
            p += 4;
            return v;
        }

        private static ulong ReadUInt64(byte[] b, ref int p)
        {
            if (p + 8 > b.Length) throw new RdbFormatException("Invalid bitmap RDB payload.");
            ulong v = 0;
            for (int i = 7; i >= 0; i--) v = (v << 8) | b[p + i];
            p += 8;
            return v;
        }

        #endregion
    }
}
