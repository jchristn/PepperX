namespace PepperX.Core.Scripting.Libraries
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.InteropServices;
    using System.Threading.Tasks;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Internal;

    /// <summary>
    /// The Lua library <c>struct</c>: converts values to and from the layout of C structures.
    /// </summary>
    internal static class StructLibrary
    {
        #region Internal-Methods

        /// <summary>
        /// Create the library table.
        /// </summary>
        /// <param name="state">Lua state.</param>
        /// <returns>Library table.</returns>
        internal static LuaTable Open(LuaState state)
        {
            LuaTable library = new LuaTable(0, 3, state.Budget);
            LibraryHelper.Add(library, "pack", static (context, _) => Pack(context));
            LibraryHelper.Add(library, "unpack", static (context, _) => Unpack(context));
            LibraryHelper.Add(library, "size", static (context, _) => GetSize(context));
            return library;
        }

        #endregion

        #region Private-Methods

        private static ValueTask<int> Pack(LuaFunctionExecutionContext context)
        {
            LuaState state = context.State;
            StructFormatReader format = new StructFormatReader(state, context.GetStringArgument(0));
            using (LibraryBuffer buffer = new LibraryBuffer(state.Budget))
            {
                int argument = 1;
                long total = 0;
                while (format.Read())
                {
                    int padding = format.Padding(total);
                    for (int i = 0; i < padding; i++) buffer.Append('\0');
                    total += padding + format.Size;
                    switch (format.Option)
                    {
                        case 'b':
                        case 'B':
                        case 'h':
                        case 'H':
                        case 'i':
                        case 'I':
                        case 'l':
                        case 'L':
                        case 'T':
                            double number = GetNumber(context, argument++);
                            buffer.AppendInteger(number < 0 ? unchecked((ulong)LuaNumber.ToInt64(number)) : LuaNumber.ToUInt64(number), format.Size, format.BigEndian);
                            break;
                        case 'f':
                            buffer.AppendInteger(unchecked((uint)LibraryHelper.ToSingleBits(GetNumber(context, argument++))), 4, format.BigEndian);
                            break;
                        case 'd':
                            buffer.AppendInteger(unchecked((ulong)LibraryHelper.ToDoubleBits(GetNumber(context, argument++))), 8, format.BigEndian);
                            break;
                        case 'x':
                            buffer.Append('\0');
                            break;
                        case 's':
                            string text = GetString(context, argument++);
                            buffer.Append(text);
                            buffer.Append('\0');
                            total += text.Length + 1L;
                            break;
                        case 'c':
                            string characters = GetString(context, argument++);
                            if (format.Size > characters.Length) LuaRuntimeException.BadArgument(state, argument + 1, "string too short");
                            int count = format.Size == 0 ? characters.Length : format.Size;
                            buffer.Append(characters.AsSpan(0, count));
                            if (format.Size == 0) total += count;
                            break;
                        default:
                            format.Control();
                            break;
                    }
                }
                return new ValueTask<int>(context.Return(buffer.Build()));
            }
        }

        private static ValueTask<int> Unpack(LuaFunctionExecutionContext context)
        {
            LuaState state = context.State;
            string source = context.GetStringArgument(0);
            string data = context.GetStringArgument(1);
            long start = context.HasArgument(2) ? LibraryHelper.GetInt64(context, 2) : 1;
            if (start == 0) LuaRuntimeException.BadArgument(state, 3, "offset must be 1 or greater");

            StructFormatReader format = new StructFormatReader(state, source);
            List<LuaValue> results = new List<LuaValue>();
            // A negative start is an offset beyond every string, as a conversion to an unsigned integer makes it.
            ulong offset = unchecked((ulong)start - 1);
            while (format.Read())
            {
                if (offset > (ulong)data.Length) TooShort(state);
                int position = (int)offset;
                long end = (long)position + format.Padding(position);
                if (end + format.Size > data.Length) TooShort(state);
                position = (int)end;
                if (context.ArgumentCount + results.Count + 2 > LibraryHelper.MaxStackSlots) throw new LuaRuntimeException(state, "stack overflow (too many results)");
                int size = format.Size;
                switch (format.Option)
                {
                    case 'b':
                    case 'h':
                    case 'i':
                    case 'l':
                        Add(state, results, (double)ReadInteger(data.AsSpan(position, size), format.BigEndian, true));
                        break;
                    case 'B':
                    case 'H':
                    case 'I':
                    case 'L':
                    case 'T':
                        Add(state, results, (double)unchecked((ulong)ReadInteger(data.AsSpan(position, size), format.BigEndian, false)));
                        break;
                    case 'f':
                        Add(state, results, LibraryHelper.FromSingleBits(unchecked((int)ReadInteger(data.AsSpan(position, size), format.BigEndian, false))));
                        break;
                    case 'd':
                        Add(state, results, LibraryHelper.FromDoubleBits(ReadInteger(data.AsSpan(position, size), format.BigEndian, false)));
                        break;
                    case 'x':
                        break;
                    case 's':
                        int length = data.AsSpan(position).IndexOf('\0');
                        state.Budget.SpendLength(length < 0 ? data.Length - position : length);
                        if (length < 0) throw new LuaRuntimeException(state, "unfinished string in data");
                        AddString(state, results, data, position, length);
                        size = length + 1;
                        break;
                    case 'c':
                        if (size == 0) size = TakeSize(state, results, data.Length - position);
                        AddString(state, results, data, position, size);
                        break;
                    default:
                        format.Control();
                        break;
                }
                offset = (ulong)position + (ulong)size;
            }
            Add(state, results, (double)unchecked((long)offset + 1));
            return new ValueTask<int>(context.Return(CollectionsMarshal.AsSpan(results)));
        }

        private static ValueTask<int> GetSize(LuaFunctionExecutionContext context)
        {
            LuaState state = context.State;
            StructFormatReader format = new StructFormatReader(state, context.GetStringArgument(0));
            long total = 0;
            while (format.Read())
            {
                total += format.Padding(total) + format.Size;
                if (format.Option == 's') LuaRuntimeException.BadArgument(state, 1, "option 's' has no fixed size");
                if (format.Option == 'c' && format.Size == 0) LuaRuntimeException.BadArgument(state, 1, "option 'c0' has no fixed size");
                // Unlike the other functions, this one ignores unknown letters and digits.
                if (!Char.IsAsciiLetterOrDigit(format.Option)) format.Control();
            }
            return new ValueTask<int>(context.Return((double)total));
        }

        private static double GetNumber(LuaFunctionExecutionContext context, int index)
        {
            if (index >= context.ArgumentCount) LuaRuntimeException.BadArgument(context.State, index + 1, "number expected, got nil");
            return context.GetArgument<double>(index);
        }

        private static string GetString(LuaFunctionExecutionContext context, int index)
        {
            if (index >= context.ArgumentCount) LuaRuntimeException.BadArgument(context.State, index + 1, "string expected, got nil");
            return context.GetStringArgument(index);
        }

        private static long ReadInteger(ReadOnlySpan<char> data, bool bigEndian, bool signed)
        {
            ulong value = 0;
            for (int i = 0; i < data.Length; i++) value = (value << 8) | (byte)data[bigEndian ? i : data.Length - 1 - i];
            if (signed)
            {
                // The shift uses the lowest 6 bits of the count, so that sizes above 8 get the sign that Redis gives them.
                ulong mask = UInt64.MaxValue << ((data.Length * 8) - 1);
                if ((value & mask) != 0) value |= mask;
            }
            return unchecked((long)value);
        }

        private static int TakeSize(LuaState state, List<LuaValue> results, int available)
        {
            if (results.Count == 0 || !results[^1].TryReadDouble(out double number)) throw new LuaRuntimeException(state, "format 'c0' needs a previous size");
            state.Budget.SpendLength(results[^1].TextLength);
            results.RemoveAt(results.Count - 1);
            ulong size = LuaNumber.ToUInt64(number);
            if (size > (ulong)available) TooShort(state);
            return (int)size;
        }

        private static void Add(LuaState state, List<LuaValue> results, LuaValue value)
        {
            state.Budget.Charge(64);
            results.Add(value);
        }

        private static void AddString(LuaState state, List<LuaValue> results, string data, int position, int length)
        {
            state.Budget.ChargeString(length);
            Add(state, results, data.Substring(position, length));
        }

        private static void TooShort(LuaState state)
        {
            LuaRuntimeException.BadArgument(state, 2, "data string too short");
        }

        #endregion
    }
}
