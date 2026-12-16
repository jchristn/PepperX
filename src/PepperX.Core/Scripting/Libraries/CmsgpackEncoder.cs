namespace PepperX.Core.Scripting.Libraries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Internal;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// Writes Lua values as MessagePack. Not thread safe.
    /// </summary>
    internal sealed class CmsgpackEncoder
    {
        #region Private-Members

        // Tables nested deeper are written as nil. The recursion of this class stops at the same depth.
        private const int _MaxDepth = 16;

        private readonly LuaBudget _Budget;
        private readonly LibraryBuffer _Buffer;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="budget">Budget of the running script.</param>
        /// <param name="buffer">Output.</param>
        internal CmsgpackEncoder(LuaBudget budget, LibraryBuffer buffer)
        {
            _Budget = budget;
            _Buffer = buffer;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Write one value. Functions, threads, and userdata become nil.
        /// </summary>
        /// <param name="value">Value.</param>
        internal void Write(LuaValue value)
        {
            Write(value, 0);
        }

        #endregion

        #region Private-Methods

        private void Write(LuaValue value, int depth)
        {
            _Budget.Spend(1);
            if (value.TryReadString(out string text)) WriteString(text);
            else if (value.TryReadNumber(out double number)) WriteNumber(number);
            else if (value.TryReadBool(out bool flag)) _Buffer.Append(flag ? '\u00C3' : '\u00C2');
            else if (value.TryReadTable(out LuaTable table) && depth < _MaxDepth) WriteTable(table, depth);
            else _Buffer.Append('\u00C0');
        }

        private void WriteString(string text)
        {
            if (text.Length < 32) WriteHead(0xA0 | (uint)text.Length, 0, 0);
            else if (text.Length <= Byte.MaxValue) WriteHead(0xD9, (uint)text.Length, 1);
            else if (text.Length <= UInt16.MaxValue) WriteHead(0xDA, (uint)text.Length, 2);
            else WriteHead(0xDB, (uint)text.Length, 4);
            _Buffer.Append(text);
        }

        private void WriteNumber(double number)
        {
            long integer = LuaNumber.ToInt64(number);
            if ((double)integer == number) WriteInteger(integer);
            else if ((float)number == number) WriteHead(0xCA, unchecked((uint)LibraryHelper.ToSingleBits(number)), 4);
            else WriteHead(0xCB, unchecked((ulong)LibraryHelper.ToDoubleBits(number)), 8);
        }

        private void WriteInteger(long integer)
        {
            ulong bits = unchecked((ulong)integer);
            if (integer >= 0)
            {
                if (integer <= SByte.MaxValue) WriteHead((uint)integer, 0, 0);
                else if (integer <= Byte.MaxValue) WriteHead(0xCC, bits, 1);
                else if (integer <= UInt16.MaxValue) WriteHead(0xCD, bits, 2);
                else if (integer <= UInt32.MaxValue) WriteHead(0xCE, bits, 4);
                else WriteHead(0xCF, bits, 8);
            }
            else
            {
                if (integer >= -32) WriteHead((uint)(integer & 0xFF), 0, 0);
                else if (integer >= SByte.MinValue) WriteHead(0xD0, bits, 1);
                else if (integer >= Int16.MinValue) WriteHead(0xD1, bits, 2);
                else if (integer >= Int32.MinValue) WriteHead(0xD2, bits, 4);
                else WriteHead(0xD3, bits, 8);
            }
        }

        private void WriteTable(LuaTable table, int depth)
        {
            uint count = 0;
            double highest = 0;
            bool isArray = true;
            foreach (KeyValuePair<LuaValue, LuaValue> pair in table)
            {
                _Budget.Spend(1);
                count++;
                if (pair.Key.TryReadNumber(out double key) && key > 0 && Math.Floor(key) == key) highest = Math.Max(highest, key);
                else isArray = false;
            }

            if (isArray && highest == count)
            {
                WriteCount(count, 0x90, 0xDC);
                for (uint i = 1; i <= count; i++) Write(table[(double)i], depth + 1);
                return;
            }

            WriteCount(count, 0x80, 0xDE);
            foreach (KeyValuePair<LuaValue, LuaValue> pair in table)
            {
                Write(pair.Key, depth + 1);
                Write(pair.Value, depth + 1);
            }
        }

        private void WriteCount(uint count, uint small, uint large)
        {
            if (count < 16) WriteHead(small | count, 0, 0);
            else if (count <= UInt16.MaxValue) WriteHead(large, count, 2);
            else WriteHead(large + 1, count, 4);
        }

        private void WriteHead(uint type, ulong value, int size)
        {
            _Buffer.Append((char)type);
            _Buffer.AppendInteger(value, size, true);
        }

        #endregion
    }
}
