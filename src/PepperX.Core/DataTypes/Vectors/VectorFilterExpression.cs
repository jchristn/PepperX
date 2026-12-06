namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// A compiled <c>VSIM ... FILTER</c> expression, a port of Redis 8.12.1's <c>expr.c</c> and its JSON field
    /// extractor <c>fastjson.c</c>, so the same expressions compile, fail, and match exactly as in Redis.
    /// <para>
    /// Grammar: numbers (<c>12</c>, <c>-3.5</c>, <c>1e3</c>), strings in single or double quotes (a backslash
    /// keeps the next character, escapes are not decoded), tuples of numbers and strings (<c>[1, "a"]</c>),
    /// <c>null</c>, and selectors (<c>.field</c>: letters, digits, <c>_</c>, and <c>-</c>; top-level fields only).
    /// Operators by precedence, highest first: <c>!</c> and <c>not</c> (unary); <c>**</c> (right associative);
    /// <c>*</c>, <c>/</c>, <c>%</c>; <c>+</c>, <c>-</c>; <c>&gt;</c>, <c>&gt;=</c>, <c>&lt;</c>, <c>&lt;=</c>,
    /// <c>==</c>, <c>!=</c>, <c>in</c>; <c>and</c>, <c>&amp;&amp;</c>; <c>or</c>, <c>||</c>; parentheses group.
    /// </para>
    /// <para>
    /// Evaluation, per element: a selector reads the element's attributes (a JSON object); when the field is
    /// missing, nested (an object), or the attributes are not parseable, the whole expression is false, and an
    /// element without attributes never matches. JSON <c>true</c> and <c>false</c> are 1 and 0. Arithmetic and
    /// ordering convert operands to numbers (a string through <c>strtod</c>, 0 when it is not entirely a number);
    /// <c>==</c> compares strings as bytes and numbers as numbers, <c>null</c> equals only <c>null</c>, mixed types
    /// compare as numbers; <c>a in [..]</c> tests membership with <c>==</c>, and <c>"x" in "xyz"</c> tests for a
    /// substring. The result is true when the final value is a non-zero number, a non-empty string, or a tuple.
    /// </para>
    /// <para>
    /// Compile errors carry Redis's position: <see cref="TryCompile"/> reports where the tokenizer stopped (or 0 for
    /// errors found after tokenizing, as Redis never sets token offsets), and <c>VSIM</c> replies
    /// <c>ERR syntax error in FILTER expression near: </c> followed by the expression from that position.
    /// </para>
    /// Instances are immutable and safe to evaluate from several threads.
    /// </summary>
    public sealed class VectorFilterExpression
    {
        #region Public-Members

        /// <summary>
        /// The expression text as compiled (up to the first NUL byte, as Redis reads a C string).
        /// </summary>
        public byte[] Text { get; }

        #endregion

        #region Private-Members

        private const int TokEof = 0;
        private const int TokNum = 1;
        private const int TokStr = 2;
        private const int TokTuple = 3;
        private const int TokSelector = 4;
        private const int TokOp = 5;
        private const int TokNull = 6;

        private const int OpOparen = 0;
        private const int OpCparen = 1;
        private const int OpNot = 2;
        private const int OpPow = 3;
        private const int OpMult = 4;
        private const int OpDiv = 5;
        private const int OpMod = 6;
        private const int OpSum = 7;
        private const int OpDiff = 8;
        private const int OpGt = 9;
        private const int OpGte = 10;
        private const int OpLt = 11;
        private const int OpLte = 12;
        private const int OpEq = 13;
        private const int OpNeq = 14;
        private const int OpIn = 15;
        private const int OpAnd = 16;
        private const int OpOr = 17;

        private static readonly OpInfo[] _OpTable = new OpInfo[]
        {
            new OpInfo("(", OpOparen, 7, 0),
            new OpInfo(")", OpCparen, 7, 0),
            new OpInfo("!", OpNot, 6, 1),
            new OpInfo("not", OpNot, 6, 1),
            new OpInfo("**", OpPow, 5, 2),
            new OpInfo("*", OpMult, 4, 2),
            new OpInfo("/", OpDiv, 4, 2),
            new OpInfo("%", OpMod, 4, 2),
            new OpInfo("+", OpSum, 3, 2),
            new OpInfo("-", OpDiff, 3, 2),
            new OpInfo(">", OpGt, 2, 2),
            new OpInfo(">=", OpGte, 2, 2),
            new OpInfo("<", OpLt, 2, 2),
            new OpInfo("<=", OpLte, 2, 2),
            new OpInfo("==", OpEq, 2, 2),
            new OpInfo("!=", OpNeq, 2, 2),
            new OpInfo("in", OpIn, 2, 2),
            new OpInfo("and", OpAnd, 1, 2),
            new OpInfo("&&", OpAnd, 1, 2),
            new OpInfo("or", OpOr, 0, 2),
            new OpInfo("||", OpOr, 0, 2)
        };

        private const string OpSpecialChars = "+-*%/!()<>=|&";

        private readonly Token[] _Program;

        #endregion

        #region Constructors-and-Factories

        private VectorFilterExpression(byte[] text, Token[] program)
        {
            Text = text;
            _Program = program;
        }

        /// <summary>
        /// Compile an expression (Redis <c>exprCompile</c>).
        /// </summary>
        /// <param name="expression">Expression bytes; reading stops at the first NUL byte, as in Redis.</param>
        /// <param name="compiled">The expression, or null on a syntax error.</param>
        /// <param name="errorPosition">On error, the byte position Redis reports (may be at or past the end).</param>
        /// <returns>True when the expression compiled.</returns>
        public static bool TryCompile(ReadOnlySpan<byte> expression, out VectorFilterExpression? compiled, out int errorPosition)
        {
            compiled = null;
            errorPosition = 0;
            int nul = expression.IndexOf((byte)0);
            byte[] text = (nul >= 0 ? expression.Slice(0, nul) : expression).ToArray();

            List<Token> tokens = new List<Token>();
            if (!Tokenize(text, tokens, out errorPosition)) return false;

            List<Token> program = new List<Token>();
            List<Token> ops = new List<Token>();
            int stackItems = 0;
            foreach (Token t in tokens)
            {
                if (t.Type == TokEof) break;
                if (t.Type == TokNum || t.Type == TokStr || t.Type == TokTuple || t.Type == TokSelector || t.Type == TokNull)
                {
                    program.Add(t);
                    stackItems++;
                    continue;
                }
                if (t.Type == TokOp)
                {
                    if (!ProcessOperator(t, ops, program, ref stackItems))
                    {
                        errorPosition = 0;
                        return false;
                    }
                }
            }

            while (ops.Count > 0)
            {
                Token op = ops[ops.Count - 1];
                ops.RemoveAt(ops.Count - 1);
                if (op.Opcode == OpOparen)
                {
                    errorPosition = 0;
                    return false;
                }
                int arity = Arity(op.Opcode);
                if (stackItems < arity)
                {
                    errorPosition = 0;
                    return false;
                }
                program.Add(op);
                stackItems = stackItems - arity + 1;
            }

            if (stackItems != 1)
            {
                errorPosition = 0;
                return false;
            }
            compiled = new VectorFilterExpression(text, program.ToArray());
            return true;
        }

        /// <summary>
        /// Compile an expression given as text (UTF-8).
        /// </summary>
        /// <param name="expression">Expression.</param>
        /// <returns>The expression.</returns>
        /// <exception cref="FormatException">The expression does not compile.</exception>
        public static VectorFilterExpression Compile(string expression)
        {
            VectorFilterExpression? compiled;
            int position;
            if (!TryCompile(Encoding.UTF8.GetBytes(expression ?? String.Empty), out compiled, out position) || compiled == null)
            {
                throw new FormatException("Syntax error in filter expression at position " + position + ".");
            }
            return compiled;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether an element's attributes satisfy the expression (Redis <c>exprRun</c>). Null attributes never
        /// match, as in Redis.
        /// </summary>
        /// <param name="attributes">The element's attribute JSON, or null.</param>
        /// <returns>True when the element passes the filter.</returns>
        public bool Matches(byte[]? attributes)
        {
            if (attributes == null) return false;
            return Run(attributes);
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Encoding.UTF8.GetString(Text);
        }

        #endregion

        #region Private-Methods

        private bool Run(byte[] json)
        {
            List<Token> stack = new List<Token>(8);
            foreach (Token t in _Program)
            {
                if (t.Type == TokSelector)
                {
                    Token? value = null;
                    if (t.Length > 0) value = JsonExtractField(json, t.Source!, t.Start, t.Length);
                    if (value == null) return false;
                    stack.Add(value);
                    continue;
                }
                if (t.Type != TokOp)
                {
                    stack.Add(t);
                    continue;
                }

                Token b = Pop(stack);
                Token? a = null;
                if (Arity(t.Opcode) == 2) a = Pop(stack);
                double result = 0;
                switch (t.Opcode)
                {
                    case OpNot:
                        result = ToBool(b) == 0 ? 1 : 0;
                        break;
                    case OpPow:
                        result = Math.Pow(ToNum(a!), ToNum(b));
                        break;
                    case OpMult:
                        result = ToNum(a!) * ToNum(b);
                        break;
                    case OpDiv:
                        result = ToNum(a!) / ToNum(b);
                        break;
                    case OpMod:
                        result = CFmod(ToNum(a!), ToNum(b));
                        break;
                    case OpSum:
                        result = ToNum(a!) + ToNum(b);
                        break;
                    case OpDiff:
                        result = ToNum(a!) - ToNum(b);
                        break;
                    case OpGt:
                        result = ToNum(a!) > ToNum(b) ? 1 : 0;
                        break;
                    case OpGte:
                        result = ToNum(a!) >= ToNum(b) ? 1 : 0;
                        break;
                    case OpLt:
                        result = ToNum(a!) < ToNum(b) ? 1 : 0;
                        break;
                    case OpLte:
                        result = ToNum(a!) <= ToNum(b) ? 1 : 0;
                        break;
                    case OpEq:
                        result = TokensEqual(a!, b) ? 1 : 0;
                        break;
                    case OpNeq:
                        result = !TokensEqual(a!, b) ? 1 : 0;
                        break;
                    case OpIn:
                        result = 0;
                        if (b.Type == TokTuple)
                        {
                            foreach (Token e in b.Tuple!)
                            {
                                if (TokensEqual(a!, e))
                                {
                                    result = 1;
                                    break;
                                }
                            }
                        }
                        else if (a!.Type == TokStr && b.Type == TokStr)
                        {
                            result = StringIn(a, b) ? 1 : 0;
                        }
                        break;
                    case OpAnd:
                        result = ToBool(a!) != 0 && ToBool(b) != 0 ? 1 : 0;
                        break;
                    case OpOr:
                        result = ToBool(a!) != 0 || ToBool(b) != 0 ? 1 : 0;
                        break;
                }
                stack.Add(Token.Number(result));
            }

            if (stack.Count == 0) return false;
            return ToBool(stack[stack.Count - 1]) != 0;
        }

        private static double CFmod(double a, double b)
        {
            return a % b;
        }

        private static Token Pop(List<Token> stack)
        {
            Token t = stack[stack.Count - 1];
            stack.RemoveAt(stack.Count - 1);
            return t;
        }

        private static bool Tokenize(byte[] s, List<Token> tokens, out int errorPosition)
        {
            errorPosition = 0;
            int p = 0;
            while (true)
            {
                while (p < s.Length && IsSpace(s[p])) p++;

                bool minusIsNumber = false;
                Token? last = tokens.Count > 0 ? tokens[tokens.Count - 1] : null;
                if (last == null) minusIsNumber = true;
                else if (last.Type == TokOp && last.Opcode != OpCparen) minusIsNumber = true;

                Token? current = null;
                byte c = p < s.Length ? s[p] : (byte)0;
                byte c1 = p + 1 < s.Length ? s[p + 1] : (byte)0;
                if (p >= s.Length)
                {
                    current = new Token(TokEof);
                }
                else if (IsDigit(c) || (minusIsNumber && c == '-' && IsDigit(c1)))
                {
                    current = ParseNumber(s, ref p);
                }
                else if (c == '"' || c == '\'')
                {
                    current = ParseString(s, ref p);
                }
                else if (c == '.' && IsSelectorChar(c1))
                {
                    p++;
                    int start = p;
                    while (p < s.Length && IsSelectorChar(s[p])) p++;
                    current = Token.Slice(TokSelector, s, start, p - start);
                }
                else if (c == '[')
                {
                    current = ParseTuple(s, ref p);
                }
                else if (IsAlpha(c) || OpSpecialChars.IndexOf((char)c) >= 0)
                {
                    current = ParseOperatorOrLiteral(s, ref p);
                }

                if (current == null)
                {
                    errorPosition = p;
                    return false;
                }
                tokens.Add(current);
                if (current.Type == TokEof) return true;
            }
        }

        private static Token? ParseOperatorOrLiteral(byte[] s, ref int p)
        {
            int start = p;
            while (p < s.Length && (IsAlpha(s[p]) || OpSpecialChars.IndexOf((char)s[p]) >= 0)) p++;
            int matchLen = p - start;

            if (matchLen == 4 && s[start] == 'n' && s[start + 1] == 'u' && s[start + 2] == 'l' && s[start + 3] == 'l')
            {
                return new Token(TokNull);
            }

            int bestLen = 0;
            int opcode = 0;
            foreach (OpInfo op in _OpTable)
            {
                if (op.Name.Length > matchLen) continue;
                bool same = true;
                for (int k = 0; k < op.Name.Length; k++)
                {
                    if (s[start + k] != op.Name[k])
                    {
                        same = false;
                        break;
                    }
                }
                if (!same) continue;
                if (op.Name.Length > bestLen)
                {
                    opcode = op.Opcode;
                    bestLen = op.Name.Length;
                }
            }
            if (bestLen == 0) return null;
            p = start + bestLen;
            Token t = new Token(TokOp);
            t.Opcode = opcode;
            return t;
        }

        private static Token? ParseNumber(byte[] s, ref int p)
        {
            int start = p;
            int idx = 0;
            while (p < s.Length && (IsDigit(s[p]) || s[p] == '.' || s[p] == 'e' || s[p] == 'E' || (idx == 0 && s[p] == '-')))
            {
                if (idx >= 255) return null;
                idx++;
                p++;
            }
            ReadOnlySpan<byte> text = s.AsSpan(start, p - start);
            int consumed;
            bool erange;
            double value = RedisDouble.Strtod(text, out consumed, out erange);
            if (consumed != text.Length) return null;
            return Token.Number(value);
        }

        private static Token? ParseString(byte[] s, ref int p)
        {
            byte quote = s[p];
            p++;
            int start = p;
            while (p < s.Length)
            {
                if (s[p] == '\\' && p + 1 < s.Length)
                {
                    p += 2;
                    continue;
                }
                if (s[p] == quote)
                {
                    Token t = Token.Slice(TokStr, s, start, p - start);
                    p++;
                    return t;
                }
                p++;
            }
            return null;
        }

        private static Token? ParseTuple(byte[] s, ref int p)
        {
            List<Token> elements = new List<Token>();
            p++;
            while (true)
            {
                while (p < s.Length && IsSpace(s[p])) p++;
                if (p < s.Length && s[p] == ']')
                {
                    p++;
                    break;
                }

                Token? element;
                byte c = p < s.Length ? s[p] : (byte)0;
                if (IsDigit(c) || c == '-') element = ParseNumber(s, ref p);
                else if (c == '"' || c == '\'') element = ParseString(s, ref p);
                else return null;
                if (element == null) return null;
                elements.Add(element);

                while (p < s.Length && IsSpace(s[p])) p++;
                if (p < s.Length && s[p] == ']')
                {
                    p++;
                    break;
                }
                if (p >= s.Length || s[p] != ',') return null;
                p++;
            }
            Token t = new Token(TokTuple);
            t.Tuple = elements;
            return t;
        }

        private static bool ProcessOperator(Token op, List<Token> ops, List<Token> program, ref int stackItems)
        {
            if (op.Opcode == OpOparen)
            {
                ops.Add(op);
                return true;
            }

            if (op.Opcode == OpCparen)
            {
                while (true)
                {
                    if (ops.Count == 0) return false;
                    Token top = ops[ops.Count - 1];
                    ops.RemoveAt(ops.Count - 1);
                    if (top.Opcode == OpOparen) return true;
                    int arity = Arity(top.Opcode);
                    if (stackItems < arity) return false;
                    program.Add(top);
                    stackItems = stackItems - arity + 1;
                }
            }

            int currentPrecedence = Precedence(op.Opcode);
            while (true)
            {
                if (ops.Count == 0) break;
                Token top = ops[ops.Count - 1];
                if (top.Opcode == OpOparen) break;
                int topPrecedence = Precedence(top.Opcode);
                if (topPrecedence < currentPrecedence) break;
                if (op.Opcode == OpPow && topPrecedence <= currentPrecedence) break;

                ops.RemoveAt(ops.Count - 1);
                int arity = Arity(top.Opcode);
                if (stackItems < arity) return false;
                program.Add(top);
                stackItems = stackItems - arity + 1;
            }
            ops.Add(op);
            return true;
        }

        private static int Precedence(int opcode)
        {
            foreach (OpInfo op in _OpTable)
            {
                if (op.Opcode == opcode) return op.Precedence;
            }
            return -1;
        }

        private static int Arity(int opcode)
        {
            foreach (OpInfo op in _OpTable)
            {
                if (op.Opcode == opcode) return op.Arity;
            }
            return -1;
        }

        private static double ToNum(Token t)
        {
            if (t.Type == TokNum) return t.Num;
            if (t.Type == TokStr && t.Length < 256)
            {
                ReadOnlySpan<byte> text = t.Span();
                int nul = text.IndexOf((byte)0);
                if (nul >= 0) text = text.Slice(0, nul);
                int consumed;
                bool erange;
                double value = RedisDouble.Strtod(text, out consumed, out erange);
                return consumed == text.Length ? value : 0;
            }
            return 0;
        }

        private static double ToBool(Token t)
        {
            if (t.Type == TokNum) return t.Num != 0 ? 1 : 0;
            if (t.Type == TokStr && t.Length == 0) return 0;
            if (t.Type == TokNull) return 0;
            return 1;
        }

        private static bool TokensEqual(Token a, Token b)
        {
            if (a.Type == TokStr && b.Type == TokStr) return a.Span().SequenceEqual(b.Span());
            if (a.Type == TokNum && b.Type == TokNum) return a.Num == b.Num;
            if (a.Type == TokNull || b.Type == TokNull) return a.Type == b.Type;
            return ToNum(a) == ToNum(b);
        }

        private static bool StringIn(Token a, Token b)
        {
            if (a.Length > b.Length) return false;
            return b.Span().IndexOf(a.Span()) >= 0;
        }

        private static bool IsSpace(byte c)
        {
            return c == ' ' || (c >= '\t' && c <= '\r');
        }

        private static bool IsDigit(byte c)
        {
            return c >= '0' && c <= '9';
        }

        private static bool IsAlpha(byte c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
        }

        private static bool IsSelectorChar(byte c)
        {
            // Redis tests strchr("_-", c), which also finds the terminating NUL: a dot at the end of the expression
            // is an empty selector (always false at run time), not a syntax error.
            return IsAlpha(c) || IsDigit(c) || c == '_' || c == '-' || c == 0;
        }

        private static bool IsJsonNumberChar(byte c)
        {
            return IsDigit(c) || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E';
        }

        // fastjson.c: find a top-level field of a JSON object and convert its value to a token.
        private static Token? JsonExtractField(byte[] json, byte[] field, int fieldStart, int fieldLength)
        {
            int end = json.Length;
            int p = 0;
            SkipSpaces(json, ref p, end);
            if (p >= end || json[p] != '{') return null;
            p++;

            ReadOnlySpan<byte> wanted = field.AsSpan(fieldStart, fieldLength);
            while (true)
            {
                SkipSpaces(json, ref p, end);
                if (p >= end) return null;
                if (json[p] == '}') return null;
                if (json[p] != '"') return null;

                int keyStart = p + 1;
                int keyEnd = p;
                if (!SkipString(json, ref keyEnd, end)) return null;
                int keyLength = (keyEnd - 1) - keyStart;
                bool match = keyLength == fieldLength && json.AsSpan(keyStart, keyLength).SequenceEqual(wanted);
                p = keyEnd;

                SkipSpaces(json, ref p, end);
                if (p >= end || json[p] != ':') return null;
                p++;
                SkipSpaces(json, ref p, end);
                if (p >= end) return null;

                if (match) return ParseValueToken(json, ref p, end);
                if (!SkipValue(json, ref p, end)) return null;

                SkipSpaces(json, ref p, end);
                if (p >= end) return null;
                if (json[p] == ',')
                {
                    p++;
                    continue;
                }
                return null;
            }
        }

        private static void SkipSpaces(byte[] json, ref int p, int end)
        {
            while (p < end && IsSpace(json[p])) p++;
        }

        private static bool SkipString(byte[] json, ref int p, int end)
        {
            if (p >= end || json[p] != '"') return false;
            p++;
            while (p < end)
            {
                if (json[p] == '\\')
                {
                    if (p + 1 >= end) return false;
                    p += 2;
                    continue;
                }
                if (json[p] == '"')
                {
                    p++;
                    return true;
                }
                p++;
            }
            return false;
        }

        private static bool SkipBracketed(byte[] json, ref int p, int end, byte opener, byte closer)
        {
            int depth = 1;
            p++;
            while (p < end && depth > 0)
            {
                byte c = json[p];
                if (c == '"')
                {
                    if (!SkipString(json, ref p, end)) return false;
                    continue;
                }
                if (c == opener) depth++;
                else if (c == closer) depth--;
                p++;
            }
            return depth == 0;
        }

        private static bool SkipLiteral(byte[] json, ref int p, int end, string literal)
        {
            if (p + literal.Length > end) return false;
            for (int k = 0; k < literal.Length; k++)
            {
                if (json[p + k] != literal[k]) return false;
            }
            p += literal.Length;
            return true;
        }

        private static bool SkipValue(byte[] json, ref int p, int end)
        {
            SkipSpaces(json, ref p, end);
            if (p >= end) return false;
            switch (json[p])
            {
                case (byte)'"':
                    return SkipString(json, ref p, end);
                case (byte)'{':
                    return SkipBracketed(json, ref p, end, (byte)'{', (byte)'}');
                case (byte)'[':
                    return SkipBracketed(json, ref p, end, (byte)'[', (byte)']');
                case (byte)'t':
                    return SkipLiteral(json, ref p, end, "true");
                case (byte)'f':
                    return SkipLiteral(json, ref p, end, "false");
                case (byte)'n':
                    return SkipLiteral(json, ref p, end, "null");
                default:
                    int start = p;
                    while (p < end && IsJsonNumberChar(json[p])) p++;
                    return p > start;
            }
        }

        private static Token? ParseValueToken(byte[] json, ref int p, int end)
        {
            SkipSpaces(json, ref p, end);
            if (p >= end) return null;
            byte c = json[p];
            switch (c)
            {
                case (byte)'"':
                    return ParseJsonString(json, ref p, end);
                case (byte)'[':
                    return ParseJsonArray(json, ref p, end);
                case (byte)'{':
                    return null;
                case (byte)'t':
                    return ParseJsonLiteral(json, ref p, end, "true", TokNum, 1);
                case (byte)'f':
                    return ParseJsonLiteral(json, ref p, end, "false", TokNum, 0);
                case (byte)'n':
                    return ParseJsonLiteral(json, ref p, end, "null", TokNull, 0);
                default:
                    if (IsDigit(c) || c == '-' || c == '+') return ParseJsonNumber(json, ref p, end);
                    return null;
            }
        }

        private static Token? ParseJsonString(byte[] json, ref int p, int end)
        {
            int start = ++p;
            bool esc = false;
            bool hasEsc = false;
            int q = p;
            int len = 0;
            while (q < end)
            {
                if (esc)
                {
                    esc = false;
                    q++;
                    len++;
                    hasEsc = true;
                    continue;
                }
                if (json[q] == '\\')
                {
                    esc = true;
                    q++;
                    continue;
                }
                if (json[q] == '"') break;
                q++;
                len++;
            }
            if (q >= end || json[q] != '"') return null;

            Token t;
            if (!hasEsc)
            {
                t = Token.Slice(TokStr, json, start, len);
            }
            else
            {
                byte[] dst = new byte[len];
                int d = 0;
                int r = start;
                esc = false;
                while (r < q)
                {
                    if (esc)
                    {
                        byte e = json[r];
                        switch (e)
                        {
                            case (byte)'n':
                                dst[d] = (byte)'\n';
                                break;
                            case (byte)'r':
                                dst[d] = (byte)'\r';
                                break;
                            case (byte)'t':
                                dst[d] = (byte)'\t';
                                break;
                            default:
                                dst[d] = e;
                                break;
                        }
                        d++;
                        esc = false;
                        r++;
                        continue;
                    }
                    if (json[r] == '\\')
                    {
                        esc = true;
                        r++;
                        continue;
                    }
                    dst[d++] = json[r++];
                }
                t = Token.Slice(TokStr, dst, 0, d);
            }
            p = q + 1;
            return t;
        }

        private static Token? ParseJsonNumber(byte[] json, ref int p, int end)
        {
            int start = p;
            int idx = 0;
            while (p < end && idx < 255 && IsJsonNumberChar(json[p]))
            {
                idx++;
                p++;
            }
            if (idx == 0) return null;
            ReadOnlySpan<byte> text = json.AsSpan(start, idx);
            int consumed;
            bool erange;
            double value = RedisDouble.Strtod(text, out consumed, out erange);
            if (consumed != text.Length)
            {
                p = start;
                return null;
            }
            return Token.Number(value);
        }

        private static Token? ParseJsonLiteral(byte[] json, ref int p, int end, string literal, int type, double num)
        {
            if (p + literal.Length > end) return null;
            for (int k = 0; k < literal.Length; k++)
            {
                if (json[p + k] != literal[k]) return null;
            }
            if (p + literal.Length < end)
            {
                byte next = json[p + literal.Length];
                if (!IsSpace(next) && next != ',' && next != ']' && next != '}') return null;
            }
            p += literal.Length;
            Token t = new Token(type);
            t.Num = num;
            return t;
        }

        private static Token? ParseJsonArray(byte[] json, ref int p, int end)
        {
            p++;
            SkipSpaces(json, ref p, end);
            List<Token> elements = new List<Token>();
            Token t = new Token(TokTuple);
            t.Tuple = elements;
            if (p < end && json[p] == ']')
            {
                p++;
                return t;
            }
            while (true)
            {
                Token? e = ParseValueToken(json, ref p, end);
                if (e == null) return null;
                elements.Add(e);
                SkipSpaces(json, ref p, end);
                if (p >= end) return null;
                if (json[p] == ',')
                {
                    p++;
                    SkipSpaces(json, ref p, end);
                    continue;
                }
                if (json[p] == ']')
                {
                    p++;
                    return t;
                }
                return null;
            }
        }

        #endregion

        #region Private-Classes

        private sealed class OpInfo
        {
            internal string Name { get; }

            internal int Opcode { get; }

            internal int Precedence { get; }

            internal int Arity { get; }

            internal OpInfo(string name, int opcode, int precedence, int arity)
            {
                Name = name;
                Opcode = opcode;
                Precedence = precedence;
                Arity = arity;
            }
        }

        private sealed class Token
        {
            internal int Type { get; }

            internal double Num { get; set; }

            internal int Opcode { get; set; }

            internal byte[]? Source { get; private set; }

            internal int Start { get; private set; }

            internal int Length { get; private set; }

            internal List<Token>? Tuple { get; set; }

            internal Token(int type)
            {
                Type = type;
            }

            internal static Token Number(double value)
            {
                Token t = new Token(TokNum);
                t.Num = value;
                return t;
            }

            internal static Token Slice(int type, byte[] source, int start, int length)
            {
                Token t = new Token(type);
                t.Source = source;
                t.Start = start;
                t.Length = length;
                return t;
            }

            internal ReadOnlySpan<byte> Span()
            {
                if (Source == null) return ReadOnlySpan<byte>.Empty;
                return Source.AsSpan(Start, Length);
            }
        }

        #endregion
    }
}
