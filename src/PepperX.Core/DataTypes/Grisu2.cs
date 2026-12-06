namespace PepperX.Core.DataTypes
{
    using System;
    using System.Numerics;

    /// <summary>
    /// The grisu2 digit generator Redis uses for doubles (fpconv): not always the shortest digits, so a
    /// general shortest-round-trip formatter does not reproduce Redis's output. This is a direct port; the
    /// table of cached powers of ten is computed at startup with exact arithmetic (64-bit significands
    /// rounded to nearest, as in the reference table).
    /// </summary>
    internal static class Grisu2
    {
        #region Private-Members

        private static readonly ulong _FracMask = 0x000FFFFFFFFFFFFFUL;
        private static readonly ulong _ExpMask = 0x7FF0000000000000UL;
        private static readonly ulong _HiddenBit = 0x0010000000000000UL;
        private static readonly int _ExpBias = 1023 + 52;
        private static readonly int _NPowers = 87;
        private static readonly int _StepPowers = 8;
        private static readonly int _FirstPower = -348;
        private static readonly int _ExpMax = -32;
        private static readonly int _ExpMin = -60;

        private static readonly ulong[] _Tens = new ulong[]
        {
            10000000000000000000UL, 1000000000000000000UL, 100000000000000000UL,
            10000000000000000UL, 1000000000000000UL, 100000000000000UL,
            10000000000000UL, 1000000000000UL, 100000000000UL,
            10000000000UL, 1000000000UL, 100000000UL,
            10000000UL, 1000000UL, 100000UL,
            10000UL, 1000UL, 100UL,
            10UL, 1UL
        };

        private static readonly ulong[] _PowFrac;
        private static readonly int[] _PowExp;

        #endregion

        #region Constructors-and-Factories

        static Grisu2()
        {
            _PowFrac = new ulong[_NPowers];
            _PowExp = new int[_NPowers];
            BigInteger two64 = BigInteger.One << 64;
            BigInteger two63 = BigInteger.One << 63;
            for (int i = 0; i < _NPowers; i++)
            {
                int k = _FirstPower + i * _StepPowers;
                BigInteger num;
                BigInteger den;
                if (k >= 0)
                {
                    num = BigInteger.Pow(10, k);
                    den = BigInteger.One;
                }
                else
                {
                    num = BigInteger.One;
                    den = BigInteger.Pow(10, -k);
                }

                // Find e so that 2^63 <= num / den / 2^e < 2^64, then round the significand to nearest.
                long bits = (long)(num.GetBitLength() - den.GetBitLength());
                int e = (int)(bits - 64);
                BigInteger frac;
                while (true)
                {
                    BigInteger n = num;
                    BigInteger d = den;
                    if (e >= 0) d <<= e;
                    else n <<= -e;
                    BigInteger q = BigInteger.DivRem(n, d, out BigInteger rem);
                    if (q >= two64)
                    {
                        e++;
                        continue;
                    }
                    if (q < two63)
                    {
                        e--;
                        continue;
                    }
                    if (rem * 2 >= d) q += 1;
                    if (q == two64)
                    {
                        q >>= 1;
                        e++;
                    }
                    frac = q;
                    break;
                }
                _PowFrac[i] = (ulong)frac;
                _PowExp[i] = e;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The first cached power, for self-checks: (0xfa8fd5a0081c0288, -1220) in the reference table.
        /// </summary>
        /// <param name="exp">Binary exponent.</param>
        /// <returns>Significand.</returns>
        public static ulong FirstCachedPower(out int exp)
        {
            exp = _PowExp[0];
            return _PowFrac[0];
        }

        /// <summary>
        /// Generate digits for a positive finite double.
        /// </summary>
        /// <param name="d">Value (sign ignored).</param>
        /// <param name="digits">Destination, at least 18 bytes.</param>
        /// <param name="k">Decimal exponent: value = digits x 10^k.</param>
        /// <returns>Number of digits.</returns>
        public static int Generate(double d, Span<byte> digits, out int k)
        {
            ulong wFrac;
            int wExp;
            BuildFp(d, out wFrac, out wExp);

            ulong lowerFrac;
            int lowerExp;
            ulong upperFrac;
            int upperExp;
            NormalizedBoundaries(wFrac, wExp, out lowerFrac, out lowerExp, out upperFrac, out upperExp);
            Normalize(ref wFrac, ref wExp);

            int kk;
            ulong cpFrac;
            int cpExp;
            FindCachedPow10(upperExp, out cpFrac, out cpExp, out kk);

            Multiply(wFrac, wExp, cpFrac, cpExp, out wFrac, out wExp);
            Multiply(upperFrac, upperExp, cpFrac, cpExp, out upperFrac, out upperExp);
            Multiply(lowerFrac, lowerExp, cpFrac, cpExp, out lowerFrac, out lowerExp);
            lowerFrac++;
            upperFrac--;
            k = -kk;
            return GenerateDigits(wFrac, upperFrac, upperExp, lowerFrac, digits, ref k);
        }

        #endregion

        #region Private-Methods

        private static void BuildFp(double d, out ulong frac, out int exp)
        {
            ulong bits = (ulong)BitConverter.DoubleToInt64Bits(d);
            frac = bits & _FracMask;
            exp = (int)((bits & _ExpMask) >> 52);
            if (exp != 0)
            {
                frac += _HiddenBit;
                exp -= _ExpBias;
            }
            else
            {
                exp = -_ExpBias + 1;
            }
        }

        private static void Normalize(ref ulong frac, ref int exp)
        {
            while ((frac & _HiddenBit) == 0)
            {
                frac <<= 1;
                exp--;
            }
            int shift = 64 - 52 - 1;
            frac <<= shift;
            exp -= shift;
        }

        private static void NormalizedBoundaries(ulong frac, int exp, out ulong lowerFrac, out int lowerExp, out ulong upperFrac, out int upperExp)
        {
            upperFrac = (frac << 1) + 1;
            upperExp = exp - 1;
            while ((upperFrac & (_HiddenBit << 1)) == 0)
            {
                upperFrac <<= 1;
                upperExp--;
            }
            int uShift = 64 - 52 - 2;
            upperFrac <<= uShift;
            upperExp -= uShift;

            int lShift = frac == _HiddenBit ? 2 : 1;
            lowerFrac = (frac << lShift) - 1;
            lowerExp = exp - lShift;
            lowerFrac <<= lowerExp - upperExp;
            lowerExp = upperExp;
        }

        private static void Multiply(ulong aFrac, int aExp, ulong bFrac, int bExp, out ulong frac, out int exp)
        {
            unchecked
            {
                ulong lomask = 0x00000000FFFFFFFFUL;
                ulong ahBl = (aFrac >> 32) * (bFrac & lomask);
                ulong alBh = (aFrac & lomask) * (bFrac >> 32);
                ulong alBl = (aFrac & lomask) * (bFrac & lomask);
                ulong ahBh = (aFrac >> 32) * (bFrac >> 32);
                ulong tmp = (ahBl & lomask) + (alBh & lomask) + (alBl >> 32);
                tmp += 1UL << 31;
                frac = ahBh + (ahBl >> 32) + (alBh >> 32) + (tmp >> 32);
                exp = aExp + bExp + 64;
            }
        }

        private static void FindCachedPow10(int exp, out ulong frac, out int pexp, out int k)
        {
            double oneLogTen = 0.30102999566398114;
            int approx = (int)(-(exp + _NPowers) * oneLogTen);
            int idx = (approx - _FirstPower) / _StepPowers;
            while (true)
            {
                int current = exp + _PowExp[idx] + 64;
                if (current < _ExpMin)
                {
                    idx++;
                    continue;
                }
                if (current > _ExpMax)
                {
                    idx--;
                    continue;
                }
                k = _FirstPower + idx * _StepPowers;
                frac = _PowFrac[idx];
                pexp = _PowExp[idx];
                return;
            }
        }

        private static void RoundDigit(Span<byte> digits, int ndigits, ulong delta, ulong rem, ulong kappa, ulong frac)
        {
            unchecked
            {
                while (rem < frac && delta - rem >= kappa && (rem + kappa < frac || frac - rem > rem + kappa - frac))
                {
                    digits[ndigits - 1]--;
                    rem += kappa;
                }
            }
        }

        private static int GenerateDigits(ulong fpFrac, ulong upperFrac, int upperExp, ulong lowerFrac, Span<byte> digits, ref int k)
        {
            unchecked
            {
                ulong wfrac = upperFrac - fpFrac;
                ulong delta = upperFrac - lowerFrac;
                int shift = -upperExp;
                ulong oneFrac = 1UL << shift;
                ulong part1 = upperFrac >> shift;
                ulong part2 = upperFrac & (oneFrac - 1);
                int idx = 0;
                int kappa = 10;

                for (int di = 10; kappa > 0; di++)
                {
                    ulong div = _Tens[di];
                    ulong digit = part1 / div;
                    if (digit != 0 || idx != 0) digits[idx++] = (byte)(digit + '0');
                    part1 -= digit * div;
                    kappa--;
                    ulong tmp = (part1 << shift) + part2;
                    if (tmp <= delta)
                    {
                        k += kappa;
                        RoundDigit(digits, idx, delta, tmp, div << shift, wfrac);
                        return idx;
                    }
                }

                int unit = 18;
                while (true)
                {
                    part2 *= 10;
                    delta *= 10;
                    kappa--;
                    ulong digit = part2 >> shift;
                    if (digit != 0 || idx != 0) digits[idx++] = (byte)(digit + '0');
                    part2 &= oneFrac - 1;
                    if (part2 < delta)
                    {
                        k += kappa;
                        RoundDigit(digits, idx, delta, part2, oneFrac, wfrac * _Tens[unit]);
                        return idx;
                    }
                    unit--;
                }
            }
        }

        #endregion
    }
}
