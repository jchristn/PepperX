namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Number helpers matching RedisJSON's Rust stack: ryu's shortest round-trip text (with its pretty layout,
    /// for example <c>1.0</c>, <c>1e16</c>, <c>0.00001</c>, <c>1e-6</c>), half, bfloat16 and single precision
    /// narrowing, and the typed-array printing rules.
    /// </summary>
    public static class JsonNumbers
    {
        #region Public-Methods

        /// <summary>
        /// Shortest round-trip text of a double in ryu's layout (as serde_json prints an <c>f64</c>).
        /// </summary>
        /// <param name="value">Finite value.</param>
        /// <returns>Text.</returns>
        public static string FormatDouble(double value)
        {
            return Layout(value.ToString("R", CultureInfo.InvariantCulture), 16, -5);
        }

        /// <summary>
        /// Shortest round-trip text of a single in ryu's layout (as serde_json prints an <c>f32</c>).
        /// </summary>
        /// <param name="value">Finite value.</param>
        /// <returns>Text.</returns>
        public static string FormatSingle(float value)
        {
            return Layout(value.ToString("R", CultureInfo.InvariantCulture), 13, -6);
        }

        /// <summary>
        /// The text of an element of a float-typed array: half and bfloat16 print the shortest decimal (up to 5
        /// significant digits) that maps back to the stored value, single precision prints the shortest single
        /// text, and double precision prints the shortest double text.
        /// </summary>
        /// <param name="value">Stored value (exact for the tag).</param>
        /// <param name="tag">Array tag.</param>
        /// <returns>Text.</returns>
        public static string FormatTypedElement(double value, JsonArrayTagEnum tag)
        {
            switch (tag)
            {
                case JsonArrayTagEnum.F32: return FormatSingle((float)value);
                case JsonArrayTagEnum.F16: return FormatDouble(ShortestRoundTrip(value, false));
                case JsonArrayTagEnum.BF16: return FormatDouble(ShortestRoundTrip(value, true));
                default: return FormatDouble(value);
            }
        }

        /// <summary>
        /// Whether a double is exactly a single.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>True when exact.</returns>
        public static bool FitsSingle(double value)
        {
            return (double)(float)value == value;
        }

        /// <summary>
        /// Whether a double is exactly a half (checked through single precision, as ijson does).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>True when exact.</returns>
        public static bool FitsHalf(double value)
        {
            if (!FitsSingle(value)) return false;
            float f = (float)value;
            return (float)(Half)f == f;
        }

        /// <summary>
        /// Whether a double is exactly a bfloat16 (checked through single precision, as ijson does).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>True when exact.</returns>
        public static bool FitsBFloat16(double value)
        {
            if (!FitsSingle(value)) return false;
            float f = (float)value;
            return BFloat16FromSingle(f) == f;
        }

        /// <summary>
        /// Round a single to bfloat16 (round to nearest even, as the <c>half</c> crate does), returned as a single.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Rounded value.</returns>
        public static float BFloat16FromSingle(float value)
        {
            uint x = (uint)BitConverter.SingleToInt32Bits(value);
            if ((x & 0x7FFF_FFFFu) > 0x7F80_0000u) return value;
            uint roundBit = 0x0000_8000u;
            uint upper;
            if ((x & roundBit) != 0 && (x & (3 * roundBit - 1)) != 0) upper = (x >> 16) + 1;
            else upper = x >> 16;
            return BitConverter.Int32BitsToSingle((int)(upper << 16));
        }

        /// <summary>
        /// Round a double directly to half precision (round to nearest even), returned as a double.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Rounded value (may be infinite).</returns>
        public static double HalfFromDouble(double value)
        {
            return (double)(Half)value;
        }

        /// <summary>
        /// Round a double directly to bfloat16 (round to nearest even), returned as a double.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Rounded value (may be infinite).</returns>
        public static double BFloat16FromDouble(double value)
        {
            if (!Double.IsFinite(value) || value == 0) return value;
            int exponent = Math.ILogB(value);
            double quantum = exponent < -126 ? Math.ScaleB(1.0, -133) : Math.ScaleB(1.0, exponent - 7);
            double rounded = Math.Round(value / quantum, MidpointRounding.ToEven) * quantum;
            if (Math.Abs(rounded) >= Math.ScaleB(1.0, 128)) return value > 0 ? Double.PositiveInfinity : Double.NegativeInfinity;
            return rounded;
        }

        /// <summary>
        /// Narrow a value to a float array type with ijson's lossy push (half and bfloat16 go through single
        /// precision first).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="tag">Float tag.</param>
        /// <returns>Narrowed value (may be infinite).</returns>
        public static double NarrowLossy(double value, JsonArrayTagEnum tag)
        {
            switch (tag)
            {
                case JsonArrayTagEnum.F16: return (double)(float)(Half)(float)value;
                case JsonArrayTagEnum.BF16: return (double)BFloat16FromSingle((float)value);
                case JsonArrayTagEnum.F32: return (double)(float)value;
                default: return value;
            }
        }

        /// <summary>
        /// Narrow a computed value to a float array type the way <c>JSON.NUMINCRBY</c> stores into a typed array
        /// (direct conversion from double).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="tag">Float tag.</param>
        /// <returns>Narrowed value (may be infinite).</returns>
        public static double NarrowDirect(double value, JsonArrayTagEnum tag)
        {
            switch (tag)
            {
                case JsonArrayTagEnum.F16: return HalfFromDouble(value);
                case JsonArrayTagEnum.BF16: return BFloat16FromDouble(value);
                case JsonArrayTagEnum.F32: return (double)(float)value;
                default: return value;
            }
        }

        /// <summary>
        /// LLVM's <c>powi</c> (repeated squaring), which Rust's <c>f64::powi</c> lowers to.
        /// </summary>
        /// <param name="a">Base.</param>
        /// <param name="b">Exponent.</param>
        /// <returns>Power.</returns>
        public static double PowI(double a, int b)
        {
            bool recip = b < 0;
            double r = 1;
            while (true)
            {
                if ((b & 1) != 0) r *= a;
                b /= 2;
                if (b == 0) break;
                a *= a;
            }
            return recip ? 1 / r : r;
        }

        #endregion

        #region Private-Methods

        private static double ShortestRoundTrip(double value, bool bfloat)
        {
            if (!Double.IsFinite(value) || Math.Truncate(value) == value) return value;
            for (int sig = 1; sig <= 5; sig++)
            {
                int order = (int)Math.Floor(Math.Log10(Math.Abs(value)));
                double scale = PowI(10.0, sig - 1 - order);
                double rounded = Math.Round(value * scale, MidpointRounding.AwayFromZero) / scale;
                double back = bfloat ? BFloat16FromDouble(rounded) : HalfFromDouble(rounded);
                if (back == value) return rounded;
            }
            return value;
        }

        private static string Layout(string roundTrip, int maxDigits, int minExponent)
        {
            // roundTrip is .NET's shortest round-trip text: [-]digits[.digits][E[+-]dd].
            bool negative = roundTrip.StartsWith("-", StringComparison.Ordinal);
            string s = negative ? roundTrip.Substring(1) : roundTrip;
            int exponent = 0;
            int e = s.IndexOfAny(new char[] { 'E', 'e' });
            if (e >= 0)
            {
                exponent = Int32.Parse(s.Substring(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                s = s.Substring(0, e);
            }
            int dot = s.IndexOf('.');
            string digits;
            if (dot >= 0)
            {
                exponent -= s.Length - dot - 1;
                digits = s.Substring(0, dot) + s.Substring(dot + 1);
            }
            else
            {
                digits = s;
            }
            digits = digits.TrimStart('0');
            if (digits.Length == 0) return negative ? "-0.0" : "0.0";
            while (digits.Length > 1 && digits[digits.Length - 1] == '0')
            {
                digits = digits.Substring(0, digits.Length - 1);
                exponent++;
            }
            int length = digits.Length;
            int k = exponent;
            int kk = length + k;
            StringBuilder sb = new StringBuilder();
            if (negative) sb.Append('-');
            if (0 <= k && kk <= maxDigits)
            {
                sb.Append(digits);
                sb.Append('0', k);
                sb.Append(".0");
            }
            else if (0 < kk && kk <= maxDigits)
            {
                sb.Append(digits, 0, kk);
                sb.Append('.');
                sb.Append(digits, kk, length - kk);
            }
            else if (minExponent < kk && kk <= 0)
            {
                sb.Append("0.");
                sb.Append('0', -kk);
                sb.Append(digits);
            }
            else if (length == 1)
            {
                sb.Append(digits);
                sb.Append('e');
                sb.Append((kk - 1).ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                sb.Append(digits[0]);
                sb.Append('.');
                sb.Append(digits, 1, length - 1);
                sb.Append('e');
                sb.Append((kk - 1).ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        #endregion
    }
}
