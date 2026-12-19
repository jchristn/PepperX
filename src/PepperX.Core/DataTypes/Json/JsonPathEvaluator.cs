namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Evaluates a compiled JSONPath parse tree over a document, ported from RedisJSON's <c>PathCalculator</c>:
    /// path steps (keys, unions, indexes clamped to the array, slices with positive steps, wildcards, recursive
    /// descent visiting a node before its children), filters over the children of arrays and objects (any-of
    /// comparisons over node lists, integer and double coercion, type-strict literal equality, substring regex
    /// search, <c>&amp;&amp;</c> binding tighter than <c>||</c>), arithmetic, functions and postfix methods.
    /// </summary>
    internal sealed class JsonPathEvaluator
    {
        #region Private-Members

        private const int _NodeWork = 8;
        // A match with its place in the list, and the array of its path.
        private const int _MatchSize = 80;

        private const int _MostSlowPatterns = 3;

        private readonly JsonValue _Root;
        private readonly Dictionary<string, JsonPathRegex?> _RegexCache = new Dictionary<string, JsonPathRegex?>(StringComparer.Ordinal);
        private int _SlowPatterns = 0;

        #endregion

        #region Constructors-and-Factories

        public JsonPathEvaluator(JsonValue root)
        {
            _Root = root;
        }

        #endregion

        #region Public-Methods

        public void Calc(List<JsonPathPair> pairs, int index, JsonValue json, List<string> path, List<JsonPathMatch> results, int limit)
        {
            if (limit > 0 && results.Count >= limit) return;
            // Several recursive steps visit the same nodes again and again.
            CommandBudget.Work(_NodeWork);
            if (index >= pairs.Count)
            {
                CommandBudget.Hold(_MatchSize + (path.Count * (long)IntPtr.Size));
                results.Add(new JsonPathMatch(json, path.ToArray()));
                return;
            }
            JsonPathPair curr = pairs[index];
            switch (curr.Rule)
            {
                case JsonPathRuleEnum.full_scan:
                    Calc(pairs, index + 1, json, path, results, limit);
                    FullScan(pairs, index + 1, json, path, results, limit);
                    break;
                case JsonPathRuleEnum.all:
                    if (json.Kind == JsonValueKindEnum.Object)
                    {
                        JsonObject o = json.Object;
                        for (int i = 0; i < o.Count; i++) Step(pairs, index + 1, o.ValueAt(i), path, o.KeyAt(i), results, limit);
                    }
                    else if (json.Kind == JsonValueKindEnum.Array)
                    {
                        JsonArray a = json.Array;
                        for (int i = 0; i < a.Count; i++) Step(pairs, index + 1, a[i], path, IndexText(i), results, limit);
                    }
                    break;
                case JsonPathRuleEnum.literal:
                    if (json.Kind == JsonValueKindEnum.Object)
                    {
                        string key = curr.AsStr();
                        JsonValue? v = json.Object.Get(key);
                        if (v != null) Step(pairs, index + 1, v, path, key, results, limit);
                    }
                    break;
                case JsonPathRuleEnum.string_list:
                    if (json.Kind == JsonValueKindEnum.Object)
                    {
                        foreach (JsonPathPair c in curr.Inner)
                        {
                            string key = Unescape(c);
                            JsonValue? v = json.Object.Get(key);
                            if (v != null) Step(pairs, index + 1, v, path, key, results, limit);
                        }
                    }
                    break;
                case JsonPathRuleEnum.numbers_list:
                    if (json.Kind == JsonValueKindEnum.Array)
                    {
                        int n = json.Array.Count;
                        foreach (JsonPathPair c in curr.Inner)
                        {
                            long i = AbsIndex(ParseIndex(c.AsStr()), n);
                            if (i < n) Step(pairs, index + 1, json.Array[(int)i], path, IndexText((int)i), results, limit);
                        }
                    }
                    break;
                case JsonPathRuleEnum.numbers_range:
                    if (json.Kind == JsonValueKindEnum.Array) CalcRange(pairs, index, curr, json, path, results, limit);
                    break;
                case JsonPathRuleEnum.filter:
                    if (json.Kind == JsonValueKindEnum.Object)
                    {
                        JsonObject o = json.Object;
                        List<string> keys = new List<string>();
                        List<JsonValue> values = new List<JsonValue>();
                        for (int i = 0; i < o.Count; i++)
                        {
                            keys.Add(o.KeyAt(i));
                            values.Add(o.ValueAt(i));
                        }
                        for (int i = 0; i < keys.Count; i++)
                        {
                            if (EvaluateFilter(curr.Inner, 0, values[i])) Step(pairs, index + 1, values[i], path, keys[i], results, limit);
                        }
                    }
                    else if (json.Kind == JsonValueKindEnum.Array)
                    {
                        JsonArray a = json.Array;
                        for (int i = 0; i < a.Count; i++)
                        {
                            if (EvaluateFilter(curr.Inner, 0, a[i])) Step(pairs, index + 1, a[i], path, IndexText(i), results, limit);
                        }
                    }
                    break;
                default:
                    break;
            }
        }

        public List<JsonValue> Project(JsonPathPair expr)
        {
            return TermToOutputs(EvaluateArithExpr(expr, _Root));
        }

        #endregion

        #region Private-Methods-Paths

        private static string IndexText(int i)
        {
            return i.ToString(CultureInfo.InvariantCulture);
        }

        private void Step(List<JsonPathPair> pairs, int index, JsonValue child, List<string> path, string token, List<JsonPathMatch> results, int limit)
        {
            path.Add(token);
            Calc(pairs, index, child, path, results, limit);
            path.RemoveAt(path.Count - 1);
        }

        private void FullScan(List<JsonPathPair> pairs, int index, JsonValue json, List<string> path, List<JsonPathMatch> results, int limit)
        {
            if (json.Kind == JsonValueKindEnum.Object)
            {
                JsonObject o = json.Object;
                for (int i = 0; i < o.Count; i++)
                {
                    path.Add(o.KeyAt(i));
                    Calc(pairs, index, o.ValueAt(i), path, results, limit);
                    FullScan(pairs, index, o.ValueAt(i), path, results, limit);
                    path.RemoveAt(path.Count - 1);
                }
            }
            else if (json.Kind == JsonValueKindEnum.Array)
            {
                JsonArray a = json.Array;
                for (int i = 0; i < a.Count; i++)
                {
                    path.Add(IndexText(i));
                    Calc(pairs, index, a[i], path, results, limit);
                    FullScan(pairs, index, a[i], path, results, limit);
                    path.RemoveAt(path.Count - 1);
                }
            }
        }

        internal static long AbsIndex(long i, long n)
        {
            if (i >= 0) return Math.Min(i, n);
            if (i == Int64.MinValue) return 0;
            return Math.Max(i + n, 0);
        }

        internal static long ParseIndex(string s)
        {
            long v;
            if (Int64.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v)) return v;
            return s.StartsWith("-", StringComparison.Ordinal) ? Int64.MinValue : Int64.MaxValue;
        }

        private static long ParseStep(string s)
        {
            ulong v;
            if (UInt64.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out v)) return v > (ulong)Int64.MaxValue ? Int64.MaxValue : (long)v;
            return Int64.MaxValue;
        }

        private void CalcRange(List<JsonPathPair> pairs, int index, JsonPathPair curr, JsonValue json, List<string> path, List<JsonPathMatch> results, int limit)
        {
            long n = json.Array.Count;
            if (curr.Inner.Count == 0) return;
            JsonPathPair spec = curr.Inner[0];
            List<JsonPathPair> it = spec.Inner;
            long start;
            long end;
            long step;
            switch (spec.Rule)
            {
                case JsonPathRuleEnum.right_range:
                    if (it.Count < 1) return;
                    start = 0;
                    end = AbsIndex(ParseIndex(it[0].AsStr()), n);
                    step = it.Count > 1 ? ParseStep(it[1].AsStr()) : 1;
                    break;
                case JsonPathRuleEnum.all_range:
                    start = 0;
                    end = n;
                    step = it.Count > 0 ? ParseStep(it[0].AsStr()) : 1;
                    break;
                case JsonPathRuleEnum.left_range:
                    if (it.Count < 1) return;
                    start = AbsIndex(ParseIndex(it[0].AsStr()), n);
                    end = n;
                    step = it.Count > 1 ? ParseStep(it[1].AsStr()) : 1;
                    break;
                case JsonPathRuleEnum.full_range:
                    if (it.Count < 2) return;
                    start = AbsIndex(ParseIndex(it[0].AsStr()), n);
                    end = AbsIndex(ParseIndex(it[1].AsStr()), n);
                    step = it.Count > 2 ? ParseStep(it[2].AsStr()) : 1;
                    break;
                default:
                    return;
            }
            for (long i = start; i < end; i += step)
            {
                if (i < n) Step(pairs, index + 1, json.Array[(int)i], path, IndexText((int)i), results, limit);
                if (step > Int64.MaxValue - i) break;
            }
        }

        internal static string Unescape(JsonPathPair pair)
        {
            string s = pair.AsStr();
            switch (pair.Rule)
            {
                case JsonPathRuleEnum.string_value_escape_1: return s.Replace("\\\\", "\\").Replace("\\\"", "\"");
                case JsonPathRuleEnum.string_value_escape_2: return s.Replace("\\\\", "\\").Replace("\\'", "'");
                default: return s;
            }
        }

        #endregion

        #region Private-Methods-Filters

        private bool EvaluateFilter(List<JsonPathPair> items, int start, JsonValue json)
        {
            if (start >= items.Count) return false;
            bool first = EvaluateFilterOperand(items[start], json);
            int i = start + 1;
            while (i < items.Count)
            {
                JsonPathPair relation = items[i];
                if (relation.Rule == JsonPathRuleEnum.and)
                {
                    if (i + 1 >= items.Count) return false;
                    JsonPathPair second = items[i + 1];
                    i += 2;
                    if (!first) continue;
                    first = EvaluateFilterOperand(second, json);
                }
                else if (relation.Rule == JsonPathRuleEnum.or)
                {
                    if (first) break;
                    return EvaluateFilter(items, i + 1, json);
                }
                else
                {
                    return false;
                }
            }
            return first;
        }

        private bool EvaluateFilterOperand(JsonPathPair operand, JsonValue json)
        {
            switch (operand.Rule)
            {
                case JsonPathRuleEnum.single_filter: return EvaluateSingleFilter(operand, json);
                case JsonPathRuleEnum.filter: return EvaluateFilter(operand.Inner, 0, json);
                case JsonPathRuleEnum.negation:
                    if (operand.Inner.Count == 0) return false;
                    return !EvaluateFilterOperand(operand.Inner[0], json);
                default: return false;
            }
        }

        private static JsonPathPair? ExistencePath(JsonPathPair expr)
        {
            while (true)
            {
                switch (expr.Rule)
                {
                    case JsonPathRuleEnum.from_current:
                    case JsonPathRuleEnum.from_root:
                        return expr;
                    case JsonPathRuleEnum.arith_expr:
                    case JsonPathRuleEnum.arith_term:
                    case JsonPathRuleEnum.arith_factor:
                        if (expr.Inner.Count != 1) return null;
                        expr = expr.Inner[0];
                        break;
                    default:
                        return null;
                }
            }
        }

        private bool PathExists(JsonPathPair path, JsonValue json)
        {
            if (path.Inner.Count == 0) return true;
            JsonValue root = path.Rule == JsonPathRuleEnum.from_root ? _Root : json;
            List<JsonPathMatch> results = new List<JsonPathMatch>();
            Calc(path.Inner[0].Inner, 0, root, new List<string>(), results, 1);
            return results.Count > 0;
        }

        private bool EvaluateSingleFilter(JsonPathPair curr, JsonValue json)
        {
            List<JsonPathPair> inner = curr.Inner;
            if (inner.Count == 0) return false;
            JsonPathPair term1 = inner[0];
            if (inner.Count == 1)
            {
                JsonPathPair? path = ExistencePath(term1);
                if (path != null) return PathExists(path, json);
            }
            Term t1 = EvaluateArithExpr(term1, json);
            if (inner.Count >= 2)
            {
                if (inner.Count < 3) return false;
                JsonPathRuleEnum op = inner[1].Rule;
                Term t2 = EvaluateArithExpr(inner[2], json);
                switch (op)
                {
                    case JsonPathRuleEnum.gt: return OrdMatches(t1, t2, 1);
                    case JsonPathRuleEnum.ge: return OrdMatches(t1, t2, 2);
                    case JsonPathRuleEnum.lt: return OrdMatches(t1, t2, 3);
                    case JsonPathRuleEnum.le: return OrdMatches(t1, t2, 4);
                    case JsonPathRuleEnum.eq: return TermEq(t1, t2);
                    case JsonPathRuleEnum.ne: return !TermEq(t1, t2);
                    case JsonPathRuleEnum.re: return Re(t1, t2);
                    case JsonPathRuleEnum.in_op: return MemberOf(t1, t2);
                    case JsonPathRuleEnum.nin_op: return !MemberOf(t1, t2);
                    case JsonPathRuleEnum.subsetof_op: return SetRelate(t1, t2, true);
                    case JsonPathRuleEnum.anyof_op: return SetRelate(t1, t2, false);
                    case JsonPathRuleEnum.noneof_op: return !SetRelate(t1, t2, false);
                    case JsonPathRuleEnum.size_op: return SizeOf(t1, t2);
                    case JsonPathRuleEnum.empty_op: return EmptyCheck(t1, t2);
                    default: return false;
                }
            }
            if (t1.Kind == TermKindEnum.Bool) return t1.B;
            if (t1.Kind == TermKindEnum.Results) return t1.List!.Count > 0;
            return t1.Kind != TermKindEnum.Invalid;
        }

        #endregion

        #region Private-Methods-Terms

        private Term EvaluateArithExpr(JsonPathPair expr, JsonValue json)
        {
            List<JsonPathPair> inner = expr.Inner;
            if (inner.Count == 0) return Term.Invalid();
            Term acc = EvaluateArithTerm(inner[0], json);
            int i = 1;
            while (i < inner.Count)
            {
                if (i + 1 >= inner.Count) return Term.Invalid();
                Term rhs = EvaluateArithTerm(inner[i + 1], json);
                acc = ArithBinop(inner[i].Rule, acc, rhs);
                i += 2;
            }
            return acc;
        }

        private Term EvaluateArithTerm(JsonPathPair term, JsonValue json)
        {
            List<JsonPathPair> inner = term.Inner;
            if (inner.Count == 0) return Term.Invalid();
            Term acc = EvaluateArithFactor(inner[0], json);
            int i = 1;
            while (i < inner.Count)
            {
                if (i + 1 >= inner.Count) return Term.Invalid();
                Term rhs = EvaluateArithFactor(inner[i + 1], json);
                acc = ArithBinop(inner[i].Rule, acc, rhs);
                i += 2;
            }
            return acc;
        }

        private Term EvaluateArithFactor(JsonPathPair factor, JsonValue json)
        {
            List<JsonPathPair> inner = factor.Inner;
            if (inner.Count == 0) return Term.Invalid();
            int k = 0;
            JsonPathRuleEnum? op = null;
            if (inner[0].Rule == JsonPathRuleEnum.neg || inner[0].Rule == JsonPathRuleEnum.pos)
            {
                op = inner[0].Rule;
                k = 1;
                if (inner.Count < 2) return Term.Invalid();
            }
            JsonPathPair operand = inner[k];
            Term value;
            if (k + 1 >= inner.Count) value = EvaluateArithOperand(operand, json);
            else value = EvaluateMethodChain(operand, inner, k + 1, json);
            if (op.HasValue) return ArithUnary(op.Value, value);
            return value;
        }

        private Term EvaluateArithOperand(JsonPathPair operand, JsonValue json)
        {
            if (operand.Rule == JsonPathRuleEnum.arith_expr) return EvaluateArithExpr(operand, json);
            return EvaluateSingleTerm(operand, json);
        }

        private Term EvaluateMethodChain(JsonPathPair recv, List<JsonPathPair> methods, int start, JsonValue json)
        {
            Term acc = EvaluateSingleTerm(recv, json);
            for (int i = start; i < methods.Count; i++)
            {
                JsonPathPair method = methods[i];
                if (method.Rule == JsonPathRuleEnum.get_keys_op)
                {
                    acc = EvalFunction("keys", new List<Term> { acc });
                    continue;
                }
                string name = method.Inner.Count > 0 ? method.Inner[0].AsStr() : String.Empty;
                List<Term> args = new List<Term> { acc };
                for (int j = 1; j < method.Inner.Count; j++) args.Add(EvaluateArithOperand(method.Inner[j], json));
                acc = EvalFunction(name, args);
            }
            return acc;
        }

        private Term EvaluateSingleTerm(JsonPathPair term, JsonValue json)
        {
            switch (term.Rule)
            {
                case JsonPathRuleEnum.@decimal:
                    {
                        string s = term.AsStr();
                        long i;
                        if (Int64.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out i)) return Term.Int(i);
                        double f;
                        if (Double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f)) return Term.Float(f);
                        return Term.Invalid();
                    }
                case JsonPathRuleEnum.boolean_true: return Term.Bool(true);
                case JsonPathRuleEnum.boolean_false: return Term.Bool(false);
                case JsonPathRuleEnum.@null: return Term.Null();
                case JsonPathRuleEnum.array_literal:
                case JsonPathRuleEnum.object_literal:
                    return Term.Literal(BuildLiteral(term));
                case JsonPathRuleEnum.function_call:
                    {
                        string name = term.Inner.Count > 0 ? term.Inner[0].AsStr() : String.Empty;
                        List<Term> args = new List<Term>();
                        for (int j = 1; j < term.Inner.Count; j++) args.Add(EvaluateSingleTerm(term.Inner[j], json));
                        return EvalFunction(name, args);
                    }
                case JsonPathRuleEnum.string_value:
                case JsonPathRuleEnum.string_value_escape_1:
                case JsonPathRuleEnum.string_value_escape_2:
                    return Term.Str(Unescape(term));
                case JsonPathRuleEnum.from_current:
                case JsonPathRuleEnum.from_root:
                    {
                        JsonValue root = term.Rule == JsonPathRuleEnum.from_root ? _Root : json;
                        if (term.Inner.Count == 0) return Term.Value(root);
                        List<JsonPathMatch> results = new List<JsonPathMatch>();
                        Calc(term.Inner[0].Inner, 0, root, new List<string>(), results, 0);
                        if (results.Count == 0) return Term.Invalid();
                        if (results.Count == 1) return Term.Value(results[0].Value);
                        List<JsonValue> nodes = new List<JsonValue>();
                        foreach (JsonPathMatch m in results) nodes.Add(m.Value);
                        return Term.NodeList(nodes);
                    }
                default:
                    return Term.Invalid();
            }
        }

        private static JsonValue BuildLiteral(JsonPathPair pair)
        {
            switch (pair.Rule)
            {
                case JsonPathRuleEnum.array_literal:
                    {
                        List<JsonValue> items = new List<JsonValue>();
                        foreach (JsonPathPair p in pair.Inner) items.Add(BuildLiteral(p));
                        return JsonValue.NewPlainArray(items);
                    }
                case JsonPathRuleEnum.object_literal:
                    {
                        // serde_json's default map orders keys.
                        SortedDictionary<string, JsonValue> map = new SortedDictionary<string, JsonValue>(StringComparer.Ordinal);
                        foreach (JsonPathPair member in pair.Inner)
                        {
                            string key = member.Inner.Count > 0 ? Unescape(member.Inner[0]) : String.Empty;
                            JsonValue value = member.Inner.Count > 1 ? BuildLiteral(member.Inner[1]) : JsonValue.Null();
                            map[key] = value;
                        }
                        JsonValue o = JsonValue.NewObject();
                        foreach (KeyValuePair<string, JsonValue> kv in map) o.Object.Set(kv.Key, kv.Value);
                        return o;
                    }
                case JsonPathRuleEnum.@decimal:
                    {
                        string s = pair.AsStr();
                        long i;
                        if (Int64.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out i)) return JsonValue.FromInteger(i);
                        double f;
                        if (Double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && Double.IsFinite(f)) return JsonValue.FromDouble(f);
                        return JsonValue.Null();
                    }
                case JsonPathRuleEnum.string_value:
                case JsonPathRuleEnum.string_value_escape_1:
                case JsonPathRuleEnum.string_value_escape_2:
                    return JsonValue.FromString(Unescape(pair));
                case JsonPathRuleEnum.boolean_true: return JsonValue.FromBoolean(true);
                case JsonPathRuleEnum.boolean_false: return JsonValue.FromBoolean(false);
                default: return JsonValue.Null();
            }
        }

        #endregion

        #region Private-Methods-Semantics

        private enum SelTypeEnum
        {
            Null,
            Bool,
            Long,
            Double,
            String,
            Array,
            Object
        }

        private static SelTypeEnum SelType(JsonValue v)
        {
            switch (v.Kind)
            {
                case JsonValueKindEnum.Null: return SelTypeEnum.Null;
                case JsonValueKindEnum.Boolean: return SelTypeEnum.Bool;
                case JsonValueKindEnum.Integer: return SelTypeEnum.Long;
                case JsonValueKindEnum.Unsigned:
                case JsonValueKindEnum.Double: return SelTypeEnum.Double;
                case JsonValueKindEnum.String: return SelTypeEnum.String;
                case JsonValueKindEnum.Array: return SelTypeEnum.Array;
                default: return SelTypeEnum.Object;
            }
        }

        internal static bool IsEqual(JsonValue a, JsonValue b)
        {
            SelTypeEnum t = SelType(a);
            if (t != SelType(b)) return false;
            switch (t)
            {
                case SelTypeEnum.Null: return true;
                case SelTypeEnum.Bool: return a.Boolean == b.Boolean;
                case SelTypeEnum.Long: return a.Integer == b.Integer;
                case SelTypeEnum.Double: return a.ToDouble() == b.ToDouble();
                case SelTypeEnum.String: return String.Equals(a.String, b.String, StringComparison.Ordinal);
                case SelTypeEnum.Array:
                    if (a.Array.Count != b.Array.Count) return false;
                    for (int i = 0; i < a.Array.Count; i++)
                    {
                        if (!IsEqual(a.Array[i], b.Array[i])) return false;
                    }
                    return true;
                default:
                    if (a.Object.Count != b.Object.Count) return false;
                    for (int i = 0; i < a.Object.Count; i++)
                    {
                        JsonValue? other = b.Object.Get(a.Object.KeyAt(i));
                        if (other == null || !IsEqual(a.Object.ValueAt(i), other)) return false;
                    }
                    return true;
            }
        }

        private static bool ValueAsNumber(JsonValue v, out bool isInt, out long i, out double f)
        {
            isInt = false;
            i = 0;
            f = 0;
            SelTypeEnum t = SelType(v);
            if (t == SelTypeEnum.Long)
            {
                isInt = true;
                i = v.Integer;
                return true;
            }
            if (t == SelTypeEnum.Double)
            {
                f = v.ToDouble();
                return true;
            }
            return false;
        }

        private static bool AsNumber(Term t, out bool isInt, out long i, out double f)
        {
            isInt = false;
            i = 0;
            f = 0;
            switch (t.Kind)
            {
                case TermKindEnum.Integer:
                    isInt = true;
                    i = t.I;
                    return true;
                case TermKindEnum.Float:
                    f = t.F;
                    return true;
                case TermKindEnum.Value:
                case TermKindEnum.Literal:
                    return ValueAsNumber(t.V!, out isInt, out i, out f);
                default:
                    return false;
            }
        }

        private static bool NumbersEqual(bool aInt, long ai, double af, bool bInt, long bi, double bf)
        {
            if (aInt && bInt) return ai == bi;
            double x = aInt ? ai : af;
            double y = bInt ? bi : bf;
            return x == y;
        }

        private static bool ValuesEqual(JsonValue a, JsonValue b)
        {
            bool ai;
            long al;
            double ad;
            bool bi;
            long bl;
            double bd;
            if (ValueAsNumber(a, out ai, out al, out ad) && ValueAsNumber(b, out bi, out bl, out bd)) return NumbersEqual(ai, al, ad, bi, bl, bd);
            return IsEqual(a, b);
        }

        private static Term LiteralValueTerm(JsonValue v)
        {
            switch (v.Kind)
            {
                case JsonValueKindEnum.Integer: return Term.Int(v.Integer);
                case JsonValueKindEnum.Unsigned: return Term.Float(v.ToDouble());
                case JsonValueKindEnum.Double: return Term.Float(v.Double);
                case JsonValueKindEnum.String: return Term.Str(v.String);
                case JsonValueKindEnum.Boolean: return Term.Bool(v.Boolean);
                case JsonValueKindEnum.Null: return Term.Null();
                default: return Term.Literal(v);
            }
        }

        // Returns -1, 0, 1, or 2 for not comparable.
        private static int Cmp(Term a, Term b)
        {
            if (a.Kind == TermKindEnum.Integer && b.Kind == TermKindEnum.Integer) return a.I.CompareTo(b.I);
            if (a.Kind == TermKindEnum.Float && b.Kind == TermKindEnum.Integer) return Cmp(a, Term.Float(b.I));
            if (a.Kind == TermKindEnum.Integer && b.Kind == TermKindEnum.Float) return Cmp(Term.Float(a.I), b);
            if (a.Kind == TermKindEnum.Float && b.Kind == TermKindEnum.Float)
            {
                if (a.F > b.F) return 1;
                if (a.F < b.F) return -1;
                return 0;
            }
            if (a.Kind == TermKindEnum.Str && b.Kind == TermKindEnum.Str) return Math.Sign(String.CompareOrdinal(a.S!, b.S!));
            if (a.Kind == TermKindEnum.Bool && b.Kind == TermKindEnum.Bool) return a.B.CompareTo(b.B);
            if (a.Kind == TermKindEnum.Null && b.Kind == TermKindEnum.Null) return 0;
            if (a.Kind == TermKindEnum.Value)
            {
                Term? s = ScalarOf(a.V!);
                return s == null ? 2 : Cmp(s, b);
            }
            if (b.Kind == TermKindEnum.Value)
            {
                Term? s = ScalarOf(b.V!);
                return s == null ? 2 : Cmp(a, s);
            }
            return 2;
        }

        private static Term? ScalarOf(JsonValue v)
        {
            switch (SelType(v))
            {
                case SelTypeEnum.Long: return Term.Int(v.Integer);
                case SelTypeEnum.Double: return Term.Float(v.ToDouble());
                case SelTypeEnum.String: return Term.Str(v.String);
                case SelTypeEnum.Bool: return Term.Bool(v.Boolean);
                case SelTypeEnum.Null: return Term.Null();
                default: return null;
            }
        }

        private static bool Pred(int cmp, int which)
        {
            if (cmp == 2) return false;
            switch (which)
            {
                case 1: return cmp > 0;
                case 2: return cmp >= 0;
                case 3: return cmp < 0;
                default: return cmp <= 0;
            }
        }

        private static bool OrdMatches(Term a, Term b, int which)
        {
            if (a.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue v in a.List!)
                {
                    if (OrdMatches(Term.Value(v), b, which)) return true;
                }
                return false;
            }
            if (b.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue v in b.List!)
                {
                    if (OrdMatches(a, Term.Value(v), which)) return true;
                }
                return false;
            }
            if (a.Kind == TermKindEnum.Results)
            {
                foreach (JsonValue v in a.List!)
                {
                    if (OrdMatches(LiteralValueTerm(v), b, which)) return true;
                }
                return false;
            }
            if (b.Kind == TermKindEnum.Results)
            {
                foreach (JsonValue v in b.List!)
                {
                    if (OrdMatches(a, LiteralValueTerm(v), which)) return true;
                }
                return false;
            }
            return Pred(Cmp(a, b), which);
        }

        private static bool TermEq(Term a, Term b)
        {
            if (a.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue v in a.List!)
                {
                    if (TermEq(Term.Value(v), b)) return true;
                }
                return false;
            }
            if (b.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue v in b.List!)
                {
                    if (TermEq(a, Term.Value(v))) return true;
                }
                return false;
            }
            if (a.Kind == TermKindEnum.Results)
            {
                foreach (JsonValue v in a.List!)
                {
                    if (TermEq(LiteralValueTerm(v), b)) return true;
                }
                return false;
            }
            if (b.Kind == TermKindEnum.Results)
            {
                foreach (JsonValue v in b.List!)
                {
                    if (TermEq(a, LiteralValueTerm(v))) return true;
                }
                return false;
            }
            bool aNode = a.Kind == TermKindEnum.Value || a.Kind == TermKindEnum.Literal;
            bool bNode = b.Kind == TermKindEnum.Value || b.Kind == TermKindEnum.Literal;
            if (aNode && bNode) return IsEqual(a.V!, b.V!);
            return Cmp(a, b) == 0;
        }

        private static bool EqualsValue(Term t, JsonValue other)
        {
            bool ai;
            long al;
            double ad;
            bool bi;
            long bl;
            double bd;
            if (AsNumber(t, out ai, out al, out ad) && ValueAsNumber(other, out bi, out bl, out bd)) return NumbersEqual(ai, al, ad, bi, bl, bd);
            switch (t.Kind)
            {
                case TermKindEnum.Value:
                case TermKindEnum.Literal:
                    return IsEqual(t.V!, other);
                case TermKindEnum.NodeList:
                    foreach (JsonValue v in t.List!)
                    {
                        if (IsEqual(v, other)) return true;
                    }
                    return false;
                case TermKindEnum.Str: return other.Kind == JsonValueKindEnum.String && String.Equals(other.String, t.S, StringComparison.Ordinal);
                case TermKindEnum.Bool: return other.Kind == JsonValueKindEnum.Boolean && other.Boolean == t.B;
                case TermKindEnum.Null: return other.Kind == JsonValueKindEnum.Null;
                default: return false;
            }
        }

        private static List<JsonValue>? ArrayItems(Term t)
        {
            if ((t.Kind == TermKindEnum.Value || t.Kind == TermKindEnum.Literal) && t.V!.Kind == JsonValueKindEnum.Array)
            {
                List<JsonValue> items = new List<JsonValue>();
                for (int i = 0; i < t.V.Array.Count; i++) items.Add(t.V.Array[i]);
                return items;
            }
            if (t.Kind == TermKindEnum.NodeList || t.Kind == TermKindEnum.Results) return t.List;
            return null;
        }

        private static bool MemberOf(Term t, Term arr)
        {
            List<JsonValue>? items = ArrayItems(arr);
            if (items == null) return false;
            foreach (JsonValue e in items)
            {
                if (EqualsValue(t, e)) return true;
            }
            return false;
        }

        private static bool ValueInArray(JsonValue needle, Term haystack)
        {
            List<JsonValue>? items = ArrayItems(haystack);
            if (items == null) return false;
            foreach (JsonValue e in items)
            {
                if (ValuesEqual(needle, e)) return true;
            }
            return false;
        }

        private static bool SetRelate(Term t, Term rhs, bool requireAll)
        {
            if (t.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue v in t.List!)
                {
                    if (SetRelate(Term.Value(v), rhs, requireAll)) return true;
                }
                return false;
            }
            List<JsonValue>? items = null;
            if ((t.Kind == TermKindEnum.Value || t.Kind == TermKindEnum.Literal) && t.V!.Kind == JsonValueKindEnum.Array) items = ArrayItems(t);
            else if (t.Kind == TermKindEnum.Results) items = t.List;
            if (items == null) return false;
            if (requireAll)
            {
                foreach (JsonValue e in items)
                {
                    if (!ValueInArray(e, rhs)) return false;
                }
                return true;
            }
            foreach (JsonValue e in items)
            {
                if (ValueInArray(e, rhs)) return true;
            }
            return false;
        }

        private static int RuneCount(string s)
        {
            int count = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (Char.IsHighSurrogate(s[i]) && i + 1 < s.Length && Char.IsLowSurrogate(s[i + 1])) i++;
                count++;
            }
            return count;
        }

        private static long? ValueLength(JsonValue v)
        {
            switch (v.Kind)
            {
                case JsonValueKindEnum.String: return RuneCount(v.String);
                case JsonValueKindEnum.Array: return v.Array.Count;
                case JsonValueKindEnum.Object: return v.Object.Count;
                default: return null;
            }
        }

        private static long? SeqLength(Term t)
        {
            switch (t.Kind)
            {
                case TermKindEnum.Str: return RuneCount(t.S!);
                case TermKindEnum.Value:
                case TermKindEnum.Literal: return ValueLength(t.V!);
                case TermKindEnum.Results: return t.List!.Count;
                default: return null;
            }
        }

        private static bool? AsBool(Term t)
        {
            if (t.Kind == TermKindEnum.Bool) return t.B;
            if ((t.Kind == TermKindEnum.Literal || t.Kind == TermKindEnum.Value) && t.V!.Kind == JsonValueKindEnum.Boolean) return t.V.Boolean;
            return null;
        }

        private static bool SizeOf(Term t, Term rhs)
        {
            if (t.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue v in t.List!)
                {
                    if (SizeOf(Term.Value(v), rhs)) return true;
                }
                return false;
            }
            if (rhs.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue v in rhs.List!)
                {
                    if (SizeOf(t, Term.Value(v))) return true;
                }
                return false;
            }
            bool isInt;
            long i;
            double f;
            if (!AsNumber(rhs, out isInt, out i, out f)) return false;
            long target;
            if (isInt)
            {
                target = i;
            }
            else
            {
                long? n = F64ToI64(Math.Truncate(f));
                if (!n.HasValue) return false;
                target = n.Value;
            }
            long? len = SeqLength(t);
            return target >= 0 && len.HasValue && len.Value == target;
        }

        private static bool EmptyCheck(Term t, Term rhs)
        {
            if (t.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue v in t.List!)
                {
                    if (EmptyCheck(Term.Value(v), rhs)) return true;
                }
                return false;
            }
            if (rhs.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue v in rhs.List!)
                {
                    if (EmptyCheck(t, Term.Value(v))) return true;
                }
                return false;
            }
            long? len = SeqLength(t);
            bool? want = AsBool(rhs);
            if (!len.HasValue || !want.HasValue) return false;
            return (len.Value == 0) == want.Value;
        }

        private static string? TermAsStr(Term t)
        {
            if (t.Kind == TermKindEnum.Str) return t.S;
            if ((t.Kind == TermKindEnum.Value || t.Kind == TermKindEnum.Literal) && t.V!.Kind == JsonValueKindEnum.String) return t.V.String;
            return null;
        }

        private bool Re(Term a, Term b)
        {
            if (a.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue v in a.List!)
                {
                    if (Re(Term.Value(v), b)) return true;
                }
                return false;
            }
            if (b.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue v in b.List!)
                {
                    if (Re(a, Term.Value(v))) return true;
                }
                return false;
            }
            string? subject = TermAsStr(a);
            string? regex = TermAsStr(b);
            if (subject == null || regex == null) return false;
            return RegexMatches(regex, false, subject);
        }

        private bool RegexMatches(string pattern, bool full, string s)
        {
            string key = (full ? "F:" : "S:") + pattern;
            JsonPathRegex? re;
            if (!_RegexCache.TryGetValue(key, out re))
            {
                try
                {
                    re = new JsonPathRegex(full ? "^(?:" + pattern + ")$" : pattern);
                }
                catch (ArgumentException)
                {
                    re = null;
                }
                if (_RegexCache.Count < 64) _RegexCache[key] = re;
            }
            if (re == null || re.IsSlow) return re != null && re.IsMatch(s, false);
            bool isMatch = re.IsMatch(s, _SlowPatterns < _MostSlowPatterns);
            if (re.IsSlow) _SlowPatterns++;
            return isMatch;
        }

        private static long? F64ToI64(double v)
        {
            if (Double.IsFinite(v) && v >= -9223372036854775808.0 && v < 9223372036854775808.0) return (long)v;
            return null;
        }

        private static Term ArithBinop(JsonPathRuleEnum op, Term a, Term b)
        {
            bool ai;
            long al;
            double ad;
            bool bi;
            long bl;
            double bd;
            if (!AsNumber(a, out ai, out al, out ad) || !AsNumber(b, out bi, out bl, out bd)) return Term.Invalid();
            double x = ai ? al : ad;
            double y = bi ? bl : bd;
            switch (op)
            {
                case JsonPathRuleEnum.add:
                case JsonPathRuleEnum.sub:
                case JsonPathRuleEnum.mul:
                    if (ai && bi)
                    {
                        try
                        {
                            long r = op == JsonPathRuleEnum.add ? checked(al + bl) : op == JsonPathRuleEnum.sub ? checked(al - bl) : checked(al * bl);
                            return Term.Int(r);
                        }
                        catch (OverflowException)
                        {
                        }
                    }
                    return Term.Float(op == JsonPathRuleEnum.add ? x + y : op == JsonPathRuleEnum.sub ? x - y : x * y);
                case JsonPathRuleEnum.div:
                    if (y == 0.0) return Term.Invalid();
                    return Term.Float(x / y);
                case JsonPathRuleEnum.rem:
                    if (ai && bi)
                    {
                        if (bl == 0 || (al == Int64.MinValue && bl == -1)) return Term.Invalid();
                        return Term.Int(al % bl);
                    }
                    if (y == 0.0) return Term.Invalid();
                    return Term.Float(x % y);
                default:
                    return Term.Invalid();
            }
        }

        private static Term ArithUnary(JsonPathRuleEnum op, Term v)
        {
            bool isInt;
            long i;
            double f;
            if (!AsNumber(v, out isInt, out i, out f)) return Term.Invalid();
            if (isInt)
            {
                if (op != JsonPathRuleEnum.neg) return Term.Int(i);
                if (i == Int64.MinValue) return Term.Float(-(double)i);
                return Term.Int(-i);
            }
            return Term.Float(op == JsonPathRuleEnum.neg ? -f : f);
        }

        #endregion

        #region Private-Methods-Functions

        private Term EvalFunction(string name, List<Term> args)
        {
            bool arityOk;
            switch (name)
            {
                case "concat": arityOk = args.Count > 0; break;
                case "index":
                case "append":
                case "subsetof":
                case "anyof":
                case "noneof": arityOk = args.Count == 2; break;
                case "length":
                case "count":
                case "ceiling":
                case "floor":
                case "abs":
                case "sum":
                case "min":
                case "max":
                case "avg":
                case "stddev":
                case "first":
                case "last":
                case "keys": arityOk = args.Count == 1; break;
                default: arityOk = true; break;
            }
            if (!arityOk) return Term.Invalid();
            switch (name)
            {
                case "subsetof": return Term.Bool(SetRelate(args[0], args[1], true));
                case "anyof": return Term.Bool(SetRelate(args[0], args[1], false));
                case "noneof": return Term.Bool(!SetRelate(args[0], args[1], false));
                case "length": return FunctionLength(args[0]);
                case "count": return Term.Int(FunctionCount(args[0]));
                case "value":
                    if (args.Count != 1) return Term.Invalid();
                    return FunctionValue(args[0]);
                case "ceiling": return FunctionRound(args[0], true);
                case "floor": return FunctionRound(args[0], false);
                case "abs": return FunctionAbs(args[0]);
                case "concat": return FunctionConcat(args);
                case "sum":
                case "min":
                case "max":
                case "avg":
                case "stddev": return FunctionAggregate(args[0], name);
                case "keys": return FunctionKeys(args[0]);
                case "append": return FunctionAppend(args[0], args[1]);
                case "first": return FunctionIndex(args[0], 0);
                case "last": return FunctionIndex(args[0], -1);
                case "index":
                    {
                        bool isInt;
                        long i;
                        double f;
                        long? idx = null;
                        if (AsNumber(args[1], out isInt, out i, out f)) idx = isInt ? i : F64ToI64(Math.Truncate(f));
                        if (!idx.HasValue) return Term.Invalid();
                        return FunctionIndex(args[0], idx.Value);
                    }
                case "match":
                case "search":
                    {
                        string? s = args.Count > 0 ? TermAsStr(args[0]) : null;
                        string? re = args.Count > 1 ? TermAsStr(args[1]) : null;
                        if (s == null || re == null) return Term.Bool(false);
                        return Term.Bool(RegexMatches(re, name == "match", s));
                    }
                default:
                    return Term.Invalid();
            }
        }

        private static Term FunctionLength(Term arg)
        {
            long? n = null;
            switch (arg.Kind)
            {
                case TermKindEnum.Str: n = RuneCount(arg.S!); break;
                case TermKindEnum.Value:
                case TermKindEnum.Literal: n = ValueLength(arg.V!); break;
                case TermKindEnum.NodeList: if (arg.List!.Count == 1) n = ValueLength(arg.List[0]); break;
                case TermKindEnum.Results: n = arg.List!.Count; break;
                default: break;
            }
            return n.HasValue ? Term.Int(n.Value) : Term.Invalid();
        }

        private static long FunctionCount(Term arg)
        {
            switch (arg.Kind)
            {
                case TermKindEnum.Invalid: return 0;
                case TermKindEnum.NodeList:
                case TermKindEnum.Results: return arg.List!.Count;
                default: return 1;
            }
        }

        private static Term FunctionValue(Term arg)
        {
            if (arg.Kind == TermKindEnum.NodeList && arg.List!.Count == 1) return Term.Value(arg.List[0]);
            if (arg.Kind == TermKindEnum.Value) return arg;
            if (arg.Kind == TermKindEnum.Results && arg.List!.Count == 1) return Term.Literal(arg.List[0]);
            return Term.Invalid();
        }

        private static Term FunctionRound(Term arg, bool ceiling)
        {
            bool isInt;
            long i;
            double f;
            if (!AsNumber(arg, out isInt, out i, out f)) return Term.Invalid();
            if (isInt) return Term.Int(i);
            long? r = F64ToI64(ceiling ? Math.Ceiling(f) : Math.Floor(f));
            return r.HasValue ? Term.Int(r.Value) : Term.Invalid();
        }

        private static Term FunctionAbs(Term arg)
        {
            bool isInt;
            long i;
            double f;
            if (!AsNumber(arg, out isInt, out i, out f)) return Term.Invalid();
            if (isInt) return i == Int64.MinValue ? Term.Invalid() : Term.Int(Math.Abs(i));
            return Term.Float(Math.Abs(f));
        }

        private static Term FunctionConcat(List<Term> args)
        {
            StringBuilder sb = new StringBuilder();
            foreach (Term a in args)
            {
                string? s = TermAsStr(a);
                if (s == null) return Term.Invalid();
                sb.Append(s);
            }
            return Term.Str(sb.ToString());
        }

        private static List<double>? NumberSeq(Term arg)
        {
            List<JsonValue>? items = null;
            if ((arg.Kind == TermKindEnum.Value || arg.Kind == TermKindEnum.Literal))
            {
                if (arg.V!.Kind != JsonValueKindEnum.Array) return null;
                items = ArrayItems(arg);
            }
            else if (arg.Kind == TermKindEnum.NodeList || arg.Kind == TermKindEnum.Results)
            {
                items = arg.List;
            }
            if (items == null) return null;
            List<double> outList = new List<double>();
            foreach (JsonValue v in items)
            {
                bool isInt;
                long i;
                double f;
                if (!ValueAsNumber(v, out isInt, out i, out f)) return null;
                outList.Add(isInt ? i : f);
            }
            return outList.Count > 0 ? outList : null;
        }

        private static Term FunctionAggregate(Term arg, string name)
        {
            List<double>? s = NumberSeq(arg);
            if (s == null) return Term.Invalid();
            double result;
            switch (name)
            {
                case "sum":
                    result = 0;
                    foreach (double d in s) result += d;
                    break;
                case "min":
                    result = Double.PositiveInfinity;
                    foreach (double d in s) result = RustMin(result, d);
                    break;
                case "max":
                    result = Double.NegativeInfinity;
                    foreach (double d in s) result = RustMax(result, d);
                    break;
                case "avg":
                    result = 0;
                    foreach (double d in s) result += d;
                    result /= s.Count;
                    break;
                default:
                    {
                        double mean = 0;
                        foreach (double d in s) mean += d;
                        mean /= s.Count;
                        double variance = 0;
                        foreach (double d in s) variance += JsonNumbers.PowI(d - mean, 2);
                        variance /= s.Count;
                        result = Math.Sqrt(variance);
                        break;
                    }
            }
            return Term.Float(result);
        }

        private static double RustMin(double a, double b)
        {
            if (Double.IsNaN(a)) return b;
            if (Double.IsNaN(b)) return a;
            return Math.Min(a, b);
        }

        private static double RustMax(double a, double b)
        {
            if (Double.IsNaN(a)) return b;
            if (Double.IsNaN(b)) return a;
            return Math.Max(a, b);
        }

        private static Term FunctionIndex(Term arg, long idx)
        {
            List<JsonValue>? items = null;
            bool literal = false;
            if (arg.Kind == TermKindEnum.Value && arg.V!.Kind == JsonValueKindEnum.Array) items = ArrayItems(arg);
            else if (arg.Kind == TermKindEnum.Literal && arg.V!.Kind == JsonValueKindEnum.Array)
            {
                items = ArrayItems(arg);
                literal = true;
            }
            else if (arg.Kind == TermKindEnum.NodeList) items = arg.List;
            else if (arg.Kind == TermKindEnum.Results)
            {
                items = arg.List;
                literal = true;
            }
            if (items == null) return Term.Invalid();
            long i = idx < 0 ? idx + items.Count : idx;
            if (i < 0 || i >= items.Count) return Term.Invalid();
            return literal ? Term.Literal(items[(int)i]) : Term.Value(items[(int)i]);
        }

        private static Term FunctionKeys(Term arg)
        {
            List<JsonValue> outList = new List<JsonValue>();
            if (arg.Kind == TermKindEnum.Value && arg.V!.Kind == JsonValueKindEnum.Object)
            {
                for (int i = 0; i < arg.V.Object.Count; i++) outList.Add(JsonValue.FromString(arg.V.Object.KeyAt(i)));
                return Term.Results(outList);
            }
            if (arg.Kind == TermKindEnum.Literal)
            {
                if (arg.V!.Kind != JsonValueKindEnum.Object) return Term.Invalid();
                for (int i = 0; i < arg.V.Object.Count; i++) outList.Add(JsonValue.FromString(arg.V.Object.KeyAt(i)));
                return Term.Results(outList);
            }
            if (arg.Kind == TermKindEnum.NodeList)
            {
                foreach (JsonValue node in arg.List!)
                {
                    if (node.Kind != JsonValueKindEnum.Object) continue;
                    for (int i = 0; i < node.Object.Count; i++) outList.Add(JsonValue.FromString(node.Object.KeyAt(i)));
                }
                return Term.Results(outList);
            }
            return Term.Invalid();
        }

        private static Term FunctionAppend(Term receiver, Term x)
        {
            JsonValue toAppend;
            if (x.Kind == TermKindEnum.Invalid) return Term.Invalid();
            if (x.Kind == TermKindEnum.NodeList) toAppend = JsonValue.NewPlainArray(Clones(x.List!));
            else if (x.Kind == TermKindEnum.Results) toAppend = JsonValue.NewPlainArray(x.List!);
            else
            {
                List<JsonValue> outs = TermToOutputs(x);
                if (outs.Count == 0) return Term.Invalid();
                toAppend = outs[0];
            }
            List<JsonValue> outList;
            switch (receiver.Kind)
            {
                case TermKindEnum.NodeList: outList = Clones(receiver.List!); break;
                case TermKindEnum.Value:
                    if (receiver.V!.Kind == JsonValueKindEnum.Array) outList = Clones(ArrayItems(receiver)!);
                    else outList = TermToOutputs(receiver);
                    break;
                case TermKindEnum.Literal:
                    if (receiver.V!.Kind == JsonValueKindEnum.Array) outList = new List<JsonValue>(ArrayItems(receiver)!);
                    else outList = new List<JsonValue> { receiver.V };
                    break;
                case TermKindEnum.Results: outList = new List<JsonValue>(receiver.List!); break;
                case TermKindEnum.Invalid: outList = new List<JsonValue>(); break;
                default: outList = TermToOutputs(receiver); break;
            }
            outList.Add(toAppend);
            return Term.Results(outList);
        }

        private static List<JsonValue> Clones(List<JsonValue> items)
        {
            List<JsonValue> outList = new List<JsonValue>();
            foreach (JsonValue v in items) outList.Add(v.DeepClone());
            return outList;
        }

        internal static List<JsonValue> TermToOutputs(Term term)
        {
            List<JsonValue> outList = new List<JsonValue>();
            switch (term.Kind)
            {
                case TermKindEnum.Integer: outList.Add(JsonValue.FromInteger(term.I)); break;
                case TermKindEnum.Float: if (Double.IsFinite(term.F)) outList.Add(JsonValue.FromDouble(term.F)); break;
                case TermKindEnum.Str: outList.Add(JsonValue.FromString(term.S!)); break;
                case TermKindEnum.Bool: outList.Add(JsonValue.FromBoolean(term.B)); break;
                case TermKindEnum.Null: outList.Add(JsonValue.Null()); break;
                case TermKindEnum.Literal:
                case TermKindEnum.Value: outList.Add(term.V!); break;
                case TermKindEnum.NodeList: outList.Add(JsonValue.NewPlainArray(term.List!)); break;
                case TermKindEnum.Results: outList.AddRange(term.List!); break;
                default: break;
            }
            return outList;
        }

        #endregion

        #region Private-Classes

        internal enum TermKindEnum
        {
            Integer,
            Float,
            Str,
            Value,
            Literal,
            Bool,
            Null,
            NodeList,
            Results,
            Invalid
        }

        internal sealed class Term
        {
            public TermKindEnum Kind { get; private set; }
            public long I { get; private set; }
            public double F { get; private set; }
            public string? S { get; private set; }
            public bool B { get; private set; }
            public JsonValue? V { get; private set; }
            public List<JsonValue>? List { get; private set; }

            private Term(TermKindEnum kind)
            {
                Kind = kind;
            }

            public static Term Int(long v)
            {
                Term t = new Term(TermKindEnum.Integer);
                t.I = v;
                return t;
            }

            public static Term Float(double v)
            {
                Term t = new Term(TermKindEnum.Float);
                t.F = v;
                return t;
            }

            public static Term Str(string v)
            {
                Term t = new Term(TermKindEnum.Str);
                t.S = v;
                return t;
            }

            public static Term Bool(bool v)
            {
                Term t = new Term(TermKindEnum.Bool);
                t.B = v;
                return t;
            }

            public static Term Null()
            {
                return new Term(TermKindEnum.Null);
            }

            public static Term Invalid()
            {
                return new Term(TermKindEnum.Invalid);
            }

            public static Term Value(JsonValue v)
            {
                Term t = new Term(TermKindEnum.Value);
                t.V = v;
                return t;
            }

            public static Term Literal(JsonValue v)
            {
                Term t = new Term(TermKindEnum.Literal);
                t.V = v;
                return t;
            }

            public static Term NodeList(List<JsonValue> v)
            {
                Term t = new Term(TermKindEnum.NodeList);
                t.List = v;
                return t;
            }

            public static Term Results(List<JsonValue> v)
            {
                Term t = new Term(TermKindEnum.Results);
                t.List = v;
                return t;
            }
        }

        #endregion
    }
}
