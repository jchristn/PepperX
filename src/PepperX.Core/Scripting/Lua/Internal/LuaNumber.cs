// Part of PepperX, not of Lua-CSharp.
using System;
using System.Globalization;

namespace PepperX.Core.Scripting.Lua.Internal;

/// <summary>Number conversions with the results of Lua 5.1 in C on x86-64, whatever processor PepperX runs on.</summary>
static class LuaNumber
{
    // Read at run time: the compiler would otherwise fold the division.
    static double zero = 0;
    static readonly double NaN = zero / zero;
    static readonly bool GeneratedNaNIsNegative = double.IsNegative(NaN);

    /// <summary>
    /// The sign that a NaN has on x86-64, where an invalid operation gives a negative one. Other processors give a
    /// positive one, and negation changes it on all of them.
    /// </summary>
    public static bool IsNegativeNaN(double value) => double.IsNegative(value) == GeneratedNaNIsNegative;

    /// <summary>The absolute value. A NaN becomes a positive one.</summary>
    public static double Abs(double value) => double.IsNaN(value) ? -NaN : Math.Abs(value);

    /// <summary>A power, with the sign that C gives a NaN: the base's, unless an odd exponent makes a negative one positive.</summary>
    public static double Pow(double x, double y)
    {
        var result = Math.Pow(x, y);
        if (!double.IsNaN(result))
            return result;
        if (double.IsNaN(x))
            return IsNegativeNaN(x) && Math.Abs(y % 2) == 1 ? -x : x;
        return double.IsNaN(y) ? y : NaN;
    }

    /// <summary>The result of a function that gives a positive NaN for a number outside its domain, and keeps a NaN.</summary>
    public static double OfDomain(double argument, double result) =>
        !double.IsNaN(result) ? result : double.IsNaN(argument) ? argument : -NaN;

    /// <summary>Truncates to a signed 64-bit integer. Values that do not fit, and NaN, give the lowest integer.</summary>
    public static long ToInt64(double value) =>
        value >= -9223372036854775808d && value < 9223372036854775808d ? (long)value : long.MinValue;

    /// <summary>Truncates to an unsigned 64-bit integer. Negative values wrap around.</summary>
    public static ulong ToUInt64(double value)
    {
        if (value >= 9223372036854775808d)
            return value < 18446744073709551616d ? (ulong)value : 0;
        return unchecked((ulong)ToInt64(value));
    }

    /// <summary>The low 32 bits of <see cref="ToInt64"/>, as C's conversion to int gives them.</summary>
    public static int ToInt32(double value) => unchecked((int)ToInt64(value));

    /// <summary>Reads a number as C's strtod does, and accepts white space around it. A NUL ends the text.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, out double result)
    {
        result = 0;
        var end = text.IndexOf('\0');
        if (end >= 0)
            text = text[..end];
        text = text.Trim(" \f\n\r\t\v");
        if (text.IsEmpty)
            return false;
        var negative = text[0] == '-';
        if (text[0] is '+' or '-')
            text = text[1..];
        if (text.IsEmpty)
            return false;

        if (text[0] is '0' && text.Length > 1 && text[1] is 'x' or 'X')
        {
            if (text.Length == 2)
                return false;
            try
            {
                result = HexConverter.ToDouble(text);
            }
            catch (FormatException)
            {
                return false;
            }
        }
        else if (text[0] is >= '0' and <= '9' or '.')
        {
            if (!double.TryParse(
                    text,
                    NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                    CultureInfo.InvariantCulture,
                    out result
                ))
                return false;
        }
        else if (text.Equals("inf", StringComparison.OrdinalIgnoreCase)
            || text.Equals("infinity", StringComparison.OrdinalIgnoreCase))
        {
            result = double.PositiveInfinity;
        }
        else if (text.Equals("nan", StringComparison.OrdinalIgnoreCase))
        {
            result = -NaN;
        }
        else
        {
            return false;
        }
        if (negative)
            result = -result;
        return true;
    }

    /// <summary>Reads an integer as C's strtoul does. Too large gives the largest value, and a sign wraps around.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, int radix, out double result)
    {
        result = 0;
        var end = text.IndexOf('\0');
        if (end >= 0)
            text = text[..end];
        text = text.Trim(" \f\n\r\t\v");
        var negative = !text.IsEmpty && text[0] == '-';
        if (!text.IsEmpty && text[0] is '+' or '-')
            text = text[1..];
        if (radix == 16 && text.Length > 2 && text[0] == '0' && text[1] is 'x' or 'X')
            text = text[2..];
        if (text.IsEmpty)
            return false;

        ulong value = 0;
        var overflow = false;
        foreach (var c in text)
        {
            var digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'A' and <= 'Z' => c - 'A' + 10,
                >= 'a' and <= 'z' => c - 'a' + 10,
                _ => 36,
            };
            if (digit >= radix)
                return false;
            var next = (UInt128)value * (uint)radix + (uint)digit;
            overflow |= next > ulong.MaxValue;
            value = (ulong)next;
        }
        result = overflow ? ulong.MaxValue : negative ? unchecked(0 - value) : value;
        return true;
    }
}
