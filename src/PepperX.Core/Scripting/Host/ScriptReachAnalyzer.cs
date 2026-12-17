namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.CodeAnalysis.Compilation;
    using PepperX.Core.Scripting.Lua.Internal;

    /// <summary>
    /// Decides from the source whether a script can leave its database. The answer "cannot" is certain: it needs every command
    /// name to be a literal, called directly or through a local alias. Any other use of <c>redis</c>, the table of globals, or code
    /// made at run time gives a reason why the script may leave.
    /// </summary>
    internal static class ScriptReachAnalyzer
    {
        #region Internal-Methods

        /// <summary>
        /// Analyze a script that compiles.
        /// </summary>
        /// <param name="state">State whose budget pays for the work.</param>
        /// <param name="tokens">The script's tokens, see <see cref="Scan"/>.</param>
        /// <param name="commands">Gets the name of every command that the script can call, in upper case. It is complete only when the script
        /// cannot leave its database. Or null.</param>
        /// <returns>Why the script may leave its database, or null when it cannot.</returns>
        internal static string? Analyze(LuaState state, List<Token> tokens, ICollection<string>? commands = null)
        {
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(tokens);

            HashSet<string> aliases = new HashSet<string>(StringComparer.Ordinal);
            HashSet<int> declarations = new HashSet<int>();
            for (int i = 0; i + 5 < tokens.Count; i++)
            {
                // local name = redis.call, with nothing after it that would call it or index it
                if (tokens[i].T != Scanner.TkLocal || tokens[i + 1].T != Scanner.TkName || tokens[i + 2].T != '=' || !IsCall(tokens, i + 3)) continue;
                int next = i + 6 < tokens.Count ? tokens[i + 6].T : Scanner.TkEos;
                if (next != ';' && next != Scanner.TkEos && next != Scanner.TkName && (next < Scanner.TkAnd || next > Scanner.TkWhile || next == Scanner.TkAnd || next == Scanner.TkOr)) continue;
                aliases.Add(tokens[i + 1].S);
                declarations.Add(i + 1);
                declarations.Add(i + 3);
            }

            for (int i = 0; i < tokens.Count; i++)
            {
                state.Budget.Spend(1);
                if (tokens[i].T != Scanner.TkName || declarations.Contains(i)) continue;
                if (i > 0 && (tokens[i - 1].T == '.' || tokens[i - 1].T == ':')) continue;

                string name = tokens[i].S;
                int arguments;
                if (name == "redis")
                {
                    if (i + 2 >= tokens.Count || tokens[i + 1].T != '.' || tokens[i + 2].T != Scanner.TkName) return "it uses the redis table as a value";
                    if (!IsCall(tokens, i)) continue;
                    arguments = i + 3;
                    // pcall(redis.call, 'get', key)
                    if (i >= 2 && tokens[i - 1].T == '(' && tokens[i - 2].T == Scanner.TkName && tokens[i - 2].S == "pcall" && tokens[i + 3].T == ',')
                    {
                        string? passed = CheckCommand(tokens, i + 4, commands);
                        if (passed != null) return passed;
                        continue;
                    }
                }
                else if (aliases.Contains(name))
                {
                    arguments = i + 1;
                }
                else if (name == "_G" || name == "load" || name == "loadstring")
                {
                    return "it uses " + name;
                }
                else
                {
                    continue;
                }

                if (arguments < tokens.Count && tokens[arguments].T == '(') arguments++;
                else if (arguments >= tokens.Count || tokens[arguments].T != Scanner.TkString) return "it uses redis.call as a value";
                string? reason = CheckCommand(tokens, arguments, commands);
                if (reason != null) return reason;
            }
            return null;
        }

        /// <summary>
        /// Split a script that compiles into its tokens.
        /// </summary>
        /// <param name="state">State whose budget pays for the work.</param>
        /// <param name="source">Source, one character for each byte, without its <c>#!</c> line.</param>
        /// <returns>Tokens, without the one for the end.</returns>
        internal static List<Token> Scan(LuaState state, string source)
        {
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(source);
            List<Token> tokens = new List<Token>();
            using StringInternPool names = new StringInternPool(4);
            Scanner scanner = new Scanner
            {
                R = new TextReader(source),
                Current = Scanner.InitialState,
                LineNumber = 1,
                LastLine = 1,
                LookAheadToken = new Token(0, Scanner.TkEos),
                L = state,
                Source = "@user_script",
                StringPool = names
            };
            try
            {
                scanner.Next();
                while (scanner.T != Scanner.TkEos)
                {
                    tokens.Add(scanner.Token);
                    scanner.Next();
                }
            }
            finally
            {
                scanner.Buffer.Dispose();
            }
            return tokens;
        }

        #endregion

        #region Private-Methods

        private static bool IsCall(List<Token> tokens, int index)
        {
            return index + 2 < tokens.Count
                && tokens[index].T == Scanner.TkName && tokens[index].S == "redis"
                && tokens[index + 1].T == '.'
                && tokens[index + 2].T == Scanner.TkName && (tokens[index + 2].S == "call" || tokens[index + 2].S == "pcall");
        }

        private static string? CheckCommand(List<Token> tokens, int index, ICollection<string>? commands)
        {
            const string computed = "it computes a command name at run time";
            if (index >= tokens.Count || tokens[index].T != Scanner.TkString) return computed;
            string command = tokens[index].S.ToUpperInvariant();
            // After a name in parentheses only a comma or the closing parenthesis leaves it as it is written. After a name without
            // parentheses any token may follow, and none of them can change the name.
            bool parenthesized = index > 0 && (tokens[index - 1].T == '(' || tokens[index - 1].T == ',');
            if (parenthesized && (index + 1 >= tokens.Count || (tokens[index + 1].T != ',' && tokens[index + 1].T != ')'))) return computed;
            commands?.Add(command);

            switch (command)
            {
                case "SELECT":
                case "MOVE":
                case "FLUSHALL":
                case "SWAPDB":
                    return "it calls " + command;
                case "COPY":
                    return parenthesized && CopyStays(tokens, index + 1) ? null : "it calls COPY with arguments that may name a database";
                default:
                    return null;
            }
        }

        // Whether COPY's arguments are a source, a destination, and then only literals other than DB.
        private static bool CopyStays(List<Token> tokens, int index)
        {
            int argument = 0;
            int depth = 0;
            for (int i = index; i < tokens.Count; i++)
            {
                int type = tokens[i].T;
                if (depth == 0 && type == ')')
                {
                    // A call or ... as the last argument can give more than one value.
                    return tokens[i - 1].T != ')' && tokens[i - 1].T != Scanner.TkDots && tokens[i - 1].T != '}' && (argument <= 2 || tokens[i - 1].T == Scanner.TkString);
                }
                if (depth == 0 && type == ',')
                {
                    argument++;
                    continue;
                }
                if (type == '(' || type == '{' || type == '[') depth++;
                else if (type == ')' || type == '}' || type == ']') depth--;
                if (argument > 2 && (type != Scanner.TkString || String.Equals(tokens[i].S, "DB", StringComparison.OrdinalIgnoreCase))) return false;
            }
            return false;
        }

        #endregion
    }
}
