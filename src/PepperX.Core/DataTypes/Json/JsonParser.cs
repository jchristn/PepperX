namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// A JSON parser that reproduces serde_json 1.0.146 as RedisJSON uses it: the same accepted texts, the same
    /// number conversion (integers to signed or unsigned 64-bit, other numbers through serde_json's fast,
    /// not always correctly rounded significand-times-power-of-ten path), the same depth limit (128), duplicate
    /// object keys keeping the first position with the last value, and the same error messages and positions
    /// (for example <c>trailing comma at line 1 column 4</c>). Columns count bytes.
    /// </summary>
    public static class JsonParser
    {
        #region Public-Members

        /// <summary>
        /// serde_json's default recursion limit.
        /// </summary>
        public const int MaxNesting = 128;

        #endregion

        #region Private-Members

        private static readonly double[] _Pow10 = BuildPow10();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse UTF-8 JSON text.
        /// </summary>
        /// <param name="utf8">Text.</param>
        /// <param name="floatType">Optional <c>FPHA</c> float type for numeric arrays.</param>
        /// <param name="limitDepth">Apply the 128-level limit.</param>
        /// <returns>Root node.</returns>
        /// <exception cref="JsonParseException">Invalid text, with serde_json's message.</exception>
        public static JsonValue Parse(ReadOnlySpan<byte> utf8, JsonFloatTypeEnum? floatType = null, bool limitDepth = true)
        {
            Reader r = new Reader(utf8.ToArray(), floatType, limitDepth, false);
            JsonValue value = r.ParseValue();
            r.End();
            return value;
        }

        /// <summary>
        /// Parse stored text with correctly rounded doubles (the shortest round-trip text the formatter writes reads
        /// back as the same double, which serde_json's default parsing does not guarantee) and no nesting limit.
        /// </summary>
        /// <param name="utf8">Text.</param>
        /// <returns>Root node.</returns>
        /// <exception cref="JsonParseException">Invalid text.</exception>
        internal static JsonValue ParseExact(ReadOnlySpan<byte> utf8)
        {
            Reader r = new Reader(utf8.ToArray(), null, false, true);
            JsonValue value = r.ParseValue();
            r.End();
            return value;
        }

        /// <summary>
        /// Parse JSON text.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="floatType">Optional <c>FPHA</c> float type for numeric arrays.</param>
        /// <returns>Root node.</returns>
        /// <exception cref="JsonParseException">Invalid text, with serde_json's message.</exception>
        public static JsonValue Parse(string text, JsonFloatTypeEnum? floatType = null)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            return Parse(Encoding.UTF8.GetBytes(text), floatType);
        }

        /// <summary>
        /// Try to parse; null with the message on failure.
        /// </summary>
        /// <param name="utf8">Text.</param>
        /// <param name="error">serde_json message on failure.</param>
        /// <returns>Root node or null.</returns>
        public static JsonValue? TryParse(ReadOnlySpan<byte> utf8, out string? error)
        {
            try
            {
                error = null;
                return Parse(utf8);
            }
            catch (JsonParseException e)
            {
                error = e.Message;
                return null;
            }
        }

        #endregion

        #region Private-Methods

        private static double[] BuildPow10()
        {
            double[] p = new double[309];
            for (int i = 0; i < p.Length; i++) p[i] = Double.Parse("1e" + i.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            return p;
        }

        #endregion

        #region Private-Classes

        private sealed class Reader
        {
            private readonly byte[] _S;
            private readonly JsonFloatTypeEnum? _FloatType;
            private readonly bool _LimitDepth;
            private readonly bool _Exact;
            private int _Index = 0;
            private int _RemainingDepth = MaxNesting;

            public Reader(byte[] s, JsonFloatTypeEnum? floatType, bool limitDepth, bool exact)
            {
                _S = s;
                _FloatType = floatType;
                _LimitDepth = limitDepth;
                _Exact = exact;
            }

            public JsonValue ParseValue()
            {
                int peek = ParseWhitespace();
                if (peek < 0) throw PeekError("EOF while parsing a value");
                switch (peek)
                {
                    case 'n':
                        _Index++;
                        ParseIdent("ull");
                        return JsonValue.Null();
                    case 't':
                        _Index++;
                        ParseIdent("rue");
                        return JsonValue.FromBoolean(true);
                    case 'f':
                        _Index++;
                        ParseIdent("alse");
                        return JsonValue.FromBoolean(false);
                    case '-':
                        {
                            int start = _Index;
                            _Index++;
                            return Exact(start, ParseInteger(false));
                        }
                    case '"':
                        _Index++;
                        return JsonValue.FromString(ParseString());
                    case '[':
                        return ParseArray();
                    case '{':
                        return ParseObject();
                    default:
                        if (peek >= '0' && peek <= '9') return Exact(_Index, ParseInteger(true));
                        throw PeekError("expected value");
                }
            }

            public void End()
            {
                if (ParseWhitespace() >= 0) throw PeekError("trailing characters");
            }

            private JsonValue Exact(int start, JsonValue number)
            {
                if (!_Exact || number.Kind != JsonValueKindEnum.Double) return number;
                string text = Encoding.ASCII.GetString(_S, start, _Index - start);
                return JsonValue.FromDouble(Double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture));
            }

            private JsonValue ParseArray()
            {
                EnterNesting();
                _Index++;
                JsonValue array = JsonValue.NewArray();
                bool first = true;
                while (true)
                {
                    int peek = ParseWhitespace();
                    if (peek < 0) throw PeekError("EOF while parsing a list");
                    if (peek == ']') break;
                    if (first)
                    {
                        first = false;
                    }
                    else if (peek == ',')
                    {
                        _Index++;
                        int next = ParseWhitespace();
                        if (next == ']') throw PeekError("trailing comma");
                        if (next < 0) throw PeekError("EOF while parsing a value");
                    }
                    else
                    {
                        throw PeekError("expected `,` or `]`");
                    }
                    JsonValue item = ParseValue();
                    if (_FloatType.HasValue)
                    {
                        if (!array.Array.AddWithFloatType(item, _FloatType.Value))
                            throw new JsonParseException("value out of range for " + _FloatType.Value.ToString() + " at line " + PositionText(_Index));
                    }
                    else
                    {
                        array.Array.Add(item);
                    }
                }
                _RemainingDepth++;
                _Index++;
                return array;
            }

            private JsonValue ParseObject()
            {
                EnterNesting();
                _Index++;
                JsonValue obj = JsonValue.NewObject();
                bool first = true;
                while (true)
                {
                    int peek = ParseWhitespace();
                    if (peek < 0) throw PeekError("EOF while parsing an object");
                    if (peek == '}') break;
                    if (first)
                    {
                        first = false;
                        if (peek != '"') throw PeekError("key must be a string");
                    }
                    else if (peek == ',')
                    {
                        _Index++;
                        int next = ParseWhitespace();
                        if (next == '}') throw PeekError("trailing comma");
                        if (next < 0) throw PeekError("EOF while parsing a value");
                        if (next != '"') throw PeekError("key must be a string");
                    }
                    else
                    {
                        throw PeekError("expected `,` or `}`");
                    }
                    _Index++;
                    string key = ParseString();
                    int colon = ParseWhitespace();
                    if (colon < 0) throw PeekError("EOF while parsing an object");
                    if (colon != ':') throw PeekError("expected `:`");
                    _Index++;
                    JsonValue value = ParseValue();
                    obj.Object.Set(key, value);
                }
                _RemainingDepth++;
                _Index++;
                return obj;
            }

            private void EnterNesting()
            {
                if (!_LimitDepth) return;
                _RemainingDepth--;
                if (_RemainingDepth == 0) throw PeekError("recursion limit exceeded");
            }

            private void ParseIdent(string ident)
            {
                foreach (char expected in ident)
                {
                    if (_Index >= _S.Length) throw Error("EOF while parsing a value");
                    byte next = _S[_Index++];
                    if (next != expected) throw Error("expected ident");
                }
            }

            private int ParseWhitespace()
            {
                while (_Index < _S.Length)
                {
                    byte b = _S[_Index];
                    if (b == ' ' || b == '\n' || b == '\t' || b == '\r') _Index++;
                    else return b;
                }
                return -1;
            }

            private int PeekOrNull()
            {
                return _Index < _S.Length ? _S[_Index] : 0;
            }

            private JsonValue ParseInteger(bool positive)
            {
                if (_Index >= _S.Length) throw Error("EOF while parsing a value");
                byte next = _S[_Index++];
                if (next == '0')
                {
                    int p = PeekOrNull();
                    if (p >= '0' && p <= '9') throw PeekError("invalid number");
                    return ParseNumber(positive, 0);
                }
                if (next >= '1' && next <= '9')
                {
                    ulong significand = (ulong)(next - '0');
                    while (true)
                    {
                        int c = PeekOrNull();
                        if (c >= '0' && c <= '9')
                        {
                            ulong digit = (ulong)(c - '0');
                            if (Overflows(significand, digit)) return JsonValue.FromDouble(ParseLongInteger(positive, significand));
                            _Index++;
                            significand = significand * 10 + digit;
                        }
                        else
                        {
                            return ParseNumber(positive, significand);
                        }
                    }
                }
                throw Error("invalid number");
            }

            private static bool Overflows(ulong significand, ulong digit)
            {
                return significand >= UInt64.MaxValue / 10 && (significand > UInt64.MaxValue / 10 || digit > UInt64.MaxValue % 10);
            }

            private JsonValue ParseNumber(bool positive, ulong significand)
            {
                int p = PeekOrNull();
                if (p == '.') return JsonValue.FromDouble(ParseDecimal(positive, significand, 0));
                if (p == 'e' || p == 'E') return JsonValue.FromDouble(ParseExponent(positive, significand, 0));
                if (positive) return JsonValue.FromUnsigned(significand);
                long neg = unchecked(-(long)significand);
                if (neg >= 0) return JsonValue.FromDouble(-(double)significand);
                return JsonValue.FromInteger(neg);
            }

            private double ParseDecimal(bool positive, ulong significand, int exponentBeforeDecimalPoint)
            {
                _Index++;
                int exponentAfterDecimalPoint = 0;
                while (true)
                {
                    int c = PeekOrNull();
                    if (c < '0' || c > '9') break;
                    ulong digit = (ulong)(c - '0');
                    if (Overflows(significand, digit))
                    {
                        return ParseDecimalOverflow(positive, significand, exponentBeforeDecimalPoint + exponentAfterDecimalPoint);
                    }
                    _Index++;
                    significand = significand * 10 + digit;
                    exponentAfterDecimalPoint--;
                }
                if (exponentAfterDecimalPoint == 0)
                {
                    if (_Index < _S.Length) throw PeekError("invalid number");
                    throw PeekError("EOF while parsing a value");
                }
                int exponent = exponentBeforeDecimalPoint + exponentAfterDecimalPoint;
                int n = PeekOrNull();
                if (n == 'e' || n == 'E') return ParseExponent(positive, significand, exponent);
                return FromParts(positive, significand, exponent);
            }

            private double ParseDecimalOverflow(bool positive, ulong significand, int exponent)
            {
                while (true)
                {
                    int c = PeekOrNull();
                    if (c < '0' || c > '9') break;
                    _Index++;
                }
                int n = PeekOrNull();
                if (n == 'e' || n == 'E') return ParseExponent(positive, significand, exponent);
                return FromParts(positive, significand, exponent);
            }

            private double ParseExponent(bool positive, ulong significand, int startingExp)
            {
                _Index++;
                bool positiveExp = true;
                int sign = PeekOrNull();
                if (sign == '+')
                {
                    _Index++;
                }
                else if (sign == '-')
                {
                    _Index++;
                    positiveExp = false;
                }
                if (_Index >= _S.Length) throw Error("EOF while parsing a value");
                byte next = _S[_Index++];
                if (next < '0' || next > '9') throw Error("invalid number");
                int exp = next - '0';
                while (true)
                {
                    int c = PeekOrNull();
                    if (c < '0' || c > '9') break;
                    _Index++;
                    int digit = c - '0';
                    if (exp >= Int32.MaxValue / 10 && (exp > Int32.MaxValue / 10 || digit > Int32.MaxValue % 10))
                    {
                        if (significand != 0 && positiveExp) throw Error("number out of range");
                        while (true)
                        {
                            int d = PeekOrNull();
                            if (d < '0' || d > '9') break;
                            _Index++;
                        }
                        return positive ? 0.0 : -0.0;
                    }
                    exp = exp * 10 + digit;
                }
                long finalExp = positiveExp ? (long)startingExp + exp : (long)startingExp - exp;
                if (finalExp > Int32.MaxValue) finalExp = Int32.MaxValue;
                if (finalExp < Int32.MinValue) finalExp = Int32.MinValue;
                return FromParts(positive, significand, (int)finalExp);
            }

            private double ParseLongInteger(bool positive, ulong significand)
            {
                int exponent = 0;
                while (true)
                {
                    int c = PeekOrNull();
                    if (c >= '0' && c <= '9')
                    {
                        _Index++;
                        exponent++;
                    }
                    else if (c == '.')
                    {
                        return ParseDecimal(positive, significand, exponent);
                    }
                    else if (c == 'e' || c == 'E')
                    {
                        return ParseExponent(positive, significand, exponent);
                    }
                    else
                    {
                        return FromParts(positive, significand, exponent);
                    }
                }
            }

            private double FromParts(bool positive, ulong significand, int exponent)
            {
                double f = (double)significand;
                while (true)
                {
                    long abs = Math.Abs((long)exponent);
                    if (abs < _Pow10.Length)
                    {
                        double pow = _Pow10[abs];
                        if (exponent >= 0)
                        {
                            f *= pow;
                            if (Double.IsInfinity(f)) throw Error("number out of range");
                        }
                        else
                        {
                            f /= pow;
                        }
                        break;
                    }
                    if (f == 0.0) break;
                    if (exponent >= 0) throw Error("number out of range");
                    f /= 1e308;
                    exponent += 308;
                }
                return positive ? f : -f;
            }

            private string ParseString()
            {
                List<byte> scratch = new List<byte>();
                while (true)
                {
                    while (_Index < _S.Length)
                    {
                        byte b = _S[_Index];
                        if (b == '"' || b == '\\' || b < 0x20) break;
                        scratch.Add(b);
                        _Index++;
                    }
                    if (_Index == _S.Length) throw Error("EOF while parsing a string");
                    byte c = _S[_Index];
                    if (c == '"')
                    {
                        _Index++;
                        byte[] bytes = scratch.ToArray();
                        try
                        {
                            return new UTF8Encoding(false, true).GetString(bytes);
                        }
                        catch (DecoderFallbackException)
                        {
                            throw Error("invalid unicode code point");
                        }
                    }
                    if (c == '\\')
                    {
                        _Index++;
                        ParseEscape(scratch);
                        continue;
                    }
                    _Index++;
                    throw Error("control character (\\u0000-\\u001F) found while parsing a string");
                }
            }

            private void ParseEscape(List<byte> scratch)
            {
                if (_Index >= _S.Length) throw Error("EOF while parsing a string");
                byte ch = _S[_Index++];
                switch (ch)
                {
                    case (byte)'"': scratch.Add((byte)'"'); return;
                    case (byte)'\\': scratch.Add((byte)'\\'); return;
                    case (byte)'/': scratch.Add((byte)'/'); return;
                    case (byte)'b': scratch.Add(0x08); return;
                    case (byte)'f': scratch.Add(0x0C); return;
                    case (byte)'n': scratch.Add((byte)'\n'); return;
                    case (byte)'r': scratch.Add((byte)'\r'); return;
                    case (byte)'t': scratch.Add((byte)'\t'); return;
                    case (byte)'u': ParseUnicodeEscape(scratch); return;
                    default: throw Error("invalid escape");
                }
            }

            private void ParseUnicodeEscape(List<byte> scratch)
            {
                int n = DecodeHexEscape();
                if (n >= 0xDC00 && n <= 0xDFFF) throw Error("lone leading surrogate in hex escape");
                if (n < 0xD800 || n > 0xDBFF)
                {
                    PushCodePoint(n, scratch);
                    return;
                }
                if (_Index >= _S.Length) throw Error("EOF while parsing a string");
                if (_S[_Index] != '\\')
                {
                    _Index++;
                    throw Error("unexpected end of hex escape");
                }
                _Index++;
                if (_Index >= _S.Length) throw Error("EOF while parsing a string");
                if (_S[_Index] != 'u')
                {
                    _Index++;
                    throw Error("unexpected end of hex escape");
                }
                _Index++;
                int n2 = DecodeHexEscape();
                if (n2 < 0xDC00 || n2 > 0xDFFF) throw Error("lone leading surrogate in hex escape");
                int cp = (((n - 0xD800) << 10) | (n2 - 0xDC00)) + 0x10000;
                PushCodePoint(cp, scratch);
            }

            private int DecodeHexEscape()
            {
                if (_S.Length - _Index < 4)
                {
                    _Index = _S.Length;
                    throw Error("EOF while parsing a string");
                }
                int value = 0;
                bool ok = true;
                for (int i = 0; i < 4; i++)
                {
                    int h = HexValue(_S[_Index + i]);
                    if (h < 0) ok = false;
                    value = (value << 4) | (h < 0 ? 0 : h);
                }
                _Index += 4;
                if (!ok) throw Error("invalid escape");
                return value;
            }

            private static int HexValue(byte b)
            {
                if (b >= '0' && b <= '9') return b - '0';
                if (b >= 'a' && b <= 'f') return b - 'a' + 10;
                if (b >= 'A' && b <= 'F') return b - 'A' + 10;
                return -1;
            }

            private static void PushCodePoint(int n, List<byte> scratch)
            {
                if (n < 0x80)
                {
                    scratch.Add((byte)n);
                }
                else if (n < 0x800)
                {
                    scratch.Add((byte)(0xC0 | (n >> 6)));
                    scratch.Add((byte)(0x80 | (n & 0x3F)));
                }
                else if (n < 0x10000)
                {
                    scratch.Add((byte)(0xE0 | (n >> 12)));
                    scratch.Add((byte)(0x80 | ((n >> 6) & 0x3F)));
                    scratch.Add((byte)(0x80 | (n & 0x3F)));
                }
                else
                {
                    scratch.Add((byte)(0xF0 | (n >> 18)));
                    scratch.Add((byte)(0x80 | ((n >> 12) & 0x3F)));
                    scratch.Add((byte)(0x80 | ((n >> 6) & 0x3F)));
                    scratch.Add((byte)(0x80 | (n & 0x3F)));
                }
            }

            private JsonParseException Error(string message)
            {
                return new JsonParseException(message + " at line " + PositionText(_Index));
            }

            private JsonParseException PeekError(string message)
            {
                return new JsonParseException(message + " at line " + PositionText(Math.Min(_S.Length, _Index + 1)));
            }

            private string PositionText(int i)
            {
                int line = 1;
                int startOfLine = 0;
                for (int k = 0; k < i && k < _S.Length; k++)
                {
                    if (_S[k] == '\n')
                    {
                        line++;
                        startOfLine = k + 1;
                    }
                }
                return line.ToString(CultureInfo.InvariantCulture) + " column " + (i - startOfLine).ToString(CultureInfo.InvariantCulture);
            }
        }

        #endregion
    }
}
