namespace PepperX.Core.Scripting.Libraries
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// Writes one Lua value as JSON. Nested tables use a list on the heap, so a script cannot exhaust the thread's stack.
    /// Dispose it, also after an error. Not thread safe.
    /// </summary>
    internal sealed class CjsonEncoder : IDisposable
    {
        #region Internal-Members

        /// <summary>After <see cref="Run"/> has returned false: the metatable in which to look up <see cref="CjsonLibrary.ArrayMarker"/>.</summary>
        internal LuaTable PendingMetatable { get; private set; } = null!;

        #endregion

        #region Private-Members

        private const int _FrameSize = 56;
        private const string _HexDigits = "0123456789abcdef";

        private readonly LuaState _State;
        private readonly LuaBudget _Budget;
        private readonly CjsonOptions _Options;
        private readonly LibraryBuffer _Buffer;
        private CjsonEncoderFrame[] _Frames = Array.Empty<CjsonEncoderFrame>();
        private int _Depth = 0;
        private int _Slots = 1;
        private long _Held = 0;
        private LuaValue _Value;
        private bool _HasValue = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">Running Lua state.</param>
        /// <param name="options">Options.</param>
        /// <param name="value">Value to write.</param>
        internal CjsonEncoder(LuaState state, CjsonOptions options, LuaValue value)
        {
            _State = state;
            _Budget = state.Budget;
            _Options = options;
            _Buffer = new LibraryBuffer(state.Budget);
            _Value = value;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Write until the value is complete or a metatable needs a lookup that can call the script.
        /// </summary>
        /// <returns>True when the value is complete. False if the caller has to look up the marker in <see cref="PendingMetatable"/> and call <see cref="Resume"/>.</returns>
        /// <exception cref="LuaRuntimeException">The value cannot be written as JSON.</exception>
        internal bool Run()
        {
            while (true)
            {
                if (_HasValue)
                {
                    _HasValue = false;
                    if (!WriteValue(_Value)) return false;
                }
                if (_Depth == 0) return true;
                _Budget.Spend(1);
                ref CjsonEncoderFrame frame = ref _Frames[_Depth - 1];
                if (frame.IsArray) NextElement(ref frame);
                else NextField(ref frame);
            }
        }

        /// <summary>
        /// Continue after a lookup.
        /// </summary>
        /// <param name="isArray">Whether the marker is set.</param>
        internal void Resume(bool isArray)
        {
            EnterTable(_Value.Read<LuaTable>(), isArray);
        }

        /// <summary>
        /// The JSON text.
        /// </summary>
        /// <returns>Byte string.</returns>
        internal string Build()
        {
            return _Buffer.Build();
        }

        /// <summary>
        /// Give the working memory back to the budget.
        /// </summary>
        public void Dispose()
        {
            _Buffer.Dispose();
            _Budget.Release(_Held);
            _Held = 0;
            _Frames = Array.Empty<CjsonEncoderFrame>();
        }

        #endregion

        #region Private-Methods

        private void NextElement(ref CjsonEncoderFrame frame)
        {
            if (frame.Index >= frame.Length)
            {
                _Buffer.Append(']');
                _Slots -= 1;
                _Depth--;
                return;
            }
            if (frame.Index > 0) _Buffer.Append(',');
            frame.Index++;
            _Value = frame.Table[(double)frame.Index];
            _HasValue = true;
        }

        private void NextField(ref CjsonEncoderFrame frame)
        {
            LuaNextStatus status = frame.Table.TryGetNextStatus(frame.Key, out KeyValuePair<LuaValue, LuaValue> pair);
            if (status == LuaNextStatus.InvalidKey) throw new LuaRuntimeException(_State, "invalid key to 'next'");
            if (status != LuaNextStatus.Found)
            {
                _Buffer.Append('}');
                _Slots -= 2;
                _Depth--;
                return;
            }
            if (frame.Index++ > 0) _Buffer.Append(',');
            frame.Key = pair.Key;
            if (pair.Key.TryReadString(out string text))
            {
                WriteString(text);
            }
            else if (pair.Key.TryReadNumber(out double number))
            {
                _Buffer.Append('"');
                WriteNumber(number);
                _Buffer.Append('"');
            }
            else
            {
                throw Unsupported(pair.Key, "table key must be a number or string");
            }
            _Buffer.Append(':');
            _Value = pair.Value;
            _HasValue = true;
        }

        private bool WriteValue(LuaValue value)
        {
            switch (value.Type)
            {
                case LuaValueType.Nil:
                    _Buffer.Append("null");
                    return true;
                case LuaValueType.Boolean:
                    _Buffer.Append(value.ToBoolean() ? "true" : "false");
                    return true;
                case LuaValueType.Number:
                    WriteNumber(value.Read<double>());
                    return true;
                case LuaValueType.String:
                    WriteString(value.Read<string>());
                    return true;
                case LuaValueType.Table:
                    return WriteTable(value.Read<LuaTable>());
                default:
                    if (value != CjsonLibrary.Null) throw Unsupported(value, "type not supported");
                    _Buffer.Append("null");
                    return true;
            }
        }

        private bool WriteTable(LuaTable table)
        {
            if (_Depth >= _Options.EncodeMaxDepth || _Slots + 3 > LibraryHelper.MaxStackSlots) throw new LuaRuntimeException(_State, "Cannot serialise, excessive nesting (" + (_Depth + 1) + ")");
            LuaTable? metatable = table.Metatable;
            bool isArray = false;
            if (metatable != null && metatable.TryGetValue(CjsonLibrary.ArrayMarker, out LuaValue marker))
            {
                isArray = marker.ToBoolean();
            }
            else if (metatable?.Metatable != null)
            {
                PendingMetatable = metatable;
                return false;
            }
            EnterTable(table, isArray);
            return true;
        }

        private void EnterTable(LuaTable table, bool isArray)
        {
            int length = isArray ? table.ArrayLength : MeasureArray(table);
            isArray |= length > 0;
            if (_Depth == _Frames.Length)
            {
                int size = Math.Max(8, _Frames.Length * 2);
                _Budget.Release(_Held);
                _Held = size * (long)_FrameSize;
                _Budget.Hold(_Held);
                Array.Resize(ref _Frames, size);
            }
            _Frames[_Depth++] = new CjsonEncoderFrame { Table = table, IsArray = isArray, Length = length };
            _Slots += isArray ? 1 : 2;
            _Buffer.Append(isArray ? '[' : '{');
        }

        // The length of a table that can be written as an array, else 0.
        private int MeasureArray(LuaTable table)
        {
            int count = 0;
            int highest = 0;
            bool outOfRange = false;
            foreach (KeyValuePair<LuaValue, LuaValue> pair in table)
            {
                _Budget.Spend(1);
                if (!pair.Key.TryReadNumber(out double key) || key < 1 || Math.Floor(key) != key) return 0;
                // On x86-64 an index that does not fit in 32 bits becomes negative, which makes the table an object.
                if (key > Int32.MaxValue) outOfRange = true;
                else highest = Math.Max(highest, (int)key);
                count++;
            }
            if (outOfRange) return 0;

            // The product wraps around, as it does in Redis.
            if (_Options.SparseRatio > 0 && highest > unchecked(count * _Options.SparseRatio) && highest > _Options.SparseSafe)
            {
                if (!_Options.ConvertSparseArrays) throw new LuaRuntimeException(_State, "Cannot serialise table: excessively sparse array");
                return 0;
            }
            return highest;
        }

        private void WriteNumber(double number)
        {
            if (!Double.IsFinite(number))
            {
                if (_Options.EncodeInvalidNumbers == CjsonInvalidNumbersEnum.Off) throw new LuaRuntimeException(_State, "Cannot serialise number: must not be NaN or Inf");
                _Buffer.Append(_Options.EncodeInvalidNumbers == CjsonInvalidNumbersEnum.Null ? "null" : Double.IsNaN(number) ? "nan" : number > 0 ? "inf" : "-inf");
                return;
            }
            Span<char> format = stackalloc char[3];
            format[0] = 'g';
            _Options.NumberPrecision.TryFormat(format.Slice(1), out int digits, default, CultureInfo.InvariantCulture);
            Span<char> text = stackalloc char[32];
            number.TryFormat(text, out int written, format.Slice(0, digits + 1), CultureInfo.InvariantCulture);
            _Buffer.Append(text.Slice(0, written));
        }

        private void WriteString(string text)
        {
            _Budget.SpendLength(text.Length);
            _Buffer.Append('"');
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char value = text[i];
                if (value >= ' ' && value != '"' && value != '\\' && value != '/' && value != '\u007F') continue;
                _Buffer.Append(text.AsSpan(start, i - start));
                start = i + 1;
                _Budget.Spend(1);
                WriteEscape(value);
            }
            _Buffer.Append(text.AsSpan(start));
            _Buffer.Append('"');
        }

        private void WriteEscape(char value)
        {
            _Buffer.Append('\\');
            switch (value)
            {
                case '\b':
                    _Buffer.Append('b');
                    break;
                case '\t':
                    _Buffer.Append('t');
                    break;
                case '\n':
                    _Buffer.Append('n');
                    break;
                case '\f':
                    _Buffer.Append('f');
                    break;
                case '\r':
                    _Buffer.Append('r');
                    break;
                case '"':
                case '\\':
                case '/':
                    _Buffer.Append(value);
                    break;
                default:
                    _Buffer.Append("u00");
                    _Buffer.Append(_HexDigits[value >> 4]);
                    _Buffer.Append(_HexDigits[value & 15]);
                    break;
            }
        }

        private LuaRuntimeException Unsupported(LuaValue value, string reason)
        {
            return new LuaRuntimeException(_State, "Cannot serialise " + LibraryHelper.TypeName(value) + ": " + reason);
        }

        #endregion
    }
}
