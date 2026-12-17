namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Random scripts that use only the keys they declare, in the small part of Lua that lets a script run beside other commands.
    /// The same seed and prefix always give the same scripts.
    /// </summary>
    internal sealed class SharedScriptGenerator
    {
        #region Internal-Members

        /// <summary>
        /// The keys of the last script.
        /// </summary>
        internal List<string> Keys { get; } = new List<string>();

        /// <summary>
        /// The arguments of every script.
        /// </summary>
        internal string[] Arguments { get; }

        #endregion

        #region Private-Members

        private static readonly string[] _Numbers = new string[] { "0", "1", "2", "7", "-1", "0.5", "-2.25", "1e15", "123456789", "0x1F", "2147483648", "1/3" };
        private static readonly string[] _Strings = new string[] { "''", "'a'", "'10'", "'m1'", "'f1'", "'-3.5'", "'x y'", "'\\0z'", "'\\255'" };

        private readonly Random _Random;
        private readonly RespFuzzGenerator _Commands;
        private readonly string _Prefix;
        private readonly string _Label;
        private readonly List<string> _Values = new List<string>();
        private readonly StringBuilder _Text = new StringBuilder();
        private string? _Number = null;
        private string? _String = null;
        private int _Next = 0;
        private bool _Core = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="seed">Seed.</param>
        /// <param name="prefix">Key prefix of the session, ending in a colon.</param>
        internal SharedScriptGenerator(int seed, string prefix)
        {
            _Prefix = prefix ?? throw new ArgumentNullException(nameof(prefix));
            _Label = prefix.Replace(":", String.Empty, StringComparison.Ordinal);
            _Random = new Random(seed);
            _Commands = new RespFuzzGenerator(seed, prefix, Array.Empty<string>());
            Arguments = new string[] { _Label, "5", "-2.5", "abc", "m1", "" };
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The next script.
        /// </summary>
        /// <returns>Lua source.</returns>
        internal string Next()
        {
            _Text.Clear();
            _Values.Clear();
            Keys.Clear();
            _Number = null;
            _String = null;
            _Next = 0;
            _Core = Chance(80);
            for (int i = _Random.Next(2, 9); i > 0; i--) Statement();
            if (Chance(8)) Line("error(" + Words() + ")");
            else Line("return {" + String.Join(", ", _Values) + "}");
            return _Text.ToString();
        }

        #endregion

        #region Private-Methods

        private void Statement()
        {
            int kind = _Random.Next(100);
            if (kind < 55)
            {
                Command(true);
            }
            else if (kind < 68)
            {
                Line("if " + Number() + " " + Pick("<", "<=", "==", "~=") + " " + Number() + " then");
                Command(false);
                if (Chance(50))
                {
                    Line("else");
                    Command(false);
                }
                Line("end");
            }
            else if (kind < 80)
            {
                Loop();
            }
            else if (kind < 90)
            {
                string name = Name();
                Line("local " + name + " = " + Number() + " " + Pick("+", "-", "*", "/", "%") + " " + Number());
                _Number = name;
                _Values.Add("tostring(" + name + ")");
            }
            else
            {
                string name = Name();
                Line("local " + name + " = " + Words() + " .. " + Words());
                _String = name;
                _Values.Add(name);
            }
        }

        private void Loop()
        {
            switch (_Random.Next(3))
            {
                case 0:
                    Line("for i = 1, " + _Random.Next(1, 4).ToString(CultureInfo.InvariantCulture) + " do");
                    Command(false);
                    break;
                case 1:
                    if (Keys.Count == 0) Command(false);
                    Line("for i, key in ipairs(KEYS) do");
                    Line("redis.pcall(" + Pick("'exists', key", "'type', key", "'append', key, i", "'expire', key, 100000", "'persist', key", "'del', key") + ")");
                    break;
                default:
                    string target = Key(_Prefix + Pick("list0", "list1", "set0", "str1"));
                    Line("for _, value in ipairs(ARGV) do");
                    Line("redis.pcall(" + Pick("'rpush'", "'sadd'", "'append'", "'incrby'") + ", " + target + ", value)");
                    break;
            }
            Line("end");
        }

        private void Command(bool keep)
        {
            RespFuzzCommand command = _Commands.Next();
            while (command.Compare == RespFuzzCompareEnum.Near || command.Args[0] == "INCRBYFLOAT" || command.Args[0] == "HINCRBYFLOAT" || (_Core && RunsAlone(command.Args[0]))) command = _Commands.Next();
            StringBuilder call = new StringBuilder(Chance(85) ? "redis.pcall(" : "redis.call(");
            for (int i = 0; i < command.Args.Length; i++)
            {
                if (i > 0) call.Append(", ");
                string argument = command.Args[i];
                int label = argument.IndexOf(_Label, StringComparison.Ordinal);
                if (argument.StartsWith(_Prefix, StringComparison.Ordinal)) call.Append(Key(argument));
                else if (label >= 0) call.Append(LuaScriptGenerator.Quote(argument.Substring(0, label))).Append(" .. ARGV[1]");
                else if (LuaScriptGenerator.IsFree(command.Args, i) && Chance(20)) call.Append(Chance(50) ? Number() : Words());
                else call.Append(LuaScriptGenerator.Quote(argument));
            }
            call.Append(')');
            if (!keep)
            {
                Line(call.ToString());
                return;
            }
            string name = Name();
            Line("local " + name + " = " + call);
            // Only the length of what has no order.
            _Values.Add(command.Compare == RespFuzzCompareEnum.Exact && !command.Args[0].StartsWith("SORT", StringComparison.Ordinal) ? name : "(type(" + name + ") == 'table' and #" + name + " or tostring(" + name + "))");
        }

        // The modules' commands, and the few others that the analysis does not know.
        private static bool RunsAlone(string command)
        {
            return command.Contains('.') || command.StartsWith('V') || command.StartsWith("SORT", StringComparison.Ordinal) || command == "BITOP";
        }

        private string Key(string key)
        {
            int index = Keys.IndexOf(key);
            if (index < 0)
            {
                index = Keys.Count;
                Keys.Add(key);
            }
            return "KEYS[" + (index + 1).ToString(CultureInfo.InvariantCulture) + "]";
        }

        private string Number()
        {
            if (_Number != null && Chance(40)) return _Number;
            return Chance(25) ? "tonumber(ARGV[" + Pick("2", "3") + "])" : "(" + Pick(_Numbers) + ")";
        }

        private string Words()
        {
            if (_String != null && Chance(40)) return _String;
            return Chance(30) ? "ARGV[" + _Random.Next(2, 7).ToString(CultureInfo.InvariantCulture) + "]" : Pick(_Strings);
        }

        private string Name()
        {
            return "v" + (++_Next).ToString(CultureInfo.InvariantCulture);
        }

        private bool Chance(int percent)
        {
            return _Random.Next(100) < percent;
        }

        private string Pick(params string[] values)
        {
            return values[_Random.Next(values.Length)];
        }

        private void Line(string text)
        {
            _Text.Append(text).Append('\n');
        }

        #endregion
    }
}
