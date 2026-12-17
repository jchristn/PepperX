namespace PepperX.Core.Scripting.Host
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Scripting.Lua;
    using PepperX.Core.Scripting.Lua.CodeAnalysis.Compilation;

    /// <summary>
    /// Decides from the source whether a script touches only the keys in <c>KEYS</c>, and is short. Such a script can hold the
    /// locks of those keys, as <c>EXEC</c> does, instead of its whole database.
    /// <para>
    /// It reads the script with a grammar that has only what is known to be harmless: every other construct, name, function,
    /// or command gives a reason why the script runs alone. So a construct that nobody thought of is safe. <c>KEYS</c> cannot
    /// change or be passed on, and neither can the functions that call commands.
    /// </para>
    /// <para>
    /// The locks of keys are shared by all databases, so a script that runs long must not hold them. The grammar has no
    /// functions, no <c>while</c> or <c>repeat</c>, no loop in a loop, and no pattern matching. It counts the operations, and those
    /// whose time grows with a text, such as a comparison. Before its first write a script can also be stopped and run again.
    /// After it that is not possible, so from there on the count has to be enough, and texts are no longer built.
    /// </para>
    /// </summary>
    internal sealed class ScriptSharingAnalyzer
    {
        #region Private-Members

        private const int _MaxTokens = 32768;
        private const int _MaxDepth = 64;
        private const int _MaxLocals = 100;

        private static readonly HashSet<string> _Functions = new HashSet<string>(StringComparer.Ordinal)
        {
            "tonumber", "tostring", "type", "select", "next", "error", "assert", "unpack",
            "string.sub", "string.len", "string.lower", "string.upper", "string.byte", "string.char", "string.reverse", "string.format",
            "table.insert", "table.remove", "table.concat", "table.getn",
            "math.abs", "math.ceil", "math.floor", "math.max", "math.min", "math.fmod", "math.modf", "math.pow", "math.sqrt", "math.exp",
            "math.log", "math.log10", "math.random", "math.randomseed", "math.huge", "math.pi",
            "cjson.encode", "cjson.decode", "cjson.null", "cmsgpack.pack", "cmsgpack.unpack", "struct.pack", "struct.unpack", "struct.size", "os.clock",
            "bit.tobit", "bit.tohex", "bit.bnot", "bit.band", "bit.bor", "bit.bxor", "bit.lshift", "bit.rshift", "bit.arshift", "bit.rol", "bit.ror", "bit.bswap",
            "redis.error_reply", "redis.status_reply", "redis.sha1hex", "redis.log", "redis.setresp", "redis.replicate_commands",
            "redis.LOG_DEBUG", "redis.LOG_VERBOSE", "redis.LOG_NOTICE", "redis.LOG_WARNING", "redis.REDIS_VERSION", "redis.REDIS_VERSION_NUM"
        };
        // Their time does not grow with the length of a text. Only these may be in a loop.
        private static readonly HashSet<string> _SmallFunctions = new HashSet<string>(StringComparer.Ordinal)
        {
            "tonumber", "tostring", "type", "select", "next", "error", "assert", "string.len", "table.insert", "table.remove", "table.getn",
            "cjson.null", "os.clock", "redis.error_reply", "redis.status_reply", "redis.setresp", "redis.replicate_commands",
            "redis.LOG_DEBUG", "redis.LOG_VERBOSE", "redis.LOG_NOTICE", "redis.LOG_WARNING", "redis.REDIS_VERSION", "redis.REDIS_VERSION_NUM"
        };
        // They neither convert their arguments to numbers nor copy them.
        private static readonly HashSet<string> _FreeFunctions = new HashSet<string>(StringComparer.Ordinal)
        {
            "tostring", "type", "select", "next", "error", "assert", "string.len", "table.insert", "table.remove", "table.getn", "os.clock", "redis.setresp", "redis.replicate_commands"
        };
        // Their result can be much longer than any text that the script has.
        private static readonly HashSet<string> _Builders = new HashSet<string>(StringComparer.Ordinal)
        {
            "table.concat", "string.format", "format", "cjson.encode", "cjson.decode", "cmsgpack.pack", "cmsgpack.unpack", "struct.pack", "struct.unpack"
        };
        private static readonly HashSet<string> _Tables = new HashSet<string>(StringComparer.Ordinal) { "string", "table", "math", "cjson", "cmsgpack", "struct", "os", "bit", "redis" };
        private static readonly HashSet<string> _Methods = new HashSet<string>(StringComparer.Ordinal) { "sub", "len", "lower", "upper", "byte", "reverse", "format" };

        private readonly List<Token> _Tokens;
        private readonly LuaState _State;
        private readonly List<ScriptLocal> _Locals = new List<ScriptLocal>();
        private int _Index = 0;
        private int _Depth = 0;
        private bool _InLoop = false;
        private bool _InProtectedCall = false;
        private ScriptLocal? _LoopIndex = null;
        private ScriptLocal? _LoopKey = null;
        private int _Calls = 0;
        private int _LargeCalls = 0;
        private int _LargeFunctions = 0;
        private bool _ReadsElements = false;
        private bool _ReadsValues = false;
        private bool _LoopsOverArguments = false;
        private readonly HashSet<int> _Texts;
        private int _Declarations = 0;
        private int _Operations = 0;
        private int _TextWork = 0;
        private int _LateFunctions = 0;
        private int _Writes = 0;
        private bool _BuildsTexts = false;
        private string? _Function = null;
        private string? _Reason = null;

        #endregion

        #region Constructors-and-Factories

        private ScriptSharingAnalyzer(LuaState state, List<Token> tokens, HashSet<int> texts)
        {
            _Texts = texts;
            _State = state;
            _Tokens = tokens;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Analyze a script that compiles.
        /// </summary>
        /// <param name="state">State whose budget pays for the work.</param>
        /// <param name="tokens">The script's tokens, without its <c>#!</c> line.</param>
        /// <returns>Why the script has to run alone in its database, or null when its keys are enough.</returns>
        internal static ScriptSharing Analyze(LuaState state, List<Token> tokens)
        {
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(tokens);
            if (tokens.Count > _MaxTokens) return new ScriptSharing { ExclusiveReason = "it is too long to analyze" };
            ScriptSharingAnalyzer analyzer = new ScriptSharingAnalyzer(state, tokens, new HashSet<int>());
            analyzer.Block();
            // A variable that looked like a number also gets a text somewhere, so look again with that known.
            for (int known = 0; analyzer._Reason == null && analyzer._Texts.Count > known;)
            {
                known = analyzer._Texts.Count;
                analyzer = new ScriptSharingAnalyzer(state, tokens, analyzer._Texts);
                analyzer.Block();
            }
            if (analyzer._Reason == null && analyzer._Index < tokens.Count) analyzer.Fail("it has code that the analysis does not know");
            return new ScriptSharing
            {
                ExclusiveReason = analyzer._Reason,
                ReadsWholeValues = analyzer._ReadsValues || (analyzer._ReadsElements && analyzer._LargeFunctions > 0),
                LoopsOverArguments = analyzer._LoopsOverArguments,
                ReadsElements = analyzer._ReadsElements,
                Writes = analyzer._Writes,
                BuildsTexts = analyzer._BuildsTexts
            };
        }

        #endregion

        #region Private-Methods

        // After a failure every token is the end of the script, so that all methods return soon.
        private void Fail(string reason)
        {
            _Reason ??= reason;
        }

        // The reason goes to traces, so a long or strange text of the script does not.
        private static string Shown(string name)
        {
            bool plain = name.Length > 0 && name.Length <= 32;
            foreach (char c in name) plain = plain && (Char.IsAsciiLetterOrDigit(c) || c == '_' || c == '.');
            return plain ? name : "something with an unusual name";
        }

        private int Peek(int offset = 0)
        {
            return _Reason != null || _Index + offset >= _Tokens.Count ? Scanner.TkEos : _Tokens[_Index + offset].T;
        }

        private string Text(int offset = 0)
        {
            return _Reason != null || _Index + offset >= _Tokens.Count ? String.Empty : _Tokens[_Index + offset].S;
        }

        private void Advance(int count = 1)
        {
            _State.Budget.Spend(1);
            _Index += count;
            _Operations += _InLoop ? count * ScriptSharingLimits.MaxRounds : count;
            if (_Operations > ScriptSharingLimits.MaxOperations) Fail("it has too many operations");
        }

        private bool Accept(int type)
        {
            if (Peek() != type) return false;
            Advance();
            return true;
        }

        private void Expect(int type)
        {
            if (!Accept(type)) Fail("it has code that the analysis does not know");
        }

        private ScriptLocal? Local(string name)
        {
            _State.Budget.Spend(1 + (_Locals.Count / 16));
            for (int i = _Locals.Count - 1; i >= 0; i--)
            {
                if (String.Equals(_Locals[i].Name, name, StringComparison.Ordinal)) return _Locals[i];
            }
            return null;
        }

        private void Declare(string name, ScriptValueEnum kind)
        {
            if (_Locals.Count >= _MaxLocals) Fail("it has too many local variables to analyze");
            int declaration = _Declarations++;
            if (kind == ScriptValueEnum.Literal || (kind == ScriptValueEnum.NoText && _Texts.Contains(declaration))) kind = ScriptValueEnum.Value;
            _Locals.Add(new ScriptLocal(name, kind, declaration));
        }

        private bool IsGlobal(int offset, string name)
        {
            return Peek(offset) == Scanner.TkName && Text(offset) == name && Local(name) == null;
        }

        // KEYS or ARGV
        private bool IsArguments(int offset)
        {
            return IsGlobal(offset, "KEYS") || IsGlobal(offset, "ARGV");
        }

        private void Block()
        {
            if (++_Depth > _MaxDepth) Fail("it is nested too deep to analyze");
            int locals = _Locals.Count;
            while (true)
            {
                int type = Peek();
                if (type == Scanner.TkEos || type == Scanner.TkEnd || type == Scanner.TkElse || type == Scanner.TkElseif) break;
                Statement(type);
            }
            _Locals.RemoveRange(locals, _Locals.Count - locals);
            _Depth--;
        }

        private void Statement(int type)
        {
            switch (type)
            {
                case ';':
                case Scanner.TkBreak:
                    Advance();
                    break;
                case Scanner.TkLocal:
                    LocalStatement();
                    break;
                case Scanner.TkIf:
                    IfStatement();
                    break;
                case Scanner.TkFor:
                    ForStatement();
                    break;
                case Scanner.TkDo:
                    Advance();
                    Block();
                    Expect(Scanner.TkEnd);
                    break;
                case Scanner.TkReturn:
                    Advance();
                    int next = Peek();
                    if (next != ';' && next != Scanner.TkEos && next != Scanner.TkEnd && next != Scanner.TkElse && next != Scanner.TkElseif) Expressions();
                    break;
                case Scanner.TkFunction:
                    Fail("it defines a function");
                    break;
                case Scanner.TkWhile:
                case Scanner.TkRepeat:
                    Fail("it has a loop that may not end");
                    break;
                case Scanner.TkName:
                case '(':
                    CallOrAssignment();
                    break;
                default:
                    Fail("it has code that the analysis does not know");
                    break;
            }
        }

        private void LocalStatement()
        {
            Advance();
            if (Peek() == Scanner.TkFunction) Fail("it defines a function");
            List<string> names = new List<string>();
            do
            {
                names.Add(Text());
                Expect(Scanner.TkName);
            }
            while (Accept(','));

            List<ScriptValueEnum> values = new List<ScriptValueEnum>();
            if (Accept('=')) values = Expressions(true);
            for (int i = 0; i < names.Count; i++)
            {
                ScriptValueEnum kind = ScriptValueEnum.Value;
                if (i < values.Count) kind = values[i];
                else if (values.Count > 0 && values[values.Count - 1] == ScriptValueEnum.Keys) kind = ScriptValueEnum.Keys;
                if (kind == ScriptValueEnum.Keys) kind = ScriptValueEnum.Key;
                else if (kind == ScriptValueEnum.Many) kind = ScriptValueEnum.Value;
                // The names exist only after the whole statement.
                Declare(names[i], kind);
            }
        }

        private void IfStatement()
        {
            do
            {
                Advance();
                Expression();
                Expect(Scanner.TkThen);
                Block();
            }
            while (Peek() == Scanner.TkElseif);
            if (Accept(Scanner.TkElse)) Block();
            Expect(Scanner.TkEnd);
        }

        private void ForStatement()
        {
            if (_InLoop) Fail("it has a loop in a loop");
            Advance();
            List<string> names = new List<string>();
            do
            {
                names.Add(Text());
                Expect(Scanner.TkName);
            }
            while (Accept(','));

            ScriptValueEnum element = ScriptValueEnum.Value;
            if (Accept('='))
            {
                LoopBound();
                Expect(',');
                LoopBound();
                if (Accept(',')) LoopStep();
            }
            else
            {
                // for i, key in ipairs(KEYS) do
                Expect(Scanner.TkIn);
                if ((!IsGlobal(0, "ipairs") && !IsGlobal(0, "pairs")) || Peek(1) != '(' || !IsArguments(2) || Peek(3) != ')') Fail("it has a loop over something other than KEYS or ARGV");
                if (Text(2) == "KEYS") element = ScriptValueEnum.Key;
                else _LoopsOverArguments = true;
                Advance(4);
            }

            Expect(Scanner.TkDo);
            int locals = _Locals.Count;
            for (int i = 0; i < names.Count; i++) Declare(names[i], i == 1 ? element : i == 0 ? ScriptValueEnum.NoText : ScriptValueEnum.Value);
            _InLoop = true;
            _LoopIndex = names.Count > 0 && _Reason == null ? _Locals[locals] : null;
            _LoopKey = element == ScriptValueEnum.Key && names.Count > 1 && _Reason == null ? _Locals[locals + 1] : null;
            Block();
            _InLoop = false;
            _LoopIndex = null;
            _LoopKey = null;
            _Locals.RemoveRange(locals, _Locals.Count - locals);
            Expect(Scanner.TkEnd);
        }

        // A number, #KEYS, or #ARGV
        private void LoopBound()
        {
            if (Peek() == '#' && IsArguments(1))
            {
                if (Text(1) == "ARGV") _LoopsOverArguments = true;
                Advance(2);
                return;
            }
            if (Peek() == '-' || LoopNumber() < 1) Fail("it has a loop whose length is not known");
        }

        private void LoopStep()
        {
            if (Math.Abs(LoopNumber()) < 1) Fail("it has a loop whose length is not known");
        }

        private double LoopNumber()
        {
            Accept('-');
            if (Peek() != Scanner.TkNumber)
            {
                Fail("it has a loop whose length is not known");
                return 0;
            }
            if (!(_Tokens[_Index].N <= ScriptSharingLimits.MaxRounds))
            {
                Fail("it has a loop of more than " + ScriptSharingLimits.MaxRounds + " rounds");
                return 0;
            }
            double number = _Tokens[_Index].N;
            Advance();
            return number;
        }

        private void CallOrAssignment()
        {
            List<ScriptLocal?> targets = new List<ScriptLocal?>();
            bool call = Target(targets);
            if (Peek() != '=' && Peek() != ',')
            {
                if (!call) Fail("it has code that the analysis does not know");
                return;
            }
            while (Accept(',')) Target(targets);
            Expect('=');
            List<ScriptValueEnum> values = Expressions();
            for (int i = 0; i < targets.Count; i++)
            {
                if (targets[i] != null && targets[i]!.Kind == ScriptValueEnum.NoText && (i >= values.Count || values[i] != ScriptValueEnum.NoText)) _Texts.Add(targets[i]!.Declaration);
            }
        }

        // A call, or a variable or field that can be assigned. Returns whether it is a call.
        private bool Target(List<ScriptLocal?> targets)
        {
            if (IsArguments(0)) Fail("it changes " + Text());
            if (Peek() == Scanner.TkName && (Peek(1) == '=' || Peek(1) == ','))
            {
                ScriptLocal? local = Local(Text());
                if (local == null) Fail("it sets a global variable");
                else if (ReferenceEquals(local, _LoopIndex)) Fail("it changes the variable of a loop");
                else if (local.Kind != ScriptValueEnum.Value && local.Kind != ScriptValueEnum.NoText) Fail("it changes the local variable " + Shown(local.Name) + ", which holds a key or a function");
                targets.Add(local);
                Advance();
                return false;
            }
            targets.Add(null);
            Operand(out bool call);
            return call;
        }

        private List<ScriptValueEnum> Expressions(bool functions = false)
        {
            List<ScriptValueEnum> kinds = new List<ScriptValueEnum>();
            do kinds.Add(Expression(functions));
            while (Accept(','));
            // Only the last can give more than one value.
            for (int i = 0; i < kinds.Count - 1; i++) kinds[i] = One(kinds[i]);
            return kinds;
        }

        private static ScriptValueEnum One(ScriptValueEnum kind)
        {
            return kind == ScriptValueEnum.Keys ? ScriptValueEnum.Key : kind == ScriptValueEnum.Many ? ScriptValueEnum.Value : kind;
        }

        // Order of evaluation does not matter: an operator costs at most what its neighbors on both sides say, and the result is a
        // new value.
        private ScriptValueEnum Expression(bool functions = false)
        {
            if (++_Depth > _MaxDepth) Fail("it is nested too deep to analyze");
            ScriptValueEnum left = UnaryAndOperand();
            ScriptValueEnum kind = left;
            bool operators = false;
            bool joins = false;
            bool used = false;
            bool text = false;
            int literals = 0;
            while (IsBinary(Peek()))
            {
                if (left == ScriptValueEnum.Call) break;
                int type = Peek();
                Advance();
                ScriptValueEnum right = UnaryAndOperand();
                if (right == ScriptValueEnum.Call) Fail("it uses redis.call as a value");
                bool consumes = type != Scanner.TkAnd && type != Scanner.TkOr;
                if (type == Scanner.TkConcat)
                {
                    LargeFunction("..");
                    joins = true;
                }
                else if (IsArithmetic(type))
                {
                    if (!IsNoText(left)) TextWork(ScriptSharingLimits.ConversionWork);
                    if (!IsNoText(right)) TextWork(ScriptSharingLimits.ConversionWork);
                }
                else if (consumes && !IsNoText(left) && !IsNoText(right))
                {
                    // Against a text in the source, the time is limited by that text, unless the neighbor is only part of a longer one.
                    if (left == ScriptValueEnum.Literal || right == ScriptValueEnum.Literal) literals++;
                    else TextWork(ScriptSharingLimits.ComparisonWork);
                }
                // What only "and" and "or" touch can be the result.
                if (!used && !consumes && !IsNoText(left)) text = true;
                used = consumes;
                left = right;
                operators = true;
            }
            if (operators)
            {
                if (!used && !IsNoText(left)) text = true;
                if (joins) TextWork(literals * ScriptSharingLimits.ComparisonWork);
                kind = text || joins ? ScriptValueEnum.Value : ScriptValueEnum.NoText;
            }
            if (kind == ScriptValueEnum.Call && (!functions || IsBinary(Peek()))) Fail("it uses redis.call as a value");
            _Depth--;
            return kind;
        }

        private static bool IsNoText(ScriptValueEnum kind)
        {
            return kind == ScriptValueEnum.NoText || kind == ScriptValueEnum.Function;
        }

        private static bool IsArithmetic(int type)
        {
            return type == '+' || type == '-' || type == '*' || type == '/' || type == '%' || type == '^';
        }

        private static bool IsBinary(int type)
        {
            switch (type)
            {
                case '+':
                case '-':
                case '*':
                case '/':
                case '%':
                case '^':
                case '<':
                case '>':
                case Scanner.TkConcat:
                case Scanner.TkEq:
                case Scanner.TkNe:
                case Scanner.TkLe:
                case Scanner.TkGe:
                case Scanner.TkAnd:
                case Scanner.TkOr:
                    return true;
                default:
                    return false;
            }
        }

        private ScriptValueEnum UnaryAndOperand()
        {
            bool unary = false;
            bool negative = false;
            while (Peek() == Scanner.TkNot || Peek() == '-' || Peek() == '#')
            {
                unary = true;
                negative = negative || Peek() == '-';
                // The length of KEYS, and not of one of its elements
                if (Peek() == '#' && IsArguments(1) && Peek(2) != '[')
                {
                    Advance(2);
                    return ScriptValueEnum.NoText;
                }
                Advance();
            }
            ScriptValueEnum kind = Operand(out bool _);
            if (unary && kind == ScriptValueEnum.Call) Fail("it uses redis.call as a value");
            if (negative && !IsNoText(kind)) TextWork(ScriptSharingLimits.ConversionWork);
            return unary ? ScriptValueEnum.NoText : kind;
        }

        private ScriptValueEnum Operand(out bool call)
        {
            call = false;
            switch (Peek())
            {
                case Scanner.TkNil:
                case Scanner.TkTrue:
                case Scanner.TkFalse:
                case Scanner.TkNumber:
                    Advance();
                    return ScriptValueEnum.NoText;
                case Scanner.TkString:
                    Advance();
                    return ScriptValueEnum.Literal;
                case Scanner.TkDots:
                    Advance();
                    return ScriptValueEnum.Many;
                case '{':
                    Table();
                    return ScriptValueEnum.NoText;
                case Scanner.TkFunction:
                    Fail("it defines a function");
                    return ScriptValueEnum.Value;
                case '(':
                    Advance();
                    ScriptValueEnum inner = One(Expression());
                    Expect(')');
                    return Suffixes(inner, out call);
                case Scanner.TkName:
                    ScriptValueEnum named = Name(out call);
                    if (!call) return Suffixes(named, out call);
                    ScriptValueEnum result = Suffixes(named, out bool again);
                    // Anything after a call that is no call, such as f().x
                    if (result != named || again) call = again;
                    return result;
                default:
                    Fail("it has code that the analysis does not know");
                    return ScriptValueEnum.Value;
            }
        }

        private ScriptValueEnum Name(out bool call)
        {
            call = false;
            string name = Text();
            ScriptLocal? local = Local(name);
            _Function = null;
            if (local != null)
            {
                Advance();
                return local.Kind;
            }

            if (name == "KEYS" || name == "ARGV")
            {
                if (Peek(1) != '[')
                {
                    Fail("it uses " + name + " as a value");
                    return ScriptValueEnum.Value;
                }
                Advance(2);
                Index();
                return name == "KEYS" ? ScriptValueEnum.Key : ScriptValueEnum.Value;
            }

            if (name == "pcall")
            {
                Advance();
                call = true;
                return ProtectedCall();
            }

            if (name == "unpack" && Peek(1) == '(' && IsArguments(2))
            {
                ScriptValueEnum kind = Text(2) == "KEYS" ? ScriptValueEnum.Keys : ScriptValueEnum.Many;
                Advance(3);
                if (kind == ScriptValueEnum.Keys) TextWork(ScriptSharingLimits.UnpackWork);
                else LargeFunction("unpack");
                if (Accept(',')) Expressions();
                Expect(')');
                call = true;
                return kind;
            }

            if (_Tables.Contains(name))
            {
                if (Peek(1) != '.' || Peek(2) != Scanner.TkName)
                {
                    Fail("it uses the " + name + " table as a value");
                    return ScriptValueEnum.Value;
                }
                string member = Text(2);
                if (name == "redis" && (member == "call" || member == "pcall"))
                {
                    Advance(3);
                    return ScriptValueEnum.Call;
                }
                name = name + "." + member;
                Advance(2);
            }
            if (!_Functions.Contains(name)) Fail("it uses " + Shown(name));
            Advance();
            if (!_SmallFunctions.Contains(name) && !name.StartsWith("math.", StringComparison.Ordinal) && !name.StartsWith("bit.", StringComparison.Ordinal))
            {
                // A name for it would hide how often it is called.
                int next = Peek();
                if (!_InProtectedCall && next != '(' && next != '{' && next != Scanner.TkString) Fail("it uses " + Shown(name) + " as a value");
                LargeFunction(name);
            }
            _Function = name;
            return ScriptValueEnum.Function;
        }

        private ScriptValueEnum Suffixes(ScriptValueEnum kind, out bool call)
        {
            call = false;
            while (true)
            {
                int type = Peek();
                bool arguments = type == '(' || type == '{' || type == Scanner.TkString;
                if (kind == ScriptValueEnum.Call)
                {
                    if (!arguments) return kind;
                    if (type == Scanner.TkString) Command(false);
                    else if (Accept('(')) Command(true);
                    else Fail("it computes a command name at run time");
                    kind = ScriptValueEnum.Many;
                    call = true;
                }
                else if (arguments)
                {
                    if (kind != ScriptValueEnum.Function) Fail("it calls a function that it computes at run time");
                    string? name = _Function;
                    List<ScriptValueEnum> values = Arguments(type);
                    Convert(name, values);
                    kind = Result(name);
                    call = true;
                }
                else if (type == '.')
                {
                    Advance();
                    Expect(Scanner.TkName);
                    kind = ScriptValueEnum.Value;
                    call = false;
                }
                else if (type == '[')
                {
                    Advance();
                    Index();
                    kind = ScriptValueEnum.Value;
                    call = false;
                }
                else if (type == ':')
                {
                    Advance();
                    string method = Text();
                    if (!_Methods.Contains(method)) Fail("it calls the method " + Shown(method));
                    Expect(Scanner.TkName);
                    LargeFunction(method);
                    Arguments(Peek());
                    kind = ScriptValueEnum.Many;
                    call = true;
                }
                else
                {
                    return kind;
                }
            }
        }

        private List<ScriptValueEnum> Arguments(int type)
        {
            if (type == Scanner.TkString)
            {
                Advance();
                return new List<ScriptValueEnum> { ScriptValueEnum.Literal };
            }
            if (type == '{')
            {
                Table();
                return new List<ScriptValueEnum> { ScriptValueEnum.NoText };
            }
            List<ScriptValueEnum> kinds = new List<ScriptValueEnum>();
            Expect('(');
            if (Accept(')')) return kinds;
            kinds = Expressions();
            Expect(')');
            return kinds;
        }

        // A function that is known only by the name of a variable may be one that converts.
        private void Convert(string? name, List<ScriptValueEnum> values)
        {
            if (name != null && _FreeFunctions.Contains(name)) return;
            foreach (ScriptValueEnum value in values)
            {
                if (!IsNoText(value) && value != ScriptValueEnum.Literal) TextWork(ScriptSharingLimits.ConversionWork);
            }
        }

        // math.modf gives two values.
        private static ScriptValueEnum Result(string? name)
        {
            bool number = name != null && name != "math.modf" && (name == "tonumber" || name == "type" || name == "string.len" || name == "table.getn" || name.StartsWith("math.", StringComparison.Ordinal) || name.StartsWith("bit.", StringComparison.Ordinal));
            return number ? ScriptValueEnum.NoText : ScriptValueEnum.Many;
        }

        // The rest of an index, whose "[" has been read. To find a text in a table takes time in proportion to it.
        private void Index()
        {
            ScriptValueEnum kind = Expression();
            if (!IsNoText(kind) && kind != ScriptValueEnum.Literal) TextWork(ScriptSharingLimits.ComparisonWork);
            Expect(']');
        }

        private void Table()
        {
            Expect('{');
            while (Peek() != '}' && Peek() != Scanner.TkEos)
            {
                if (Peek() == Scanner.TkName && Peek(1) == '=')
                {
                    Advance(2);
                }
                else if (Accept('['))
                {
                    Index();
                    Expect('=');
                }
                Expression();
                if (!Accept(',') && !Accept(';')) break;
            }
            Expect('}');
        }

        // pcall(redis.call, 'get', KEYS[1]) or pcall(cjson.decode, ARGV[1])
        private ScriptValueEnum ProtectedCall()
        {
            const string other = "it uses pcall with something other than redis.call or a library function";
            if (!Accept('(') || Peek() != Scanner.TkName)
            {
                Fail(other);
                return ScriptValueEnum.Many;
            }
            _InProtectedCall = true;
            ScriptValueEnum kind = Name(out bool call);
            _InProtectedCall = false;
            if (call || (kind != ScriptValueEnum.Call && kind != ScriptValueEnum.Function)) Fail(other);
            if (kind == ScriptValueEnum.Call)
            {
                Expect(',');
                Command(true);
            }
            else
            {
                string? name = _Function;
                if (Accept(',')) Convert(name, Expressions());
                Expect(')');
            }
            return ScriptValueEnum.Many;
        }

        private void Command(bool parenthesized)
        {
            string name = Text().ToUpperInvariant();
            if (Peek() != Scanner.TkString || (parenthesized && Peek(1) != ',' && Peek(1) != ')'))
            {
                Fail("it computes a command name at run time");
                return;
            }
            if (!ScriptKeyLayouts.All.TryGetValue(name, out ScriptKeyLayoutEnum layout))
            {
                Fail("it calls " + Shown(name));
                return;
            }
            Advance();
            bool ownKey = parenthesized && Peek() == ',' && IsLoopKey(1);
            int arguments = 0;
            if (parenthesized && Accept(','))
            {
                List<ScriptValueEnum> kinds = Expressions();
                arguments = kinds.Count > 0 && (kinds[kinds.Count - 1] == ScriptValueEnum.Keys || kinds[kinds.Count - 1] == ScriptValueEnum.Many) ? Int32.MaxValue : kinds.Count;
                for (int i = 0; i < kinds.Count; i++)
                {
                    ScriptValueEnum kind = kinds[i];
                    if (!IsNoText(kind) && kind != ScriptValueEnum.Literal) TextWork(ScriptSharingLimits.ComparisonWork);
                    if (kind == ScriptValueEnum.Key || kind == ScriptValueEnum.Keys) continue;
                    if (kind == ScriptValueEnum.Many ? ScriptKeyLayouts.HasKeyFrom(layout, i + 1) : ScriptKeyLayouts.IsKey(layout, i + 1)) Fail("it calls " + name + " with a key that is not an element of KEYS");
                }
            }
            if (parenthesized) Expect(')');
            Count(name, arguments, ownKey);
        }

        // The key of this round of a loop over KEYS, as the first argument: then each key is used once, as MGET does.
        private bool IsLoopKey(int offset)
        {
            int length = 1;
            if (Peek(offset) != Scanner.TkName) return false;
            if (_LoopKey == null || !ReferenceEquals(Local(Text(offset)), _LoopKey))
            {
                if (_LoopIndex == null || !IsGlobal(offset, "KEYS") || Peek(offset + 1) != '[' || Peek(offset + 2) != Scanner.TkName || Peek(offset + 3) != ']') return false;
                if (!ReferenceEquals(Local(Text(offset + 2)), _LoopIndex)) return false;
                length = 4;
            }
            return Peek(offset + length) == ',' || Peek(offset + length) == ')';
        }

        private void Count(string name, int arguments, bool ownKey)
        {
            _Calls += _InLoop ? ScriptSharingLimits.MaxRounds : 1;
            if (_Calls > ScriptSharingLimits.MaxCalls) Fail("it may call more than " + ScriptSharingLimits.MaxCalls + " commands");
            ScriptCommandCostEnum cost = ScriptKeyLayouts.Cost(name, arguments);
            if (_InLoop && cost != ScriptCommandCostEnum.Constant && !(ownKey && name == "GET")) Fail("it calls " + name + " in a loop");
            if (ScriptKeyLayouts.IsWrite(name)) _Writes += _InLoop ? ScriptSharingLimits.MaxRounds : 1;
            if (cost != ScriptCommandCostEnum.Element && cost != ScriptCommandCostEnum.Value) return;
            _ReadsElements = true;
            if (cost == ScriptCommandCostEnum.Value) _ReadsValues = true;
            if (++_LargeCalls > ScriptSharingLimits.MaxLargeCalls) Fail("it has more than " + ScriptSharingLimits.MaxLargeCalls + " commands whose time grows with a value");
        }

        private void LargeFunction(string name)
        {
            if (_InLoop) Fail("it works on texts in a loop");
            if (++_LargeFunctions > ScriptSharingLimits.MaxLargeFunctions) Fail("it has more than " + ScriptSharingLimits.MaxLargeFunctions + " calls whose time grows with a text");
            if (_Writes > 0 && (_Builders.Contains(name) || ++_LateFunctions > ScriptSharingLimits.MaxLateFunctions)) Fail("it works on texts after a write");
            if (name != "unpack") _BuildsTexts = true;
        }

        private void TextWork(int work)
        {
            _TextWork += _InLoop ? work * ScriptSharingLimits.MaxRounds : work;
            if (_TextWork > ScriptSharingLimits.MaxTextWork) Fail("it compares, converts, or passes on too many texts");
        }

        #endregion
    }
}
