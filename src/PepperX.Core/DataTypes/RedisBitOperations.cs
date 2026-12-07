namespace PepperX.Core.DataTypes
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// BITCOUNT, BITPOS, and BITOP with Redis's range normalization and edge rules, over byte strings
    /// (bit 0 is the most significant bit of byte 0, as in Redis).
    /// </summary>
    public static class RedisBitOperations
    {
        #region Public-Methods

        /// <summary>
        /// BITCOUNT over the whole string.
        /// </summary>
        /// <param name="value">String bytes.</param>
        /// <returns>Number of set bits.</returns>
        public static long BitCount(ReadOnlySpan<byte> value)
        {
            return Popcount(value);
        }

        /// <summary>
        /// BITCOUNT over a byte or bit range (negative indexes count from the end).
        /// </summary>
        /// <param name="value">String bytes.</param>
        /// <param name="start">Start index.</param>
        /// <param name="end">End index (inclusive).</param>
        /// <param name="isBit">True for BIT units, false for BYTE.</param>
        /// <returns>Number of set bits.</returns>
        public static long BitCount(ReadOnlySpan<byte> value, long start, long end, bool isBit)
        {
            long totlen = value.Length;
            if (isBit) totlen <<= 3;
            if (start < 0 && end < 0 && start > end) return 0;
            if (start < 0) start = totlen + start;
            if (end < 0) end = totlen + end;
            if (start < 0) start = 0;
            if (end < 0) end = 0;
            if (end >= totlen) end = totlen - 1;

            int firstNeg = 0;
            int lastNeg = 0;
            if (isBit && start <= end)
            {
                firstNeg = ~((1 << (8 - (int)(start & 7))) - 1) & 0xFF;
                lastNeg = (1 << (7 - (int)(end & 7))) - 1;
                start >>= 3;
                end >>= 3;
            }

            if (start > end) return 0;
            long count = Popcount(value.Slice((int)start, (int)(end - start + 1)));
            if (firstNeg != 0 || lastNeg != 0)
            {
                int a = firstNeg != 0 ? value[(int)start] & firstNeg : 0;
                int b = lastNeg != 0 ? value[(int)end] & lastNeg : 0;
                count -= System.Numerics.BitOperations.PopCount((uint)a) + System.Numerics.BitOperations.PopCount((uint)b);
            }
            return count;
        }

        /// <summary>
        /// BITPOS (Redis <c>bitposCommand</c> after the key lookup).
        /// </summary>
        /// <param name="value">String bytes (the key exists).</param>
        /// <param name="bit">0 or 1.</param>
        /// <param name="start">Start index, or null for the whole string.</param>
        /// <param name="end">End index, or null when not given.</param>
        /// <param name="isBit">True for BIT units.</param>
        /// <returns>Bit position, or -1.</returns>
        public static long BitPos(ReadOnlySpan<byte> value, int bit, long? start, long? end, bool isBit)
        {
            long s;
            long e;
            bool endGiven = end.HasValue;
            int firstNeg = 0;
            int lastNeg = 0;

            if (start.HasValue)
            {
                long totlen = value.Length;
                s = start.Value;
                if (endGiven) e = end!.Value;
                else e = isBit ? (totlen << 3) + 7 : totlen - 1;
                if (isBit) totlen <<= 3;
                if (s < 0) s = totlen + s;
                if (e < 0) e = totlen + e;
                if (s < 0) s = 0;
                if (e < 0) e = 0;
                if (e >= totlen) e = totlen - 1;
                if (isBit && s <= e)
                {
                    firstNeg = ~((1 << (8 - (int)(s & 7))) - 1) & 0xFF;
                    lastNeg = (1 << (7 - (int)(e & 7))) - 1;
                    s >>= 3;
                    e >>= 3;
                }
            }
            else
            {
                s = 0;
                e = value.Length - 1;
            }

            if (s > e) return -1;

            long bytes = e - s + 1;
            long pos;
            Span<byte> tmp = stackalloc byte[1];

            if (firstNeg != 0)
            {
                int t = bit != 0 ? value[(int)s] & ~firstNeg : value[(int)s] | firstNeg;
                if (lastNeg != 0 && bytes == 1)
                {
                    t = bit != 0 ? t & ~lastNeg : t | lastNeg;
                }
                tmp[0] = (byte)t;
                pos = RawBitPos(tmp, bit);
                if (bytes == 1 || (pos != -1 && pos != 8)) return Finish(pos, bytes, s, endGiven, bit);
                s++;
                bytes--;
            }

            long curbytes = bytes - (lastNeg != 0 ? 1 : 0);
            if (curbytes > 0)
            {
                pos = RawBitPos(value.Slice((int)s, (int)curbytes), bit);
                if (bytes == curbytes || (pos != -1 && pos != curbytes << 3)) return Finish(pos, bytes, s, endGiven, bit);
                s += curbytes;
                bytes -= curbytes;
            }

            int last = bit != 0 ? value[(int)e] & ~lastNeg : value[(int)e] | lastNeg;
            tmp[0] = (byte)last;
            pos = RawBitPos(tmp, bit);
            return Finish(pos, bytes, s, endGiven, bit);
        }

        /// <summary>
        /// BITOP: combine sources (shorter sources are zero-padded) into a result as long as the longest.
        /// </summary>
        /// <param name="op">Operation.</param>
        /// <param name="sources">Source strings; missing keys are empty.</param>
        /// <returns>Result bytes (empty when every source is empty).</returns>
        public static byte[] BitOp(BitOpEnum op, IReadOnlyList<byte[]> sources)
        {
            int maxlen = 0;
            foreach (byte[] src in sources) maxlen = Math.Max(maxlen, src.Length);
            byte[] res = new byte[maxlen];
            if (maxlen == 0) return res;

            for (int j = 0; j < maxlen; j++)
            {
                int output;
                switch (op)
                {
                    case BitOpEnum.Not:
                        output = ~At(sources[0], j) & 0xff;
                        break;
                    case BitOpEnum.And:
                        output = At(sources[0], j);
                        for (int i = 1; i < sources.Count; i++) output &= At(sources[i], j);
                        break;
                    case BitOpEnum.Or:
                        output = At(sources[0], j);
                        for (int i = 1; i < sources.Count; i++) output |= At(sources[i], j);
                        break;
                    case BitOpEnum.Xor:
                        output = At(sources[0], j);
                        for (int i = 1; i < sources.Count; i++) output ^= At(sources[i], j);
                        break;
                    case BitOpEnum.Diff:
                    {
                        int others = 0;
                        for (int i = 1; i < sources.Count; i++) others |= At(sources[i], j);
                        output = At(sources[0], j) & ~others & 0xff;
                        break;
                    }
                    case BitOpEnum.Diff1:
                    {
                        int others = 0;
                        for (int i = 1; i < sources.Count; i++) others |= At(sources[i], j);
                        output = ~At(sources[0], j) & others & 0xff;
                        break;
                    }
                    case BitOpEnum.AndOr:
                    {
                        int others = 0;
                        for (int i = 1; i < sources.Count; i++) others |= At(sources[i], j);
                        output = At(sources[0], j) & others;
                        break;
                    }
                    default:
                    {
                        int ones = 0;
                        int more = 0;
                        for (int i = 0; i < sources.Count; i++)
                        {
                            int x = At(sources[i], j);
                            more |= ones & x;
                            ones = (ones ^ x) & ~more;
                        }
                        output = ones & 0xff;
                        break;
                    }
                }
                res[j] = (byte)output;
            }
            return res;
        }

        /// <summary>
        /// Read a bit (GETBIT); bits past the end are 0.
        /// </summary>
        /// <param name="value">String bytes.</param>
        /// <param name="offset">Bit offset.</param>
        /// <returns>0 or 1.</returns>
        public static int GetBit(ReadOnlySpan<byte> value, long offset)
        {
            long bytePos = offset >> 3;
            if (bytePos >= value.Length) return 0;
            int bit = 7 - (int)(offset & 7);
            return (value[(int)bytePos] >> bit) & 1;
        }

        /// <summary>
        /// Set a bit (SETBIT) in a buffer at least <c>offset / 8 + 1</c> bytes long.
        /// </summary>
        /// <param name="value">String bytes.</param>
        /// <param name="offset">Bit offset.</param>
        /// <param name="on">New bit value.</param>
        /// <returns>The previous bit value.</returns>
        public static int SetBit(byte[] value, long offset, bool on)
        {
            long bytePos = offset >> 3;
            int bit = 7 - (int)(offset & 7);
            int old = (value[bytePos] >> bit) & 1;
            if (on) value[bytePos] = (byte)(value[bytePos] | (1 << bit));
            else value[bytePos] = (byte)(value[bytePos] & ~(1 << bit));
            return old;
        }

        #endregion

        #region Private-Methods

        private static long Finish(long pos, long bytes, long start, bool endGiven, int bit)
        {
            if (endGiven && bit == 0 && pos == bytes << 3) return -1;
            if (pos != -1) pos += start << 3;
            return pos;
        }

        private static long RawBitPos(ReadOnlySpan<byte> c, int bit)
        {
            for (int i = 0; i < c.Length; i++)
            {
                int b = c[i];
                if (bit == 1 ? b != 0 : b != 0xff)
                {
                    for (int k = 7; k >= 0; k--)
                    {
                        if (((b >> k) & 1) == bit) return ((long)i << 3) + (7 - k);
                    }
                }
            }
            return bit == 1 ? -1 : (long)c.Length << 3;
        }

        private static long Popcount(ReadOnlySpan<byte> s)
        {
            long count = 0;
            int i = 0;
            while (i + 8 <= s.Length)
            {
                count += System.Numerics.BitOperations.PopCount(System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(s.Slice(i, 8)));
                i += 8;
            }
            for (; i < s.Length; i++) count += System.Numerics.BitOperations.PopCount((uint)s[i]);
            return count;
        }

        private static int At(byte[] s, int j)
        {
            return j < s.Length ? s[j] : 0;
        }

        #endregion
    }
}
