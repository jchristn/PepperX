namespace Test.Shared.Scripting
{
    using System;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Makes random calls of cjson, cmsgpack, struct, and bit. The same seed gives the same calls. They avoid the cases in which
    /// Redis's answer depends on the processor or on the order of <c>pairs</c>.
    /// </summary>
    internal sealed class LuaLibraryProbeGenerator
    {
        #region Internal-Members

        /// <summary>
        /// Lua source before every call. <c>d</c> writes any values as text with sorted keys, and <c>u</c> sorts the bytes of a string,
        /// which hides the order of keys. The length of a table with holes is left out, because it depends on how Lua stores the table. It also hides which of several errors comes first.
        /// </summary>
        internal const string Prelude =
            "local function e(v, n) local t = type(v) if t == 'number' then return string.format('%.17g', v) elseif t == 'string' then return 's' .. #v .. ':' .. v"
            + " elseif t ~= 'table' then return tostring(v) elseif n > 40 then return '...' end"
            + " local k = {} for a, b in pairs(v) do k[#k + 1] = e(a, n + 1) .. '=' .. e(b, n + 1) end table.sort(k)"
            + " local l, m = 0, table.maxn(v) while v[l + 1] ~= nil do l = l + 1 end return (getmetatable(v) and 'A' or '') .. (m > l and '' or #v) .. '{' .. table.concat(k, ',') .. '}' end"
            + " local function d(...) local o = {} for i = 1, select('#', ...) do o[i] = e((select(i, ...)), 0) end return table.concat(o, '|') end"
            + " local function u(ok, s) if not ok then return 'error' elseif #s > 7000 then return #s .. '' end local b = {s:byte(1, -1)} table.sort(b) return #s .. ':' .. string.char(unpack(b)) end ";

        #endregion

        #region Private-Members

        private static readonly string[] _JsonPieces = new string[]
        {
            "{", "}", "[", "]", ":", ",", "\"", "\\", "\\u", "\\ud83d", "\\ude00", "\\u00e9", "\\n", "null", "true", "false", "nan", "inf", "-", "+", ".", "0", "00", "0x", "1", "e", "E+", "p1", " ", "\n", "\t", "\0", "\u00ff", "a"
        };

        private static readonly string[] _JsonOptions = new string[]
        {
            "cjson.encode_sparse_array(true)", "cjson.encode_sparse_array(true, 1, 2)", "cjson.encode_sparse_array(false, 0)", "cjson.encode_max_depth(2)", "cjson.decode_max_depth(2)", "cjson.encode_number_precision(3)",
            "cjson.encode_number_precision(7)", "cjson.encode_invalid_numbers(true)", "cjson.encode_invalid_numbers('null')", "cjson.decode_invalid_numbers(false)", "cjson.decode_array_with_array_mt(true)"
        };

        private static readonly string[] _StructOptions = new string[]
        {
            "b", "B", "h", "H", "i", "I", "l", "L", "T", "f", "d", "x", "c1", "c", "c3", "s", "Bc0", "i3", "I5", "i7", "I9", "i16", "I32", " ", "<", ">", "!", "!1", "!2", "!4", "!16", "i33", "!3", "q", "i0"
        };

        private static readonly string[] _BitFunctions = new string[]
        {
            "tobit", "bnot", "band", "bor", "bxor", "lshift", "rshift", "arshift", "rol", "ror", "bswap", "tohex"
        };

        private readonly Random _Random;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="seed">Seed.</param>
        internal LuaLibraryProbeGenerator(int seed)
        {
            _Random = new Random(seed);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Make the next call.
        /// </summary>
        /// <returns>Lua source that returns one string. It is ASCII and needs <see cref="Prelude"/> before it.</returns>
        internal string Next()
        {
            switch (_Random.Next(10))
            {
                case 0:
                case 1:
                    return JsonOptions() + "return d(pcall(cjson.decode, " + Quote(Mutate(Json(0))) + "))";
                case 2:
                    return JsonOptions() + "return d(pcall(cjson.decode, " + Quote(JsonPieces()) + "))";
                case 3:
                    return JsonOptions() + "return u(pcall(cjson.encode, " + Value(0) + "))";
                case 4:
                    return "return u(pcall(cmsgpack.pack, " + Value(0) + ", " + Value(1) + "))";
                case 5:
                    return "return d(pcall(cmsgpack.unpack, " + Quote(MessagePack(0) + MessagePack(0)) + "))";
                case 6:
                    return "local s = " + Quote(Mutate(MessagePack(0) + MessagePack(0))) + " return d(pcall(cmsgpack.unpack_limit, s, " + _Random.Next(-1, 4) + ", " + _Random.Next(-1, 5) + "))";
                case 7:
                    return StructPack();
                case 8:
                    return "return d(pcall(struct.unpack, " + Quote(StructFormat(_Random.Next(1, 7))) + ", " + Quote(Bytes(_Random.Next(0, 60))) + ", " + _Random.Next(-2, 12) + "))";
                default:
                    string function = _BitFunctions[_Random.Next(_BitFunctions.Length)];
                    return "return d(pcall(bit." + function + ", " + Number(1e15) + ", " + (_Random.Next(2) == 0 ? _Random.Next(-40, 40).ToString(CultureInfo.InvariantCulture) : Number(1e15)) + "))";
            }
        }

        #endregion

        #region Private-Methods

        private string JsonOptions()
        {
            string options = String.Empty;
            while (_Random.Next(3) == 0) options += _JsonOptions[_Random.Next(_JsonOptions.Length)] + " ";
            return options;
        }

        private string Json(int depth)
        {
            StringBuilder text = new StringBuilder();
            switch (_Random.Next(depth > 4 ? 5 : 9))
            {
                case 0:
                    return _Random.Next(3) switch { 0 => "null", 1 => "true", _ => "false" };
                case 1:
                case 2:
                    return JsonNumber();
                case 3:
                case 4:
                    return JsonString();
                case 5:
                case 6:
                    text.Append('[');
                    for (int i = _Random.Next(5); i > 0; i--) text.Append(Json(depth + 1)).Append(i > 1 ? "," : String.Empty);
                    return text.Append(']').ToString();
                default:
                    text.Append('{');
                    for (int i = _Random.Next(5); i > 0; i--) text.Append(JsonString()).Append(':').Append(Json(depth + 1)).Append(i > 1 ? ", " : String.Empty);
                    return text.Append('}').ToString();
            }
        }

        private string JsonNumber()
        {
            switch (_Random.Next(5))
            {
                case 0:
                    return _Random.Next(-1000, 1000).ToString(CultureInfo.InvariantCulture);
                case 1:
                    return BitConverter.Int64BitsToDouble(_Random.NextInt64() & 0x7FEFFFFFFFFFFFFF).ToString("R", CultureInfo.InvariantCulture);
                case 2:
                    return _Random.NextInt64().ToString(CultureInfo.InvariantCulture) + "." + _Random.NextInt64().ToString(CultureInfo.InvariantCulture) + "e" + _Random.Next(-345, 320);
                case 3:
                    return "0x" + _Random.Next().ToString("x", CultureInfo.InvariantCulture) + "." + _Random.Next(4096).ToString("X", CultureInfo.InvariantCulture) + "p" + _Random.Next(-60, 60);
                default:
                    return (_Random.Next() / 1000.0).ToString(CultureInfo.InvariantCulture);
            }
        }

        private string JsonString()
        {
            StringBuilder text = new StringBuilder("\"");
            for (int i = _Random.Next(6); i > 0; i--)
            {
                int kind = _Random.Next(8);
                if (kind == 0) text.Append("\\u").Append(_Random.Next(0x10000).ToString("x4", CultureInfo.InvariantCulture));
                else if (kind == 1) text.Append('\\').Append("\"\\/bfnrt"[_Random.Next(8)]);
                else if (kind == 2) text.Append("\\ud8").Append(_Random.Next(256).ToString("x2", CultureInfo.InvariantCulture)).Append("\\uDC").Append(_Random.Next(256).ToString("X2", CultureInfo.InvariantCulture));
                else if (kind == 3) text.Append((char)_Random.Next(128, 256));
                else text.Append((char)_Random.Next('a', 'z'));
            }
            return text.Append('"').ToString();
        }

        private string JsonPieces()
        {
            StringBuilder text = new StringBuilder();
            for (int i = _Random.Next(1, 9); i > 0; i--) text.Append(_JsonPieces[_Random.Next(_JsonPieces.Length)]);
            return text.ToString();
        }

        private string Mutate(string text)
        {
            if (text.Length == 0 || _Random.Next(3) == 0) return text;
            int position = _Random.Next(text.Length);
            return _Random.Next(3) switch
            {
                0 => text.Remove(position, 1),
                1 => text.Substring(0, position),
                _ => text.Insert(position, _Random.Next(2) == 0 ? _JsonPieces[_Random.Next(_JsonPieces.Length)] : ((char)_Random.Next(256)).ToString())
            };
        }

        // A Lua expression.
        private string Value(int depth)
        {
            switch (_Random.Next(depth > 3 ? 6 : 9))
            {
                case 0:
                    return _Random.Next(5) switch { 0 => "nil", 1 => "cjson.null", 2 => "true", 3 => "false", _ => "1/0" };
                case 1:
                case 2:
                case 3:
                    return Number(1e300);
                case 4:
                case 5:
                    return Quote(Bytes(_Random.Next(_Random.Next(20) == 0 ? 400 : 8)));
                default:
                    StringBuilder text = new StringBuilder("{");
                    for (int i = _Random.Next(6); i > 0; i--) text.Append(Value(depth + 1)).Append(", ");
                    for (int i = _Random.Next(3); i > 0; i--) text.Append("k").Append(_Random.Next(9)).Append(" = ").Append(Value(depth + 1)).Append(", ");
                    if (_Random.Next(4) == 0) text.Append('[').Append(_Random.Next(-2, 30)).Append("] = ").Append(Value(depth + 1)).Append(", ");
                    if (_Random.Next(9) == 0) text.Append('[').Append(Number(1000)).Append("] = ").Append(Value(depth + 1));
                    return text.Append('}').ToString();
            }
        }

        private string Number(double limit)
        {
            double number = _Random.Next(6) switch
            {
                0 => _Random.Next(-300, 300),
                1 => Math.Pow(2, _Random.Next(0, 62)) * (_Random.Next(2) == 0 ? 1 : -1) + _Random.Next(-2, 3),
                2 => _Random.Next(-100000, 100000) / 8.0,
                3 => (_Random.NextDouble() - 0.5) * Math.Pow(10, _Random.Next(-20, 18)),
                4 => _Random.NextInt64(-(1L << 53), 1L << 53),
                _ => BitConverter.Int64BitsToDouble(_Random.NextInt64())
            };
            if (!Double.IsFinite(number) || Math.Abs(number) > limit) number = _Random.Next(-70000, 70000);
            return "(" + number.ToString("R", CultureInfo.InvariantCulture) + ")";
        }

        private string MessagePack(int depth)
        {
            StringBuilder text = new StringBuilder();
            int kind = _Random.Next(depth > 5 ? 8 : 13);
            int count = _Random.Next(5);
            switch (kind)
            {
                case 0:
                    return ((char)_Random.Next(0x80)).ToString();
                case 1:
                    return ((char)_Random.Next(0xE0, 0x100)).ToString();
                case 2:
                    return ((char)_Random.Next(0xC0, 0xC4)).ToString();
                case 3:
                    return (char)_Random.Next(0xCA, 0xD4) + Bytes(_Random.Next(5) == 0 ? _Random.Next(8) : 8);
                case 4:
                    return (char)(0xA0 + count) + Bytes(count);
                case 5:
                    return "\u00D9" + (char)count + Bytes(count);
                case 6:
                    return "\u00DA\0" + (char)count + Bytes(count);
                case 7:
                    return "\u00DB\0\0\0" + (char)count + Bytes(count);
                case 8:
                case 9:
                    text.Append(kind == 8 ? ((char)(0x90 + count)).ToString() : "\u00DC\0" + (char)count);
                    for (int i = 0; i < count; i++) text.Append(MessagePack(depth + 1));
                    return text.ToString();
                case 10:
                    text.Append("\u00DD\0\0\0").Append((char)count);
                    for (int i = 0; i < count; i++) text.Append(MessagePack(depth + 1));
                    return text.ToString();
                default:
                    text.Append(kind == 11 ? ((char)(0x80 + count)).ToString() : "\u00DE\0" + (char)count);
                    for (int i = 0; i < count; i++) text.Append(_Random.Next(12) == 0 ? MessagePack(depth + 1) : "\u00A1" + (char)_Random.Next('a', 'z')).Append(MessagePack(depth + 1));
                    return text.ToString();
            }
        }

        private string StructFormat(int count)
        {
            StringBuilder format = new StringBuilder();
            for (int i = 0; i < count; i++) format.Append(_StructOptions[_Random.Next(_Random.Next(3) == 0 ? _StructOptions.Length : _StructOptions.Length - 4)]);
            return format.ToString();
        }

        private string StructPack()
        {
            StringBuilder source = new StringBuilder("return d(pcall(struct.pack, ");
            StringBuilder format = new StringBuilder();
            StringBuilder arguments = new StringBuilder();
            for (int i = _Random.Next(1, 8); i > 0; i--)
            {
                string option = StructFormat(1);
                format.Append(option);
                if (option == "Bc0") arguments.Append(", ").Append(Number(255)).Append(", ").Append(Quote(Bytes(_Random.Next(5))));
                else if (option[0] == 'c' || option == "s") arguments.Append(", ").Append(Quote(Bytes(_Random.Next(5))));
                else if (Char.IsLetter(option[0]) && option != "x") arguments.Append(", ").Append(Number(option is "f" or "d" ? 1e300 : 9e18));
            }
            return source.Append(Quote(format.ToString())).Append(_Random.Next(12) == 0 ? String.Empty : arguments.ToString()).Append("))").ToString();
        }

        private string Bytes(int count)
        {
            StringBuilder text = new StringBuilder();
            for (int i = 0; i < count; i++) text.Append(_Random.Next(3) == 0 ? (char)_Random.Next(8) : (char)_Random.Next(256));
            return text.ToString();
        }

        private static string Quote(string text)
        {
            StringBuilder quoted = new StringBuilder("'");
            foreach (char value in text)
            {
                if (value is >= ' ' and <= '~' and not '\'' and not '\\') quoted.Append(value);
                else quoted.Append('\\').Append(((int)value).ToString("D3", CultureInfo.InvariantCulture));
            }
            return quoted.Append('\'').ToString();
        }

        #endregion
    }
}
