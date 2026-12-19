namespace PepperX.Core.DataTypes.Search.Aggregate
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>COLLECT nargs FIELDS (* | n @f...) [SORTBY n @f [ASC|DESC]...] [LIMIT offset count] [DISTINCT]</c>:
    /// each group's rows projected to maps, optionally sorted, de-duplicated, and paged. Best effort: the argument
    /// checks follow <c>collect.c</c>; output ordering of equal rows is first-seen.
    /// </summary>
    public sealed class CollectReducer : SearchReducer
    {
        #region Public-Members

        /// <inheritdoc/>
        public override string Name => "COLLECT";

        /// <summary>
        /// Projected fields, or null for <c>*</c> (every row property).
        /// </summary>
        public IReadOnlyList<string>? Fields { get; }

        /// <summary>
        /// Sort fields.
        /// </summary>
        public IReadOnlyList<string> SortFields { get; }

        /// <summary>
        /// Sort directions (true for ascending), parallel to <see cref="SortFields"/>.
        /// </summary>
        public IReadOnlyList<bool> SortAscending { get; }

        /// <summary>
        /// LIMIT offset, or -1 without LIMIT.
        /// </summary>
        public long Offset { get; }

        /// <summary>
        /// LIMIT count.
        /// </summary>
        public long Limit { get; }

        /// <summary>
        /// DISTINCT given.
        /// </summary>
        public bool Distinct { get; }

        /// <summary>
        /// Maximum FIELDS count.
        /// </summary>
        public static int MaxFields { get; set; } = 64;

        /// <summary>
        /// Maximum SORTBY fields.
        /// </summary>
        public static int MaxSortKeys { get; set; } = 8;

        /// <summary>
        /// Maximum LIMIT offset and count (<c>search-max-aggregate-results</c>).
        /// </summary>
        public static long MaxAggregateResults { get; set; } = 10000;

        #endregion

        #region Constructors-and-Factories

        private CollectReducer(List<string>? fields, List<string> sortFields, List<bool> sortAsc, long offset, long limit, bool distinct)
        {
            Fields = fields;
            SortFields = sortFields;
            SortAscending = sortAsc;
            Offset = offset;
            Limit = limit;
            Distinct = distinct;
        }

        /// <summary>
        /// Parse COLLECT arguments.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <param name="error">Error, or null.</param>
        /// <returns>Reducer or null.</returns>
        public static CollectReducer? Parse(IReadOnlyList<string> args, out string? error)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            error = null;
            List<string>? fields = null;
            bool loadAll = false;
            List<string> sortFields = new List<string>();
            List<bool> sortAsc = new List<bool>();
            long offset = -1;
            long limit = 0;
            bool distinct = false;
            int pos = 0;
            if (pos >= args.Count || !String.Equals(args[pos], "FIELDS", StringComparison.OrdinalIgnoreCase))
            {
                error = "SEARCH_PARSE_ARGS Bad arguments for COLLECT: Missing required argument FIELDS";
                return null;
            }
            pos++;
            if (pos >= args.Count)
            {
                error = "SEARCH_PARSE_ARGS Bad arguments for COLLECT: Missing argument for FIELDS";
                return null;
            }
            string first = args[pos++];
            if (first == "*")
            {
                loadAll = true;
            }
            else
            {
                long count;
                if (!Int64.TryParse(first, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out count))
                {
                    error = "SEARCH_PARSE_ARGS Expected number of fields or `*` after FIELDS";
                    return null;
                }
                if (count < 1 || count > MaxFields)
                {
                    error = "SEARCH_LIMIT_OVER FIELDS count must be in [1, " + MaxFields.ToString(CultureInfo.InvariantCulture) + "]";
                    return null;
                }
                if (pos + count > args.Count)
                {
                    error = "SEARCH_PARSE_ARGS Not enough arguments were provided based on argument count for FIELDS";
                    return null;
                }
                fields = new List<string>();
                for (long i = 0; i < count; i++)
                {
                    string? name = AtName(args[pos++], out error);
                    if (name == null) return null;
                    fields.Add(name);
                }
            }
            while (pos < args.Count)
            {
                string tok = args[pos++];
                if (String.Equals(tok, "DISTINCT", StringComparison.OrdinalIgnoreCase))
                {
                    distinct = true;
                }
                else if (String.Equals(tok, "SORTBY", StringComparison.OrdinalIgnoreCase))
                {
                    int n;
                    if (pos >= args.Count || !Int32.TryParse(args[pos], NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 1 || n > MaxSortKeys * 2 || pos + 1 + n > args.Count)
                    {
                        error = "SEARCH_PARSE_ARGS Bad arguments for COLLECT: Invalid SORTBY arguments";
                        return null;
                    }
                    pos++;
                    int end = pos + n;
                    while (pos < end)
                    {
                        string? name = AtName(args[pos++], out error);
                        if (name == null) return null;
                        if (sortFields.Count >= MaxSortKeys)
                        {
                            error = "SEARCH_LIMIT_OVER SORTBY exceeds maximum of " + MaxSortKeys.ToString(CultureInfo.InvariantCulture) + " fields";
                            return null;
                        }
                        bool asc = true;
                        if (pos < end && String.Equals(args[pos], "ASC", StringComparison.OrdinalIgnoreCase)) pos++;
                        else if (pos < end && String.Equals(args[pos], "DESC", StringComparison.OrdinalIgnoreCase))
                        {
                            asc = false;
                            pos++;
                        }
                        sortFields.Add(name);
                        sortAsc.Add(asc);
                    }
                }
                else if (String.Equals(tok, "LIMIT", StringComparison.OrdinalIgnoreCase))
                {
                    if (pos + 2 > args.Count)
                    {
                        error = "SEARCH_PARSE_ARGS Bad arguments for COLLECT: Not enough arguments for LIMIT";
                        return null;
                    }
                    ulong o;
                    ulong c;
                    if (!UInt64.TryParse(args[pos], NumberStyles.None, CultureInfo.InvariantCulture, out o))
                    {
                        error = "SEARCH_PARSE_ARGS LIMIT offset must be a non-negative integer";
                        return null;
                    }
                    if (!UInt64.TryParse(args[pos + 1], NumberStyles.None, CultureInfo.InvariantCulture, out c) || c < 1)
                    {
                        error = "SEARCH_PARSE_ARGS LIMIT count must be a positive integer";
                        return null;
                    }
                    if (o > (ulong)MaxAggregateResults)
                    {
                        error = "SEARCH_LIMIT_OVER LIMIT offset exceeds maximum of " + MaxAggregateResults.ToString(CultureInfo.InvariantCulture);
                        return null;
                    }
                    if (c > (ulong)MaxAggregateResults)
                    {
                        error = "SEARCH_LIMIT_OVER LIMIT count exceeds maximum of " + MaxAggregateResults.ToString(CultureInfo.InvariantCulture);
                        return null;
                    }
                    offset = (long)o;
                    limit = (long)c;
                    pos += 2;
                }
                else
                {
                    error = "SEARCH_PARSE_ARGS Bad arguments for COLLECT: Unknown argument '" + tok + "'";
                    return null;
                }
            }
            return new CollectReducer(loadAll ? null : fields, sortFields, sortAsc, offset, limit, distinct);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override object CreateState()
        {
            return new List<AggregateRow>();
        }

        /// <inheritdoc/>
        public override void Add(object state, AggregateRow row)
        {
            ((List<AggregateRow>)state).Add(row);
        }

        /// <inheritdoc/>
        public override SearchValue Finalize(object state)
        {
            List<AggregateRow> rows = new List<AggregateRow>((List<AggregateRow>)state);
            if (SortFields.Count > 0)
            {
                List<KeyValuePair<int, AggregateRow>> indexed = new List<KeyValuePair<int, AggregateRow>>();
                for (int i = 0; i < rows.Count; i++) indexed.Add(new KeyValuePair<int, AggregateRow>(i, rows[i]));
                indexed.Sort((a, b) =>
                {
                    int c = CompareRows(a.Value, b.Value);
                    return c != 0 ? c : a.Key.CompareTo(b.Key);
                });
                rows.Clear();
                foreach (KeyValuePair<int, AggregateRow> kv in indexed) rows.Add(kv.Value);
            }
            List<SearchValue> items = new List<SearchValue>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            long skipped = 0;
            foreach (AggregateRow row in rows)
            {
                List<KeyValuePair<SearchValue, SearchValue>> entries = new List<KeyValuePair<SearchValue, SearchValue>>();
                IReadOnlyList<string> names = Fields ?? row.Names;
                StringBuilder key = new StringBuilder();
                foreach (string f in names)
                {
                    SearchValue? v = row.Get(f);
                    key.Append(f).Append('\u0001').Append(v == null ? "\u0002" : v.DistinctKey()).Append('\u0003');
                    if (v == null) continue;
                    entries.Add(new KeyValuePair<SearchValue, SearchValue>(SearchValue.FromString(f), v));
                }
                CommandBudget.Work(key.Length + 64L);
                if (Distinct)
                {
                    if (!seen.Add(key.ToString())) continue;
                    CommandBudget.Hold(64 + 2L * key.Length);
                }
                if (Offset >= 0 && skipped < Offset)
                {
                    skipped++;
                    continue;
                }
                if (Offset >= 0 && items.Count >= Limit) break;
                items.Add(SearchValue.FromMap(entries));
            }
            return SearchValue.FromArray(items);
        }

        #endregion

        #region Private-Methods

        private int CompareRows(AggregateRow a, AggregateRow b)
        {
            for (int i = 0; i < SortFields.Count; i++)
            {
                SearchValue? va = a.Get(SortFields[i]);
                SearchValue? vb = b.Get(SortFields[i]);
                if (va == null && vb == null) continue;
                if (va == null) return 1;
                if (vb == null) return -1;
                int c = SearchValue.CompareLenient(va, vb);
                if (c != 0) return SortAscending[i] ? c : -c;
            }
            return 0;
        }

        private static string? AtName(string s, out string? error)
        {
            error = null;
            if (!s.StartsWith("@", StringComparison.Ordinal) || s.Length < 2)
            {
                error = "SEARCH_PARSE_ARGS Missing prefix: name requires '@' prefix (" + s + ")";
                return null;
            }
            return s.Substring(1);
        }

        #endregion
    }
}
