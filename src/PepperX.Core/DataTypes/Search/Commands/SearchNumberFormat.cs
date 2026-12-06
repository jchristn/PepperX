namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// RediSearch's number texts: row values (<c>num_to_str</c>: an integer when integral, else C's <c>%.12g</c>) and
    /// sort keys (<c>#</c> plus <c>%.17g</c>).
    /// </summary>
    public static class SearchNumberFormat
    {
        #region Public-Methods

        /// <summary>
        /// <c>RSValue_NumToString</c>: integral values in the 64-bit range print as integers, others as <c>%.12g</c>.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Text.</returns>
        public static string RowNumber(double value)
        {
            if (!Double.IsInfinity(value) && !Double.IsNaN(value) && Math.Floor(value) == value && value >= -9223372036854775808.0 && value < 9223372036854775807.0)
            {
                return ((long)value).ToString(CultureInfo.InvariantCulture);
            }
            return FormatG(value, 12);
        }

        /// <summary>
        /// The <c>WITHSORTKEYS</c> text of a number: <c>#</c> and <c>%.17g</c>.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Text.</returns>
        public static string SortKeyNumber(double value)
        {
            return "#" + FormatG(value, 17);
        }

        /// <summary>
        /// C's <c>printf("%.Ng")</c>.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="precision">Significant digits (0 means 1).</param>
        /// <returns>Text.</returns>
        public static string FormatG(double value, int precision)
        {
            if (Double.IsNaN(value)) return BitConverter.DoubleToInt64Bits(value) < 0 ? "-nan" : "nan";
            if (Double.IsPositiveInfinity(value)) return "inf";
            if (Double.IsNegativeInfinity(value)) return "-inf";
            if (precision <= 0) precision = 1;
            if (value == 0)
            {
                return BitConverter.DoubleToInt64Bits(value) < 0 ? "-0" : "0";
            }
            string e = value.ToString("E" + (precision - 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            int ePos = e.IndexOf('E');
            int exponent = Int32.Parse(e.Substring(ePos + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            if (exponent < -4 || exponent >= precision)
            {
                string mantissa = TrimZeros(e.Substring(0, ePos));
                StringBuilder sb = new StringBuilder(mantissa);
                sb.Append('e');
                sb.Append(exponent < 0 ? '-' : '+');
                int abs = Math.Abs(exponent);
                if (abs < 10) sb.Append('0');
                sb.Append(abs.ToString(CultureInfo.InvariantCulture));
                return sb.ToString();
            }
            string fixedText = value.ToString("F" + (precision - 1 - exponent).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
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

        #endregion
    }
}
