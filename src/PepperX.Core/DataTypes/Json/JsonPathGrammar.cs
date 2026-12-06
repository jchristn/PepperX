namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;

    /// <summary>
    /// RedisJSON's JSONPath grammar run by a small PEG interpreter that follows pest 2.8 exactly: implicit
    /// whitespace (a single space) between the items of sequences and repetitions in non-atomic rules, atomic
    /// rules that suppress inner pairs and error tracking, silent rules, positive and negative lookahead, and pest's
    /// error tracking (the furthest failing position and the rules attempted there, a parent dropped when exactly
    /// one child rule was attempted at its position), so compile errors match RedisJSON's text.
    /// </summary>
    internal static class JsonPathGrammar
    {
        #region Private-Members

        private static readonly Dictionary<JsonPathRuleEnum, RuleDef> _Rules = Build();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse a path with the top-level <c>query</c> rule.
        /// </summary>
        /// <param name="input">Path bytes.</param>
        /// <param name="pairs">Top-level pairs (<c>arith_expr</c> then <c>EOI</c>).</param>
        /// <param name="errorPosition">Failure position.</param>
        /// <param name="errorMessage">Failure text after <c>Error at position N: </c>.</param>
        /// <returns>True on success.</returns>
        public static bool TryParse(byte[] input, out List<JsonPathPair> pairs, out int errorPosition, out string errorMessage)
        {
            Parser p = new Parser(input);
            List<JsonPathPair> top = new List<JsonPathPair>();
            p.Children = top;
            bool ok = p.Match(_Rules[JsonPathRuleEnum.query].Body);
            pairs = top;
            errorPosition = 0;
            errorMessage = String.Empty;
            if (ok) return true;
            errorPosition = p.AttemptPos;
            SortedSet<JsonPathRuleEnum> positives = new SortedSet<JsonPathRuleEnum>(p.PosAttempts);
            SortedSet<JsonPathRuleEnum> negatives = new SortedSet<JsonPathRuleEnum>(p.NegAttempts);
            string pos = Join(positives);
            string neg = Join(negatives);
            if (positives.Count == 0 && negatives.Count == 0) errorMessage = "parsing error";
            else if (negatives.Count == 0) errorMessage = "expected one of the following: " + pos;
            else if (positives.Count == 0) errorMessage = "unexpected tokens found: " + neg;
            else errorMessage = "expected one of the following: " + pos + ", unexpected tokens found: " + neg;
            return false;
        }

        /// <summary>
        /// RedisJSON's display name of a rule in compile errors.
        /// </summary>
        /// <param name="rule">Rule.</param>
        /// <returns>Name.</returns>
        public static string DisplayName(JsonPathRuleEnum rule)
        {
            switch (rule)
            {
                case JsonPathRuleEnum.literal: return "<string>";
                case JsonPathRuleEnum.all: return "'*'";
                case JsonPathRuleEnum.full_scan: return "'..'";
                case JsonPathRuleEnum.numbers_list: return "'<number>[,<number>,...]'";
                case JsonPathRuleEnum.string_list: return "'<string>[,<string>,...]'";
                case JsonPathRuleEnum.numbers_range: return "['start:end:steps']";
                case JsonPathRuleEnum.number: return "'<number>'";
                case JsonPathRuleEnum.filter: return "'[?(filter_expression)]'";
                default: return rule.ToString();
            }
        }

        #endregion

        #region Private-Methods

        private static string Join(IEnumerable<JsonPathRuleEnum> rules)
        {
            StringBuilder sb = new StringBuilder();
            foreach (JsonPathRuleEnum r in rules)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(DisplayName(r));
            }
            return sb.ToString();
        }

        private static Dictionary<JsonPathRuleEnum, RuleDef> Build()
        {
            Dictionary<JsonPathRuleEnum, RuleDef> g = new Dictionary<JsonPathRuleEnum, RuleDef>();
            Expr wordBoundary = Neg(C(AsciiAlphanumeric(), L("_")));
            Expr rangeTail = Opt(C(S(L(":"), R(JsonPathRuleEnum.pos_number)), L(":")));

            Atomic(g, JsonPathRuleEnum.literal, Plus(C(Rg('a', 'z'), Rg('A', 'Z'), Rg('0', '9'), L("-"), L("_"), L("`"), L("+"), L("#"), L("%"), L("$"), L("^"), L("/"), L(":"))));
            Silent(g, JsonPathRuleEnum.@string, C(
                S(L("'"), R(JsonPathRuleEnum.string_value), L("'")),
                S(L("\""), R(JsonPathRuleEnum.string_value), L("\"")),
                S(L("\""), R(JsonPathRuleEnum.string_value_escape_1), L("\"")),
                S(L("'"), R(JsonPathRuleEnum.string_value_escape_2), L("'"))));
            Atomic(g, JsonPathRuleEnum.string_escape, L("\\"));
            Atomic(g, JsonPathRuleEnum.string_value, Star(Plus(S(Neg(C(L("\""), L("\\"), L("'"))), Any()))));
            Atomic(g, JsonPathRuleEnum.string_value_escape_1, Star(C(Plus(S(Neg(C(L("\""), L("\\"))), Any())), S(R(JsonPathRuleEnum.string_escape), C(L("\""), L("\\"))))));
            Atomic(g, JsonPathRuleEnum.string_value_escape_2, Star(C(Plus(S(Neg(C(L("'"), L("\\"))), Any())), S(R(JsonPathRuleEnum.string_escape), C(L("'"), L("\\"))))));
            Normal(g, JsonPathRuleEnum.string_list, S(R(JsonPathRuleEnum.@string), Star(S(L(","), R(JsonPathRuleEnum.@string)))));
            Atomic(g, JsonPathRuleEnum.pos_number, S(Rg('1', '9'), Star(Rg('0', '9'))));
            Atomic(g, JsonPathRuleEnum.number, C(S(Opt(L("-")), Rg('1', '9'), Star(Rg('0', '9'))), S(Opt(L("-")), Rg('0', '9'))));
            Atomic(g, JsonPathRuleEnum.@decimal, S(R(JsonPathRuleEnum.number), Opt(S(L("."), Plus(Rg('0', '9'))))));
            Normal(g, JsonPathRuleEnum.numbers_list, S(R(JsonPathRuleEnum.number), Star(S(L(","), R(JsonPathRuleEnum.number)))));
            Normal(g, JsonPathRuleEnum.numbers_range, C(R(JsonPathRuleEnum.full_range), R(JsonPathRuleEnum.right_range), R(JsonPathRuleEnum.all_range), R(JsonPathRuleEnum.left_range)));
            Normal(g, JsonPathRuleEnum.right_range, S(L(":"), R(JsonPathRuleEnum.number), rangeTail));
            Normal(g, JsonPathRuleEnum.all_range, S(L(":"), rangeTail));
            Normal(g, JsonPathRuleEnum.left_range, S(R(JsonPathRuleEnum.number), L(":"), rangeTail));
            Normal(g, JsonPathRuleEnum.full_range, S(R(JsonPathRuleEnum.number), L(":"), R(JsonPathRuleEnum.number), rangeTail));
            Normal(g, JsonPathRuleEnum.from_current, S(L("@"), Opt(R(JsonPathRuleEnum.root))));
            Normal(g, JsonPathRuleEnum.from_root, S(L("$"), Opt(R(JsonPathRuleEnum.root))));
            Silent(g, JsonPathRuleEnum.select_term, C(R(JsonPathRuleEnum.from_current), R(JsonPathRuleEnum.from_root)));
            Silent(g, JsonPathRuleEnum.op, C(R(JsonPathRuleEnum.ge), R(JsonPathRuleEnum.gt), R(JsonPathRuleEnum.le), R(JsonPathRuleEnum.lt), R(JsonPathRuleEnum.eq), R(JsonPathRuleEnum.ne), R(JsonPathRuleEnum.re),
                R(JsonPathRuleEnum.in_op), R(JsonPathRuleEnum.nin_op), R(JsonPathRuleEnum.subsetof_op), R(JsonPathRuleEnum.anyof_op), R(JsonPathRuleEnum.noneof_op), R(JsonPathRuleEnum.size_op), R(JsonPathRuleEnum.empty_op)));
            Atomic(g, JsonPathRuleEnum.ge, L(">="));
            Atomic(g, JsonPathRuleEnum.gt, L(">"));
            Atomic(g, JsonPathRuleEnum.le, L("<="));
            Atomic(g, JsonPathRuleEnum.lt, L("<"));
            Atomic(g, JsonPathRuleEnum.eq, L("=="));
            Atomic(g, JsonPathRuleEnum.ne, L("!="));
            Atomic(g, JsonPathRuleEnum.re, L("=~"));
            Atomic(g, JsonPathRuleEnum.in_op, S(L("in"), wordBoundary));
            Atomic(g, JsonPathRuleEnum.nin_op, S(L("nin"), wordBoundary));
            Atomic(g, JsonPathRuleEnum.subsetof_op, S(L("subsetof"), wordBoundary));
            Atomic(g, JsonPathRuleEnum.anyof_op, S(L("anyof"), wordBoundary));
            Atomic(g, JsonPathRuleEnum.noneof_op, S(L("noneof"), wordBoundary));
            Atomic(g, JsonPathRuleEnum.size_op, S(C(L("sizeof"), L("size")), wordBoundary));
            Atomic(g, JsonPathRuleEnum.empty_op, S(L("empty"), wordBoundary));
            Silent(g, JsonPathRuleEnum.boolean, C(R(JsonPathRuleEnum.boolean_true), R(JsonPathRuleEnum.boolean_false)));
            Atomic(g, JsonPathRuleEnum.boolean_true, L("true"));
            Atomic(g, JsonPathRuleEnum.boolean_false, L("false"));
            Atomic(g, JsonPathRuleEnum.@null, L("null"));
            Normal(g, JsonPathRuleEnum.array_literal, S(L("["), Opt(S(R(JsonPathRuleEnum.json_value), Star(S(L(","), R(JsonPathRuleEnum.json_value))))), L("]")));
            Normal(g, JsonPathRuleEnum.object_literal, S(L("{"), Opt(S(R(JsonPathRuleEnum.object_member), Star(S(L(","), R(JsonPathRuleEnum.object_member))))), L("}")));
            Normal(g, JsonPathRuleEnum.object_member, S(R(JsonPathRuleEnum.@string), L(":"), R(JsonPathRuleEnum.json_value)));
            Silent(g, JsonPathRuleEnum.json_value, C(R(JsonPathRuleEnum.@decimal), R(JsonPathRuleEnum.@string), R(JsonPathRuleEnum.boolean), R(JsonPathRuleEnum.@null), R(JsonPathRuleEnum.array_literal), R(JsonPathRuleEnum.object_literal)));
            Atomic(g, JsonPathRuleEnum.function_name, S(C(Rg('a', 'z'), Rg('A', 'Z')), Star(C(AsciiAlphanumeric(), L("_")))));
            Normal(g, JsonPathRuleEnum.function_call, S(R(JsonPathRuleEnum.function_name), L("("), Opt(S(R(JsonPathRuleEnum.term), Star(S(L(","), R(JsonPathRuleEnum.term))))), L(")")));
            Silent(g, JsonPathRuleEnum.term, C(R(JsonPathRuleEnum.select_term), R(JsonPathRuleEnum.@decimal), R(JsonPathRuleEnum.@string), R(JsonPathRuleEnum.boolean), R(JsonPathRuleEnum.@null),
                R(JsonPathRuleEnum.array_literal), R(JsonPathRuleEnum.object_literal), R(JsonPathRuleEnum.function_call)));
            Atomic(g, JsonPathRuleEnum.add, L("+"));
            Atomic(g, JsonPathRuleEnum.sub, L("-"));
            Atomic(g, JsonPathRuleEnum.mul, L("*"));
            Atomic(g, JsonPathRuleEnum.div, L("/"));
            Atomic(g, JsonPathRuleEnum.rem, L("%"));
            Silent(g, JsonPathRuleEnum.add_op, C(R(JsonPathRuleEnum.add), R(JsonPathRuleEnum.sub)));
            Silent(g, JsonPathRuleEnum.mul_op, C(R(JsonPathRuleEnum.mul), R(JsonPathRuleEnum.div), R(JsonPathRuleEnum.rem)));
            Atomic(g, JsonPathRuleEnum.neg, L("-"));
            Atomic(g, JsonPathRuleEnum.pos, L("+"));
            Silent(g, JsonPathRuleEnum.unary_op, C(R(JsonPathRuleEnum.neg), R(JsonPathRuleEnum.pos)));
            Normal(g, JsonPathRuleEnum.postfix_method, S(L("."), R(JsonPathRuleEnum.function_name), L("("), Opt(S(R(JsonPathRuleEnum.arith_expr), Star(S(L(","), R(JsonPathRuleEnum.arith_expr))))), L(")")));
            Normal(g, JsonPathRuleEnum.get_keys_op, L("~"));
            Silent(g, JsonPathRuleEnum.method_chain, S(R(JsonPathRuleEnum.term), Opt(C(R(JsonPathRuleEnum.get_keys_op), Plus(R(JsonPathRuleEnum.postfix_method))))));
            Silent(g, JsonPathRuleEnum.arith_primary, C(S(L("("), R(JsonPathRuleEnum.arith_expr), L(")")), R(JsonPathRuleEnum.method_chain)));
            Normal(g, JsonPathRuleEnum.arith_factor, S(Opt(R(JsonPathRuleEnum.unary_op)), R(JsonPathRuleEnum.arith_primary)));
            Normal(g, JsonPathRuleEnum.arith_term, S(R(JsonPathRuleEnum.arith_factor), Star(S(R(JsonPathRuleEnum.mul_op), R(JsonPathRuleEnum.arith_factor)))));
            Normal(g, JsonPathRuleEnum.arith_expr, S(R(JsonPathRuleEnum.arith_term), Star(S(R(JsonPathRuleEnum.add_op), R(JsonPathRuleEnum.arith_term)))));
            Normal(g, JsonPathRuleEnum.single_filter, S(R(JsonPathRuleEnum.arith_expr), Opt(S(R(JsonPathRuleEnum.op), R(JsonPathRuleEnum.arith_expr)))));
            Silent(g, JsonPathRuleEnum.filter_relation, C(R(JsonPathRuleEnum.and), R(JsonPathRuleEnum.or)));
            Normal(g, JsonPathRuleEnum.and, L("&&"));
            Normal(g, JsonPathRuleEnum.or, L("||"));
            Normal(g, JsonPathRuleEnum.negation, S(L("!"), R(JsonPathRuleEnum.inner_filter)));
            Silent(g, JsonPathRuleEnum.filter_parentheses, S(L("("), Star(C(R(JsonPathRuleEnum.@string), R(JsonPathRuleEnum.filter_parentheses), S(Neg(C(L("("), L(")"), L("'"), L("\""))), Any()))), L(")")));
            Silent(g, JsonPathRuleEnum.grouped_filter, S(Pos(S(R(JsonPathRuleEnum.filter_parentheses), Neg(C(R(JsonPathRuleEnum.op), R(JsonPathRuleEnum.add_op), R(JsonPathRuleEnum.mul_op))))), L("("), R(JsonPathRuleEnum.filter), L(")")));
            Silent(g, JsonPathRuleEnum.inner_filter, C(R(JsonPathRuleEnum.negation), R(JsonPathRuleEnum.grouped_filter), R(JsonPathRuleEnum.single_filter)));
            Normal(g, JsonPathRuleEnum.filter, S(R(JsonPathRuleEnum.inner_filter), Star(S(R(JsonPathRuleEnum.filter_relation), R(JsonPathRuleEnum.inner_filter)))));
            Normal(g, JsonPathRuleEnum.all, L("*"));
            Normal(g, JsonPathRuleEnum.full_scan, L(".."));
            Silent(g, JsonPathRuleEnum.bracket, C(R(JsonPathRuleEnum.numbers_range), R(JsonPathRuleEnum.numbers_list), R(JsonPathRuleEnum.string_list), R(JsonPathRuleEnum.all), S(L("?"), R(JsonPathRuleEnum.filter))));
            Silent(g, JsonPathRuleEnum.element, C(
                S(L("."), Neg(S(R(JsonPathRuleEnum.function_name), L("("))), R(JsonPathRuleEnum.literal)),
                S(R(JsonPathRuleEnum.full_scan), C(R(JsonPathRuleEnum.literal), R(JsonPathRuleEnum.all), S(L("["), R(JsonPathRuleEnum.bracket), L("]")))),
                S(L("."), R(JsonPathRuleEnum.all)),
                S(Opt(L(".")), L("["), R(JsonPathRuleEnum.bracket), L("]"))));
            Atomic(g, JsonPathRuleEnum.op_keyword, S(C(L("in"), L("nin"), L("subsetof"), L("anyof"), L("noneof"), L("sizeof"), L("size"), L("empty")), wordBoundary));
            Silent(g, JsonPathRuleEnum.first_element, C(S(Neg(R(JsonPathRuleEnum.op_keyword)), R(JsonPathRuleEnum.literal)), R(JsonPathRuleEnum.all)));
            Normal(g, JsonPathRuleEnum.root, S(C(R(JsonPathRuleEnum.element), R(JsonPathRuleEnum.first_element)), Star(R(JsonPathRuleEnum.element))));
            Normal(g, JsonPathRuleEnum.simple_root, S(L("."), R(JsonPathRuleEnum.literal)));
            Silent(g, JsonPathRuleEnum.query, S(new SoiExpr(), R(JsonPathRuleEnum.arith_expr), R(JsonPathRuleEnum.EOI)));
            g[JsonPathRuleEnum.EOI] = new RuleDef(JsonPathRuleEnum.EOI, RuleKindEnum.Normal, new EoiExpr());
            g[JsonPathRuleEnum.WHITESPACE] = new RuleDef(JsonPathRuleEnum.WHITESPACE, RuleKindEnum.SilentAtomic, L(" "));
            return g;
        }

        private static void Normal(Dictionary<JsonPathRuleEnum, RuleDef> g, JsonPathRuleEnum rule, Expr body)
        {
            g[rule] = new RuleDef(rule, RuleKindEnum.Normal, body);
        }

        private static void Atomic(Dictionary<JsonPathRuleEnum, RuleDef> g, JsonPathRuleEnum rule, Expr body)
        {
            g[rule] = new RuleDef(rule, RuleKindEnum.Atomic, body);
        }

        private static void Silent(Dictionary<JsonPathRuleEnum, RuleDef> g, JsonPathRuleEnum rule, Expr body)
        {
            g[rule] = new RuleDef(rule, RuleKindEnum.Silent, body);
        }

        private static Expr L(string s)
        {
            return new LitExpr(Encoding.ASCII.GetBytes(s));
        }

        private static Expr Rg(char lo, char hi)
        {
            return new RangeExpr((byte)lo, (byte)hi);
        }

        private static Expr AsciiAlphanumeric()
        {
            return C(Rg('a', 'z'), Rg('A', 'Z'), Rg('0', '9'));
        }

        private static Expr R(JsonPathRuleEnum rule)
        {
            return new RefExpr(rule);
        }

        private static Expr S(params Expr[] items)
        {
            return new SeqExpr(items);
        }

        private static Expr C(params Expr[] items)
        {
            return new ChoiceExpr(items);
        }

        private static Expr Opt(Expr e)
        {
            return new OptExpr(e);
        }

        private static Expr Star(Expr e)
        {
            return new RepeatExpr(e, false);
        }

        private static Expr Plus(Expr e)
        {
            return new RepeatExpr(e, true);
        }

        private static Expr Pos(Expr e)
        {
            return new LookExpr(e, true);
        }

        private static Expr Neg(Expr e)
        {
            return new LookExpr(e, false);
        }

        private static Expr Any()
        {
            return new AnyExpr();
        }

        #endregion

        #region Private-Classes

        private enum RuleKindEnum
        {
            Normal,
            Atomic,
            Silent,
            SilentAtomic
        }

        private enum LookaheadEnum
        {
            None,
            Positive,
            Negative
        }

        private sealed class RuleDef
        {
            public JsonPathRuleEnum Rule { get; }
            public RuleKindEnum Kind { get; }
            public Expr Body { get; }

            public RuleDef(JsonPathRuleEnum rule, RuleKindEnum kind, Expr body)
            {
                Rule = rule;
                Kind = kind;
                Body = body;
            }
        }

        private sealed class Parser
        {
            public byte[] Input { get; }
            public int Pos { get; set; } = 0;
            public bool IsAtomic { get; set; } = false;
            public LookaheadEnum Lookahead { get; set; } = LookaheadEnum.None;
            public int AttemptPos { get; set; } = 0;
            public List<JsonPathRuleEnum> PosAttempts { get; } = new List<JsonPathRuleEnum>();
            public List<JsonPathRuleEnum> NegAttempts { get; } = new List<JsonPathRuleEnum>();
            public List<JsonPathPair> Children { get; set; } = new List<JsonPathPair>();
            public int Calls { get; set; } = 0;

            public Parser(byte[] input)
            {
                Input = input;
            }

            public bool Match(Expr e)
            {
                int pos = Pos;
                int count = Children.Count;
                bool ok = e.Match(this);
                if (!ok)
                {
                    Pos = pos;
                    if (Children.Count > count) Children.RemoveRange(count, Children.Count - count);
                }
                return ok;
            }

            public void Skip()
            {
                if (IsAtomic) return;
                while (Pos < Input.Length && Input[Pos] == (byte)' ') Pos++;
            }

            public bool CallRule(JsonPathRuleEnum rule)
            {
                RuleDef def = _Rules[rule];
                if (def.Kind == RuleKindEnum.Silent) return Match(def.Body);
                if (def.Kind == RuleKindEnum.SilentAtomic)
                {
                    bool saved = IsAtomic;
                    IsAtomic = true;
                    bool r = Match(def.Body);
                    IsAtomic = saved;
                    return r;
                }
                int actualPos = Pos;
                int posIndex = 0;
                int negIndex = 0;
                if (actualPos == AttemptPos)
                {
                    posIndex = PosAttempts.Count;
                    negIndex = NegAttempts.Count;
                }
                int attempts = AttemptsAt(actualPos);
                bool makesPair = Lookahead == LookaheadEnum.None && !IsAtomic;
                List<JsonPathPair> parent = Children;
                List<JsonPathPair> mine = new List<JsonPathPair>();
                Children = mine;
                bool ok;
                if (def.Kind == RuleKindEnum.Atomic)
                {
                    bool saved = IsAtomic;
                    IsAtomic = true;
                    ok = Match(def.Body);
                    IsAtomic = saved;
                }
                else
                {
                    ok = Match(def.Body);
                }
                Children = parent;
                if (ok)
                {
                    if (Lookahead == LookaheadEnum.Negative) Track(rule, actualPos, posIndex, negIndex, attempts);
                    if (makesPair) parent.Add(new JsonPathPair(rule, Input, actualPos, Pos, mine));
                    else if (!IsAtomic && Lookahead == LookaheadEnum.None) parent.AddRange(mine);
                    return true;
                }
                if (Lookahead != LookaheadEnum.Negative) Track(rule, actualPos, posIndex, negIndex, attempts);
                Pos = actualPos;
                return false;
            }

            private int AttemptsAt(int pos)
            {
                return AttemptPos == pos ? PosAttempts.Count + NegAttempts.Count : 0;
            }

            private void Track(JsonPathRuleEnum rule, int pos, int posIndex, int negIndex, int prevAttempts)
            {
                if (IsAtomic) return;
                int curr = AttemptsAt(pos);
                if (curr > prevAttempts && curr - prevAttempts == 1) return;
                if (pos == AttemptPos)
                {
                    if (PosAttempts.Count > posIndex) PosAttempts.RemoveRange(posIndex, PosAttempts.Count - posIndex);
                    if (NegAttempts.Count > negIndex) NegAttempts.RemoveRange(negIndex, NegAttempts.Count - negIndex);
                }
                if (pos > AttemptPos)
                {
                    PosAttempts.Clear();
                    NegAttempts.Clear();
                    AttemptPos = pos;
                }
                if (pos == AttemptPos)
                {
                    if (Lookahead != LookaheadEnum.Negative) PosAttempts.Add(rule);
                    else NegAttempts.Add(rule);
                }
            }
        }

        private abstract class Expr
        {
            public abstract bool Match(Parser p);
        }

        private sealed class LitExpr : Expr
        {
            private readonly byte[] _Bytes;

            public LitExpr(byte[] bytes)
            {
                _Bytes = bytes;
            }

            public override bool Match(Parser p)
            {
                if (p.Pos + _Bytes.Length > p.Input.Length) return false;
                for (int i = 0; i < _Bytes.Length; i++)
                {
                    if (p.Input[p.Pos + i] != _Bytes[i]) return false;
                }
                p.Pos += _Bytes.Length;
                return true;
            }
        }

        private sealed class RangeExpr : Expr
        {
            private readonly byte _Lo;
            private readonly byte _Hi;

            public RangeExpr(byte lo, byte hi)
            {
                _Lo = lo;
                _Hi = hi;
            }

            public override bool Match(Parser p)
            {
                if (p.Pos >= p.Input.Length) return false;
                byte b = p.Input[p.Pos];
                if (b < _Lo || b > _Hi) return false;
                p.Pos++;
                return true;
            }
        }

        private sealed class AnyExpr : Expr
        {
            public override bool Match(Parser p)
            {
                if (p.Pos >= p.Input.Length) return false;
                byte b = p.Input[p.Pos];
                int len = b < 0x80 ? 1 : b >= 0xF0 ? 4 : b >= 0xE0 ? 3 : b >= 0xC0 ? 2 : 1;
                p.Pos = Math.Min(p.Input.Length, p.Pos + len);
                return true;
            }
        }

        private sealed class SoiExpr : Expr
        {
            public override bool Match(Parser p)
            {
                return p.Pos == 0;
            }
        }

        private sealed class EoiExpr : Expr
        {
            public override bool Match(Parser p)
            {
                return p.Pos == p.Input.Length;
            }
        }

        private sealed class RefExpr : Expr
        {
            private readonly JsonPathRuleEnum _Rule;

            public RefExpr(JsonPathRuleEnum rule)
            {
                _Rule = rule;
            }

            public override bool Match(Parser p)
            {
                return p.CallRule(_Rule);
            }
        }

        private sealed class SeqExpr : Expr
        {
            private readonly Expr[] _Items;

            public SeqExpr(Expr[] items)
            {
                _Items = items;
            }

            public override bool Match(Parser p)
            {
                for (int i = 0; i < _Items.Length; i++)
                {
                    if (i > 0) p.Skip();
                    if (!p.Match(_Items[i])) return false;
                }
                return true;
            }
        }

        private sealed class ChoiceExpr : Expr
        {
            private readonly Expr[] _Items;

            public ChoiceExpr(Expr[] items)
            {
                _Items = items;
            }

            public override bool Match(Parser p)
            {
                foreach (Expr e in _Items)
                {
                    if (p.Match(e)) return true;
                }
                return false;
            }
        }

        private sealed class OptExpr : Expr
        {
            private readonly Expr _Item;

            public OptExpr(Expr item)
            {
                _Item = item;
            }

            public override bool Match(Parser p)
            {
                p.Match(_Item);
                return true;
            }
        }

        private sealed class RepeatExpr : Expr
        {
            private readonly Expr _Item;
            private readonly bool _AtLeastOne;

            public RepeatExpr(Expr item, bool atLeastOne)
            {
                _Item = item;
                _AtLeastOne = atLeastOne;
            }

            public override bool Match(Parser p)
            {
                if (!p.Match(_Item)) return !_AtLeastOne;
                while (true)
                {
                    int pos = p.Pos;
                    int count = p.Children.Count;
                    p.Skip();
                    if (!p.Match(_Item))
                    {
                        p.Pos = pos;
                        if (p.Children.Count > count) p.Children.RemoveRange(count, p.Children.Count - count);
                        return true;
                    }
                    if (p.Pos == pos) return true;
                }
            }
        }

        private sealed class LookExpr : Expr
        {
            private readonly Expr _Item;
            private readonly bool _Positive;

            public LookExpr(Expr item, bool positive)
            {
                _Item = item;
                _Positive = positive;
            }

            public override bool Match(Parser p)
            {
                LookaheadEnum initial = p.Lookahead;
                if (_Positive) p.Lookahead = initial == LookaheadEnum.Negative ? LookaheadEnum.Negative : LookaheadEnum.Positive;
                else p.Lookahead = initial == LookaheadEnum.Negative ? LookaheadEnum.Positive : LookaheadEnum.Negative;
                int pos = p.Pos;
                int count = p.Children.Count;
                bool ok = p.Match(_Item);
                p.Pos = pos;
                if (p.Children.Count > count) p.Children.RemoveRange(count, p.Children.Count - count);
                p.Lookahead = initial;
                return _Positive ? ok : !ok;
            }
        }

        #endregion
    }
}
