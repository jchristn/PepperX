namespace PepperX.Core.Scripting.Libraries
{
    using System;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.Internal;
    using PepperX.Core.Scripting.Lua.Runtime;

    /// <summary>
    /// Reads one Lua value from a JSON text. Nested tables use a list on the heap, so input cannot exhaust the thread's stack.
    /// Dispose it, also after an error. Not thread safe.
    /// </summary>
    internal sealed class CjsonDecoder : IDisposable
    {
        #region Private-Members

        private const int _FrameSize = 24;

        // Names of the tokens in error messages, in the order of CjsonTokenEnum.
        private static readonly string[] _TokenNames = new string[]
        {
            "T_OBJ_BEGIN", "T_OBJ_END", "T_ARR_BEGIN", "T_ARR_END", "T_STRING", "T_NUMBER", "T_BOOLEAN", "T_NULL", "T_COLON", "T_COMMA", "T_END"
        };

        private readonly LuaState _State;
        private readonly LuaBudget _Budget;
        private readonly CjsonOptions _Options;
        private readonly string _Text;
        private readonly int _StackBase;
        private CjsonDecoderFrame[] _Frames = Array.Empty<CjsonDecoderFrame>();
        private int _Depth = 0;
        private int _Slots = 1;
        private long _Held = 0;

        private int _Position = 0;
        private CjsonTokenEnum _Token = CjsonTokenEnum.End;
        private int _TokenPosition = 0;
        private string _TokenText = String.Empty;
        private double _TokenNumber = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="state">Running Lua state.</param>
        /// <param name="options">Options.</param>
        /// <param name="text">JSON text.</param>
        internal CjsonDecoder(LuaState state, CjsonOptions options, string text)
        {
            _State = state;
            _Budget = state.Budget;
            _Options = options;
            _Text = text;
            _StackBase = state.Stack.Count;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the value.
        /// </summary>
        /// <returns>Value. JSON null is <see cref="CjsonLibrary.Null"/>.</returns>
        /// <exception cref="LuaRuntimeException">The text is not valid JSON, or is nested too deeply.</exception>
        internal LuaValue Decode()
        {
            if (_Text.Length >= 2 && (_Text[0] == '\0' || _Text[1] == '\0')) throw new LuaRuntimeException(_State, "JSON parser does not support UTF-16 or UTF-32");
            NextToken();
            while (true)
            {
                LuaValue value;
                if (!ReadValue(out value)) continue;

                // Store the value, and every table that it completes.
                while (_Depth > 0 && Store(ref _Frames[_Depth - 1], value))
                {
                    ref CjsonDecoderFrame frame = ref _Frames[--_Depth];
                    _State.Stack.Pop();
                    _Slots -= frame.Key == null ? 1 : 2;
                    value = frame.Table;
                }
                if (_Depth > 0) continue;

                NextToken();
                if (_Token != CjsonTokenEnum.End) throw Unexpected("the end");
                return value;
            }
        }

        /// <summary>
        /// Give the working memory back to the budget, and the Lua stack its former height.
        /// </summary>
        public void Dispose()
        {
            _State.Stack.PopUntil(_StackBase);
            _Budget.Release(_Held);
            _Held = 0;
            _Frames = Array.Empty<CjsonDecoderFrame>();
        }

        #endregion

        #region Private-Methods

        // Reads the value that starts at the current token. False after the start of a table with content: the current
        // token is then the first one of its first value.
        private bool ReadValue(out LuaValue value)
        {
            switch (_Token)
            {
                case CjsonTokenEnum.String:
                    value = _TokenText;
                    return true;
                case CjsonTokenEnum.Number:
                    value = _TokenNumber;
                    return true;
                case CjsonTokenEnum.Boolean:
                    value = _Text[_TokenPosition] == 't';
                    return true;
                case CjsonTokenEnum.Null:
                    value = CjsonLibrary.Null;
                    return true;
                case CjsonTokenEnum.ArrayBegin:
                    CheckNesting(2);
                    LuaTable array = new LuaTable(0, 0, _Budget);
                    if (_Options.DecodeArrayWithMetatable) array.Metatable = CreateArrayMetatable();
                    value = array;
                    NextToken();
                    if (_Token == CjsonTokenEnum.ArrayEnd) return true;
                    Enter(array, null);
                    return false;
                case CjsonTokenEnum.ObjectBegin:
                    CheckNesting(3);
                    LuaTable table = new LuaTable(0, 0, _Budget);
                    value = table;
                    NextToken();
                    if (_Token == CjsonTokenEnum.ObjectEnd) return true;
                    Enter(table, ReadKey());
                    return false;
                default:
                    throw Unexpected("value");
            }
        }

        // True if the value was the last one of the table. Otherwise the current token is the first one of the next value.
        private bool Store(ref CjsonDecoderFrame frame, LuaValue value)
        {
            bool isArray = frame.Key == null;
            if (frame.Key == null) frame.Table[(double)(++frame.Index)] = value;
            else frame.Table[frame.Key] = value;

            NextToken();
            if (_Token == (isArray ? CjsonTokenEnum.ArrayEnd : CjsonTokenEnum.ObjectEnd)) return true;
            if (_Token != CjsonTokenEnum.Comma) throw Unexpected(isArray ? "comma or array end" : "comma or object end");
            NextToken();
            if (!isArray) frame.Key = ReadKey();
            return false;
        }

        private string ReadKey()
        {
            if (_Token != CjsonTokenEnum.String) throw Unexpected("object key string");
            string key = _TokenText;
            NextToken();
            if (_Token != CjsonTokenEnum.Colon) throw Unexpected("colon");
            NextToken();
            return key;
        }

        private void CheckNesting(int slots)
        {
            if (_Depth >= _Options.DecodeMaxDepth || _Slots + slots > LibraryHelper.MaxStackSlots)
                throw new LuaRuntimeException(_State, "Found too many nested data structures (" + (_Depth + 1) + ") at character " + (_TokenPosition + 1));
        }

        private void Enter(LuaTable table, string? key)
        {
            if (_Depth == _Frames.Length)
            {
                int size = Math.Max(8, _Frames.Length * 2);
                _Budget.Release(_Held);
                _Held = size * (long)_FrameSize;
                _Budget.Hold(_Held);
                Array.Resize(ref _Frames, size);
            }
            _Frames[_Depth++] = new CjsonDecoderFrame { Table = table, Key = key };
            // On the Lua stack the budget finds the table when it measures the script's memory.
            _State.Stack.Push(table);
            _Slots += key == null ? 1 : 2;
        }

        // Every array gets a metatable of its own, which a script can see by comparing them.
        private LuaTable CreateArrayMetatable()
        {
            if (_Slots + 3 > LibraryHelper.MaxStackSlots) throw new LuaRuntimeException(_State, "max lua stack reached");
            LuaTable metatable = new LuaTable(0, 1, _Budget);
            metatable[CjsonLibrary.ArrayMarker] = true;
            metatable.Freeze();
            return metatable;
        }

        private void NextToken()
        {
            int start = _Position;
            while (_Position < _Text.Length && _Text[_Position] is ' ' or '\t' or '\r' or '\n') _Position++;
            _Budget.Spend(1);
            _Budget.SpendLength(_Position - start);
            _TokenPosition = _Position;
            if (_Position == _Text.Length || _Text[_Position] == '\0')
            {
                _Token = CjsonTokenEnum.End;
                return;
            }
            switch (_Text[_Position])
            {
                case '{':
                    Punctuation(CjsonTokenEnum.ObjectBegin);
                    break;
                case '}':
                    Punctuation(CjsonTokenEnum.ObjectEnd);
                    break;
                case '[':
                    Punctuation(CjsonTokenEnum.ArrayBegin);
                    break;
                case ']':
                    Punctuation(CjsonTokenEnum.ArrayEnd);
                    break;
                case ':':
                    Punctuation(CjsonTokenEnum.Colon);
                    break;
                case ',':
                    Punctuation(CjsonTokenEnum.Comma);
                    break;
                case '"':
                    ReadString();
                    break;
                case '-':
                case >= '0' and <= '9':
                    if (_Options.DecodeInvalidNumbers || IsValidNumber()) ReadNumber();
                    else Fail("invalid number", _Position);
                    break;
                case '+' when _Options.DecodeInvalidNumbers:
                    ReadNumber();
                    break;
                default:
                    if (Word("true") || Word("false")) _Token = CjsonTokenEnum.Boolean;
                    else if (Word("null")) _Token = CjsonTokenEnum.Null;
                    else if (_Options.DecodeInvalidNumbers && _Text[_Position] is 'n' or 'N' or 'i' or 'I' && MeasureNumber() > 0) ReadNumber();
                    else Fail("invalid token", _Position);
                    break;
            }
        }

        private void Punctuation(CjsonTokenEnum token)
        {
            _Token = token;
            _Position++;
        }

        private bool Word(string word)
        {
            if (String.CompareOrdinal(_Text, _Position, word, 0, word.Length) != 0) return false;
            _Position += word.Length;
            return true;
        }

        private void Fail(string problem, int position)
        {
            _Token = CjsonTokenEnum.Error;
            _TokenText = problem;
            _TokenPosition = position;
        }

        private LuaRuntimeException Unexpected(string expected)
        {
            string found = _Token == CjsonTokenEnum.Error ? _TokenText : _TokenNames[(int)_Token];
            return new LuaRuntimeException(_State, "Expected " + expected + " but found " + found + " at character " + (_TokenPosition + 1));
        }

        private void ReadString()
        {
            int start = _Position + 1;
            int end = _Text.AsSpan(start).IndexOfAny('"', '\\', '\0');
            end = end < 0 ? _Text.Length : start + end;
            _Budget.SpendLength(end - start);
            if (end < _Text.Length && _Text[end] == '"')
            {
                _Budget.ChargeString(end - start);
                _TokenText = _Text.Substring(start, end - start);
                _Token = CjsonTokenEnum.String;
                _Position = end + 1;
                return;
            }

            using (LibraryBuffer buffer = new LibraryBuffer(_Budget))
            {
                _Position = start;
                while (true)
                {
                    _Budget.Spend(1);
                    buffer.Append(_Text.AsSpan(_Position, end - _Position));
                    _Position = end;
                    if (_Position == _Text.Length || _Text[_Position] == '\0')
                    {
                        Fail("unexpected end of string", _Position);
                        return;
                    }
                    if (_Text[_Position] == '"') break;
                    if (!ReadEscape(buffer)) return;
                    end = _Text.AsSpan(_Position).IndexOfAny('"', '\\', '\0');
                    end = end < 0 ? _Text.Length : _Position + end;
                }
                _Position++;
                _TokenText = buffer.Build();
                _Token = CjsonTokenEnum.String;
            }
        }

        private bool ReadEscape(LibraryBuffer buffer)
        {
            char escape = _Position + 1 < _Text.Length ? _Text[_Position + 1] : '\0';
            switch (escape)
            {
                case '"':
                case '\\':
                case '/':
                    buffer.Append(escape);
                    break;
                case 'b':
                    buffer.Append('\b');
                    break;
                case 'f':
                    buffer.Append('\f');
                    break;
                case 'n':
                    buffer.Append('\n');
                    break;
                case 'r':
                    buffer.Append('\r');
                    break;
                case 't':
                    buffer.Append('\t');
                    break;
                case 'u':
                    return ReadUnicodeEscape(buffer);
                default:
                    Fail("invalid escape code", _Position);
                    return false;
            }
            _Position += 2;
            return true;
        }

        private bool ReadUnicodeEscape(LibraryBuffer buffer)
        {
            int start = _Position;
            int value = ReadCodeUnit(start);
            int length = 6;
            if (value >= 0xD800 && value <= 0xDFFF)
            {
                int low = value < 0xDC00 ? ReadCodeUnit(start + 6) : -1;
                value = low >= 0xDC00 && low <= 0xDFFF ? 0x10000 + ((value - 0xD800) << 10) + (low - 0xDC00) : -1;
                length = 12;
            }
            if (value < 0)
            {
                Fail("invalid unicode escape code", start);
                return false;
            }

            if (value < 0x80)
            {
                buffer.Append((char)value);
            }
            else if (value < 0x800)
            {
                buffer.Append((char)(0xC0 | (value >> 6)));
                buffer.Append((char)(0x80 | (value & 0x3F)));
            }
            else if (value < 0x10000)
            {
                buffer.Append((char)(0xE0 | (value >> 12)));
                buffer.Append((char)(0x80 | ((value >> 6) & 0x3F)));
                buffer.Append((char)(0x80 | (value & 0x3F)));
            }
            else
            {
                buffer.Append((char)(0xF0 | (value >> 18)));
                buffer.Append((char)(0x80 | ((value >> 12) & 0x3F)));
                buffer.Append((char)(0x80 | ((value >> 6) & 0x3F)));
                buffer.Append((char)(0x80 | (value & 0x3F)));
            }
            _Position = start + length;
            return true;
        }

        // The value of \uXXXX at a position, or -1.
        private int ReadCodeUnit(int position)
        {
            if (position + 6 > _Text.Length || _Text[position] != '\\' || _Text[position + 1] != 'u') return -1;
            int value = 0;
            for (int i = position + 2; i < position + 6; i++)
            {
                if (!Char.IsAsciiHexDigit(_Text[i])) return -1;
                value = (value << 4) | Convert.ToInt32(_Text[i].ToString(), 16);
            }
            return value;
        }

        // Checks only what Redis checks if invalid numbers are off: no leading zero, hexadecimal digits, nan, or infinity.
        private bool IsValidNumber()
        {
            int position = _Text[_Position] == '-' ? _Position + 1 : _Position;
            char first = CharacterAt(position);
            if (first == '0') return !Char.IsAsciiDigit(CharacterAt(position + 1)) && CharacterAt(position + 1) is not ('x' or 'X');
            return first is not ('n' or 'N' or 'i' or 'I');
        }

        private void ReadNumber()
        {
            int length = MeasureNumber();
            _Budget.SpendLength(length);
            ReadOnlySpan<char> text = _Text.AsSpan(_Position, length);
            int bracket = text.IndexOf('(');
            if (bracket >= 0) text = text.Slice(0, bracket);
            if (length == 0 || !LuaNumber.TryParse(text, out _TokenNumber))
            {
                Fail("invalid number", _Position);
                return;
            }
            _Token = CjsonTokenEnum.Number;
            _Position += length;
        }

        // The number of characters at the current position that C's strtod reads, or 0.
        private int MeasureNumber()
        {
            int position = _Position;
            if (CharacterAt(position) is '+' or '-') position++;
            if (StartsWith(position, "infinity")) return position + 8 - _Position;
            if (StartsWith(position, "inf")) return position + 3 - _Position;
            if (StartsWith(position, "nan"))
            {
                position += 3;
                int end = position + 1;
                if (CharacterAt(position) != '(') return position - _Position;
                while (Char.IsAsciiLetterOrDigit(CharacterAt(end)) || CharacterAt(end) == '_') end++;
                _Budget.SpendLength(end - position);
                return (CharacterAt(end) == ')' ? end + 1 : position) - _Position;
            }
            if (CharacterAt(position) == '0' && CharacterAt(position + 1) is 'x' or 'X')
            {
                int length = MeasureDigits(position + 2, true);
                if (length > 0) return position + 2 + length - _Position;
            }
            int digits = MeasureDigits(position, false);
            return digits == 0 ? 0 : position + digits - _Position;
        }

        // The length of digits with at most one point and an exponent, or 0.
        private int MeasureDigits(int start, bool hexadecimal)
        {
            int position = start;
            int digits = 0;
            bool point = false;
            while (true)
            {
                char value = CharacterAt(position);
                if (hexadecimal ? Char.IsAsciiHexDigit(value) : Char.IsAsciiDigit(value)) digits++;
                else if (value == '.' && !point) point = true;
                else break;
                position++;
            }
            if (digits == 0) return 0;

            char exponent = CharacterAt(position);
            if (hexadecimal ? exponent is 'p' or 'P' : exponent is 'e' or 'E')
            {
                int end = position + 1;
                if (CharacterAt(end) is '+' or '-') end++;
                if (Char.IsAsciiDigit(CharacterAt(end)))
                {
                    while (Char.IsAsciiDigit(CharacterAt(end))) end++;
                    position = end;
                }
            }
            return position - start;
        }

        private char CharacterAt(int position)
        {
            return position < _Text.Length ? _Text[position] : '\0';
        }

        private bool StartsWith(int position, string word)
        {
            return String.Compare(_Text, position, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        #endregion
    }
}
