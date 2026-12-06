namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// The FT.AGGREGATE step pipeline: <c>LOAD</c>, <c>GROUPBY ... REDUCE ... [AS]</c>, <c>APPLY expr [AS alias]</c>,
    /// <c>FILTER expr</c>, <c>SORTBY n (@f [ASC|DESC])... [MAX m]</c>, and <c>LIMIT offset num</c>. A LIMIT and a
    /// SORTBY that follow each other share one arrange step (as in Redis, so <c>LIMIT 0 1 SORTBY ...</c> sorts
    /// first). Parse with <see cref="Parse"/>, then run rows from the query through <see cref="Execute"/>.
    /// </summary>
    public sealed class AggregatePipeline
    {
        #region Public-Members

        /// <summary>
        /// Loads a property for a row during LOAD (return null when the document lacks it). When null, LOAD keeps
        /// whatever the row already carries.
        /// </summary>
        public Func<AggregateRow, string, SearchValue?>? Loader { get; set; } = null;

        /// <summary>
        /// Loads every document property for <c>LOAD *</c>.
        /// </summary>
        public Action<AggregateRow>? LoadAll { get; set; } = null;

        /// <summary>
        /// Rows kept by a SORTBY without MAX or LIMIT.
        /// </summary>
        public long DefaultSortMax { get; set; } = 10;

        /// <summary>
        /// Properties named by LOAD steps (without <c>@</c>).
        /// </summary>
        public IReadOnlyList<string> LoadedFields
        {
            get
            {
                List<string> ret = new List<string>();
                foreach (AggregateStep s in _Steps) if (s.Kind == AggregateStep.Load) ret.AddRange(s.Fields);
                return ret;
            }
        }

        #endregion

        #region Private-Members

        private readonly List<AggregateStep> _Steps = new List<AggregateStep>();

        #endregion

        #region Constructors-and-Factories

        private AggregatePipeline()
        {
        }

        /// <summary>
        /// Parse the pipeline arguments (everything after the query that is a pipeline step).
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="error">Error text with Redis's code prefix, or null.</param>
        /// <returns>Pipeline, or null on error.</returns>
        public static AggregatePipeline? Parse(IReadOnlyList<string> args, out string? error)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            error = null;
            AggregatePipeline p = new AggregatePipeline();
            int pos = 0;
            try
            {
                while (pos < args.Count)
                {
                    string tok = args[pos++].ToUpperInvariant();
                    switch (tok)
                    {
                        case "LOAD": p.ParseLoad(args, ref pos); break;
                        case "GROUPBY": p.ParseGroup(args, ref pos); break;
                        case "APPLY":
                        case "FILTER": p.ParseApply(args, ref pos, tok == "FILTER"); break;
                        case "SORTBY": p.ParseSort(args, ref pos); break;
                        case "LIMIT": p.ParseLimit(args, ref pos); break;
                        default:
                            throw new SearchExpressionException("SEARCH_PARSE_ARGS Unknown argument `" + args[pos - 1] + "`");
                    }
                }
            }
            catch (SearchExpressionException e)
            {
                error = e.Message;
                return null;
            }
            return p;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run rows through the pipeline.
        /// </summary>
        /// <param name="rows">Rows in query order (score order or doc id order).</param>
        /// <returns>Output rows.</returns>
        /// <exception cref="SearchExpressionException">Expression evaluation error (the query fails, as in Redis).</exception>
        public List<AggregateRow> Execute(IEnumerable<AggregateRow> rows)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            List<AggregateRow> cur = new List<AggregateRow>(rows);
            foreach (AggregateStep s in _Steps)
            {
                switch (s.Kind)
                {
                    case AggregateStep.Load: RunLoad(s, cur); break;
                    case AggregateStep.Group: cur = RunGroup(s, cur); break;
                    case AggregateStep.Apply:
                        foreach (AggregateRow r in cur) r.Set(s.Alias, s.Expression!.Evaluate(r));
                        break;
                    case AggregateStep.Filter:
                        {
                            List<AggregateRow> kept = new List<AggregateRow>();
                            foreach (AggregateRow r in cur) if (s.Expression!.Evaluate(r).BoolTest()) kept.Add(r);
                            cur = kept;
                            break;
                        }
                    default: cur = RunArrange(s, cur); break;
                }
            }
            return cur;
        }

        #endregion

        #region Private-Methods-Parse

        private static long ReadCount(IReadOnlyList<string> args, ref int pos, string what)
        {
            long n;
            if (pos >= args.Count || !Int64.TryParse(args[pos], NumberStyles.None, CultureInfo.InvariantCulture, out n))
            {
                throw new SearchExpressionException("SEARCH_PARSE_ARGS Bad arguments for " + what + ": "
                    + (pos >= args.Count ? "Expected an argument, but none provided" : "Could not convert argument to expected type"));
            }
            pos++;
            if (pos + n > args.Count) throw new SearchExpressionException("SEARCH_PARSE_ARGS Bad arguments for " + what + ": Not enough arguments were provided");
            return n;
        }

        private static string StripAt(string s)
        {
            return s.StartsWith("@", StringComparison.Ordinal) ? s.Substring(1) : s;
        }

        private void ParseLoad(IReadOnlyList<string> args, ref int pos)
        {
            AggregateStep s = new AggregateStep();
            s.Kind = AggregateStep.Load;
            if (pos < args.Count && args[pos] == "*")
            {
                s.LoadAll = true;
                pos++;
            }
            else
            {
                long n = ReadCount(args, ref pos, "LOAD");
                for (long i = 0; i < n; i++) s.Fields.Add(StripAt(args[pos++]));
            }
            _Steps.Add(s);
        }

        private void ParseGroup(IReadOnlyList<string> args, ref int pos)
        {
            AggregateStep s = new AggregateStep();
            s.Kind = AggregateStep.Group;
            long n = ReadCount(args, ref pos, "GROUPBY");
            for (long i = 0; i < n; i++)
            {
                string f = args[pos++];
                if (!f.StartsWith("@", StringComparison.Ordinal)) throw new SearchExpressionException("SEARCH_PARSE_ARGS Bad arguments for GROUPBY: Unknown property `" + f + "`. Did you mean `@" + f + "`?");
                s.Fields.Add(f.Substring(1));
            }
            while (pos < args.Count && String.Equals(args[pos], "REDUCE", StringComparison.OrdinalIgnoreCase))
            {
                pos++;
                if (pos >= args.Count) throw new SearchExpressionException("SEARCH_PARSE_ARGS Bad arguments for REDUCE: Expected an argument, but none provided");
                string name = args[pos++];
                long rn = ReadCount(args, ref pos, name);
                List<string> rargs = new List<string>();
                for (long i = 0; i < rn; i++) rargs.Add(args[pos++]);
                string? err;
                SearchReducer? r = SearchReducer.Create(name, rargs, out err);
                if (r == null) throw new SearchExpressionException(err ?? "SEARCH_PARSE_ARGS Bad reducer");
                string alias = SearchReducer.GeneratedAlias(name, rargs);
                if (pos + 1 < args.Count && String.Equals(args[pos], "AS", StringComparison.OrdinalIgnoreCase))
                {
                    alias = args[pos + 1];
                    pos += 2;
                }
                s.Reducers.Add(r);
                s.Aliases.Add(alias);
            }
            _Steps.Add(s);
        }

        private void ParseApply(IReadOnlyList<string> args, ref int pos, bool filter)
        {
            if (pos >= args.Count) throw new SearchExpressionException("SEARCH_PARSE_ARGS Bad arguments for " + (filter ? "FILTER" : "APPLY") + ": Expected an argument, but none provided");
            AggregateStep s = new AggregateStep();
            s.Kind = filter ? AggregateStep.Filter : AggregateStep.Apply;
            string text = args[pos++];
            s.Expression = ApplyExpression.Parse(text);
            s.Alias = text;
            if (!filter && pos + 1 < args.Count && String.Equals(args[pos], "AS", StringComparison.OrdinalIgnoreCase))
            {
                s.Alias = args[pos + 1];
                pos += 2;
            }
            _Steps.Add(s);
        }

        private AggregateStep CurrentArrange()
        {
            if (_Steps.Count > 0 && _Steps[_Steps.Count - 1].Kind == AggregateStep.Arrange) return _Steps[_Steps.Count - 1];
            AggregateStep s = new AggregateStep();
            s.Kind = AggregateStep.Arrange;
            _Steps.Add(s);
            return s;
        }

        private void ParseSort(IReadOnlyList<string> args, ref int pos)
        {
            AggregateStep s = CurrentArrange();
            if (s.HasSort) throw new SearchExpressionException("SEARCH_PARSE_ARGS Multiple SORTBY steps are not allowed. Sort multiple fields in a single step");
            s.HasSort = true;
            long n = ReadCount(args, ref pos, "SORTBY");
            int end = pos + (int)n;
            while (pos < end)
            {
                string f = args[pos++];
                if (String.Equals(f, "ASC", StringComparison.OrdinalIgnoreCase) || String.Equals(f, "DESC", StringComparison.OrdinalIgnoreCase))
                {
                    if (s.Ascending.Count == 0) throw new SearchExpressionException("SEARCH_PARSE_ARGS Bad arguments for SORTBY: ASC/DESC must follow a property");
                    s.Ascending[s.Ascending.Count - 1] = String.Equals(f, "ASC", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!f.StartsWith("@", StringComparison.Ordinal)) throw new SearchExpressionException("SEARCH_PARSE_ARGS MISSING ASC or DESC after sort field (" + f + ")");
                s.Fields.Add(f.Substring(1));
                s.Ascending.Add(true);
            }
            if (pos + 1 < args.Count && String.Equals(args[pos], "MAX", StringComparison.OrdinalIgnoreCase))
            {
                long max;
                if (!Int64.TryParse(args[pos + 1], NumberStyles.None, CultureInfo.InvariantCulture, out max))
                {
                    throw new SearchExpressionException("SEARCH_PARSE_ARGS Bad arguments for MAX: Could not convert argument to expected type");
                }
                s.Max = max;
                pos += 2;
            }
        }

        private void ParseLimit(IReadOnlyList<string> args, ref int pos)
        {
            AggregateStep s = CurrentArrange();
            long offset;
            long limit;
            if (pos + 1 >= args.Count
                || !Int64.TryParse(args[pos], NumberStyles.None, CultureInfo.InvariantCulture, out offset)
                || !Int64.TryParse(args[pos + 1], NumberStyles.None, CultureInfo.InvariantCulture, out limit))
            {
                throw new SearchExpressionException("SEARCH_PARSE_ARGS LIMIT requires two arguments");
            }
            s.HasLimit = true;
            s.Offset = offset;
            s.Limit = limit;
            pos += 2;
        }

        #endregion

        #region Private-Methods-Run

        private void RunLoad(AggregateStep s, List<AggregateRow> rows)
        {
            foreach (AggregateRow r in rows)
            {
                if (s.LoadAll)
                {
                    if (LoadAll != null) LoadAll(r);
                    continue;
                }
                if (Loader == null) continue;
                foreach (string f in s.Fields)
                {
                    SearchValue? v = Loader(r, f);
                    if (v != null) r.Set(f, v);
                }
            }
        }

        private static List<AggregateRow> RunGroup(AggregateStep s, List<AggregateRow> rows)
        {
            Dictionary<string, KeyValuePair<AggregateRow, object[]>> groups = new Dictionary<string, KeyValuePair<AggregateRow, object[]>>(StringComparer.Ordinal);
            List<string> order = new List<string>();
            foreach (AggregateRow row in rows)
            {
                List<List<SearchValue>> combos = new List<List<SearchValue>>();
                combos.Add(new List<SearchValue>());
                foreach (string f in s.Fields)
                {
                    SearchValue v = row.Get(f) ?? SearchValue.NullValue;
                    List<SearchValue> choices = new List<SearchValue>();
                    if (v.Kind == SearchValueKindEnum.Array && v.Items!.Count > 0) choices.AddRange(v.Items);
                    else choices.Add(v.Kind == SearchValueKindEnum.Array ? SearchValue.NullValue : v);
                    List<List<SearchValue>> next = new List<List<SearchValue>>();
                    foreach (List<SearchValue> c in combos)
                    {
                        foreach (SearchValue ch in choices)
                        {
                            List<SearchValue> n = new List<SearchValue>(c);
                            n.Add(ch);
                            next.Add(n);
                        }
                    }
                    combos = next;
                }
                foreach (List<SearchValue> combo in combos)
                {
                    List<string> keyParts = new List<string>();
                    foreach (SearchValue v in combo) keyParts.Add(v.DistinctKey());
                    string key = String.Join("\u0001", keyParts);
                    KeyValuePair<AggregateRow, object[]> g;
                    if (!groups.TryGetValue(key, out g))
                    {
                        AggregateRow outRow = new AggregateRow();
                        for (int i = 0; i < s.Fields.Count; i++) outRow.Set(s.Fields[i], combo[i]);
                        object[] states = new object[s.Reducers.Count];
                        for (int i = 0; i < states.Length; i++) states[i] = s.Reducers[i].CreateState();
                        g = new KeyValuePair<AggregateRow, object[]>(outRow, states);
                        groups[key] = g;
                        order.Add(key);
                    }
                    for (int i = 0; i < s.Reducers.Count; i++) s.Reducers[i].Add(g.Value[i], row);
                }
            }
            List<AggregateRow> ret = new List<AggregateRow>();
            foreach (string key in order)
            {
                KeyValuePair<AggregateRow, object[]> g = groups[key];
                for (int i = 0; i < s.Reducers.Count; i++) g.Key.Set(s.Aliases[i], s.Reducers[i].Finalize(g.Value[i]));
                ret.Add(g.Key);
            }
            return ret;
        }

        private List<AggregateRow> RunArrange(AggregateStep s, List<AggregateRow> rows)
        {
            List<AggregateRow> cur = rows;
            if (s.HasSort)
            {
                List<KeyValuePair<int, AggregateRow>> indexed = new List<KeyValuePair<int, AggregateRow>>();
                for (int i = 0; i < rows.Count; i++) indexed.Add(new KeyValuePair<int, AggregateRow>(i, rows[i]));
                indexed.Sort((a, b) =>
                {
                    int c = CompareRows(s, a.Value, b.Value);
                    return c != 0 ? c : a.Key.CompareTo(b.Key);
                });
                long keep = s.HasLimit ? s.Offset + s.Limit : (s.Max >= 0 ? s.Max : DefaultSortMax);
                if (s.Max >= 0 && s.HasLimit) keep = Math.Min(keep, s.Max);
                cur = new List<AggregateRow>();
                foreach (KeyValuePair<int, AggregateRow> kv in indexed)
                {
                    if (cur.Count >= keep) break;
                    cur.Add(kv.Value);
                }
            }
            if (!s.HasLimit) return cur;
            List<AggregateRow> page = new List<AggregateRow>();
            for (long i = s.Offset; i < cur.Count && page.Count < s.Limit; i++) page.Add(cur[(int)i]);
            return page;
        }

        private static int CompareRows(AggregateStep s, AggregateRow a, AggregateRow b)
        {
            for (int i = 0; i < s.Fields.Count; i++)
            {
                SearchValue? va = a.Get(s.Fields[i]);
                SearchValue? vb = b.Get(s.Fields[i]);
                if (va == null && vb == null) continue;
                if (va == null) return 1;
                if (vb == null) return -1;
                int c = SearchValue.CompareLenient(va, vb);
                if (c != 0) return s.Ascending[i] ? c : -c;
            }
            return 0;
        }

        #endregion
    }
}
