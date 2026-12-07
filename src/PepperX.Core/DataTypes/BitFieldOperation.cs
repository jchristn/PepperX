namespace PepperX.Core.DataTypes
{
    using System;

    /// <summary>
    /// BITFIELD reads, writes, and overflow arithmetic exactly as Redis's bitops.c implements them.
    /// </summary>
    public static class BitFieldOperation
    {
        #region Public-Methods

        /// <summary>
        /// Read an unsigned field; bits past the end read as 0.
        /// </summary>
        /// <param name="p">String bytes.</param>
        /// <param name="offset">Bit offset.</param>
        /// <param name="bits">Width.</param>
        /// <returns>Value.</returns>
        public static ulong GetUnsigned(ReadOnlySpan<byte> p, ulong offset, int bits)
        {
            ulong value = 0;
            for (int j = 0; j < bits; j++)
            {
                ulong bytePos = offset >> 3;
                int bit = 7 - (int)(offset & 0x7);
                int byteval = bytePos < (ulong)p.Length ? p[(int)bytePos] : 0;
                ulong bitval = (ulong)((byteval >> bit) & 1);
                value = (value << 1) | bitval;
                offset++;
            }
            return value;
        }

        /// <summary>
        /// Read a signed field (two's complement, sign-extended).
        /// </summary>
        /// <param name="p">String bytes.</param>
        /// <param name="offset">Bit offset.</param>
        /// <param name="bits">Width.</param>
        /// <returns>Value.</returns>
        public static long GetSigned(ReadOnlySpan<byte> p, ulong offset, int bits)
        {
            ulong u = GetUnsigned(p, offset, bits);
            if (bits < 64 && (u & (1UL << (bits - 1))) != 0) u |= UInt64.MaxValue << bits;
            return unchecked((long)u);
        }

        /// <summary>
        /// Write a field into a buffer that already covers it.
        /// </summary>
        /// <param name="p">String bytes.</param>
        /// <param name="offset">Bit offset.</param>
        /// <param name="bits">Width.</param>
        /// <param name="value">Value (low <paramref name="bits"/> bits are written).</param>
        public static void Set(byte[] p, ulong offset, int bits, ulong value)
        {
            for (int j = 0; j < bits; j++)
            {
                ulong bitval = (value & (1UL << (bits - 1 - j))) != 0 ? 1UL : 0UL;
                ulong bytePos = offset >> 3;
                int bit = 7 - (int)(offset & 0x7);
                int byteval = p[bytePos];
                byteval &= ~(1 << bit);
                byteval |= (int)bitval << bit;
                p[bytePos] = (byte)byteval;
                offset++;
            }
        }

        /// <summary>
        /// Redis <c>checkUnsignedBitfieldOverflow</c>.
        /// </summary>
        /// <param name="value">Current value.</param>
        /// <param name="incr">Increment (for SET, the new value minus nothing: pass the value with value 0).</param>
        /// <param name="bits">Width.</param>
        /// <param name="overflow">Overflow mode.</param>
        /// <param name="limit">Wrapped or saturated result when overflow occurs.</param>
        /// <returns>0 when no overflow, 1 on overflow, -1 on underflow.</returns>
        public static int CheckUnsignedOverflow(ulong value, long incr, int bits, BitFieldOverflowEnum overflow, out ulong limit)
        {
            unchecked
            {
                limit = 0;
                ulong max = bits == 64 ? UInt64.MaxValue : ((1UL << bits) - 1);
                long maxincr = (long)(max - value);
                long minincr = -(long)value;

                if (value > max || (incr > 0 && incr > maxincr))
                {
                    if (overflow == BitFieldOverflowEnum.Wrap)
                    {
                        limit = Wrap(value, incr, bits);
                    }
                    else if (overflow == BitFieldOverflowEnum.Sat)
                    {
                        limit = max;
                    }
                    return 1;
                }
                else if (incr < 0 && incr < minincr)
                {
                    if (overflow == BitFieldOverflowEnum.Wrap)
                    {
                        limit = Wrap(value, incr, bits);
                        return 1;
                    }
                    else if (overflow == BitFieldOverflowEnum.Sat)
                    {
                        limit = 0;
                    }
                    return -1;
                }
                return 0;
            }
        }

        /// <summary>
        /// Redis <c>checkSignedBitfieldOverflow</c>.
        /// </summary>
        /// <param name="value">Current value.</param>
        /// <param name="incr">Increment.</param>
        /// <param name="bits">Width.</param>
        /// <param name="overflow">Overflow mode.</param>
        /// <param name="limit">Wrapped or saturated result when overflow occurs.</param>
        /// <returns>0 when no overflow, 1 on overflow, -1 on underflow.</returns>
        public static int CheckSignedOverflow(long value, long incr, int bits, BitFieldOverflowEnum overflow, out long limit)
        {
            unchecked
            {
                limit = 0;
                long max = bits == 64 ? Int64.MaxValue : ((1L << (bits - 1)) - 1);
                long min = (-max) - 1;
                long maxincr = (long)((ulong)max - (ulong)value);
                long minincr = min - value;

                if (value > max || (bits != 64 && incr > maxincr) || (value >= 0 && incr > 0 && incr > maxincr))
                {
                    if (overflow == BitFieldOverflowEnum.Wrap)
                    {
                        limit = WrapSigned(value, incr, bits);
                    }
                    else if (overflow == BitFieldOverflowEnum.Sat)
                    {
                        limit = max;
                    }
                    return 1;
                }
                else if (value < min || (bits != 64 && incr < minincr) || (value < 0 && incr < 0 && incr < minincr))
                {
                    if (overflow == BitFieldOverflowEnum.Wrap)
                    {
                        limit = WrapSigned(value, incr, bits);
                        return 1;
                    }
                    else if (overflow == BitFieldOverflowEnum.Sat)
                    {
                        limit = min;
                    }
                    return -1;
                }
                return 0;
            }
        }

        #endregion

        #region Private-Methods

        private static ulong Wrap(ulong value, long incr, int bits)
        {
            unchecked
            {
                ulong mask = bits == 64 ? 0UL : (UInt64.MaxValue << bits);
                ulong res = value + (ulong)incr;
                res &= ~mask;
                return res;
            }
        }

        private static long WrapSigned(long value, long incr, int bits)
        {
            unchecked
            {
                ulong msb = 1UL << (bits - 1);
                ulong c = (ulong)value + (ulong)incr;
                if (bits < 64)
                {
                    ulong mask = UInt64.MaxValue << bits;
                    if ((c & msb) != 0) c |= mask;
                    else c &= ~mask;
                }
                return (long)c;
            }
        }

        #endregion
    }
}
