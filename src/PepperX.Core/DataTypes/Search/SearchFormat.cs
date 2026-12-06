namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// C <c>printf</c> number formats as glibc prints them, for the texts RediSearch builds with <c>%.2f</c>, <c>%f</c>,
    /// and <c>%g</c> (score explanations, <c>FT.EXPLAIN</c>, aggregate results): exact decimal expansion with
    /// round-half-even on the exact binary value.
    /// </summary>
    public static class SearchFormat
    {
        #region Public-Methods

        /// <summary>
        /// <c>%.Nf</c>.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="decimals">Digits after the point.</param>
        /// <returns>Text.</returns>
        public static string Fixed(double value, int decimals)
        {
            if (Double.IsNaN(value)) return value < 0 || BitConverter.DoubleToInt64Bits(value) < 0 ? "-nan" : "nan";
            if (Double.IsPositiveInfinity(value)) return "inf";
            if (Double.IsNegativeInfinity(value)) return "-inf";
            bool negative = value < 0 || (value == 0 && BitConverter.DoubleToInt64Bits(value) < 0);
            string exact = Math.Abs(value).ToString("F" + (decimals + 1100).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            int point = exact.IndexOf('.');
            string intPart = point < 0 ? exact : exact.Substring(0, point);
            string frac = point < 0 ? "" : exact.Substring(point + 1);
            string keep = frac.Length > decimals ? frac.Substring(0, decimals) : frac.PadRight(decimals, '0');
            string rest = frac.Length > decimals ? frac.Substring(decimals) : "";
            bool roundUp = false;
            if (rest.Length > 0)
            {
                char first = rest[0];
                if (first > '5') roundUp = true;
                else if (first == '5')
                {
                    bool sticky = false;
                    for (int i = 1; i < rest.Length; i++)
                    {
                        if (rest[i] != '0')
                        {
                            sticky = true;
                            break;
                        }
                    }
                    if (sticky) roundUp = true;
                    else
                    {
                        char last = keep.Length > 0 ? keep[keep.Length - 1] : intPart[intPart.Length - 1];
                        roundUp = ((last - '0') % 2) == 1;
                    }
                }
            }
            string digits = intPart + keep;
            if (roundUp) digits = Increment(digits);
            int intLen = digits.Length - decimals;
            StringBuilder sb = new StringBuilder();
            if (negative) sb.Append('-');
            sb.Append(digits, 0, intLen);
            if (decimals > 0)
            {
                sb.Append('.');
                sb.Append(digits, intLen, decimals);
            }
            return sb.ToString();
        }

        /// <summary>
        /// <c>%g</c> with a precision (default 6).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="precision">Significant digits.</param>
        /// <returns>Text.</returns>
        public static string General(double value, int precision = 6)
        {
            if (Double.IsNaN(value)) return BitConverter.DoubleToInt64Bits(value) < 0 ? "-nan" : "nan";
            if (Double.IsPositiveInfinity(value)) return "inf";
            if (Double.IsNegativeInfinity(value)) return "-inf";
            if (precision == 0) precision = 1;
            if (value == 0) return BitConverter.DoubleToInt64Bits(value) < 0 ? "-0" : "0";
            string e = Exponential(value, precision - 1);
            int ePos = e.IndexOf('e');
            int exponent = Int32.Parse(e.Substring(ePos + 1), CultureInfo.InvariantCulture);
            string result;
            if (exponent < -4 || exponent >= precision)
            {
                string mantissa = StripZeros(e.Substring(0, ePos));
                result = mantissa + e.Substring(ePos);
            }
            else
            {
                result = StripZeros(Fixed(value, precision - 1 - exponent));
            }
            return result;
        }

        /// <summary>
        /// <c>%.Ne</c>.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="decimals">Digits after the point.</param>
        /// <returns>Text such as <c>1.50e+03</c>.</returns>
        public static string Exponential(double value, int decimals)
        {
            if (Double.IsNaN(value)) return "nan";
            if (Double.IsInfinity(value)) return value > 0 ? "inf" : "-inf";
            bool negative = value < 0;
            double abs = Math.Abs(value);
            int exponent = 0;
            if (abs != 0)
            {
                exponent = (int)Math.Floor(Math.Log10(abs));
                string probe = ScaledDigits(abs, exponent, decimals);
                if (probe.Length > decimals + 1)
                {
                    exponent++;
                }
                else if (probe[0] == '0')
                {
                    exponent--;
                }
            }
            string digits = abs == 0 ? new string('0', decimals + 1) : ScaledDigits(abs, exponent, decimals);
            if (digits.Length > decimals + 1)
            {
                exponent++;
                digits = ScaledDigits(abs, exponent, decimals);
            }
            StringBuilder sb = new StringBuilder();
            if (negative) sb.Append('-');
            sb.Append(digits[0]);
            if (decimals > 0)
            {
                sb.Append('.');
                sb.Append(digits, 1, decimals);
            }
            sb.Append('e');
            sb.Append(exponent < 0 ? '-' : '+');
            int absExp = Math.Abs(exponent);
            if (absExp < 10) sb.Append('0');
            sb.Append(absExp.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        #endregion

        #region Private-Methods

        private static string ScaledDigits(double abs, int exponent, int decimals)
        {
            // Digits of abs / 10^exponent rounded to `decimals` places, computed exactly from the decimal expansion.
            string exact = abs.ToString("F1100", CultureInfo.InvariantCulture);
            int point = exact.IndexOf('.');
            string all = exact.Substring(0, point) + exact.Substring(point + 1);
            int intLen = point;
            int firstSig = intLen - 1 - exponent;
            int needed = decimals + 1;
            string head;
            string rest;
            if (firstSig < 0)
            {
                all = new string('0', -firstSig) + all;
                firstSig = 0;
            }
            if (firstSig + needed <= all.Length)
            {
                head = all.Substring(firstSig, needed);
                rest = all.Substring(firstSig + needed);
            }
            else
            {
                head = all.Substring(firstSig).PadRight(needed, '0');
                rest = "";
            }
            bool roundUp = false;
            if (rest.Length > 0)
            {
                if (rest[0] > '5') roundUp = true;
                else if (rest[0] == '5')
                {
                    bool sticky = rest.Substring(1).TrimEnd('0').Length > 0;
                    roundUp = sticky || ((head[head.Length - 1] - '0') % 2) == 1;
                }
            }
            if (roundUp) head = Increment(head);
            return head;
        }

        private static string Increment(string digits)
        {
            char[] chars = digits.ToCharArray();
            int i = chars.Length - 1;
            while (i >= 0)
            {
                if (chars[i] == '9')
                {
                    chars[i] = '0';
                    i--;
                }
                else
                {
                    chars[i] = (char)(chars[i] + 1);
                    return new string(chars);
                }
            }
            return "1" + new string(chars);
        }

        private static string StripZeros(string s)
        {
            if (s.IndexOf('.') < 0) return s;
            s = s.TrimEnd('0');
            if (s.EndsWith(".", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 1);
            return s;
        }

        #endregion
    }
}
