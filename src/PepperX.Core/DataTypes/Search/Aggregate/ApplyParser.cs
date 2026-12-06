namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// Precedence-climbing parser equivalent to the Lemon grammar in <c>aggregate/expr/parser.y</c>.
    /// </summary>
    internal sealed class ApplyParser
    {
        #region Private-Members

        private readonly List<ApplyToken> _Tokens;
        private int _Pos = 0;

        private const int _LevelOr = 1;
        private const int _LevelAnd = 2;
        private const int _LevelNot = 3;
        private const int _LevelCmp = 4;
        private const int _LevelAdd = 5;
        private const int _LevelMul = 6;
        private const int _LevelPow = 7;

        #endregion

        #region Constructors-and-Factories

        internal ApplyParser(List<ApplyToken> tokens)
        {
            _Tokens = tokens;
        }

        #endregion

        #region Internal-Methods

        internal ApplyNode ParseProgram()
        {
            ApplyNode root = ParseLevel(_LevelOr);
            if (Peek().Type != ApplyToken.End) throw SyntaxError(Peek());
            return root;
        }

        #endregion

        #region Private-Methods

        private ApplyToken Peek()
        {
            return _Tokens[_Pos];
        }

        private ApplyToken Next()
        {
            ApplyToken t = _Tokens[_Pos];
            if (_Pos < _Tokens.Count - 1) _Pos++;
            return t;
        }

        private static SearchExpressionException SyntaxError(ApplyToken t)
        {
            return new SearchExpressionException("SEARCH_EXPR Syntax error at offset " + t.Position.ToString(CultureInfo.InvariantCulture) + " near '" + t.Text + "'");
        }

        private static int LevelOf(string type)
        {
            switch (type)
            {
                case "||": return _LevelOr;
                case "&&": return _LevelAnd;
                case "==":
                case "!=":
                case "<":
                case "<=":
                case ">":
                case ">=": return _LevelCmp;
                case "+":
                case "-": return _LevelAdd;
                case "*":
                case "/":
                case "%": return _LevelMul;
                case "^": return _LevelPow;
                default: return 0;
            }
        }

        private ApplyNode ParseLevel(int min)
        {
            ApplyNode left;
            if (Peek().Type == "!")
            {
                Next();
                ApplyNode child = ParseLevel(_LevelNot);
                if (child.Kind == ApplyNode.Inverted)
                {
                    left = child.Left!;
                }
                else
                {
                    left = new ApplyNode();
                    left.Kind = ApplyNode.Inverted;
                    left.Left = child;
                }
            }
            else
            {
                left = ParsePrimary();
            }
            while (true)
            {
                ApplyToken t = Peek();
                int level = LevelOf(t.Type);
                if (level == 0 || level < min) break;
                Next();
                int nextMin = level == _LevelPow ? level : level + 1;
                ApplyNode right = ParseLevel(nextMin);
                ApplyNode node = new ApplyNode();
                if (level == _LevelOr || level == _LevelAnd || level == _LevelCmp)
                {
                    node.Kind = ApplyNode.Predicate;
                    node.Condition = t.Type;
                }
                else
                {
                    node.Kind = ApplyNode.Op;
                    node.Operator = t.Type[0];
                }
                node.Left = left;
                node.Right = right;
                left = node;
                if (level == _LevelCmp && LevelOf(Peek().Type) == _LevelCmp) throw SyntaxError(Peek());
            }
            return left;
        }

        private ApplyNode ParsePrimary()
        {
            ApplyToken t = Next();
            ApplyNode n = new ApplyNode();
            switch (t.Type)
            {
                case "(":
                    {
                        ApplyNode inner = ParseLevel(_LevelOr);
                        if (Peek().Type != ")") throw SyntaxError(Peek());
                        Next();
                        return inner;
                    }
                case ApplyToken.Number:
                    n.Kind = ApplyNode.Literal;
                    n.Value = SearchValue.FromNumber(t.NumberValue);
                    return n;
                case ApplyToken.StringLit:
                    n.Kind = ApplyNode.Literal;
                    n.Value = SearchValue.FromString(Unescape(t.Text));
                    return n;
                case ApplyToken.Property:
                    n.Kind = ApplyNode.Property;
                    n.Name = t.Text;
                    return n;
                case ApplyToken.Symbol:
                    if (Peek().Type == "(")
                    {
                        Next();
                        n.Kind = ApplyNode.Function;
                        n.Name = t.Text;
                        if (Peek().Type != ")")
                        {
                            n.Args.Add(ParseLevel(_LevelOr));
                            while (Peek().Type == ",")
                            {
                                Next();
                                n.Args.Add(ParseLevel(_LevelOr));
                            }
                        }
                        if (Peek().Type != ")") throw SyntaxError(Peek());
                        Next();
                        int min;
                        int max;
                        if (!ApplyFunctions.TryGetArity(t.Text, out min, out max))
                        {
                            throw new SearchExpressionException("SEARCH_EXPR Unknown function name '" + t.Text + "'");
                        }
                        if (n.Args.Count < min || n.Args.Count > max)
                        {
                            if (min == max)
                            {
                                throw new SearchExpressionException("SEARCH_EXPR Function '" + t.Text + "' expects " + min.ToString(CultureInfo.InvariantCulture)
                                    + " arguments, but got " + n.Args.Count.ToString(CultureInfo.InvariantCulture));
                            }
                            throw new SearchExpressionException("SEARCH_EXPR Function '" + t.Text + "' expects between " + min.ToString(CultureInfo.InvariantCulture) + " and "
                                + max.ToString(CultureInfo.InvariantCulture) + " arguments, but got " + n.Args.Count.ToString(CultureInfo.InvariantCulture));
                        }
                        return n;
                    }
                    if (t.Text == "NULL")
                    {
                        n.Kind = ApplyNode.Literal;
                        n.Value = SearchValue.NullValue;
                        return n;
                    }
                    throw new SearchExpressionException("SEARCH_EXPR Unknown symbol '" + t.Text + "'");
                default:
                    throw SyntaxError(t);
            }
        }

        /// <summary>
        /// <c>unescapeStringDup</c>: drop the quotes and the backslash before punctuation or a space.
        /// </summary>
        private static string Unescape(string quoted)
        {
            byte[] b = Encoding.UTF8.GetBytes(quoted);
            List<byte> outp = new List<byte>();
            int end = b.Length - 1;
            int i = 1;
            while (i < end)
            {
                if (b[i] == '\\' && i + 1 < end && (ApplyLexer.IsPunct(b[i + 1]) || ApplyLexer.IsSpace(b[i + 1])))
                {
                    i++;
                    continue;
                }
                outp.Add(b[i]);
                i++;
            }
            return Encoding.UTF8.GetString(outp.ToArray());
        }

        #endregion
    }
}
