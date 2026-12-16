namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Makes scripts by changing and joining real ones. The same seed gives the same scripts.
    /// </summary>
    internal sealed class LuaScriptMutator
    {
        #region Private-Members

        private static readonly string[] _Words = new string[]
        {
            "nil", "true", "false", "0", "-1", "1e308", "0/0", "1/0", "2^53", "2^31", "-2^63", "''", "'a'", "'%'", "'[a'", "'(%w+)'", "'%b()'", "'\\0\\255'", "{}", "{1, nil, 3}", "...", "#", "-", "not",
            "..", "==", "<", "<=", "^", "%", "(", ")", "{", "}", "[", "]", ",", ";", "=", ":", ".", "and", "or", "if", "then", "else", "elseif", "end", "do", "while", "for", "in", "repeat", "until", "function", "local",
            "return", "break", "t", "x", "self", "_G", "KEYS", "ARGV", "wait()", "pcall", "xpcall", "error", "select", "unpack", "type", "tostring", "tonumber", "next", "pairs", "ipairs", "rawget", "rawset", "rawequal",
            "setmetatable", "getmetatable", "load", "loadstring", "assert", "collectgarbage", "coroutine.create", "coroutine.wrap", "coroutine.yield", "coroutine.resume", "coroutine.status", "coroutine.running",
            "string.rep", "string.sub", "string.format", "string.gsub", "string.gmatch", "string.find", "string.match", "string.byte", "string.char", "string.dump", "table.concat", "table.insert", "table.remove",
            "table.sort", "table.maxn", "table.getn", "table.foreach", "table.foreachi", "math.floor", "math.random", "math.randomseed", "math.ldexp", "math.frexp", "math.modf", "__index", "__newindex", "__call",
            "__add", "__concat", "__eq", "__lt", "__le", "__tostring", "__metatable", "__mode", "__len", "__unm", "--[[", "]]", "\"", "'", "\\", "\n"
        };

        private static readonly Regex _Tokens = new Regex("\\s+|[A-Za-z_][A-Za-z_0-9.]*|[0-9][0-9a-zA-Z.]*|'[^'\\n]*'|\"[^\"\\n]*\"|\\.\\.\\.?|[=<>~]=|.", RegexOptions.Singleline);
        private readonly Random _Random;
        private readonly List<string[]> _Sources = new List<string[]>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="seed">Seed.</param>
        internal LuaScriptMutator(int seed)
        {
            _Random = new Random(seed);
            foreach (string line in Text("hostile.txt").Split('\n'))
            {
                int tab = line.IndexOf('\t');
                if (tab > 0 && line[0] != '#') _Sources.Add(Split(line.Substring(tab + 1)));
            }
            string[] probes = Text("probes.txt").Split('\n').Where(l => l.Length > 0 && l[0] != '#').ToArray();
            foreach (string probe in probes) _Sources.Add(Split(probe));
            foreach (string name in ScriptFixtures.CorpusNames())
            {
                byte[] bytes = ScriptFixtures.Read(name);
                if (bytes.Length < 4000) _Sources.Add(Split(Encoding.Latin1.GetString(bytes)));
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Make the next script.
        /// </summary>
        /// <returns>Source text with one character per byte.</returns>
        internal string Next()
        {
            List<string> tokens = new List<string>(Pick());
            int changes = 1 + _Random.Next(6);
            for (int i = 0; i < changes && tokens.Count > 0; i++)
            {
                int at = _Random.Next(tokens.Count);
                switch (_Random.Next(8))
                {
                    case 0:
                        tokens.RemoveAt(at);
                        break;
                    case 1:
                        tokens.Insert(at, " " + Word() + " ");
                        break;
                    case 2:
                    case 3:
                        tokens[at] = " " + Word() + " ";
                        break;
                    case 4:
                        int other = _Random.Next(tokens.Count);
                        string swapped = tokens[at];
                        tokens[at] = tokens[other];
                        tokens[other] = swapped;
                        break;
                    case 5:
                        tokens.InsertRange(at, tokens.Skip(_Random.Next(tokens.Count)).Take(_Random.Next(20)).ToArray());
                        break;
                    case 6:
                        string[] donor = Pick();
                        tokens.InsertRange(at, donor.Skip(_Random.Next(donor.Length)).Take(_Random.Next(30)));
                        break;
                    default:
                        tokens.Insert(at, ((char)_Random.Next(256)).ToString());
                        break;
                }
            }
            return String.Concat(tokens);
        }

        #endregion

        #region Private-Methods

        private static string Text(string name) => Encoding.Latin1.GetString(ScriptFixtures.Read(name));

        private static string[] Split(string source) => _Tokens.Matches(source).Select(m => m.Value).ToArray();

        private string Word() => _Words[_Random.Next(_Words.Length)];

        private string[] Pick() => _Sources[_Random.Next(_Sources.Count)];

        #endregion
    }
}
