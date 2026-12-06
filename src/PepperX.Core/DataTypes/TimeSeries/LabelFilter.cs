namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One label filter expression of <c>TS.MGET</c>, <c>TS.MRANGE</c>, <c>TS.MREVRANGE</c>, <c>TS.QUERYINDEX</c>, and
    /// <c>TS.QUERYLABELS</c>, with RedisTimeSeries's grammar (<c>parseLabelListFromArgs</c>, <c>parsePredicate</c>):
    /// <c>l=v</c>, <c>l!=v</c>, <c>l=(v1,v2)</c>, <c>l!=(v1,v2)</c>, <c>l=</c> (has no <c>l</c>), and <c>l!=</c>
    /// (has <c>l</c>). Like Redis, the name and value are split with <c>strtok</c> on the operator's characters, so
    /// <c>a==b</c> means <c>a=b</c> and a value list must end with <c>)</c> and hold no empty item. Immutable.
    /// </summary>
    public sealed class LabelFilter
    {
        #region Public-Members

        /// <summary>
        /// Operator.
        /// </summary>
        public LabelPredicateTypeEnum Type { get; }

        /// <summary>
        /// Label name.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Values (one for <c>=</c> and <c>!=</c>, any number for the list forms, none for the existence forms).
        /// </summary>
        public IReadOnlyList<string> Values { get; }

        /// <summary>
        /// Whether a series must match a value or have the label (<c>=</c>, <c>=(..)</c>, <c>!=</c> with no value);
        /// at least one inclusion with a value (<c>=</c> or <c>=(..)</c>) is required per query.
        /// </summary>
        public bool IsInclusion => Type == LabelPredicateTypeEnum.Equal || Type == LabelPredicateTypeEnum.Contains || Type == LabelPredicateTypeEnum.ListMatch;

        /// <summary>
        /// Whether the expression is a matcher (<c>=</c> with a value, or <c>=(..)</c>).
        /// </summary>
        public bool IsMatcher => Type == LabelPredicateTypeEnum.Equal || Type == LabelPredicateTypeEnum.ListMatch;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="type">Operator.</param>
        /// <param name="name">Label name.</param>
        /// <param name="values">Values.</param>
        public LabelFilter(LabelPredicateTypeEnum type, string name, IReadOnlyList<string>? values = null)
        {
            Type = type;
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Values = values ?? Array.Empty<string>();
        }

        /// <summary>
        /// Parse one expression.
        /// </summary>
        /// <param name="expression">Expression.</param>
        /// <param name="filter">Filter.</param>
        /// <returns>False when Redis rejects it (<c>TSDB: failed parsing labels</c>).</returns>
        public static bool TryParse(string expression, out LabelFilter? filter)
        {
            filter = null;
            if (expression == null) return false;
            int nul = expression.IndexOf('\0');
            if (nul >= 0) expression = expression.Substring(0, nul);
            if (expression.Contains("!=(", StringComparison.Ordinal))
            {
                return TryPredicate(expression, "!=(", LabelPredicateTypeEnum.ListNotMatch, out filter);
            }
            if (expression.Contains("!=", StringComparison.Ordinal))
            {
                if (!TryPredicate(expression, "!=", LabelPredicateTypeEnum.NotEqual, out filter)) return false;
                if (filter!.Values.Count == 0) filter = new LabelFilter(LabelPredicateTypeEnum.Contains, filter.Name);
                return true;
            }
            if (expression.Contains("=(", StringComparison.Ordinal))
            {
                return TryPredicate(expression, "=(", LabelPredicateTypeEnum.ListMatch, out filter);
            }
            if (expression.Contains('='))
            {
                if (!TryPredicate(expression, "=", LabelPredicateTypeEnum.Equal, out filter)) return false;
                if (filter!.Values.Count == 0) filter = new LabelFilter(LabelPredicateTypeEnum.NotContains, filter.Name);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Parse a filter list as the commands do, with Redis's errors: <c>TSDB: failed parsing labels</c> for a bad
        /// expression, then <c>TSDB: please provide at least one matcher</c> when none is <c>=</c> or <c>=(..)</c>.
        /// </summary>
        /// <param name="expressions">Expressions.</param>
        /// <param name="filters">Filters.</param>
        /// <returns>Null on success, else the error text.</returns>
        public static string? TryParseList(IReadOnlyList<string> expressions, out List<LabelFilter> filters)
        {
            filters = new List<LabelFilter>();
            if (expressions == null) return TimeSeriesErrors.FailedParsingLabels;
            foreach (string e in expressions)
            {
                LabelFilter? f;
                if (!TryParse(e, out f) || f == null) return TimeSeriesErrors.FailedParsingLabels;
                filters.Add(f);
            }
            bool matcher = false;
            foreach (LabelFilter f in filters)
            {
                if (f.IsMatcher) matcher = true;
            }
            if (!matcher) return TimeSeriesErrors.NoMatcher;
            return null;
        }

        /// <summary>
        /// Whether a series with these labels satisfies the expression.
        /// </summary>
        /// <param name="labels">The series labels.</param>
        /// <returns>True when it matches.</returns>
        public bool Matches(IReadOnlyList<TimeSeriesLabel> labels)
        {
            string? value = null;
            bool has = false;
            if (labels != null)
            {
                foreach (TimeSeriesLabel l in labels)
                {
                    if (String.Equals(l.Name, Name, StringComparison.Ordinal))
                    {
                        has = true;
                        value = l.Value;
                        break;
                    }
                }
            }
            switch (Type)
            {
                case LabelPredicateTypeEnum.Equal:
                    return has && Values.Count > 0 && String.Equals(value, Values[0], StringComparison.Ordinal);
                case LabelPredicateTypeEnum.NotEqual:
                    return !(has && Values.Count > 0 && String.Equals(value, Values[0], StringComparison.Ordinal));
                case LabelPredicateTypeEnum.ListMatch:
                    return has && InList(value);
                case LabelPredicateTypeEnum.ListNotMatch:
                    return !(has && InList(value));
                case LabelPredicateTypeEnum.Contains:
                    return has;
                case LabelPredicateTypeEnum.NotContains:
                    return !has;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Whether a series with these labels satisfies every expression and has at least one label (only labeled
        /// series are in the index).
        /// </summary>
        /// <param name="filters">Filters.</param>
        /// <param name="labels">The series labels.</param>
        /// <returns>True when it matches.</returns>
        public static bool MatchesAll(IReadOnlyList<LabelFilter> filters, IReadOnlyList<TimeSeriesLabel> labels)
        {
            if (labels == null || labels.Count == 0) return false;
            foreach (LabelFilter f in filters)
            {
                if (!f.Matches(labels)) return false;
            }
            return true;
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            switch (Type)
            {
                case LabelPredicateTypeEnum.Equal: return Name + "=" + Values[0];
                case LabelPredicateTypeEnum.NotEqual: return Name + "!=" + Values[0];
                case LabelPredicateTypeEnum.ListMatch: return Name + "=(" + String.Join(",", Values) + ")";
                case LabelPredicateTypeEnum.ListNotMatch: return Name + "!=(" + String.Join(",", Values) + ")";
                case LabelPredicateTypeEnum.Contains: return Name + "!=";
                default: return Name + "=";
            }
        }

        #endregion

        #region Private-Methods

        private bool InList(string? value)
        {
            foreach (string v in Values)
            {
                if (String.Equals(v, value, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static bool TryPredicate(string expression, string separator, LabelPredicateTypeEnum type, out LabelFilter? filter)
        {
            filter = null;
            int pos = 0;
            string? key = Strtok(expression, ref pos, separator);
            if (key == null) return false;
            string? token = Strtok(expression, ref pos, separator);
            if (separator.Contains("=(", StringComparison.Ordinal))
            {
                List<string>? list = ParseValueList(token);
                if (list == null) return false;
                filter = new LabelFilter(type, key, list);
                return true;
            }
            filter = new LabelFilter(type, key, token != null ? new string[] { token } : Array.Empty<string>());
            return true;
        }

        private static List<string>? ParseValueList(string? token)
        {
            if (token == null || token.Length == 0) return null;
            if (token[token.Length - 1] != ')') return null;
            int originalLength = token.Length;
            token = token.Substring(0, token.Length - 1);
            int commas = 0;
            foreach (char c in token)
            {
                if (c == ',') commas++;
            }
            List<string> values = new List<string>();
            if (originalLength <= 1) return values;
            int count = commas + 1;
            int pos = 0;
            for (int i = 0; i < count; i++)
            {
                string? sub = Strtok(token, ref pos, ",");
                if (sub == null) return null;
                values.Add(sub);
            }
            return values;
        }

        private static string? Strtok(string s, ref int pos, string delimiters)
        {
            while (pos < s.Length && delimiters.IndexOf(s[pos]) >= 0) pos++;
            if (pos >= s.Length) return null;
            int start = pos;
            while (pos < s.Length && delimiters.IndexOf(s[pos]) < 0) pos++;
            string token = s.Substring(start, pos - start);
            if (pos < s.Length) pos++;
            return token;
        }

        #endregion
    }
}
