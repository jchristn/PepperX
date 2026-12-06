namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// An APPLY or FILTER expression (RediSearch 8.12.1 <c>aggregate/expr</c>): the Ragel lexer's longest-match
    /// tokens (so <c>4-3</c> lexes as two numbers and is a syntax error, as in Redis), the Lemon grammar's
    /// precedences (<c>||</c> lowest, then <c>&amp;&amp;</c>, <c>!</c>, comparisons (non-associative), <c>+ -</c>,
    /// <c>* / %</c>, and right-associative <c>^</c>), and the evaluator's semantics for missing properties, comparisons,
    /// and every function in <c>aggregate/functions</c> (see <see cref="ApplyFunctions"/>).
    /// </summary>
    public sealed class ApplyExpression
    {
        #region Public-Members

        /// <summary>
        /// The expression text.
        /// </summary>
        public string Text { get; }

        /// <summary>
        /// Properties the expression reads (without the <c>@</c>), in first-use order.
        /// </summary>
        public IReadOnlyList<string> Properties => _Properties;

        #endregion

        #region Private-Members

        private readonly ApplyNode _Root;
        private readonly List<string> _Properties = new List<string>();

        private const int _Ok = 0;
        private const int _Err = 1;
        private const int _Missing = 2;

        #endregion

        #region Constructors-and-Factories

        private ApplyExpression(string text, ApplyNode root)
        {
            Text = text;
            _Root = root;
            CollectProperties(root);
        }

        /// <summary>
        /// Parse an expression.
        /// </summary>
        /// <param name="text">Expression.</param>
        /// <returns>Expression.</returns>
        /// <exception cref="SearchExpressionException">Syntax error, with Redis's message.</exception>
        public static ApplyExpression Parse(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            List<ApplyToken> tokens = ApplyLexer.Tokenize(text);
            ApplyParser parser = new ApplyParser(tokens);
            ApplyNode root = parser.ParseProgram();
            return new ApplyExpression(text, root);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Evaluate against a row.
        /// </summary>
        /// <param name="row">Row.</param>
        /// <returns>Value.</returns>
        /// <exception cref="SearchExpressionException">Evaluation error, with Redis's message.</exception>
        public SearchValue Evaluate(AggregateRow row)
        {
            if (row == null) throw new ArgumentNullException(nameof(row));
            ApplyEvalContext ctx = new ApplyEvalContext(row);
            SearchValue result;
            int rc = Eval(ctx, _Root, out result);
            if (rc != _Ok) throw new SearchExpressionException(ctx.Error ?? "Error evaluating expression");
            return result;
        }

        #endregion

        #region Private-Methods

        private void CollectProperties(ApplyNode n)
        {
            if (n.Kind == ApplyNode.Property && !_Properties.Contains(n.Name)) _Properties.Add(n.Name);
            if (n.Left != null) CollectProperties(n.Left);
            if (n.Right != null) CollectProperties(n.Right);
            foreach (ApplyNode a in n.Args) CollectProperties(a);
        }

        internal static int Eval(ApplyEvalContext ctx, ApplyNode e, out SearchValue result)
        {
            switch (e.Kind)
            {
                case ApplyNode.Literal:
                    result = e.Value;
                    return _Ok;
                case ApplyNode.Property:
                    {
                        SearchValue? v = ctx.Row.Get(e.Name);
                        if (v == null)
                        {
                            ctx.SetError("SEARCH_VALUE_NOT_FOUND Could not find the value for a parameter name, consider using EXISTS if applicable for " + e.Name);
                            result = SearchValue.NullValue;
                            return _Missing;
                        }
                        result = v;
                        return _Ok;
                    }
                case ApplyNode.Function:
                    return EvalFunction(ctx, e, out result);
                case ApplyNode.Op:
                    return EvalOp(ctx, e, out result);
                case ApplyNode.Predicate:
                    return EvalPredicate(ctx, e, out result);
                case ApplyNode.Inverted:
                    {
                        SearchValue child;
                        if (Eval(ctx, e.Left!, out child) != _Ok)
                        {
                            result = SearchValue.NullValue;
                            return _Err;
                        }
                        result = SearchValue.FromNumber(child.BoolTest() ? 0 : 1);
                        return _Ok;
                    }
            }
            result = SearchValue.NullValue;
            return _Err;
        }

        private static int EvalFunction(ApplyEvalContext ctx, ApplyNode f, out SearchValue result)
        {
            result = SearchValue.NullValue;
            if (String.Equals(f.Name, "case", StringComparison.OrdinalIgnoreCase))
            {
                SearchValue cond;
                int rc = Eval(ctx, f.Args[0], out cond);
                if (rc != _Ok) return rc;
                return Eval(ctx, f.Args[cond.BoolTest() ? 1 : 2], out result);
            }
            if (String.Equals(f.Name, "exists", StringComparison.OrdinalIgnoreCase))
            {
                SearchValue ev;
                int erc = Eval(ctx, f.Args[0], out ev);
                if (erc == _Err) return _Err;
                if (erc == _Missing) ctx.Error = null;
                result = SearchValue.FromNumber(erc == _Missing ? 0 : 1);
                return _Ok;
            }
            List<SearchValue> args = new List<SearchValue>();
            foreach (ApplyNode a in f.Args)
            {
                SearchValue v;
                int rc = Eval(ctx, a, out v);
                if (rc != _Ok) return _Err;
                args.Add(v);
            }
            string? error;
            SearchValue? r = ApplyFunctions.Invoke(f.Name, args, ctx.Row, out error);
            if (error != null)
            {
                ctx.SetError(error);
                return _Err;
            }
            result = r ?? SearchValue.NullValue;
            return _Ok;
        }

        private static int EvalOp(ApplyEvalContext ctx, ApplyNode op, out SearchValue result)
        {
            result = SearchValue.NullValue;
            SearchValue l;
            SearchValue r;
            if (Eval(ctx, op.Left!, out l) != _Ok) return _Err;
            if (Eval(ctx, op.Right!, out r) != _Ok) return _Err;
            double n1;
            double n2;
            if (!l.TryToNumber(out n1) || !r.TryToNumber(out n2))
            {
                ctx.SetError("SEARCH_NUMERIC_VALUE_INVALID Invalid numeric value");
                return _Err;
            }
            double res;
            switch (op.Operator)
            {
                case '+': res = n1 + n2; break;
                case '-': res = n1 - n2; break;
                case '*': res = n1 * n2; break;
                case '/': res = n1 / n2; break;
                case (char)37: res = CFmod(n1, n2); break;
                default: res = Math.Pow(n1, n2); break;
            }
            if (Double.IsNaN(res) && !Double.IsNaN(n1) && !Double.IsNaN(n2)) res = NegativeNaN;
            result = SearchValue.FromNumber(res);
            return _Ok;
        }

        /// <summary>
        /// The NaN x86-64 produces for invalid operations (sign bit set, printed <c>-nan</c> by glibc).
        /// </summary>
        internal static readonly double NegativeNaN = BitConverter.Int64BitsToDouble(unchecked((long)0xFFF8000000000000UL));

        /// <summary>
        /// The C <c>NAN</c> macro (printed <c>nan</c>).
        /// </summary>
        internal static readonly double PositiveNaN = BitConverter.Int64BitsToDouble(0x7FF8000000000000L);

        /// <summary>
        /// C <c>fmod</c>.
        /// </summary>
        /// <param name="x">Dividend.</param>
        /// <param name="y">Divisor.</param>
        /// <returns>Remainder with the sign of the dividend.</returns>
        internal static double CFmod(double x, double y)
        {
            return x % y;
        }

        private static int EvalPredicate(ApplyEvalContext ctx, ApplyNode p, out SearchValue result)
        {
            result = SearchValue.NullValue;
            bool logical = p.Condition == "&&" || p.Condition == "||";
            SearchValue l;
            SearchValue r;
            int rc = EvalOperand(ctx, p.Left!, logical, p.Condition, out l, ref result);
            if (rc != -1) return rc;
            rc = EvalOperand(ctx, p.Right!, logical, p.Condition, out r, ref result);
            if (rc != -1) return rc;
            bool res;
            string? error = null;
            switch (p.Condition)
            {
                case "==": res = SearchValue.AreEqual(l, r); break;
                case "!=": res = !SearchValue.AreEqual(l, r); break;
                case "<": res = SearchValue.Compare(l, r, out error) < 0; break;
                case "<=": res = SearchValue.Compare(l, r, out error) <= 0; break;
                case ">": res = SearchValue.Compare(l, r, out error) > 0; break;
                case ">=": res = SearchValue.Compare(l, r, out error) >= 0; break;
                case "&&": res = l.BoolTest() && r.BoolTest(); break;
                default: res = l.BoolTest() || r.BoolTest(); break;
            }
            if (error != null) ctx.SetError(error);
            if (ctx.Error != null) return _Err;
            result = SearchValue.FromNumber(res ? 1 : 0);
            return _Ok;
        }

        // Returns -1 to continue, otherwise the code to return (result possibly set).
        private static int EvalOperand(ApplyEvalContext ctx, ApplyNode operand, bool logical, string cond, out SearchValue val, ref SearchValue result)
        {
            int rc = Eval(ctx, operand, out val);
            if (rc == _Err) return _Err;
            if (rc == _Missing && !logical) return _Err;
            if (logical)
            {
                bool b = val.BoolTest();
                if ((cond == "&&" && !b) || (cond == "||" && b))
                {
                    result = SearchValue.FromNumber(b ? 1 : 0);
                    return _Ok;
                }
            }
            return -1;
        }

        #endregion
    }
}
