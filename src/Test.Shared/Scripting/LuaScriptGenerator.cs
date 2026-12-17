namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using Test.Shared;

    /// <summary>
    /// Seeded random Lua scripts that mix language features with commands, for <c>RespScriptFuzzSuite</c>. The commands are those of
    /// <see cref="RespFuzzGenerator"/>. The sequence depends on the seed only. <c>KEYS[1]</c> is the prefix of every key, and
    /// <c>ARGV[1]</c> the same without colons.
    /// <para>What Lua leaves open is never shown: the order of <c>pairs</c> is hidden by sorting, addresses and random numbers are not
    /// used, and the length of a table is taken only if it has no holes. Loops are bounded, so every script ends. The value of
    /// <c>error</c> is a string, a number, a boolean, nil, or a plain table. Functions of <c>math</c> whose last digit depends on the platform are left out.</para>
    /// </summary>
    internal sealed class LuaScriptGenerator
    {
        #region Internal-Members

        /// <summary>
        /// Functions that every script starts with. <c>D</c> writes any value as text with sorted fields, and <c>S</c> and <c>P</c> do
        /// so for replies whose elements, or pairs of elements, have no order. <c>T</c> is <c>tostring</c> without addresses.
        /// </summary>
        internal const string Prelude =
            "local p, l = KEYS[1], ARGV[1] local function T(v) local t = type(v) if t == 'table' or t == 'function' then return t end return tostring(v) end "
            + "local function D(v, n) n = n or 0 local t = type(v) if t == 'number' then return string.format('%.17g', v) elseif t == 'string' then return #v .. ':' .. v "
            + "elseif t == 'function' or t == 'thread' then return t elseif t ~= 'table' then return tostring(v) elseif n > 5 then return '...' end "
            + "local k = {} for a, b in pairs(v) do k[#k + 1] = D(a, n + 1) .. '=' .. D(b, n + 1) end table.sort(k) return '{' .. table.concat(k, ',') .. '}' end "
            + "local function S(v) if type(v) ~= 'table' or v.map or v.set or v.err then return D(v) end local k = {} for i = 1, #v do k[i] = D(v[i]) end table.sort(k) return table.concat(k, ';') end "
            + "local function P(v) if type(v) ~= 'table' or v.map or v.err then return D(v) end local k = {} for i = 1, #v, 2 do k[#k + 1] = D(v[i]) .. '=' .. D(v[i + 1]) end table.sort(k) return table.concat(k, ';') end "
            + "local function H(t) local n = 0 for k in pairs(t) do if type(k) == 'number' then n = n + 1 end end for i = 1, n do if t[i] == nil then return false end end return true end "
            + "local O function O(t) if type(t) == 'table' then for k, v in pairs(t) do if type(k) ~= 'number' or O(v) ~= v and v == v then return D(t) end end end return t end\n";

        #endregion

        #region Private-Members

        private static readonly string[] _Numbers = new string[]
        {
            "0", "1", "2", "3", "7", "-1", "10", "255", "0.5", "-2.25", "0.1", "1e3", "0x1F", "123456789", "1e15", "1e16", "-1e-5", "9007199254740993", "3.14159", "100", "1e100", "2147483648", "-4294967296", "1/3", "1/0", "-1/0", "0/0"
        };

        private static readonly string[] _Strings = new string[]
        {
            "''", "'a'", "'abc'", "'hello world'", "'10'", "'0x10'", "' 12 '", "'1e2'", "'-3.5'", "'a,b,c'", "'x=1, y=2'", "'\\0z'", "'\\255\\254'", "'%d'", "\"it's\"", "[[long\nline]]", "'nan'", "'aXbXc'", "'ABC'", "'\\r\\n'", "'f1'", "'m1'"
        };

        private static readonly string[] _Patterns = new string[]
        {
            "'%d+'", "'%a'", "'(%w)(%w)'", "'^%s*(.-)%s*$'", "'.'", "'[^,]+'", "'%w*'", "'()b()'", "'X'", "'(%w+)=(%w+)'", "'%b()'", "'%f[%w]%w+'", "'[a-c]-$'", "'%s'", "'l+'", "'%%'", "''", "'(a'", "'[a'", "'%'", "'%1'"
        };

        private static readonly string[] _Formats = new string[]
        {
            "%d", "%5d", "%-5d|", "%05d", "%+d", "%x", "%X", "%o", "%c", "%5.2f", "%.3f", "%e", "%g", "%.14g", "%.17g", "%i", "%u", "%10.4s|", "%s", "%q", "%%", "%#x", "% d", "%.0f", "%G", "%.20f", "%y"
        };

        private static readonly string[] _Comparisons = new string[] { "==", "~=", "<", "<=", ">", ">=" };
        private static readonly string[] _Arithmetic = new string[] { "+", "-", "*", "/", "%" };
        private static readonly string[] _MathOne = new string[] { "floor", "ceil", "abs", "sqrt" };
        private static readonly string[] _MathTwo = new string[] { "max", "min", "fmod", "ldexp" };
        private static readonly string[] _BitTwo = new string[] { "band", "bor", "bxor", "lshift", "rshift", "arshift", "rol", "ror" };
        private static readonly string[] _BitOne = new string[] { "tobit", "bnot", "bswap" };

        // Commands with arguments that can be anything: the position from which a value may take the place of the argument.
        // Not those that reserve as much memory as they are told.
        private static readonly Dictionary<string, int> _Free = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            { "APPEND", 2 }, { "GETSET", 2 }, { "SETNX", 2 }, { "INCRBY", 2 }, { "DECRBY", 2 }, { "GETRANGE", 2 }, { "HSETNX", 3 }, { "HGET", 2 }, { "HMGET", 2 }, { "HDEL", 2 }, { "HINCRBY", 3 }, { "LPUSH", 2 }, { "RPUSH", 2 },
            { "LRANGE", 2 }, { "LINDEX", 2 }, { "LSET", 2 }, { "LREM", 2 }, { "LTRIM", 2 }, { "SADD", 2 }, { "SREM", 2 }, { "SISMEMBER", 2 }, { "SMISMEMBER", 2 }, { "ZSCORE", 2 }, { "ZINCRBY", 2 }, { "ZREM", 2 }, { "ZCOUNT", 2 }, { "ZRANK", 2 },
            { "BF.ADD", 2 }, { "BF.EXISTS", 2 }, { "CF.ADD", 2 }, { "CF.EXISTS", 2 }, { "PFADD", 2 }, { "ZRANGEBYSCORE", 2 }
        };

        private readonly Random _Random;
        private readonly RespFuzzGenerator _Commands;
        private readonly string _Prefix;
        private readonly string _Label;
        private readonly List<string> _Names = new List<string>();
        private readonly List<char> _Types = new List<char>();
        private StringBuilder _Text = new StringBuilder();
        private int _Next = 0;
        private int _Loops = 0;
        private bool _Resp3 = false;
        private bool _Varargs = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="seed">Seed.</param>
        /// <param name="prefix">Key prefix of the session, ending in a colon.</param>
        internal LuaScriptGenerator(int seed, string prefix)
        {
            _Prefix = prefix ?? throw new ArgumentNullException(nameof(prefix));
            _Label = prefix.Replace(":", String.Empty, StringComparison.Ordinal);
            _Random = new Random(seed);
            _Commands = new RespFuzzGenerator(seed, prefix, Array.Empty<string>());
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A number below a limit, from the generator's own sequence.
        /// </summary>
        /// <param name="limit">Limit.</param>
        /// <returns>Number.</returns>
        internal int Roll(int limit)
        {
            return _Random.Next(limit);
        }

        /// <summary>
        /// The next script, without the prelude.
        /// </summary>
        /// <returns>Lua source.</returns>
        internal string Next()
        {
            _Text = new StringBuilder();
            _Names.Clear();
            _Types.Clear();
            _Next = 0;
            _Loops = 0;
            _Varargs = false;
            _Resp3 = Chance(15);
            if (_Resp3) _Text.Append("redis.setresp(3)\n");
            int statements = _Random.Next(2, 12);
            for (int i = 0; i < statements; i++) Statement(0);
            Return();
            return _Text.ToString();
        }

        /// <summary>
        /// Whether any value may take the place of an argument.
        /// </summary>
        /// <param name="arguments">Command.</param>
        /// <param name="index">Argument.</param>
        /// <returns>True when it may.</returns>
        internal static bool IsFree(string[] arguments, int index)
        {
            return _Free.TryGetValue(arguments[0], out int from) && index >= from;
        }

        /// <summary>
        /// A Lua string literal.
        /// </summary>
        /// <param name="text">Text without line ends.</param>
        /// <returns>Literal.</returns>
        internal static string Quote(string text)
        {
            StringBuilder quoted = new StringBuilder("'");
            foreach (char c in text)
            {
                if (c == '\'' || c == '\\') quoted.Append('\\').Append(c);
                else quoted.Append(c);
            }
            return quoted.Append('\'').ToString();
        }

        #endregion

        #region Private-Methods-Statements

        private void Block(int depth)
        {
            int names = _Names.Count;
            int statements = _Random.Next(1, 4);
            for (int i = 0; i < statements; i++) Statement(depth);
            Leave(names);
        }

        private void Leave(int names)
        {
            _Names.RemoveRange(names, _Names.Count - names);
            _Types.RemoveRange(names, _Types.Count - names);
        }

        private void Statement(int depth)
        {
            int kind = _Random.Next(depth > 2 ? 60 : 100);
            if (kind < 24) Command();
            else if (kind < 42) Local();
            else if (kind < 50) Assign();
            else if (kind < 55) TableChange();
            else if (kind < 57) Line("pcall(error, " + ErrorValue() + ")");
            else if (kind < 60 && _Loops > 0) Line("if " + Bool(1) + " then break end");
            else if (kind < 60) Line(Chance(20) ? "assert(" + Bool(1) + ", " + Str(1) + ")" : "local _ = " + Any(1));
            else if (kind < 70) If(depth);
            else if (kind < 82) Loop(depth);
            else if (kind < 88) Function(depth);
            else if (kind < 94) Protected(depth);
            else if (kind < 97) Coroutine(depth);
            else Meta();
        }

        private void Command()
        {
            RespFuzzCommand command = _Commands.Next();
            while (command.Compare == RespFuzzCompareEnum.Near || command.Args[0] == "INCRBYFLOAT" || command.Args[0] == "HINCRBYFLOAT") command = _Commands.Next();
            StringBuilder arguments = new StringBuilder();
            for (int i = 0; i < command.Args.Length; i++)
            {
                if (i > 0) arguments.Append(", ");
                arguments.Append(Argument(command.Args, i));
            }
            // Without STORE, Redis orders texts only up to a NUL.
            RespFuzzCompareEnum compare = command.Args[0].StartsWith("SORT", StringComparison.Ordinal) ? RespFuzzCompareEnum.Unordered : command.Compare;
            string how = Chance(60) ? "redis.pcall(" : Chance(70) ? "redis.call(" : "select(2, pcall(redis.call, ";
            string call = how + arguments + (how[0] == 's' ? "))" : ")");
            if (compare != RespFuzzCompareEnum.Exact)
            {
                Declare('S', (compare == RespFuzzCompareEnum.UnorderedPairs ? "P(" : "S(") + call + ")");
                return;
            }
            if (Chance(25)) Line(call.StartsWith("select", StringComparison.Ordinal) ? "local _ = " + call : call);
            else Declare('X', call);
        }

        private string Argument(string[] arguments, int index)
        {
            string argument = arguments[index];
            if (IsFree(arguments, index) && Chance(20)) return Chance(50) ? Num(1) : Chance(95) ? Str(1) : Wrong();
            if (argument.StartsWith(_Prefix, StringComparison.Ordinal)) return "p .. " + Quote(argument.Substring(_Prefix.Length));
            int label = argument.IndexOf(_Label, StringComparison.Ordinal);
            if (label >= 0) return Quote(argument.Substring(0, label)) + " .. l";
            long number;
            if (index > 0 && Chance(40) && Int64.TryParse(argument, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number) && number.ToString(CultureInfo.InvariantCulture) == argument) return argument;
            return index == 0 && Chance(50) ? Quote(argument.ToLowerInvariant()) : Quote(argument);
        }

        private void Local()
        {
            switch (_Random.Next(12))
            {
                case 0:
                case 1:
                case 2: Declare('N', Num(3)); return;
                case 3:
                case 4:
                case 5:
                case 6: Declare('S', Str(3)); return;
                case 7: Declare('B', Bool(2)); return;
                case 8:
                case 9: Declare('T', Table(2)); return;
                case 10: Declare('X', Any(2)); return;
                default:
                    string first = Name();
                    string second = Name();
                    Line("local " + first + ", " + second + " = " + (Chance(50) ? "pcall(tonumber, " + Any(1) + ")" : "string.find(" + Str(1) + ", " + Pattern() + ")"));
                    Add(first, 'X');
                    Add(second, 'X');
                    return;
            }
        }

        private void Assign()
        {
            if (_Names.Count == 0)
            {
                Local();
                return;
            }
            int i = _Random.Next(_Names.Count);
            switch (_Types[i])
            {
                case 'N': Line(_Names[i] + " = " + Num(2)); return;
                case 'S': Line(_Names[i] + " = " + Str(2)); return;
                case 'B': Line(_Names[i] + " = " + Bool(2)); return;
                case 'X': Line(_Names[i] + " = " + Any(2)); return;
                default: TableChange(); return;
            }
        }

        private void TableChange()
        {
            string? table = Variable('T');
            if (table == null)
            {
                Declare('T', Table(2));
                return;
            }
            // The length of a table with holes that has grown is not compared: Lua does not define it.
            string whole = "if H(" + table + ") then ";
            switch (_Random.Next(7))
            {
                case 0:
                case 1: Line(whole + table + "[#" + table + " + 1] = " + Scalar(1) + " end"); return;
                case 2: Line(whole + "table.insert(" + table + ", " + Scalar(1) + ") end"); return;
                case 3: Line(whole + "table.insert(" + table + ", 1, " + Scalar(1) + " or 0) end"); return;
                case 4: Line(whole + "table.remove(" + table + (Chance(50) ? ") end" : ", 1) end")); return;
                case 5: Line(whole + "table.sort(" + table + ", function(a, b) return D(a) " + (Chance(50) ? "<" : ">") + " D(b) end) end"); return;
                default: Line("if #" + table + " > 0 then " + table + "[1] = " + Scalar(1) + " or 0 end"); return;
            }
        }

        private void If(int depth)
        {
            Line("if " + Bool(2) + " then");
            Block(depth + 1);
            if (Chance(30))
            {
                Line("elseif " + Bool(1) + " then");
                Block(depth + 1);
            }
            if (Chance(50))
            {
                Line("else");
                Block(depth + 1);
            }
            Line("end");
        }

        private void Loop(int depth)
        {
            int names = _Names.Count;
            string counter = Name();
            string value = Name();
            string end = "end";
            switch (_Random.Next(6))
            {
                case 0:
                    Line("for " + counter + " = 1, " + _Random.Next(0, 5) + " do");
                    Add(counter, 'N');
                    break;
                case 1:
                    Line("for " + counter + " = " + _Random.Next(-3, 10) + ", " + _Random.Next(-3, 10) + ", " + (Chance(50) ? "-2" : "1.5") + " do");
                    Add(counter, 'N');
                    break;
                case 2:
                    Line("for " + counter + ", " + value + " in ipairs(" + Table(1) + ") do if " + counter + " > 4 then break end");
                    Add(counter, 'N');
                    Add(value, 'X');
                    break;
                case 3:
                    Line("for " + counter + " in string.gmatch(string.sub(" + Str(1) + ", 1, 6), '" + (Chance(50) ? "%w" : "[^,]+") + "') do");
                    Add(counter, 'S');
                    break;
                case 4:
                    Line("local " + value + " = 0 while " + value + " < " + _Random.Next(1, 5) + " and " + Bool(1) + " do " + value + " = " + value + " + 1");
                    break;
                default:
                    Line("local " + value + " = 0 repeat " + value + " = " + value + " + 1");
                    end = "until " + value + " >= " + _Random.Next(1, 4) + " or " + Bool(1);
                    break;
            }
            _Loops++;
            Block(depth + 1);
            _Loops--;
            Line(end);
            Leave(names);
        }

        private void Function(int depth)
        {
            string name = Name();
            string one = Name();
            string two = Name();
            bool varargs = Chance(40);
            int names = _Names.Count;
            int loops = _Loops;
            bool outer = _Varargs;
            Line("local function " + name + "(" + one + ", " + two + (varargs ? ", ..." : String.Empty) + ")");
            Add(one, 'X');
            Add(two, 'X');
            _Loops = 0;
            _Varargs = varargs;
            Block(depth + 1);
            Line("return " + Any(1) + (Chance(30) ? ", " + Any(1) : String.Empty) + " end");
            _Varargs = outer;
            _Loops = loops;
            Leave(names);
            string arguments = "(" + Any(1) + ", " + Any(1) + (Chance(40) ? ", " + Any(1) : String.Empty) + ")";
            if (Chance(50)) Declare('X', name + arguments);
            else Declare('S', "D({" + name + arguments + "})");
        }

        private void Protected(int depth)
        {
            string ok = Name();
            string value = Name();
            int loops = _Loops;
            bool outer = _Varargs;
            bool handler = Chance(25);
            Line("local " + ok + ", " + value + " = " + (handler ? "xpcall(function()" : "pcall(function()"));
            _Loops = 0;
            _Varargs = false;
            Block(depth + 1);
            Line(Chance(50) ? "error(" + ErrorValue() + (Chance(40) ? ", " + _Random.Next(0, 3) : String.Empty) + ")" : "return " + Any(1));
            Line(handler ? "end, function(e) return D(e) end)" : "end)");
            _Varargs = outer;
            _Loops = loops;
            Add(ok, 'B');
            Add(value, 'X');
        }

        private void Coroutine(int depth)
        {
            string name = Name();
            int loops = _Loops;
            bool outer = _Varargs;
            Line("local " + name + " = coroutine." + (Chance(50) ? "wrap" : "create") + "(function()");
            bool wrapped = _Text.ToString().EndsWith("wrap(function()\n", StringComparison.Ordinal);
            _Loops = 0;
            _Varargs = false;
            Block(depth + 1);
            Line("coroutine.yield(" + Any(1) + ")");
            Block(depth + 1);
            Line("return " + Any(1));
            Line("end)");
            _Varargs = outer;
            _Loops = loops;
            for (int i = _Random.Next(1, 4); i > 0; i--) Declare('S', wrapped ? "D({pcall(" + name + ")})" : "D({coroutine.resume(" + name + ", " + Any(1) + ")}) .. coroutine.status(" + name + ")");
        }

        private void Meta()
        {
            // Never leaves the statement, so no other value has a metatable.
            string name = Name();
            string line = "local " + name + " = setmetatable({" + Num(0) + "}, {__index = function(t, k) return D(k) end, __call = function(t, a) return D(a) end, __add = function(a, b) return 7 end, "
                + "__concat = function(a, b) return 'c' end, __eq = function() return true end, __lt = function() return true end, __unm = function() return -1 end, __len = function() return 5 end, __tostring = function() return 'meta' end})";
            Line(line);
            string result = Name();
            Line("local " + result + " = D({" + name + "[" + Scalar(0) + "], " + name + "(" + Scalar(0) + "), " + name + " + 1, 1 + " + name + ", " + name + " .. 'x', -" + name + ", #" + name + ", tostring(" + name + "), " + name + " == {}, " + name + " < " + name + "})");
            Add(result, 'S');
        }

        private void Return()
        {
            int kind = _Random.Next(10);
            if (kind == 0)
            {
                Line("error(" + ErrorValue() + ")");
                return;
            }
            if (kind < 3)
            {
                Line("return " + (_Resp3 ? Scalar(2) : Any(2)));
                return;
            }
            if (kind == 3)
            {
                string[] shapes = new string[] { "{ok = " + Str(1) + "}", "{err = " + Str(1) + "}", "{double = " + Num(1) + "}", "redis.status_reply(" + Str(1) + ")", "redis.error_reply(" + Str(1) + ")", "{map = {a = " + Scalar(1) + "}}", "{set = {a = true}}", "{big_number = " + Str(1) + "}", "{verbatim_string = {format = 'txt', string = " + Str(1) + "}}" };
                Line("return " + Pick(shapes));
                return;
            }
            StringBuilder values = new StringBuilder("return {");
            for (int i = 0; i < _Names.Count; i++)
            {
                if (i > 0) values.Append(", ");
                bool plain = _Types[i] == 'N' || _Types[i] == 'S' || (_Types[i] == 'B' && !Chance(20));
                values.Append(plain || (!_Resp3 && Chance(30)) ? _Names[i] : "D(" + _Names[i] + ")");
            }
            Line(values.Append('}').ToString());
        }

        private string ErrorValue()
        {
            switch (_Random.Next(8))
            {
                case 0: return Num(1);
                case 1: return "{err = " + Str(1) + "}";
                case 2: return "{err = 'ERR " + Pick("x", "a b", "%s") + "'}";
                case 3: return Pick("nil", "true", "{}", "{1, 2}", "{ok = 'fine'}", "{err = 5}");
                default: return Str(1);
            }
        }

        #endregion

        #region Private-Methods-Expressions

        private string Num(int depth)
        {
            if (Chance(2)) return Wrong();
            string? variable = Variable('N');
            if (depth <= 0 || Chance(25)) return variable != null && Chance(60) ? variable : "(" + Pick(_Numbers) + ")";
            switch (_Random.Next(16))
            {
                case 0:
                case 1:
                case 2:
                case 3: return "(" + Num(depth - 1) + " " + Pick(_Arithmetic) + " " + Num(depth - 1) + ")";
                // The last digit of a power belongs to the C library, so no more than tostring shows goes on.
                case 4: return "tonumber(T(" + Num(depth - 1) + " ^ " + _Random.Next(0, 4) + "))";
                case 5: return "(- " + Num(depth - 1) + ")";
                case 6: return "#" + Wrap(Str(depth - 1));
                case 7: return Variable('T') != null ? "#" + Variable('T') : "0";
                case 8: return "math." + Pick(_MathOne) + "(" + Num(depth - 1) + ")";
                case 9: return "math." + Pick(_MathTwo) + "(" + Num(depth - 1) + ", " + Num(depth - 1) + ")";
                case 10: return "(tonumber(" + Str(depth - 1) + (Chance(30) ? ", " + _Random.Next(2, 37) : String.Empty) + ") or " + Num(0) + ")";
                case 11: return "(string.byte(" + Str(depth - 1) + ", " + _Random.Next(-2, 4) + ") or 0)";
                case 12: return "bit." + Pick(_BitTwo) + "(" + Num(depth - 1) + ", " + Num(depth - 1) + ")";
                case 13: return "bit." + Pick(_BitOne) + "(" + Num(depth - 1) + ")";
                case 14: return "select('#', " + (_Varargs && Chance(50) ? "..." : Any(depth - 1) + ", nil") + ")";
                default: return "(" + Wrap(Str(depth - 1)) + " + " + Num(depth - 1) + ")";
            }
        }

        private string Str(int depth)
        {
            if (Chance(2)) return Wrong();
            string? variable = Variable('S');
            if (depth <= 0 || Chance(25)) return variable != null && Chance(60) ? variable : Pick(_Strings);
            switch (_Random.Next(20))
            {
                case 0:
                case 1: return "(" + Str(depth - 1) + " .. " + Str(depth - 1) + ")";
                case 2: return "(" + Str(depth - 1) + " .. " + Num(depth - 1) + ")";
                case 3: return "T(" + Scalar(depth - 1) + ")";
                case 4: return "string.sub(" + Str(depth - 1) + ", " + _Random.Next(-4, 5) + (Chance(60) ? ", " + _Random.Next(-3, 6) : String.Empty) + ")";
                case 5: return "string.rep(" + Str(depth - 1) + ", " + _Random.Next(-1, 4) + ")";
                case 6: return "string." + Pick("upper", "lower", "reverse") + "(" + Str(depth - 1) + ")";
                case 7:
                case 8: return "string.format('" + Pick(_Formats) + "', " + (Chance(70) ? Num(depth - 1) : Str(depth - 1)) + ")";
                case 9: return "(string.gsub(" + Str(depth - 1) + ", " + Pattern() + ", " + Pick("'<%0>'", "'%1'", "''", "function(a) return D(a) end", "{a = 'A', b = false}", "'%2'", "'%'") + (Chance(20) ? ", 1" : String.Empty) + "))";
                case 10: return "D({string.match(" + Str(depth - 1) + ", " + Pattern() + ")})";
                case 11: return "table.concat(" + Table(depth - 1) + ", " + Pick("','", "''", "'\\0'") + ")";
                case 12: return "redis.sha1hex(" + Str(depth - 1) + ")";
                case 13: return "cjson.encode(O(" + (Chance(50) ? Table(depth - 1) : Scalar(depth - 1)) + "))";
                case 14: return "cmsgpack.pack(O(" + (Chance(50) ? Table(depth - 1) : Scalar(depth - 1)) + "))";
                case 15: return "type(" + Any(depth - 1) + ")";
                case 16: return "string.char(" + _Random.Next(0, 256) + ", " + _Random.Next(32, 127) + ")";
                case 17: return "struct.pack('" + Pick(">I4", "<d", ">h", "z", "Bc0", "<i8", "f") + "', " + Scalar(depth - 1) + ")";
                case 18: return "bit.tohex(" + Num(depth - 1) + ")";
                default: return "D(" + Any(depth - 1) + ")";
            }
        }

        private string Bool(int depth)
        {
            string? variable = Variable('B');
            if (depth <= 0 || Chance(15)) return variable != null && Chance(60) ? variable : Pick("true", "false");
            switch (_Random.Next(8))
            {
                case 0:
                case 1: return "(" + Num(depth - 1) + " " + Pick(_Comparisons) + " " + Num(depth - 1) + ")";
                case 2:
                case 3: return "(" + Str(depth - 1) + " " + Pick(_Comparisons) + " " + Str(depth - 1) + ")";
                case 4: return "(not " + Any(depth - 1) + ")";
                case 5: return "(" + Any(depth - 1) + " == " + Any(depth - 1) + ")";
                case 6: return "(" + Bool(depth - 1) + " and " + Bool(depth - 1) + ")";
                default: return "(" + Bool(depth - 1) + " or " + Bool(depth - 1) + ")";
            }
        }

        private string Table(int depth)
        {
            string? variable = Variable('T');
            if (variable != null && Chance(50)) return variable;
            if (depth > 0 && Chance(15)) return "cjson.decode('[1,\"a\",2.5,true,[1,[]]]')";
            if (depth > 0 && Chance(15)) return "{cmsgpack.unpack(cmsgpack.pack(" + Scalar(depth - 1) + ", " + Scalar(depth - 1) + "))}";
            StringBuilder items = new StringBuilder("{");
            for (int i = _Random.Next(5); i > 0; i--) items.Append(Scalar(depth - 1)).Append(i > 1 ? ", " : String.Empty);
            return items.Append('}').ToString();
        }

        private string Scalar(int depth)
        {
            // Never nil, so that a list of them has no holes.
            int kind = _Random.Next(9);
            return kind < 4 ? Num(depth) : kind < 8 ? Str(depth) : Bool(depth);
        }

        private string Any(int depth)
        {
            string? variable = Variable('X');
            if (variable != null && Chance(50)) return variable;
            switch (_Random.Next(10))
            {
                case 0: return Table(depth);
                case 1: return "nil";
                case 2: return depth > 0 ? "(" + Any(depth - 1) + " or " + Scalar(depth - 1) + ")" : "nil";
                case 3: return depth > 0 ? "(" + Any(depth - 1) + " and " + Scalar(depth - 1) + ")" : "false";
                default: return Scalar(depth);
            }
        }

        private string Wrong()
        {
            // A value of the wrong type, for the error text.
            switch (_Random.Next(7))
            {
                case 0: return "nil";
                case 1: return "{}";
                case 2: return "true";
                case 3: return "nope";
                case 4: return "p.x.y";
                case 5: return "p";
                default: return Variable('X') ?? "D";
            }
        }

        private string Pattern()
        {
            return Pick(_Patterns);
        }

        #endregion

        #region Private-Methods

        private static string Wrap(string text)
        {
            return "(" + text + ")";
        }

        private void Line(string text)
        {
            _Text.Append(text).Append('\n');
        }

        private void Declare(char type, string value)
        {
            string name = Name();
            Line("local " + name + " = " + value);
            Add(name, type);
        }

        private string Name()
        {
            _Next++;
            return "v" + _Next.ToString(CultureInfo.InvariantCulture);
        }

        private void Add(string name, char type)
        {
            _Names.Add(name);
            _Types.Add(type);
        }

        private string? Variable(char type)
        {
            int count = 0;
            string? chosen = null;
            for (int i = 0; i < _Types.Count; i++)
            {
                if (_Types[i] != type) continue;
                count++;
                if (_Random.Next(count) == 0) chosen = _Names[i];
            }
            return chosen;
        }

        private bool Chance(int percent)
        {
            return _Random.Next(100) < percent;
        }

        private string Pick(params string[] options)
        {
            return options[_Random.Next(options.Length)];
        }

        #endregion
    }
}
