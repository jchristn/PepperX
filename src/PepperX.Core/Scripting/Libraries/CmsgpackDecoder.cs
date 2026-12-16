namespace PepperX.Core.Scripting.Libraries
{
    using System;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// Reads Lua values from MessagePack. Nested tables use a list on the heap, so input cannot exhaust the thread's stack.
    /// Dispose it, also after an error. Not thread safe.
    /// </summary>
    internal sealed class CmsgpackDecoder : IDisposable
    {
        #region Internal-Members

        /// <summary>Offset of the next byte.</summary>
        internal int Position { get; private set; }

        /// <summary>Whether all input is read.</summary>
        internal bool AtEnd => Position >= _Data.Length;

        #endregion

        #region Private-Members

        private const int _FrameSize = 64;

        private readonly LuaState _State;
        private readonly LuaBudget _Budget;
        private readonly string _Data;
        private CmsgpackFrame[] _Frames = Array.Empty<CmsgpackFrame>();
        private int _Depth = 0;
        private long _Held = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">Running Lua state.</param>
        /// <param name="data">Input.</param>
        /// <param name="position">Offset of the first byte to read, at most the length of the input.</param>
        internal CmsgpackDecoder(LuaState state, string data, int position)
        {
            _State = state;
            _Budget = state.Budget;
            _Data = data;
            Position = position;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read one value with everything in it.
        /// </summary>
        /// <param name="slots">Lua stack slots in use. Redis limits the nesting by them.</param>
        /// <returns>Value.</returns>
        /// <exception cref="LuaRuntimeException">The input is incomplete or invalid, or nested too deeply.</exception>
        internal LuaValue Read(int slots)
        {
            _Depth = 0;
            while (true)
            {
                LuaValue value;
                if (ReadItem(slots, out value))
                {
                    // Store the value, and every table that it completes.
                    while (_Depth > 0 && Store(ref _Frames[_Depth - 1], value))
                    {
                        value = _Frames[--_Depth].Table;
                        _State.Stack.Pop();
                    }
                    if (_Depth == 0) return value;
                }
                ref CmsgpackFrame frame = ref _Frames[_Depth - 1];
                slots = frame.Slots + (frame.IsMap && !frame.HasKey ? 1 : 2);
            }
        }

        /// <summary>
        /// Give the working memory back to the budget.
        /// </summary>
        public void Dispose()
        {
            _Budget.Release(_Held);
            _Held = 0;
            _Frames = Array.Empty<CmsgpackFrame>();
        }

        #endregion

        #region Private-Methods

        // False for a table that still needs elements.
        private bool ReadItem(int slots, out LuaValue value)
        {
            _Budget.Spend(1);
            if (slots + 1 > LibraryHelper.MaxStackSlots) throw new LuaRuntimeException(_State, "stack overflow (too many return values at once; use unpack_one or unpack_limit instead.)");
            byte type = (byte)ReadInteger(1);
            value = LuaValue.Nil;
            switch (type)
            {
                case <= 0x7F:
                    value = (double)type;
                    return true;
                case >= 0xE0:
                    value = (double)(sbyte)type;
                    return true;
                case <= 0x8F:
                    return Enter(true, (uint)(type & 0x0F), slots, out value);
                case <= 0x9F:
                    return Enter(false, (uint)(type & 0x0F), slots, out value);
                case <= 0xBF:
                    value = ReadString((uint)(type & 0x1F));
                    return true;
                case 0xC0:
                    return true;
                case 0xC2:
                case 0xC3:
                    value = type == 0xC3;
                    return true;
                case 0xCA:
                    value = LibraryHelper.FromSingleBits((int)ReadInteger(4));
                    return true;
                case 0xCB:
                    value = LibraryHelper.FromDoubleBits(ReadInteger(8));
                    return true;
                case 0xCC:
                case 0xCD:
                case 0xCE:
                    value = (double)ReadInteger(1 << (type - 0xCC));
                    return true;
                case 0xD0:
                    value = (double)(sbyte)ReadInteger(1);
                    return true;
                case 0xD1:
                    value = (double)(short)ReadInteger(2);
                    return true;
                case 0xD2:
                    value = (double)(int)ReadInteger(4);
                    return true;
                case 0xCF:
                case 0xD3:
                    // Redis reads unsigned 64-bit integers as signed ones.
                    value = (double)ReadInteger(8);
                    return true;
                case 0xD9:
                case 0xDA:
                case 0xDB:
                    value = ReadString((uint)ReadInteger(1 << (type - 0xD9)));
                    return true;
                case 0xDC:
                case 0xDD:
                    return Enter(false, (uint)ReadInteger(type == 0xDC ? 2 : 4), slots, out value);
                case 0xDE:
                case 0xDF:
                    return Enter(true, (uint)ReadInteger(type == 0xDE ? 2 : 4), slots, out value);
                default:
                    throw new LuaRuntimeException(_State, "Bad data format in input.");
            }
        }

        private long ReadInteger(int size)
        {
            if (size > _Data.Length - Position) throw MissingBytes();
            long value = 0;
            for (int i = 0; i < size; i++) value = (value << 8) | (byte)_Data[Position++];
            return value;
        }

        private string ReadString(uint length)
        {
            if (length > (uint)(_Data.Length - Position)) throw MissingBytes();
            _Budget.ChargeString(length);
            string text = _Data.Substring(Position, (int)length);
            Position += (int)length;
            return text;
        }

        private bool Enter(bool isMap, uint count, int slots, out LuaValue value)
        {
            if (!isMap && slots + 2 > LibraryHelper.MaxStackSlots) throw new LuaRuntimeException(_State, "stack overflow (in function mp_decode_to_lua_array)");
            LuaTable table = new LuaTable(0, 0, _Budget);
            value = table;
            if (count == 0) return true;

            if (_Depth == _Frames.Length)
            {
                int size = Math.Max(8, _Frames.Length * 2);
                _Budget.Release(_Held);
                _Held = size * (long)_FrameSize;
                _Budget.Hold(_Held);
                Array.Resize(ref _Frames, size);
            }
            _Frames[_Depth++] = new CmsgpackFrame { Table = table, IsMap = isMap, Remaining = count, Slots = slots };
            // On the Lua stack the budget finds the table when it measures the script's memory.
            _State.Stack.Push(table);
            return false;
        }

        // True if the table is complete.
        private bool Store(ref CmsgpackFrame frame, LuaValue value)
        {
            if (!frame.IsMap)
            {
                frame.Index++;
                if (value.Type != LuaValueType.Nil) frame.Table[(double)frame.Index] = value;
                return --frame.Remaining == 0;
            }
            if (!frame.HasKey)
            {
                frame.Key = value;
                frame.HasKey = true;
                if (value.TryReadTable(out _)) _State.Stack.Push(value);
                return false;
            }
            // These errors have no position in Redis, because Lua raises them and not the library.
            if (frame.Key.Type == LuaValueType.Nil) throw new LuaRuntimeException(_State, "table index is nil", 0);
            if (frame.Key.TryReadNumber(out double number) && Double.IsNaN(number)) throw new LuaRuntimeException(_State, "table index is NaN", 0);
            frame.HasKey = false;
            if (frame.Key.TryReadTable(out _)) _State.Stack.Pop();
            if (value.Type != LuaValueType.Nil || frame.Table.ContainsKey(frame.Key)) frame.Table[frame.Key] = value;
            return --frame.Remaining == 0;
        }

        private LuaRuntimeException MissingBytes()
        {
            return new LuaRuntimeException(_State, "Missing bytes in input.");
        }

        #endregion
    }
}
