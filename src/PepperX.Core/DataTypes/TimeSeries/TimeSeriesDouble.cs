namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// The number text rules of RedisTimeSeries: sample values are parsed with <c>fast_double_parser</c> plus the
    /// <c>nan</c> spellings, and RESP2 replies format doubles with dragonbox <c>to_chars</c> (shortest round-trip
    /// digits, <c>E</c> notation outside a fixed window). RESP3 replies send native doubles instead.
    /// </summary>
    public static class TimeSeriesDouble
    {
        #region Public-Methods

        /// <summary>
        /// Parse a sample value as <c>TS.ADD</c>, <c>TS.MADD</c>, and <c>TS.CREATE</c> defaults do
        /// (<c>parse_double</c>): <c>-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?</c> with no spaces, finite after
        /// rounding, or one of <c>nan</c>, <c>-nan</c>, <c>+nan</c> in any case.
        /// </summary>
        /// <param name="text">Argument bytes.</param>
        /// <param name="value">Value.</param>
        /// <returns>True when valid.</returns>
        public static bool TryParseValue(ReadOnlySpan<byte> text, out double value)
        {
            value = 0;
            if (IsNanText(text))
            {
                value = Double.NaN;
                return true;
            }
            int p = 0;
            int n = text.Length;
            if (n == 0) return false;
            if (text[p] == '-')
            {
                p++;
                if (p >= n || !IsDigit(text[p])) return false;
            }
            if (p >= n) return false;
            if (text[p] == '0')
            {
                p++;
                if (p < n && IsDigit(text[p])) return false;
            }
            else
            {
                if (!IsDigit(text[p])) return false;
                while (p < n && IsDigit(text[p])) p++;
            }
            if (p < n && text[p] == '.')
            {
                p++;
                if (p >= n || !IsDigit(text[p])) return false;
                while (p < n && IsDigit(text[p])) p++;
            }
            if (p < n && (text[p] == 'e' || text[p] == 'E'))
            {
                p++;
                if (p < n && (text[p] == '-' || text[p] == '+')) p++;
                if (p >= n || !IsDigit(text[p])) return false;
                while (p < n && IsDigit(text[p])) p++;
            }
            if (p != n) return false;
            double parsed;
            if (!Double.TryParse(Encoding.ASCII.GetString(text), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) return false;
            if (Double.IsInfinity(parsed)) return false;
            value = parsed;
            return true;
        }

        /// <summary>
        /// Format a double as RedisTimeSeries replies it in RESP2 (dragonbox <c>to_chars</c>): <c>NaN</c>,
        /// <c>Infinity</c>, <c>-Infinity</c>, <c>0</c>, <c>-0</c>, plain digits inside the fixed window
        /// (<c>3.14159</c>, <c>1000000000000000</c>), otherwise <c>d.dddE[-]x</c> (<c>1E16</c>, <c>5E-1</c>).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Text.</returns>
        public static string Format(double value)
        {
            if (Double.IsNaN(value)) return "NaN";
            if (Double.IsPositiveInfinity(value)) return "Infinity";
            if (Double.IsNegativeInfinity(value)) return "-Infinity";
            if (value == 0) return Double.IsNegative(value) ? "-0" : "0";

            string digits;
            int exponent;
            ShortestDigits(Math.Abs(value), out digits, out exponent);

            long bits = BitConverter.DoubleToInt64Bits(value);
            long expBits = (bits >> 52) & 0x7FF;
            long fraction = bits & 0xFFFFFFFFFFFFFL;
            long e = expBits == 0 ? -1074 : expBits - 1075;
            long rSucc;
            long rFail;
            if (fraction == 0 && expBits > 1)
            {
                long mk = (e * 631305 - 261663) >> 21;
                rSucc = mk + 1;
                rFail = mk;
            }
            else
            {
                long fl = (e * 315653) >> 20;
                rSucc = fl + 1;
                rFail = fl;
            }
            long r = exponent >= rSucc ? rSucc : rFail;

            StringBuilder sb = new StringBuilder(32);
            if (value < 0) sb.Append('-');
            if (r >= -16 && r <= 0 && digits.Length + exponent > 0)
            {
                if (exponent >= 0)
                {
                    sb.Append(digits);
                    sb.Append('0', exponent);
                }
                else
                {
                    int point = digits.Length + exponent;
                    sb.Append(digits, 0, point);
                    sb.Append('.');
                    sb.Append(digits, point, digits.Length - point);
                }
                return sb.ToString();
            }
            sb.Append(digits[0]);
            if (digits.Length > 1)
            {
                sb.Append('.');
                sb.Append(digits, 1, digits.Length - 1);
            }
            sb.Append('E');
            sb.Append((exponent + digits.Length - 1).ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        #endregion

        #region Private-Methods

        private static bool IsDigit(byte b)
        {
            return b >= '0' && b <= '9';
        }

        private static bool IsNanText(ReadOnlySpan<byte> text)
        {
            int start = 0;
            if (text.Length == 4 && (text[0] == '-' || text[0] == '+')) start = 1;
            else if (text.Length != 3) return false;
            return (text[start] | 0x20) == 'n' && (text[start + 1] | 0x20) == 'a' && (text[start + 2] | 0x20) == 'n';
        }

        private static void ShortestDigits(double positive, out string digits, out int exponent)
        {
            string r = positive.ToString("R", CultureInfo.InvariantCulture);
            int ePos = r.IndexOfAny(new char[] { 'E', 'e' });
            string mantissa = ePos >= 0 ? r.Substring(0, ePos) : r;
            int exp10 = ePos >= 0 ? Int32.Parse(r.Substring(ePos + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : 0;
            int dot = mantissa.IndexOf('.');
            string intPart = dot >= 0 ? mantissa.Substring(0, dot) : mantissa;
            string fracPart = dot >= 0 ? mantissa.Substring(dot + 1) : String.Empty;
            string all = intPart + fracPart;
            int exp = exp10 - fracPart.Length;
            int lead = 0;
            while (lead < all.Length - 1 && all[lead] == '0') lead++;
            all = all.Substring(lead);
            int trail = all.Length;
            while (trail > 1 && all[trail - 1] == '0') trail--;
            exp += all.Length - trail;
            digits = all.Substring(0, trail);
            exponent = exp;
        }

        #endregion
    }
}
