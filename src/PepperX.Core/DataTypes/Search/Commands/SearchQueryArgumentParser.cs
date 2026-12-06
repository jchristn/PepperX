namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// A port of RediSearch 8.12.1's <c>AREQ_Compile</c> argument parsing (<c>parseQueryArgs</c>,
    /// <c>handleCommonArgs</c>, <c>parseSortby</c>, <c>parseAggPlan</c>, <c>parseParams</c>, the legacy filters, and
    /// <c>SUMMARIZE</c>/<c>HIGHLIGHT</c>) with the same order of checks and the same error texts.
    /// </summary>
    internal sealed class SearchQueryArgumentParser
    {
        #region Internal-Members

        internal enum ModeEnum
        {
            Search,
            Aggregate,
            Explain
        }

        #endregion

        #region Private-Members

        private readonly CommandArguments _Args;
        private readonly SearchQueryRequestBase _Request;
        private readonly SearchQueryRequest? _Search;
        private bool _IsSearch;
        private bool _IsAggregate;
        private bool _HasParams = false;
        private bool _HasEmptyFilterValue = false;
        private bool _Expand = false;
        private string? _Language = null;
        private SearchArgsCursor? _ReturnFields = null;
        private readonly HashSet<SearchPipelineStep> _SortedSteps = new HashSet<SearchPipelineStep>();

        #endregion

        #region Constructors-and-Factories

        private SearchQueryArgumentParser(CommandArguments args, SearchQueryRequestBase request, ModeEnum mode)
        {
            _Args = args;
            _Request = request;
            _Search = request as SearchQueryRequest;
            _IsSearch = mode == ModeEnum.Search;
            _IsAggregate = mode == ModeEnum.Aggregate;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Parse <paramref name="args"/> from <paramref name="queryOffset"/> (the query string) to the end into
        /// <paramref name="request"/>.
        /// </summary>
        /// <exception cref="CommandException">With Redis's text.</exception>
        internal static void Compile(CommandArguments args, int queryOffset, SearchQueryRequestBase request, ModeEnum mode)
        {
            SearchQueryArgumentParser parser = new SearchQueryArgumentParser(args, request, mode);
            parser.Run(queryOffset);
        }

        /// <summary>
        /// <c>parseDialect</c>.
        /// </summary>
        internal static int ParseDialect(SearchArgsCursor ac)
        {
            if (ac.Remaining < 1) throw Error(SearchErrors.ParseArgs("Need an argument for DIALECT"));
            long dialect;
            if (ac.GetUnsigned(out dialect, SearchArgsCursor.FlagGe1) != SearchArgsCursor.Ok || dialect > SearchCommandParser.MaxDialect)
            {
                throw Error(SearchErrors.ParseArgs("DIALECT requires a non negative integer >=" + SearchCommandParser.MinDialect.ToString(CultureInfo.InvariantCulture) + " and <= " + SearchCommandParser.MaxDialect.ToString(CultureInfo.InvariantCulture)));
            }
            return (int)dialect;
        }

        /// <summary>
        /// <c>parseParams</c>, after the <c>PARAMS</c> keyword.
        /// </summary>
        internal static void ParseParams(SearchArgsCursor ac, SearchQueryOptions options, bool alreadyDefined)
        {
            SearchArgsCursor? sub;
            int rv = ac.GetVarArgs(out sub);
            if (rv != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments("PARAMS", SearchArgsCursor.Strerror(rv)));
            if (alreadyDefined) throw Error(SearchErrors.AddArgsPrefix + "Multiple PARAMS are not allowed. Parameters can be defined only once");
            if (sub!.Count == 0 || sub.Count % 2 != 0) throw Error(SearchErrors.AddArgsPrefix + "Parameters must be specified in PARAM VALUE pairs");
            Dictionary<string, byte[]> parameters = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            while (!sub.IsAtEnd)
            {
                string name = sub.Next();
                byte[] value = sub.NextBytes();
                if (parameters.ContainsKey(name)) throw Error(SearchErrors.AddArgsPrefix + "Duplicate parameter `" + name + "`");
                parameters.Add(name, value);
            }
            options.Parameters = parameters;
        }

        #endregion

        #region Private-Methods

        private static CommandException Error(string message)
        {
            return new CommandException(message);
        }

        private void Run(int queryOffset)
        {
            if (queryOffset >= _Args.Count) throw Error(SearchErrors.NoQueryString);
            _Request.Query = _Args.Text(queryOffset);
            SearchArgsCursor ac = new SearchArgsCursor(_Args, queryOffset + 1, _Args.Count);
            ParseQueryArgs(ac);
            ParseAggPlan(ac);
            if (_Language != null)
            {
                SearchLanguageEnum language;
                if (!SnowballStemmer.TryParseLanguage(_Language, out language)) throw Error(SearchErrors.InvalidPrefix + "No such language");
                _Request.Options.Language = language;
            }
        }

        private int Dialect()
        {
            return _Request.Options.Dialect ?? SearchCommandParser.DefaultDialect;
        }

        private void ParseQueryArgs(SearchArgsCursor ac)
        {
            SearchQueryOptions options = _Request.Options;
            while (!ac.IsAtEnd)
            {
                if (ParseSpecArgument(ac)) continue;
                if (ac.AdvanceIfMatch("SUMMARIZE"))
                {
                    if (!EnsureSimpleMode()) throw Error(SearchErrors.ParseArgs("SUMMARIZE is not supported on FT.AGGREGATE"));
                    SearchSummarizeOptions summarize = new SearchSummarizeOptions();
                    if (!ParseSummarizeOrHighlight(ac, summarize, null)) throw Error(SearchErrors.ParseArgs("Bad arguments for SUMMARIZE"));
                    if (_Search != null) _Search.Summarize = summarize;
                }
                else if (ac.AdvanceIfMatch("HIGHLIGHT"))
                {
                    if (!EnsureSimpleMode()) throw Error(SearchErrors.ParseArgs("HIGHLIGHT is not supported on FT.AGGREGATE"));
                    SearchHighlightOptions highlight = new SearchHighlightOptions();
                    if (!ParseSummarizeOrHighlight(ac, null, highlight)) throw Error(SearchErrors.ParseArgs("Bad arguments for HIGHLIGHT"));
                    if (_Search != null) _Search.Highlight = highlight;
                }
                else if (_IsSearch && ac.AdvanceIfMatch("FILTER"))
                {
                    ParseLegacyNumericFilter(ac);
                }
                else if (_IsSearch && ac.AdvanceIfMatch("GEOFILTER"))
                {
                    ParseLegacyGeoFilter(ac);
                }
                else if (ac.AdvanceIfMatch("WITHCOUNT"))
                {
                    _Request.WithCount = true;
                }
                else if (ac.AdvanceIfMatch("WITHOUTCOUNT"))
                {
                    _Request.WithCount = false;
                }
                else if (!HandleCommonArgs(ac))
                {
                    break;
                }
            }

            if (Dialect() >= 2 && _HasEmptyFilterValue) throw Error(SearchErrors.ParseArgs("Numeric/Geo filter value/s cannot be empty"));
            if (_Request.ExplainScore && !_Request.WithScores) throw Error(SearchErrors.ParseArgs("EXPLAINSCORE must be accompanied with WITHSCORES"));
            if (_IsSearch && _Request.AddScores) throw Error(SearchErrors.ParseArgs("ADDSCORES is not supported on FT.SEARCH"));

            if (_ReturnFields != null)
            {
                if (!EnsureSimpleMode()) throw Error(SearchErrors.ParseArgs("RETURN is not supported on FT.AGGREGATE"));
                List<SearchReturnField> fields = new List<SearchReturnField>();
                if (_ReturnFields.Count == 0) _Request.SendNoFields = true;
                while (!_ReturnFields.IsAtEnd)
                {
                    string path = _ReturnFields.Next();
                    string name = path;
                    if (_ReturnFields.AdvanceIfMatch("AS"))
                    {
                        if (_ReturnFields.GetString(out name) != SearchArgsCursor.Ok) throw Error(SearchErrors.ParseArgs("RETURN path AS name - must be accompanied with NAME"));
                        if (SearchArgsCursor.AsciiEquals(name, "AS")) throw Error(SearchErrors.ParseArgs("Alias for RETURN cannot be `AS`"));
                    }
                    SearchReturnField? existing = null;
                    foreach (SearchReturnField f in fields)
                    {
                        if (String.Equals(f.Name, name, StringComparison.Ordinal)) existing = f;
                    }
                    if (existing == null) fields.Add(new SearchReturnField { Path = path, Name = name });
                }
                if (_Search != null) _Search.Return = fields;
            }
        }

        private bool ParseSpecArgument(SearchArgsCursor ac)
        {
            string s = ac.Peek();
            string upper = s.ToUpperInvariant();
            SearchQueryOptions options = _Request.Options;
            int rv = SearchArgsCursor.Ok;
            string name;
            switch (upper)
            {
                case "INFIELDS":
                case "INKEYS":
                case "RETURN":
                    if (!SearchArgsCursor.AsciiEquals(s, upper)) return false;
                    ac.Advance();
                    SearchArgsCursor? sub;
                    rv = ac.GetVarArgs(out sub);
                    if (rv == SearchArgsCursor.Ok)
                    {
                        if (upper == "INFIELDS") options.InFields = Texts(sub!);
                        else if (upper == "INKEYS") options.InKeys = Texts(sub!);
                        else _ReturnFields = sub;
                    }
                    break;
                case "SLOP":
                    if (!SearchArgsCursor.AsciiEquals(s, upper)) return false;
                    ac.Advance();
                    long slop;
                    rv = ac.GetInt(out slop, SearchArgsCursor.FlagCoalesce);
                    if (rv == SearchArgsCursor.Ok) options.Slop = (int)slop;
                    break;
                case "LANGUAGE":
                case "EXPANDER":
                case "SCORER":
                case "PAYLOAD":
                    if (!SearchArgsCursor.AsciiEquals(s, upper)) return false;
                    ac.Advance();
                    if (upper == "PAYLOAD" && !ac.IsAtEnd)
                    {
                        _Request.Payload = ac.NextBytes();
                        break;
                    }
                    rv = ac.GetString(out name);
                    if (rv == SearchArgsCursor.Ok)
                    {
                        if (upper == "LANGUAGE") _Language = name;
                        else if (upper == "EXPANDER") options.Expander = name;
                        else if (upper == "SCORER") options.Scorer = name;
                    }
                    break;
                case "INORDER":
                case "VERBATIM":
                case "WITHSCORES":
                case "ADDSCORES":
                case "WITHSORTKEYS":
                case "WITHPAYLOADS":
                case "NOCONTENT":
                case "NOSTOPWORDS":
                case "EXPLAINSCORE":
                    if (!SearchArgsCursor.AsciiEquals(s, upper)) return false;
                    ac.Advance();
                    SetFlag(upper);
                    return true;
                default:
                    return false;
            }
            if (rv != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments(upper, SearchArgsCursor.Strerror(rv)));
            return true;
        }

        private void SetFlag(string flag)
        {
            switch (flag)
            {
                case "INORDER": _Request.Options.InOrder = true; break;
                case "VERBATIM": _Request.Options.Verbatim = true; break;
                case "WITHSCORES": _Request.WithScores = true; break;
                case "ADDSCORES": _Request.AddScores = true; break;
                case "WITHSORTKEYS": _Request.WithSortKeys = true; break;
                case "WITHPAYLOADS": _Request.WithPayloads = true; break;
                case "NOCONTENT":
                    _Request.SendNoFields = true;
                    if (_Search != null) _Search.NoContent = true;
                    break;
                case "NOSTOPWORDS": _Request.Options.NoStopWords = true; break;
                case "EXPLAINSCORE": _Request.ExplainScore = true; break;
            }
        }

        private static List<string> Texts(SearchArgsCursor sub)
        {
            List<string> list = new List<string>();
            while (!sub.IsAtEnd) list.Add(sub.Next());
            return list;
        }

        private bool EnsureSimpleMode()
        {
            if (_IsAggregate) return false;
            _IsSearch = true;
            return true;
        }

        private bool ParseSummarizeOrHighlight(SearchArgsCursor ac, SearchSummarizeOptions? summarize, SearchHighlightOptions? highlight)
        {
            bool isHighlight = highlight != null;
            List<string>? fields = null;
            if (ac.AdvanceIfMatch("FIELDS"))
            {
                SearchArgsCursor? sub;
                if (ac.GetVarArgs(out sub) != SearchArgsCursor.Ok) return false;
                fields = Texts(sub!);
            }
            while (!ac.IsAtEnd)
            {
                if (isHighlight && ac.AdvanceIfMatch("TAGS"))
                {
                    if (ac.Remaining < 2) return false;
                    highlight!.OpenTag = ac.Next();
                    highlight.CloseTag = ac.Next();
                }
                else if (!isHighlight && ac.AdvanceIfMatch("LEN"))
                {
                    long len;
                    if (ac.GetUnsigned(out len, 0) != SearchArgsCursor.Ok) return false;
                    summarize!.Length = len;
                }
                else if (!isHighlight && ac.AdvanceIfMatch("FRAGS"))
                {
                    long frags;
                    if (ac.GetUnsigned(out frags, 0) != SearchArgsCursor.Ok) return false;
                    summarize!.Fragments = frags;
                }
                else if (!isHighlight && ac.AdvanceIfMatch("SEPARATOR"))
                {
                    string separator;
                    if (ac.GetString(out separator) != SearchArgsCursor.Ok) return false;
                    summarize!.Separator = separator;
                }
                else
                {
                    break;
                }
            }
            if (isHighlight) highlight!.Fields = fields;
            else summarize!.Fields = fields;
            return true;
        }

        private void ParseLegacyNumericFilter(SearchArgsCursor ac)
        {
            if (ac.Remaining < 3) throw Error(SearchErrors.ParseArgs("FILTER requires 3 arguments"));
            QueryNumericFilter filter = new QueryNumericFilter();
            filter.FieldName = ac.Next();
            string min = ac.Next();
            if (min.Length == 0) _HasEmptyFilterValue = true;
            bool inclusive;
            double value;
            ParseDoubleRange(min, true, out inclusive, out value);
            filter.MinInclusive = inclusive;
            filter.Min = value;
            string max = ac.Next();
            if (max.Length == 0) _HasEmptyFilterValue = true;
            ParseDoubleRange(max, false, out inclusive, out value);
            filter.MaxInclusive = inclusive;
            filter.Max = value;
            _Request.Options.NumericFilters.Add(filter);
        }

        private static void ParseDoubleRange(string s, bool isMin, out bool inclusive, out double target)
        {
            inclusive = true;
            if (s.Length > 0 && s[0] == '(')
            {
                inclusive = false;
                s = s.Substring(1);
            }
            string unsigned = s.Length > 0 && s[0] == '+' ? s.Substring(1) : s;
            if (isMin && String.Equals(s, "-inf", StringComparison.OrdinalIgnoreCase))
            {
                target = Double.NegativeInfinity;
                return;
            }
            if (!isMin && String.Equals(unsigned, "inf", StringComparison.OrdinalIgnoreCase))
            {
                target = Double.PositiveInfinity;
                return;
            }
            if (!FastFloat(s, out target) || Double.IsInfinity(target))
            {
                throw Error(SearchErrors.ParseArgs((isMin ? "Bad lower range" : "Bad upper range") + ": " + s));
            }
        }

        /// <summary>
        /// <c>fast_float_strtod</c> requiring the whole string: an empty string is 0, no leading <c>+</c> or space,
        /// <c>nan</c>/<c>inf</c>/<c>infinity</c> accepted (infinity then fails the caller's range check).
        /// </summary>
        private static bool FastFloat(string s, out double value)
        {
            value = 0;
            if (s.Length == 0) return true;
            int p = 0;
            bool negative = false;
            if (s[0] == '-')
            {
                negative = true;
                p = 1;
            }
            string rest = s.Substring(p);
            if (String.Equals(rest, "nan", StringComparison.OrdinalIgnoreCase))
            {
                value = Double.NaN;
                return true;
            }
            if (String.Equals(rest, "inf", StringComparison.OrdinalIgnoreCase) || String.Equals(rest, "infinity", StringComparison.OrdinalIgnoreCase))
            {
                value = negative ? Double.NegativeInfinity : Double.PositiveInfinity;
                return true;
            }
            int i = p;
            int digits = 0;
            while (i < s.Length && s[i] >= '0' && s[i] <= '9') { i++; digits++; }
            if (i < s.Length && s[i] == '.')
            {
                i++;
                while (i < s.Length && s[i] >= '0' && s[i] <= '9') { i++; digits++; }
            }
            if (digits == 0) return false;
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                int e = i + 1;
                if (e < s.Length && (s[e] == '+' || s[e] == '-')) e++;
                int expDigits = 0;
                while (e < s.Length && s[e] >= '0' && s[e] <= '9') { e++; expDigits++; }
                if (expDigits > 0) i = e;
            }
            if (i != s.Length) return false;
            return Double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private void ParseLegacyGeoFilter(SearchArgsCursor ac)
        {
            if (ac.Remaining < 5) throw Error(SearchErrors.ParseArgs("GEOFILTER requires 5 arguments"));
            QueryGeoFilter filter = new QueryGeoFilter();
            filter.FieldName = ac.Next();
            filter.Longitude = GeoValue(ac, "<lon>");
            filter.Latitude = GeoValue(ac, "<lat>");
            filter.Radius = GeoValue(ac, "<radius>");
            string unit = ac.Next();
            string lower = unit.ToLowerInvariant();
            if (!SearchArgsCursor.AsciiEquals(unit, lower) || (lower != "m" && lower != "km" && lower != "mi" && lower != "ft"))
            {
                throw Error(SearchErrors.ParseArgs("Unknown distance unit " + unit));
            }
            filter.Unit = lower;
            _Request.Options.GeoFilters.Add(filter);
        }

        private double GeoValue(SearchArgsCursor ac, string label)
        {
            double value;
            int rv = ac.GetDouble(out value, 0, false);
            if (rv != SearchArgsCursor.Ok)
            {
                if (ac.Peek().Length != 0) throw Error(SearchErrors.BadArguments(label, SearchArgsCursor.Strerror(rv)));
                value = 0;
                _HasEmptyFilterValue = true;
            }
            ac.Advance();
            return value;
        }

        private SearchPipelineStep? GetArrangeStep()
        {
            for (int i = _Request.Steps.Count - 1; i >= 0; i--)
            {
                SearchPipelineStep step = _Request.Steps[i];
                if (step.Type == SearchPipelineStepTypeEnum.GroupBy) break;
                if (step.Type == SearchPipelineStepTypeEnum.Arrange) return step;
            }
            return null;
        }

        private bool HandleCommonArgs(SearchArgsCursor ac)
        {
            bool dialectSpecified = false;
            if (ac.AdvanceIfMatch("LIMIT"))
            {
                SearchPipelineStep? arrange = GetArrangeStep();
                if (arrange == null)
                {
                    arrange = new SearchPipelineStep { Type = SearchPipelineStepTypeEnum.Arrange };
                    _Request.Steps.Add(arrange);
                }
                arrange.IsLimited = true;
                if (ac.Remaining < 2) throw Error(SearchErrors.ParseArgs("LIMIT requires two arguments"));
                long offset;
                long limit;
                if (ac.GetUnsigned64(out offset, 0) != SearchArgsCursor.Ok || ac.GetUnsigned64(out limit, 0) != SearchArgsCursor.Ok)
                {
                    throw Error(SearchErrors.ParseArgs("LIMIT needs two numeric arguments"));
                }
                arrange.Offset = offset;
                arrange.Limit = limit;
                if (limit == 0 && offset != 0) throw Error(SearchErrors.LimitPrefix + "The `offset` of the LIMIT must be 0 when `num` is 0");
                if (limit == 0)
                {
                    _Request.NoRows = true;
                    _Request.SendNoFields = true;
                }
                else if (limit > SearchCommandParser.MaxSearchResults && _IsSearch)
                {
                    throw Error(SearchErrors.LimitPrefix + "LIMIT exceeds maximum of " + SearchCommandParser.MaxSearchResults.ToString(CultureInfo.InvariantCulture));
                }
                else if (limit > SearchCommandParser.MaxAggregateResults && !_IsSearch)
                {
                    throw Error(SearchErrors.LimitPrefix + "LIMIT exceeds maximum of " + SearchCommandParser.MaxAggregateResults.ToString(CultureInfo.InvariantCulture));
                }
                else if (offset > SearchCommandParser.MaxSearchResults)
                {
                    throw Error(SearchErrors.LimitPrefix + "OFFSET exceeds maximum of " + SearchCommandParser.MaxSearchResults.ToString(CultureInfo.InvariantCulture));
                }
            }
            else if (ac.AdvanceIfMatch("SORTBY"))
            {
                SearchPipelineStep? arrange = GetArrangeStep();
                bool existing = arrange != null;
                if (arrange == null) arrange = new SearchPipelineStep { Type = SearchPipelineStepTypeEnum.Arrange };
                ParseSortBy(arrange, ac);
                if (!existing && (arrange.SortKeys.Count > 0 || (arrange.SortMax ?? 0) > 0)) _Request.Steps.Add(arrange);
            }
            else if (ac.AdvanceIfMatch("TIMEOUT"))
            {
                if (ac.Remaining < 1) throw Error(SearchErrors.ParseArgs("Need argument for TIMEOUT"));
                long timeout;
                if (ac.GetLongLong(out timeout, SearchArgsCursor.FlagGe0) != SearchArgsCursor.Ok) throw Error(SearchErrors.ParseArgs("TIMEOUT requires a non negative integer"));
                _Request.Options.TimeoutMs = timeout;
            }
            else if (ac.AdvanceIfMatch("WITHCURSOR"))
            {
                SearchCursorOptions cursor = _Request.Cursor ?? new SearchCursorOptions();
                while (!ac.IsAtEnd)
                {
                    string name;
                    if (SearchArgsCursor.AsciiEquals(ac.Peek(), "MAXIDLE")) name = "MAXIDLE";
                    else if (SearchArgsCursor.AsciiEquals(ac.Peek(), "COUNT")) name = "COUNT";
                    else break;
                    ac.Advance();
                    long value;
                    int rv = ac.GetUnsigned(out value, SearchArgsCursor.FlagGe1);
                    if (rv != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments(name, SearchArgsCursor.Strerror(rv)));
                    if (name == "MAXIDLE") cursor.MaxIdleMs = value;
                    else cursor.Count = value;
                }
                _Request.Cursor = cursor;
            }
            else if (ac.AdvanceIfMatch("_NUM_SSTRING") || ac.AdvanceIfMatch("WITHRAWIDS"))
            {
                return true;
            }
            else if (ac.AdvanceIfMatch("PARAMS"))
            {
                ParseParams(ac, _Request.Options, _HasParams);
                _HasParams = true;
            }
            else if (ac.AdvanceIfMatch("_REQUIRED_FIELDS"))
            {
                SearchArgsCursor? sub;
                int rv = ac.GetVarArgs(out sub);
                if (rv != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments("_REQUIRED_FIELDS", SearchArgsCursor.Strerror(rv)));
            }
            else if (ac.AdvanceIfMatch("DIALECT"))
            {
                dialectSpecified = true;
                _Request.Options.Dialect = ParseDialect(ac);
            }
            else if (ac.AdvanceIfMatch("FORMAT"))
            {
                string format;
                if (ac.GetString(out format) != SearchArgsCursor.Ok) throw Error(SearchErrors.BadValuePrefix + "Need an argument for FORMAT");
                if (SearchArgsCursor.AsciiEquals(format, "EXPAND"))
                {
                    _Expand = true;
                    _Request.Format = SearchReplyFormatEnum.Expand;
                }
                else if (SearchArgsCursor.AsciiEquals(format, "STRING"))
                {
                    _Expand = false;
                    _Request.Format = SearchReplyFormatEnum.String;
                }
                else
                {
                    throw Error(SearchErrors.ParseArgs("FORMAT " + format + " is not supported"));
                }
            }
            else if (ac.AdvanceIfMatch("_INDEX_PREFIXES"))
            {
                SearchArgsCursor? sub;
                if (ac.GetVarArgs(out sub) != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments("_INDEX_PREFIXES", SearchArgsCursor.Strerror(SearchArgsCursor.ErrParse)));
            }
            else if (ac.AdvanceIfMatch("BM25STD_TANH_FACTOR"))
            {
                if (ac.Remaining < 1) throw Error(SearchErrors.ParseArgs("Need an argument for BM25STD_TANH_FACTOR"));
                long factor;
                if (ac.GetUnsigned64(out factor, SearchArgsCursor.FlagGe1) != SearchArgsCursor.Ok) throw Error(SearchErrors.ParseArgs("BM25STD_TANH_FACTOR must be between 1 and 10000 inclusive"));
                _Request.Bm25StdTanhFactor = factor;
            }
            else
            {
                return false;
            }
            if (dialectSpecified && Dialect() < 3 && _Expand) throw Error(SearchErrors.LimitPrefix + "EXPAND format requires dialect 3 or greater");
            return true;
        }

        private void ParseSortBy(SearchPipelineStep arrange, SearchArgsCursor ac)
        {
            bool legacy = _IsSearch;
            if (_SortedSteps.Contains(arrange))
            {
                throw Error(SearchErrors.ParseArgs(legacy ? "Multiple SORTBY steps are not allowed" : "Multiple SORTBY steps are not allowed. Sort multiple fields in a single step"));
            }
            List<SearchSortKey> keys = new List<SearchSortKey>();
            if (legacy)
            {
                if (ac.Remaining == 0) throw Error(SearchErrors.ParseArgs("Bad SORTBY arguments"));
                SearchSortKey key = new SearchSortKey { Name = ac.Next() };
                if (ac.AdvanceIfMatch("DESC")) key.Ascending = false;
                else if (ac.AdvanceIfMatch("ASC")) key.Ascending = true;
                keys.Add(key);
            }
            else
            {
                SearchArgsCursor? sub;
                int rv = ac.GetVarArgs(out sub);
                if (rv != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments("SORTBY", SearchArgsCursor.Strerror(rv)));
                while (!sub!.IsAtEnd)
                {
                    string s = sub.Next();
                    if (s.Length > 0 && s[0] == '@')
                    {
                        if (keys.Count >= SearchCommandParser.MaxSortFields)
                        {
                            throw Error(SearchErrors.LimitPrefix + "Cannot sort by more than " + SearchCommandParser.MaxSortFields.ToString(CultureInfo.InvariantCulture) + " fields");
                        }
                        keys.Add(new SearchSortKey { Name = s.Substring(1) });
                        continue;
                    }
                    if (SearchArgsCursor.AsciiEquals(s, "ASC"))
                    {
                        if (keys.Count > 0) keys[keys.Count - 1].Ascending = true;
                    }
                    else if (SearchArgsCursor.AsciiEquals(s, "DESC"))
                    {
                        if (keys.Count > 0) keys[keys.Count - 1].Ascending = false;
                    }
                    else
                    {
                        throw Error(SearchErrors.ParseArgs("MISSING ASC or DESC after sort field (" + s + ")"));
                    }
                }
            }
            if (ac.AdvanceIfMatch("MAX"))
            {
                if (legacy) throw Error(SearchErrors.ParseArgs("SORTBY MAX is not supported by FT.SEARCH"));
                long max;
                if (ac.GetUnsigned(out max, 0) != SearchArgsCursor.Ok)
                {
                    throw Error(SearchErrors.BadArguments("MAX", SearchArgsCursor.Strerror(SearchArgsCursor.ErrParse)));
                }
                arrange.SortMax = max;
                arrange.Limit = max;
            }
            arrange.SortKeys = keys;
            _SortedSteps.Add(arrange);
        }

        private void ParseAggPlan(SearchArgsCursor ac)
        {
            while (!ac.IsAtEnd)
            {
                if (HandleCommonArgs(ac)) continue;
                if (ac.AdvanceIfMatch("GROUPBY"))
                {
                    if (_IsSearch) throw Error(SearchErrors.InvalidPrefix + "option `GROUPBY` is mutually exclusive with simple (i.e. search) options");
                    _IsAggregate = true;
                    ParseGroupBy(ac);
                }
                else if (ac.AdvanceIfMatch("APPLY"))
                {
                    ParseApplyOrFilter(ac, true);
                }
                else if (ac.AdvanceIfMatch("LOAD"))
                {
                    ParseLoad(ac);
                }
                else if (ac.AdvanceIfMatch("FILTER"))
                {
                    ParseApplyOrFilter(ac, false);
                }
                else
                {
                    throw Error(SearchErrors.UnknownArgument(ac.Peek(), ac.Offset, "<main>"));
                }
            }
        }

        private void ParseGroupBy(SearchArgsCursor ac)
        {
            SearchArgsCursor? props;
            int rv = ac.GetVarArgs(out props);
            if (rv != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments("GROUPBY", SearchArgsCursor.Strerror(rv)));
            if (props!.Count > UInt16.MaxValue) throw Error(SearchErrors.BadArguments("GROUPBY", SearchArgsCursor.Strerror(SearchArgsCursor.ErrLimit)));
            SearchPipelineStep step = new SearchPipelineStep { Type = SearchPipelineStepTypeEnum.GroupBy };
            while (!props.IsAtEnd)
            {
                string property = props.Next();
                if (property.Length == 0 || property[0] != '@')
                {
                    throw Error(SearchErrors.ParseArgs("Bad arguments for GROUPBY: Unknown property `" + property + "`. Did you mean `@" + property + "`?"));
                }
                step.GroupProperties.Add(property);
            }
            _Request.Steps.Add(step);
            while (ac.AdvanceIfMatch("REDUCE"))
            {
                string name;
                if (ac.GetString(out name) != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments("REDUCE", SearchArgsCursor.Strerror(SearchArgsCursor.Ok)));
                SearchArgsCursor? args;
                rv = ac.GetVarArgs(out args);
                if (rv != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments(name, SearchArgsCursor.Strerror(rv)));
                SearchReducer reducer = new SearchReducer { Name = name, Arguments = Texts(args!) };
                if (ac.AdvanceIfMatch("AS"))
                {
                    string alias;
                    rv = ac.GetString(out alias);
                    if (rv != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments("AS", SearchArgsCursor.Strerror(rv)));
                    reducer.Alias = alias;
                }
                else
                {
                    reducer.Alias = GeneratedAlias(name, reducer.Arguments);
                    reducer.AliasGenerated = true;
                }
                step.Reducers.Add(reducer);
            }
        }

        /// <summary>
        /// <c>getReducerAlias</c>: <c>__generated_alias</c>, the function, and its arguments (leading <c>@</c>s
        /// dropped) joined by commas, all ASCII-lowercased.
        /// </summary>
        internal static string GeneratedAlias(string function, IReadOnlyList<string> arguments)
        {
            StringBuilder sb = new StringBuilder("__generated_alias");
            sb.Append(function);
            for (int i = 0; i < arguments.Count; i++)
            {
                string a = arguments[i];
                int p = 0;
                while (p < a.Length && a[p] == '@') p++;
                sb.Append(a, p, a.Length - p);
                if (i < arguments.Count - 1) sb.Append(',');
            }
            for (int i = 0; i < sb.Length; i++)
            {
                char c = sb[i];
                if (c >= 'A' && c <= 'Z') sb[i] = (char)(c | 0x20);
            }
            return sb.ToString();
        }

        private void ParseApplyOrFilter(SearchArgsCursor ac, bool isApply)
        {
            string expression;
            int rv = ac.GetString(out expression);
            if (rv != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments("APPLY/FILTER", SearchArgsCursor.Strerror(rv)));
            SearchPipelineStep step = new SearchPipelineStep
            {
                Type = isApply ? SearchPipelineStepTypeEnum.Apply : SearchPipelineStepTypeEnum.Filter,
                Expression = expression
            };
            if (isApply)
            {
                step.Alias = expression;
                if (ac.AdvanceIfMatch("AS"))
                {
                    string alias;
                    if (ac.GetString(out alias) != SearchArgsCursor.Ok) throw Error(SearchErrors.ParseArgs("AS needs argument"));
                    step.Alias = alias;
                }
            }
            _Request.Steps.Add(step);
        }

        private void ParseLoad(SearchArgsCursor ac)
        {
            SearchArgsCursor? fields;
            int rc = ac.GetVarArgs(out fields);
            SearchPipelineStep step = new SearchPipelineStep { Type = SearchPipelineStepTypeEnum.Load };
            if (rc == SearchArgsCursor.ErrParse)
            {
                string s;
                rc = ac.GetString(out s);
                if (rc != SearchArgsCursor.Ok) throw Error(SearchErrors.BadArguments("LOAD", SearchArgsCursor.Strerror(rc)));
                if (!String.Equals(s, "*", StringComparison.Ordinal)) throw Error(SearchErrors.ParseArgs("Bad arguments for LOAD: Expected number of fields or `*`"));
                step.LoadAll = true;
            }
            else if (rc != SearchArgsCursor.Ok)
            {
                throw Error(SearchErrors.BadArguments("LOAD", SearchArgsCursor.Strerror(rc)));
            }
            if (fields != null)
            {
                while (!fields.IsAtEnd)
                {
                    SearchLoadField field = new SearchLoadField { Path = fields.Next() };
                    if (fields.AdvanceIfMatch("AS"))
                    {
                        if (fields.IsAtEnd) throw Error(SearchErrors.ParseArgs("LOAD path AS name - must be accompanied with NAME"));
                        field.Name = fields.Next();
                    }
                    step.LoadFields.Add(field);
                }
            }
            _Request.Steps.Add(step);
        }

        #endregion
    }
}
