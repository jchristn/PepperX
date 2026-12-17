namespace PepperX.Core.DataTypes
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// The text Redis stores for a float increment (<c>INCRBYFLOAT</c>, <c>INCREX BYFLOAT</c>, <c>HINCRBYFLOAT</c>):
    /// <c>ld2string</c> in human mode, <c>%.17Lf</c> of an x86-64 80-bit long double with trailing zeros and point
    /// removed. .NET has no long double, so the sum is computed in <see cref="decimal"/> (28 significant digits,
    /// more than the long double's 19) from the operands' texts and rounded to 17 decimal places; values outside
    /// the decimal range fall back to double arithmetic (a documented approximation).
    /// </summary>
    internal static class RedisFloatText
    {
        #region Internal-Methods

        /// <summary>
        /// The text of <paramref name="currentText"/> (or 0 when null) plus <paramref name="delta"/>.
        /// </summary>
        /// <param name="currentText">Current stored text, or null for a missing key.</param>
        /// <param name="current">Current value as a double.</param>
        /// <param name="deltaText">The increment as the client wrote it, or null. A double alone loses digits of long integers.</param>
        /// <param name="delta">Increment.</param>
        /// <returns>Text.</returns>
        internal static byte[] Add(byte[]? currentText, double current, byte[]? deltaText, double delta)
        {
            decimal a;
            decimal b;
            if (ToDecimal(currentText, current, out a) && ToDecimal(deltaText, delta, out b))
            {
                try
                {
                    return FormatDecimal(a + b);
                }
                catch (OverflowException)
                {
                }
            }
            return FormatDouble(current + delta);
        }

        /// <summary>
        /// The text of <paramref name="minuendText"/> minus <paramref name="subtrahendText"/>.
        /// </summary>
        /// <param name="minuendText">Minuend text, or null.</param>
        /// <param name="minuend">Minuend.</param>
        /// <param name="subtrahendText">Subtrahend text, or null for zero (a missing key).</param>
        /// <param name="subtrahend">Subtrahend.</param>
        /// <returns>Text.</returns>
        internal static byte[] Subtract(byte[]? minuendText, double minuend, byte[]? subtrahendText, double subtrahend)
        {
            decimal a;
            decimal b;
            if (ToDecimal(minuendText, minuend, out a) && ToDecimal(subtrahendText, subtrahend, out b))
            {
                try
                {
                    return FormatDecimal(a - b);
                }
                catch (OverflowException)
                {
                }
            }
            return FormatDouble(minuend - subtrahend);
        }

        /// <summary>
        /// The text of one value.
        /// </summary>
        /// <param name="text">Its original text, or null.</param>
        /// <param name="value">Value.</param>
        /// <returns>Text.</returns>
        internal static byte[] Format(byte[]? text, double value)
        {
            decimal d;
            if (ToDecimal(text, value, out d)) return FormatDecimal(d);
            return FormatDouble(value);
        }

        #endregion

        #region Private-Methods

        private static bool ToDecimal(byte[]? text, double value, out decimal result)
        {
            result = 0;
            if (text != null)
            {
                if (text.Length == 0) return true;
                if (Decimal.TryParse(Encoding.ASCII.GetString(text), NumberStyles.Float, CultureInfo.InvariantCulture, out result)) return true;
            }
            if (Double.IsNaN(value) || Double.IsInfinity(value)) return false;
            // The shortest round-trip text of a double is the closest stand-in for the argument the user typed.
            return Decimal.TryParse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
        }

        private static byte[] FormatDecimal(decimal value)
        {
            decimal rounded = Decimal.Round(value, 17, MidpointRounding.ToEven);
            return Strip(rounded.ToString("F17", CultureInfo.InvariantCulture));
        }

        private static byte[] FormatDouble(double value)
        {
            return Strip(value.ToString("F17", CultureInfo.InvariantCulture));
        }

        private static byte[] Strip(string text)
        {
            if (text.IndexOf('.') >= 0)
            {
                text = text.TrimEnd('0');
                if (text.EndsWith(".", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 1);
            }
            if (text == "-0") text = "0";
            return Encoding.ASCII.GetBytes(text);
        }

        #endregion
    }
}
