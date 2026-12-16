namespace PepperX.Core.Scripting.Libraries
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Internal;

    /// <summary>
    /// Parts that the Redis libraries share.
    /// </summary>
    internal static class LibraryHelper
    {
        #region Internal-Members

        /// <summary>Stack slots that Lua 5.1 gives to a library function. Redis's nesting and result limits follow from it.</summary>
        internal const int MaxStackSlots = 8000;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add a function to a library table.
        /// </summary>
        /// <param name="library">Library table.</param>
        /// <param name="name">Name in the table.</param>
        /// <param name="function">Function.</param>
        internal static void Add(LuaTable library, string name, Func<LuaFunctionExecutionContext, CancellationToken, ValueTask<int>> function)
        {
            library[name] = new LuaFunction(name, function);
        }

        /// <summary>
        /// Name of a value's type in error messages.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Type name, such as <c>table</c>.</returns>
        internal static string TypeName(LuaValue value)
        {
            return LuaValue.ToString(value.Type);
        }

        /// <summary>
        /// Read a number argument as a 64-bit integer, truncated as x86-64 does it.
        /// </summary>
        /// <param name="context">Call.</param>
        /// <param name="index">Index of the argument, from 0.</param>
        /// <returns>Integer. Values out of range and NaN give the lowest one.</returns>
        internal static long GetInt64(LuaFunctionExecutionContext context, int index)
        {
            return LuaNumber.ToInt64(context.GetArgument<double>(index));
        }

        /// <summary>
        /// The bits of a number as x86-64 holds them. The sign of a NaN differs between processors.
        /// </summary>
        /// <param name="value">Number.</param>
        /// <returns>IEEE 754 bits.</returns>
        internal static long ToDoubleBits(double value)
        {
            long bits = BitConverter.DoubleToInt64Bits(value);
            if (Double.IsNaN(value)) bits = LuaNumber.IsNegativeNaN(value) ? bits | Int64.MinValue : bits & Int64.MaxValue;
            return bits;
        }

        /// <summary>
        /// The number for bits written on x86-64. Opposite of <see cref="ToDoubleBits"/>.
        /// </summary>
        /// <param name="bits">IEEE 754 bits.</param>
        /// <returns>Number.</returns>
        internal static double FromDoubleBits(long bits)
        {
            double value = BitConverter.Int64BitsToDouble(bits);
            return Double.IsNaN(value) && LuaNumber.IsNegativeNaN(value) != (bits < 0) ? BitConverter.Int64BitsToDouble(bits ^ Int64.MinValue) : value;
        }

        /// <summary>
        /// The single-precision bits of a number as x86-64 holds them.
        /// </summary>
        /// <param name="value">Number.</param>
        /// <returns>IEEE 754 bits.</returns>
        internal static int ToSingleBits(double value)
        {
            return BitConverter.SingleToInt32Bits((float)BitConverter.Int64BitsToDouble(ToDoubleBits(value)));
        }

        /// <summary>
        /// The number for single-precision bits written on x86-64.
        /// </summary>
        /// <param name="bits">IEEE 754 bits.</param>
        /// <returns>Number.</returns>
        internal static double FromSingleBits(int bits)
        {
            return FromDoubleBits(BitConverter.DoubleToInt64Bits(BitConverter.Int32BitsToSingle(bits)));
        }

        #endregion
    }
}
