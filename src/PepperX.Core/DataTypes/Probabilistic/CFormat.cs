namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Globalization;

    /// <summary>
    /// C <c>printf</c> conversions RedisBloom uses in its replies.
    /// </summary>
    public static class CFormat
    {
        #region Public-Methods

        /// <summary>
        /// <c>%g</c> (six significant digits, trailing zeros removed, exponent form below 1e-4 or from 1e6, with
        /// at least two exponent digits).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Text.</returns>
        public static string G(double value)
        {
            if (Double.IsNaN(value)) return Double.IsNegative(value) ? "-nan" : "nan";
            if (Double.IsPositiveInfinity(value)) return "inf";
            if (Double.IsNegativeInfinity(value)) return "-inf";
            if (value == 0) return Double.IsNegative(value) ? "-0" : "0";

            string e = value.ToString("E5", CultureInfo.InvariantCulture);
            int at = e.IndexOf('E');
            int exponent = Int32.Parse(e.Substring(at + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            if (exponent < -4 || exponent >= 6)
            {
                string mantissa = TrimZeros(e.Substring(0, at));
                string sign = exponent < 0 ? "-" : "+";
                int abs = Math.Abs(exponent);
                return mantissa + "e" + sign + (abs < 10 ? "0" : String.Empty) + abs.ToString(CultureInfo.InvariantCulture);
            }
            string fixedText = value.ToString("F" + (5 - exponent).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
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
