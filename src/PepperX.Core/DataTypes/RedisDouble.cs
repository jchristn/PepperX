namespace PepperX.Core.DataTypes
{
    using System;
    using System.Globalization;
    using System.Numerics;
    using System.Text;

    /// <summary>
    /// Parses and formats doubles exactly as Redis does: <c>strtod</c> grammar (decimal, hexadecimal,
    /// <c>inf</c>, <c>infinity</c>, <c>nan</c>), Redis's <c>string2d</c> strictness rules, and the
    /// <c>d2string</c> reply format (integers printed as integers, <c>-0</c>, <c>inf</c>, and the shortest
    /// round-trip form otherwise).
    /// </summary>
    public static class RedisDouble
    {
        #region Public-Methods

        /// <summary>
        /// Redis <c>string2d</c>: the whole string must be a number, with no leading space, not NaN, and not
        /// out of range (overflow to infinity or underflow to zero). Used by ZADD scores, INCRBYFLOAT
        /// increments, and most double arguments.
        /// </summary>
        /// <param name="s">Input bytes.</param>
        /// <param name="value">Parsed value.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParseStrict(ReadOnlySpan<byte> s, out double value)
        {
            value = 0;
            if (s.Length == 0 || IsSpace(s[0])) return false;
            int consumed;
            bool erange;
            double v = Strtod(s, out consumed, out erange);
            if (consumed != s.Length) return false;
            if (Double.IsNaN(v)) return false;

            long mantissaDigits;
            long decimalExponent;
            bool nonZero;
            if (TryDecimalShape(s, out mantissaDigits, out decimalExponent, out nonZero))
            {
                // Redis 8 parses decimals with fast_float: out of range only when the decimal exponent of the
                // (19-digit) mantissa is outside [-342, 308], or, with more than 19 significant digits, when
                // the value rounds to zero or infinity.
                if (nonZero && (decimalExponent < -342 || decimalExponent > 308)) return false;
                if (mantissaDigits > 19 && (v == 0 || Double.IsInfinity(v))) return false;
                value = v;
                return true;
            }

            // Hexadecimal, inf, and nan fall back to strtod's ERANGE rule.
            if (erange && (Double.IsInfinity(v) || v == 0)) return false;
            value = v;
            return true;
        }

        /// <summary>
        /// Redis <c>string2d</c> over a string.
        /// </summary>
        /// <param name="s">Input.</param>
        /// <param name="value">Parsed value.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParseStrict(string s, out double value)
        {
            return TryParseStrict(Encoding.UTF8.GetBytes(s ?? String.Empty), out value);
        }

        /// <summary>
        /// Plain <c>strtod</c> requiring the whole input to be consumed and the result not NaN (the rule
        /// Redis uses for score range bounds, where leading whitespace and out-of-range values are allowed).
        /// </summary>
        /// <param name="s">Input bytes.</param>
        /// <param name="value">Parsed value.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParseLoose(ReadOnlySpan<byte> s, out double value)
        {
            int consumed;
            bool erange;
            value = Strtod(s, out consumed, out erange);
            if (consumed != s.Length || Double.IsNaN(value))
            {
                value = 0;
                return false;
            }
            return true;
        }

        /// <summary>
        /// glibc <c>strtod</c> semantics: skips leading whitespace and parses the longest valid prefix.
        /// </summary>
        /// <param name="s">Input bytes.</param>
        /// <param name="consumed">Bytes consumed; 0 when no number was found.</param>
        /// <param name="erange">True on overflow or underflow.</param>
        /// <returns>The parsed value (0 when nothing was consumed).</returns>
        public static double Strtod(ReadOnlySpan<byte> s, out int consumed, out bool erange)
        {
            consumed = 0;
            erange = false;
            int i = 0;
            while (i < s.Length && IsSpace(s[i])) i++;

            bool negative = false;
            if (i < s.Length && (s[i] == '+' || s[i] == '-'))
            {
                negative = s[i] == '-';
                i++;
            }

            if (MatchesIgnoreCase(s, i, "infinity"))
            {
                consumed = i + 8;
                return negative ? Double.NegativeInfinity : Double.PositiveInfinity;
            }
            if (MatchesIgnoreCase(s, i, "inf"))
            {
                consumed = i + 3;
                return negative ? Double.NegativeInfinity : Double.PositiveInfinity;
            }
            if (MatchesIgnoreCase(s, i, "nan"))
            {
                int j = i + 3;
                if (j < s.Length && s[j] == '(')
                {
                    int k = j + 1;
                    while (k < s.Length && (IsAlnum(s[k]) || s[k] == '_')) k++;
                    if (k < s.Length && s[k] == ')') j = k + 1;
                }
                consumed = j;
                return Double.NaN;
            }

            if (i + 1 < s.Length && s[i] == '0' && (s[i + 1] == 'x' || s[i + 1] == 'X'))
            {
                int hexConsumed;
                double hex = ParseHex(s, i + 2, out hexConsumed, out erange);
                if (hexConsumed > 0)
                {
                    consumed = hexConsumed;
                    return negative ? -hex : hex;
                }
                consumed = i + 1;
                return negative ? -0.0 : 0.0;
            }

            int start = i;
            int digits = 0;
            bool nonZeroDigit = false;
            while (i < s.Length && IsDigit(s[i]))
            {
                if (s[i] != '0') nonZeroDigit = true;
                i++;
                digits++;
            }
            if (i < s.Length && s[i] == '.')
            {
                i++;
                while (i < s.Length && IsDigit(s[i]))
                {
                    if (s[i] != '0') nonZeroDigit = true;
                    i++;
                    digits++;
                }
            }
            if (digits == 0) return 0;

            int mantissaEnd = i;
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                int j = i + 1;
                if (j < s.Length && (s[j] == '+' || s[j] == '-')) j++;
                int expDigits = 0;
                while (j < s.Length && IsDigit(s[j]))
                {
                    j++;
                    expDigits++;
                }
                if (expDigits > 0) mantissaEnd = j;
            }

            string text = Encoding.ASCII.GetString(s.Slice(start, mantissaEnd - start));
            double parsed = Double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            consumed = mantissaEnd;
            if (Double.IsInfinity(parsed)) erange = true;
            else if (parsed == 0 && nonZeroDigit) erange = true;
            else if (parsed != 0 && Math.Abs(parsed) < Double.Epsilon * 4503599627370496.0) erange = true;
            return negative ? -parsed : parsed;
        }

        /// <summary>
        /// Redis <c>d2string</c>: <c>nan</c>, <c>inf</c>, <c>-inf</c>, <c>0</c> or <c>-0</c>, an integer
        /// when the value is integral and within ±2^62, otherwise the shortest round-trip digits laid out
        /// the way Redis's fpconv does.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Formatted text.</returns>
        public static string Format(double value)
        {
            if (Double.IsNaN(value)) return "nan";
            if (Double.IsInfinity(value)) return value < 0 ? "-inf" : "inf";
            if (value == 0) return Double.IsNegative(value) ? "-0" : "0";

            long lvalue;
            if (TryDoubleToLong(value, out lvalue)) return lvalue.ToString(CultureInfo.InvariantCulture);
            return FormatShortest(value);
        }

        /// <summary>
        /// Redis <c>double2ll</c>: whether a double is an integer that fits safely in a 64-bit integer.
        /// </summary>
        /// <param name="d">Value.</param>
        /// <param name="value">Integer value.</param>
        /// <returns>True when integral and within ±(2^63 - 1) / 2.</returns>
        public static bool TryDoubleToLong(double d, out long value)
        {
            value = 0;
            double limit = Int64.MaxValue / 2;
            if (d < -limit || d > limit) return false;
            long ll = (long)d;
            if (ll == d)
            {
                value = ll;
                return true;
            }
            return false;
        }

        #endregion

        #region Private-Methods

        private static string FormatShortest(double value)
        {
            bool neg = value < 0;
            Span<byte> buf = stackalloc byte[24];
            int k;
            int n = Grisu2.Generate(Math.Abs(value), buf, out k);
            string digits = Encoding.ASCII.GetString(buf.Slice(0, n));
            StringBuilder sb = new StringBuilder(32);
            if (neg) sb.Append('-');
            EmitDigits(sb, digits, k, neg);
            return sb.ToString();
        }

        private static void EmitDigits(StringBuilder dest, string digits, int k, bool neg)
        {
            int ndigits = digits.Length;
            int exp = Math.Abs(k + ndigits - 1);

            if (k >= 0 && exp < (ndigits + 7))
            {
                dest.Append(digits);
                dest.Append('0', k);
                return;
            }

            if (k < 0 && (k > -7 || exp < 4))
            {
                int offset = ndigits - Math.Abs(k);
                if (offset <= 0)
                {
                    offset = -offset;
                    dest.Append("0.");
                    dest.Append('0', offset);
                    dest.Append(digits);
                }
                else
                {
                    dest.Append(digits, 0, offset);
                    dest.Append('.');
                    dest.Append(digits, offset, ndigits - offset);
                }
                return;
            }

            ndigits = Math.Min(ndigits, 18 - (neg ? 1 : 0));
            dest.Append(digits[0]);
            if (ndigits > 1)
            {
                dest.Append('.');
                dest.Append(digits, 1, ndigits - 1);
            }
            dest.Append('e');
            dest.Append(k + ndigits - 1 < 0 ? '-' : '+');
            int cent = 0;
            if (exp > 99)
            {
                cent = exp / 100;
                dest.Append((char)('0' + cent));
                exp -= cent * 100;
            }
            if (exp > 9)
            {
                int dec = exp / 10;
                dest.Append((char)('0' + dec));
                exp -= dec * 10;
            }
            else if (cent != 0)
            {
                dest.Append('0');
            }
            dest.Append((char)('0' + (exp % 10)));
        }

        private static double ParseHex(ReadOnlySpan<byte> s, int i, out int consumed, out bool erange)
        {
            consumed = 0;
            erange = false;
            BigInteger mantissa = BigInteger.Zero;
            int binaryExponent = 0;
            int digits = 0;
            while (i < s.Length && HexValue(s[i]) >= 0)
            {
                mantissa = (mantissa << 4) + HexValue(s[i]);
                i++;
                digits++;
            }
            if (i < s.Length && s[i] == '.')
            {
                i++;
                while (i < s.Length && HexValue(s[i]) >= 0)
                {
                    mantissa = (mantissa << 4) + HexValue(s[i]);
                    binaryExponent -= 4;
                    i++;
                    digits++;
                }
            }
            if (digits == 0) return 0;

            int end = i;
            if (i < s.Length && (s[i] == 'p' || s[i] == 'P'))
            {
                int j = i + 1;
                bool expNeg = false;
                if (j < s.Length && (s[j] == '+' || s[j] == '-'))
                {
                    expNeg = s[j] == '-';
                    j++;
                }
                long e = 0;
                int expDigits = 0;
                while (j < s.Length && IsDigit(s[j]))
                {
                    if (e < 100000) e = e * 10 + (s[j] - '0');
                    j++;
                    expDigits++;
                }
                if (expDigits > 0)
                {
                    binaryExponent += (int)(expNeg ? -e : e);
                    end = j;
                }
            }

            consumed = end;
            if (mantissa.IsZero) return 0;
            double result = ScaleExact(mantissa, binaryExponent);
            if (Double.IsInfinity(result) || result == 0) erange = true;
            return result;
        }

        private static double ScaleExact(BigInteger mantissa, int binaryExponent)
        {
            long bitLength = (long)mantissa.GetBitLength();
            long topExponent = bitLength - 1 + binaryExponent;
            if (topExponent > 1023) return Double.PositiveInfinity;

            int keep = 53;
            if (topExponent < -1022) keep = (int)Math.Max(0, 53 - (-1022 - topExponent));
            long shift = bitLength - keep;
            BigInteger kept;
            if (shift > 0)
            {
                BigInteger half = BigInteger.One << (int)(shift - 1);
                BigInteger remainder = mantissa & ((BigInteger.One << (int)shift) - 1);
                kept = mantissa >> (int)shift;
                if (remainder > half || (remainder == half && !kept.IsEven)) kept += 1;
            }
            else
            {
                kept = mantissa;
                shift = 0;
            }
            return Math.ScaleB((double)kept, (int)(shift + binaryExponent));
        }

        private static int HexValue(byte b)
        {
            if (b >= '0' && b <= '9') return b - '0';
            if (b >= 'a' && b <= 'f') return b - 'a' + 10;
            if (b >= 'A' && b <= 'F') return b - 'A' + 10;
            return -1;
        }

        private static bool MatchesIgnoreCase(ReadOnlySpan<byte> s, int i, string word)
        {
            if (i + word.Length > s.Length) return false;
            for (int k = 0; k < word.Length; k++)
            {
                int c = s[i + k];
                if (c >= 'A' && c <= 'Z') c += 32;
                if (c != word[k]) return false;
            }
            return true;
        }

        private static bool TryDecimalShape(ReadOnlySpan<byte> s, out long significantDigits, out long decimalExponent, out bool nonZero)
        {
            // fast_float's view of a decimal: the significant digits (leading zeros skipped), the first 19 of
            // them forming the mantissa, and the decimal exponent of that mantissa.
            significantDigits = 0;
            decimalExponent = 0;
            nonZero = false;
            int i = 0;
            if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
            if (i >= s.Length) return false;
            if (!(IsDigit(s[i]) || s[i] == '.')) return false;
            if (s[i] == '0' && i + 1 < s.Length && (s[i + 1] == 'x' || s[i + 1] == 'X')) return false;

            long kept = 0;
            long dropped = 0;
            long fractionKept = 0;
            bool started = false;
            bool inFraction = false;
            for (; i < s.Length; i++)
            {
                byte b = s[i];
                if (b == '.')
                {
                    inFraction = true;
                    continue;
                }
                if (!IsDigit(b)) break;
                if (!started && b == '0')
                {
                    if (inFraction) fractionKept++;
                    continue;
                }
                started = true;
                if (b != '0') nonZero = true;
                significantDigits++;
                if (kept < 19)
                {
                    kept++;
                    if (inFraction) fractionKept++;
                }
                else if (!inFraction)
                {
                    dropped++;
                }
            }

            long exp = 0;
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                int j = i + 1;
                bool negExp = false;
                if (j < s.Length && (s[j] == '+' || s[j] == '-'))
                {
                    negExp = s[j] == '-';
                    j++;
                }
                while (j < s.Length && IsDigit(s[j]))
                {
                    if (exp < 100000000) exp = exp * 10 + (s[j] - '0');
                    j++;
                }
                if (negExp) exp = -exp;
            }

            decimalExponent = exp + dropped - fractionKept;
            return true;
        }

        private static bool IsSpace(byte b)
        {
            return b == ' ' || b == '\t' || b == '\n' || b == '\v' || b == '\f' || b == '\r';
        }

        private static bool IsDigit(byte b)
        {
            return b >= '0' && b <= '9';
        }

        private static bool IsAlnum(byte b)
        {
            return IsDigit(b) || (b >= 'a' && b <= 'z') || (b >= 'A' && b <= 'Z');
        }

        #endregion
    }
}
