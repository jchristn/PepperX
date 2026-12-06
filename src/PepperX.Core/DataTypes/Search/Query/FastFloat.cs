namespace PepperX.Core.DataTypes.Search.Query
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// RediSearch's <c>fast_float_strtod</c>: the fast_float library's <c>from_chars</c> in general format with a
    /// leading <c>+</c> allowed (<c>FASTFLOAT_ALLOWS_LEADING_PLUS</c>), plus the <c>ParseDouble</c>,
    /// <c>ParseInteger</c>, and <c>ParseBoolean</c> helpers built on it. No white space is skipped.
    /// </summary>
    internal static class FastFloat
    {
        #region Internal-Methods

        /// <summary>
        /// Parse the longest number at the start of a byte range.
        /// </summary>
        /// <param name="s">Bytes.</param>
        /// <param name="start">Start.</param>
        /// <param name="end">End (exclusive).</param>
        /// <param name="consumed">Bytes used (0 when nothing parsed).</param>
        /// <param name="outOfRange">Overflow or underflow (<c>ERANGE</c>).</param>
        /// <returns>Value (0 when nothing parsed).</returns>
        internal static double Parse(byte[] s, int start, int end, out int consumed, out bool outOfRange)
        {
            consumed = 0;
            outOfRange = false;
            int p = start;
            if (p >= end) return 0;
            bool negative = s[p] == '-';
            if (s[p] == '-' || s[p] == '+') p++;
            int digitsStart = p;
            int intDigits = 0;
            while (p < end && s[p] >= '0' && s[p] <= '9')
            {
                p++;
                intDigits++;
            }
            int fracDigits = 0;
            if (p < end && s[p] == '.')
            {
                p++;
                while (p < end && s[p] >= '0' && s[p] <= '9')
                {
                    p++;
                    fracDigits++;
                }
            }
            if (intDigits == 0 && fracDigits == 0)
            {
                return ParseInfNan(s, start, end, out consumed);
            }
            int mantissaEnd = p;
            if (p < end && (s[p] == 'e' || s[p] == 'E'))
            {
                int q = p + 1;
                if (q < end && (s[q] == '+' || s[q] == '-')) q++;
                int expDigits = 0;
                while (q < end && s[q] >= '0' && s[q] <= '9')
                {
                    q++;
                    expDigits++;
                }
                if (expDigits > 0) p = q;
            }
            consumed = p - start;
            string text = Encoding.ASCII.GetString(s, digitsStart, p - digitsStart);
            if (text.StartsWith(".", StringComparison.Ordinal)) text = "0" + text;
            double value = Double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            bool nonZeroMantissa = false;
            for (int i = digitsStart; i < mantissaEnd; i++)
            {
                if (s[i] >= '1' && s[i] <= '9')
                {
                    nonZeroMantissa = true;
                    break;
                }
            }
            if (Double.IsInfinity(value) || (nonZeroMantissa && value == 0)) outOfRange = true;
            return negative ? -value : value;
        }

        /// <summary>
        /// Parse a whole string as <c>fast_float_strtod</c> on a C string (stopping at a NUL).
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="consumed">Bytes used.</param>
        /// <param name="length">Bytes up to the first NUL.</param>
        /// <param name="outOfRange">Overflow or underflow.</param>
        /// <returns>Value.</returns>
        internal static double ParseCString(string text, out int consumed, out int length, out bool outOfRange)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            int nul = Array.IndexOf(bytes, (byte)0);
            length = nul >= 0 ? nul : bytes.Length;
            return Parse(bytes, 0, length, out consumed, out outOfRange);
        }

        /// <summary>
        /// RediSearch <c>ParseDouble</c>: the whole string must parse; the empty string is 0; a sign of -1 negates.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="value">Value.</param>
        /// <param name="sign">1 or -1.</param>
        /// <returns>True when valid.</returns>
        internal static bool ParseDouble(string text, out double value, int sign)
        {
            int consumed;
            int length;
            bool outOfRange;
            if (text.Length == 0 || text[0] == '\0')
            {
                value = 0;
                return true;
            }
            value = ParseCString(text, out consumed, out length, out outOfRange);
            bool error = consumed == 0;
            if ((outOfRange && Double.IsInfinity(value)) || (error && value == 0) || (outOfRange && value == 0) || consumed != length)
            {
                return false;
            }
            if (sign == -1) value = -value;
            return true;
        }

        /// <summary>
        /// RediSearch <c>ParseInteger</c> (<c>strtoll</c> base 10, whole string).
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="value">Value (-1 on failure).</param>
        /// <returns>True when valid.</returns>
        internal static bool ParseInteger(string text, out long value)
        {
            int nul = text.IndexOf('\0');
            if (nul >= 0) text = text.Substring(0, nul);
            int i = 0;
            while (i < text.Length && SearchText.IsSpace(text[i])) i++;
            int signStart = i;
            if (i < text.Length && (text[i] == '+' || text[i] == '-')) i++;
            int digits = i;
            while (i < text.Length && text[i] >= '0' && text[i] <= '9') i++;
            if (i == digits)
            {
                // strtoll consumed nothing: *e is the first character, so only "" passes with value 0.
                value = 0;
                if (text.Length == 0) return true;
                value = -1;
                return false;
            }
            if (i != text.Length)
            {
                value = -1;
                return false;
            }
            long parsed;
            if (!Int64.TryParse(text.Substring(signStart, i - signStart), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out parsed))
            {
                value = -1;
                return false;
            }
            value = parsed;
            return true;
        }

        /// <summary>
        /// RediSearch <c>ParseBoolean</c>: <c>true</c>/<c>1</c> or <c>false</c>/<c>0</c>, any case.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="value">Value.</param>
        /// <returns>True when valid.</returns>
        internal static bool ParseBoolean(string text, out bool value)
        {
            int nul = text.IndexOf('\0');
            if (nul >= 0) text = text.Substring(0, nul);
            if (String.Equals(text, "true", StringComparison.OrdinalIgnoreCase) || text == "1")
            {
                value = true;
                return true;
            }
            if (String.Equals(text, "false", StringComparison.OrdinalIgnoreCase) || text == "0")
            {
                value = false;
                return true;
            }
            value = false;
            return false;
        }

        /// <summary>
        /// C <c>%f</c>: six decimals, <c>inf</c>/<c>-inf</c>/<c>nan</c>/<c>-nan</c>.
        /// </summary>
        /// <param name="d">Value.</param>
        /// <returns>Text.</returns>
        internal static string FormatF(double d)
        {
            if (Double.IsPositiveInfinity(d)) return "inf";
            if (Double.IsNegativeInfinity(d)) return "-inf";
            if (Double.IsNaN(d)) return BitConverter.DoubleToInt64Bits(d) < 0 ? "-nan" : "nan";
            string r = d.ToString("F6", CultureInfo.InvariantCulture);
            if (d == 0 && BitConverter.DoubleToInt64Bits(d) < 0 && !r.StartsWith("-", StringComparison.Ordinal)) r = "-" + r;
            return r;
        }

        /// <summary>
        /// C <c>%g</c> (precision 6).
        /// </summary>
        /// <param name="d">Value.</param>
        /// <returns>Text.</returns>
        internal static string FormatG(double d)
        {
            if (Double.IsPositiveInfinity(d)) return "inf";
            if (Double.IsNegativeInfinity(d)) return "-inf";
            if (Double.IsNaN(d)) return BitConverter.DoubleToInt64Bits(d) < 0 ? "-nan" : "nan";
            if (d == 0) return BitConverter.DoubleToInt64Bits(d) < 0 ? "-0" : "0";
            int precision = 6;
            string e = d.ToString("E" + (precision - 1), CultureInfo.InvariantCulture);
            int ePos = e.IndexOf('E');
            int exponent = Int32.Parse(e.Substring(ePos + 1), CultureInfo.InvariantCulture);
            if (exponent < -4 || exponent >= precision)
            {
                string mantissa = TrimZeros(e.Substring(0, ePos));
                string sign = exponent < 0 ? "-" : "+";
                int abs = Math.Abs(exponent);
                return mantissa + "e" + sign + (abs < 10 ? "0" + abs.ToString(CultureInfo.InvariantCulture) : abs.ToString(CultureInfo.InvariantCulture));
            }
            string fixedText = d.ToString("F" + Math.Max(0, precision - 1 - exponent), CultureInfo.InvariantCulture);
            return TrimZeros(fixedText);
        }

        #endregion

        #region Private-Methods

        private static string TrimZeros(string s)
        {
            if (s.IndexOf('.') < 0) return s;
            s = s.TrimEnd('0');
            if (s.EndsWith(".", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 1);
            return s;
        }

        private static double ParseInfNan(byte[] s, int start, int end, out int consumed)
        {
            consumed = 0;
            int p = start;
            bool negative = s[p] == '-';
            if (s[p] == '-' || s[p] == '+') p++;
            if (end - p >= 3)
            {
                if (Matches(s, p, "nan"))
                {
                    p += 3;
                    if (p < end && s[p] == '(')
                    {
                        for (int q = p + 1; q < end; q++)
                        {
                            if (s[q] == ')')
                            {
                                p = q + 1;
                                break;
                            }
                            bool ok = (s[q] >= 'a' && s[q] <= 'z') || (s[q] >= 'A' && s[q] <= 'Z') || (s[q] >= '0' && s[q] <= '9') || s[q] == '_';
                            if (!ok) break;
                        }
                    }
                    consumed = p - start;
                    return negative ? -Double.NaN : Double.NaN;
                }
                if (Matches(s, p, "inf"))
                {
                    if (end - p >= 8 && Matches(s, p + 3, "inity")) p += 8;
                    else p += 3;
                    consumed = p - start;
                    return negative ? Double.NegativeInfinity : Double.PositiveInfinity;
                }
            }
            return 0;
        }

        private static bool Matches(byte[] s, int p, string word)
        {
            for (int i = 0; i < word.Length; i++)
            {
                int c = s[p + i];
                if (c >= 'A' && c <= 'Z') c += 32;
                if (c != word[i]) return false;
            }
            return true;
        }

        #endregion
    }
}
