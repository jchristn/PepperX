namespace PepperX.Core.Scripting.Libraries
{
    using System;
    using System.Buffers.Binary;
    using System.Globalization;
    using System.Numerics;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Lua;

    /// <summary>
    /// The Lua library <c>bit</c>: operations on 32-bit integers. Results are signed.
    /// </summary>
    internal static class BitLibrary
    {
        #region Private-Members

        // Adding 2^52 + 2^51 moves the integer part of a double to its lowest bits, rounded to the nearest even.
        private const double _Shift = 6755399441055744.0;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Create the library table.
        /// </summary>
        /// <param name="state">Lua state.</param>
        /// <returns>Library table.</returns>
        internal static LuaTable Open(LuaState state)
        {
            LuaTable library = new LuaTable(0, 12, state.Budget);
            LibraryHelper.Add(library, "tobit", static (context, _) => Return(context, GetBits(context, 0)));
            LibraryHelper.Add(library, "bnot", static (context, _) => Return(context, ~GetBits(context, 0)));
            LibraryHelper.Add(library, "bswap", static (context, _) => Return(context, BinaryPrimitives.ReverseEndianness(GetBits(context, 0))));
            LibraryHelper.Add(library, "band", static (context, _) => Combine(context, static (a, b) => a & b));
            LibraryHelper.Add(library, "bor", static (context, _) => Combine(context, static (a, b) => a | b));
            LibraryHelper.Add(library, "bxor", static (context, _) => Combine(context, static (a, b) => a ^ b));
            LibraryHelper.Add(library, "lshift", static (context, _) => Shift(context, static (a, n) => a << n));
            LibraryHelper.Add(library, "rshift", static (context, _) => Shift(context, static (a, n) => a >>> n));
            LibraryHelper.Add(library, "arshift", static (context, _) => Shift(context, static (a, n) => a >> n));
            LibraryHelper.Add(library, "rol", static (context, _) => Shift(context, static (a, n) => (int)BitOperations.RotateLeft((uint)a, n)));
            LibraryHelper.Add(library, "ror", static (context, _) => Shift(context, static (a, n) => (int)BitOperations.RotateRight((uint)a, n)));
            LibraryHelper.Add(library, "tohex", static (context, _) => ToHex(context));
            return library;
        }

        #endregion

        #region Private-Methods

        private static int GetBits(LuaFunctionExecutionContext context, int index)
        {
            return unchecked((int)BitConverter.DoubleToInt64Bits(context.GetArgument<double>(index) + _Shift));
        }

        private static ValueTask<int> Return(LuaFunctionExecutionContext context, int value)
        {
            return new ValueTask<int>(context.Return((double)value));
        }

        private static ValueTask<int> Combine(LuaFunctionExecutionContext context, Func<int, int, int> operation)
        {
            int result = GetBits(context, 0);
            context.State.Budget.Spend(context.ArgumentCount);
            for (int i = 1; i < context.ArgumentCount; i++) result = operation(result, GetBits(context, i));
            return Return(context, result);
        }

        private static ValueTask<int> Shift(LuaFunctionExecutionContext context, Func<int, int, int> operation)
        {
            int value = GetBits(context, 0);
            return Return(context, operation(value, GetBits(context, 1) & 31));
        }

        private static ValueTask<int> ToHex(LuaFunctionExecutionContext context)
        {
            int value = GetBits(context, 0);
            int digits = context.ArgumentCount > 1 ? GetBits(context, 1) : 8;
            string format = digits < 0 ? "X8" : "x8";
            int count = (int)Math.Min(Math.Abs((long)digits), 8);
            string text = value.ToString(format, CultureInfo.InvariantCulture).Substring(8 - count);
            context.State.Budget.ChargeString(text.Length);
            return new ValueTask<int>(context.Return(text));
        }

        #endregion
    }
}
