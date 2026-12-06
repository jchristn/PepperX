namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// T-SRCH parser cases: the command table, arity and flags, the requests each command builds, and every argument
    /// error with Redis's text (from RediSearch 8.12.1's source).
    /// </summary>
    internal static class SearchParserCases
    {
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(SearchKit.Fixed("T-SRCH-01", "The command table has Redis's arities, flags, and family", () =>
            {
                Dictionary<string, int> arities = new Dictionary<string, int>
                {
                    { "FT.CREATE", -5 }, { "FT.ALTER", -6 }, { "FT.DROPINDEX", -2 }, { "FT.INFO", 2 }, { "FT._LIST", -1 },
                    { "FT.SEARCH", -3 }, { "FT.AGGREGATE", -3 }, { "FT.HYBRID", -7 }, { "FT.PROFILE", -5 }, { "FT.CURSOR", -2 },
                    { "FT.EXPLAIN", -3 }, { "FT.EXPLAINCLI", -3 }, { "FT.ALIASADD", 3 }, { "FT.ALIASUPDATE", 3 }, { "FT.ALIASDEL", 2 },
                    { "FT.ALIASLIST", 2 }, { "FT.TAGVALS", 3 }, { "FT.SPELLCHECK", -3 }, { "FT.DICTADD", -3 }, { "FT.DICTDEL", -3 },
                    { "FT.DICTDUMP", 2 }, { "FT.SYNUPDATE", -4 }, { "FT.SYNDUMP", 2 }, { "FT.SYNADD", -1 }, { "FT.CONFIG", -2 },
                    { "FT.SUGADD", -4 }, { "FT.SUGGET", -3 }, { "FT.SUGDEL", 3 }, { "FT.SUGLEN", 2 }
                };
                HashSet<string> writeOom = new HashSet<string> { "FT.CREATE", "FT.ALTER", "FT.SYNUPDATE", "FT.DICTADD", "FT.ALIASADD", "FT.ALIASUPDATE", "FT.SUGADD", "FT.SYNADD" };
                HashSet<string> write = new HashSet<string> { "FT.DICTDEL", "FT.ALIASDEL", "FT.DROPINDEX", "FT.SUGDEL" };
                Check.Equal(arities.Count, SearchCommandParser.Specs.Count, "command count");
                foreach (DataTypeCommandSpec spec in SearchCommandParser.Specs)
                {
                    Check.True(arities.ContainsKey(spec.Name), "known command " + spec.Name);
                    Check.Equal(arities[spec.Name], spec.Arity, "arity of " + spec.Name);
                    Check.Equal(DataTypeFamilyEnum.Search, spec.Family, "family of " + spec.Name);
                    bool isWrite = (spec.Flags & DataTypeCommandFlagsEnum.Write) != 0;
                    bool isReadOnly = (spec.Flags & DataTypeCommandFlagsEnum.ReadOnly) != 0;
                    bool denyOom = (spec.Flags & DataTypeCommandFlagsEnum.DenyOom) != 0;
                    Check.Equal(writeOom.Contains(spec.Name) || write.Contains(spec.Name), isWrite, "write flag of " + spec.Name);
                    Check.Equal(!isWrite, isReadOnly, "readonly flag of " + spec.Name);
                    Check.Equal(writeOom.Contains(spec.Name), denyOom, "deny-oom flag of " + spec.Name);
                }
                Dictionary<string, int> subs = new Dictionary<string, int>
                {
                    { "FT.CURSOR|READ", -4 }, { "FT.CURSOR|DEL", -4 }, { "FT.CURSOR|GC", -2 },
                    { "FT.CONFIG|GET", -3 }, { "FT.CONFIG|SET", -3 }, { "FT.CONFIG|HELP", -3 }
                };
                int seen = 0;
                foreach (DataTypeCommandSpec spec in SearchCommandParser.Specs)
                {
                    foreach (DataTypeCommandSpec sub in spec.Subcommands)
                    {
                        seen++;
                        Check.Equal(subs[sub.Name], sub.Arity, "arity of " + sub.Name);
                        Check.Equal(sub.Name == "FT.CONFIG|SET", sub.IsWrite, "write flag of " + sub.Name);
                    }
                }
                Check.Equal(subs.Count, seen, "subcommand count");
                Check.True(SearchCommandParser.IsSearchCommand("ft.search"), "names are case-insensitive");
                Check.False(SearchCommandParser.IsSearchCommand("FT.ADD"), "legacy FT.ADD is not in the contract");
                DataTypeCommand? none;
                Check.False(SearchCommandParser.TryParse(CommandArguments.FromStrings(new[] { "GET", "k" }), out none), "GET is not a search command");
                Check.True(none == null, "no command for GET");
                string? unknown = SearchKit.ErrorOf("FT.NOPE", "x");
                Check.True(unknown != null && unknown.StartsWith("ERR unknown command 'FT.NOPE'", StringComparison.Ordinal), "Parse rejects an unknown name: " + unknown);
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-02", "Arity errors carry the module's upper-case name", () =>
            {
                string[][] calls = new string[][]
                {
                    new[] { "FT.CREATE", "idx", "SCHEMA" }, new[] { "FT.ALTER", "idx", "SCHEMA", "ADD", "f" }, new[] { "FT.DROPINDEX" },
                    new[] { "FT.DROPINDEX", "idx", "DD", "x" }, new[] { "FT.INFO" }, new[] { "FT.INFO", "a", "b" }, new[] { "FT._LIST", "a", "b" },
                    new[] { "FT.SEARCH", "idx" }, new[] { "FT.AGGREGATE", "idx" }, new[] { "FT.HYBRID", "idx", "SEARCH", "q", "VSIM" },
                    new[] { "FT.PROFILE", "idx", "SEARCH", "QUERY" }, new[] { "FT.CURSOR" }, new[] { "FT.EXPLAIN", "idx" },
                    new[] { "FT.EXPLAINCLI", "idx" }, new[] { "FT.ALIASADD", "a" }, new[] { "FT.ALIASUPDATE", "a", "b", "c" },
                    new[] { "FT.ALIASDEL" }, new[] { "FT.ALIASLIST" }, new[] { "FT.TAGVALS", "idx" }, new[] { "FT.SPELLCHECK", "idx" },
                    new[] { "FT.DICTADD", "d" }, new[] { "FT.DICTDEL", "d" }, new[] { "FT.DICTDUMP" }, new[] { "FT.SYNUPDATE", "idx", "g" },
                    new[] { "FT.SYNDUMP" }, new[] { "FT.SUGADD", "k", "s" }, new[] { "FT.SUGADD", "k", "s", "1", "INCR", "PAYLOAD", "p", "x" },
                    new[] { "FT.SUGGET", "k" }, new[] { "FT.SUGGET", "k", "p", "FUZZY", "MAX", "1", "WITHSCORES", "WITHPAYLOADS", "TRIM", "OPTIMIZE", "x" },
                    new[] { "FT.SUGDEL", "k" }, new[] { "FT.SUGLEN" }, new[] { "FT.SUGLEN", "a", "b" }
                };
                foreach (string[] call in calls)
                {
                    SearchKit.Error("ERR wrong number of arguments for '" + call[0] + "' command", call);
                }
                SearchKit.Error("ERR wrong number of arguments for 'FT.SEARCH' command", "ft.search", "idx");
                SearchKit.Error("ERR wrong number of arguments for 'FT.CURSOR|READ' command", "FT.CURSOR", "READ", "idx");
                SearchKit.Error("ERR wrong number of arguments for 'FT.CURSOR|DEL' command", "FT.CURSOR", "del", "idx");
                SearchKit.Error("ERR wrong number of arguments for 'FT.CURSOR|GC' command", "FT.CURSOR", "GC", "idx");
                SearchKit.Error("ERR wrong number of arguments for 'FT.CONFIG|GET' command", "FT.CONFIG", "GET");
                SearchKit.Error("ERR wrong number of arguments for 'FT.CONFIG|SET' command", "FT.CONFIG", "SET");
                SearchKit.Error("ERR unknown subcommand 'NOPE'. Try FT.CURSOR HELP.", "FT.CURSOR", "NOPE", "idx", "1");
                SearchKit.Error("ERR unknown subcommand 'nope'. Try FT.CONFIG HELP.", "FT.CONFIG", "nope", "x");
                SearchKit.Error("No longer supported, use FT.SYNUPDATE", "FT.SYNADD");
                SearchKit.Error("No longer supported, use FT.SYNUPDATE", "FT.SYNADD", "idx", "a", "b");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-03", "Commands are keyless except the suggestion dictionaries", () =>
            {
                Check.Equal(0, SearchKit.Parse("FT.SEARCH", "idx", "q").Keys.Count, "FT.SEARCH");
                Check.Equal(0, SearchKit.Parse("FT.DICTADD", "d", "a").Keys.Count, "FT.DICTADD");
                Check.Equal(0, SearchKit.Parse("FT._LIST").Keys.Count, "FT._LIST");
                Check.Equal(0, SearchKit.Parse("FT.CURSOR", "READ", "idx", "1").Keys.Count, "FT.CURSOR READ");
                Check.Equal("k", SearchKit.Parse("FT.SUGADD", "k", "s", "1").Keys[0], "FT.SUGADD key");
                Check.Equal("k", SearchKit.Parse("FT.SUGGET", "k", "s").Keys[0], "FT.SUGGET key");
                Check.Equal("k", SearchKit.Parse("FT.SUGDEL", "k", "s").Keys[0], "FT.SUGDEL key");
                Check.Equal("k", SearchKit.Parse("FT.SUGLEN", "k").Keys[0], "FT.SUGLEN key");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-04", "FT.SEARCH builds its request", () =>
            {
                SearchQueryRequest r = SearchKit.Request<SearchQueryRequest>("FT.SEARCH", "idx", "hello world", "NOCONTENT", "WITHSCORES", "WITHPAYLOADS",
                    "WITHSORTKEYS", "VERBATIM", "NOSTOPWORDS", "INORDER", "SLOP", "2", "LANGUAGE", "german", "EXPANDER", "ex", "SCORER", "BM25",
                    "PAYLOAD", "pl", "INFIELDS", "2", "a", "b", "INKEYS", "1", "k1", "TIMEOUT", "50", "LIMIT", "10", "20", "SORTBY", "price", "DESC",
                    "DIALECT", "2", "PARAMS", "2", "n", "v", "WITHCOUNT", "EXPLAINSCORE");
                Check.Equal<string?>(null, r.ArgumentError, "no error");
                Check.Equal("idx", r.IndexName, "index");
                Check.Equal("hello world", r.Query, "query");
                Check.True(r.IsSearch, "is search");
                Check.True(r.NoContent && r.SendNoFields, "NOCONTENT");
                Check.True(r.WithScores && r.WithPayloads && r.WithSortKeys && r.ExplainScore, "reply flags");
                Check.True(r.Options.Verbatim && r.Options.NoStopWords && r.Options.InOrder, "query flags");
                Check.Equal(2, r.Options.Slop, "slop");
                Check.NotNull(r.Options.Language, "language");
                Check.Equal("ex", r.Options.Expander, "expander");
                Check.Equal("BM25", r.Options.Scorer, "scorer");
                Check.Equal("pl", Encoding.UTF8.GetString(r.Payload!), "payload");
                Check.Equal(2, r.Options.InFields!.Count, "infields");
                Check.Equal("k1", r.Options.InKeys![0], "inkeys");
                Check.Equal(50L, r.Options.TimeoutMs, "timeout");
                Check.Equal(2, r.Options.Dialect, "dialect");
                Check.Equal("v", Encoding.UTF8.GetString(r.Options.Parameters["n"]), "params");
                Check.Equal<bool?>(true, r.WithCount, "WITHCOUNT");
                Check.Equal(1, r.Steps.Count, "one arrange step");
                SearchPipelineStep arrange = r.Steps[0];
                Check.Equal(SearchPipelineStepTypeEnum.Arrange, arrange.Type, "arrange");
                Check.True(arrange.IsLimited, "limited");
                Check.Equal(10L, arrange.Offset, "offset");
                Check.Equal(20L, arrange.Limit, "limit");
                Check.Equal("price", arrange.SortKeys[0].Name, "sort key");
                Check.False(arrange.SortKeys[0].Ascending, "DESC");

                SearchQueryRequest ret = SearchKit.Request<SearchQueryRequest>("FT.SEARCH", "idx", "q", "RETURN", "4", "a", "AS", "b", "c",
                    "SUMMARIZE", "FIELDS", "1", "t", "FRAGS", "2", "LEN", "10", "SEPARATOR", "|", "HIGHLIGHT", "TAGS", "<i>", "</i>",
                    "FILTER", "n", "(1", "+inf", "GEOFILTER", "g", "1.5", "2.5", "10", "km", "FORMAT", "STRING");
                Check.Equal<string?>(null, ret.ArgumentError, "no error");
                Check.Equal(2, ret.Return!.Count, "return fields");
                Check.Equal("a", ret.Return[0].Path, "return path");
                Check.Equal("b", ret.Return[0].Name, "return alias");
                Check.Equal("c", ret.Return[1].Name, "return plain");
                Check.Equal(2L, ret.Summarize!.Fragments, "frags");
                Check.Equal(10L, ret.Summarize.Length, "len");
                Check.Equal("|", ret.Summarize.Separator, "separator");
                Check.Equal("<i>", ret.Highlight!.OpenTag, "open tag");
                Check.Equal(1, ret.Options.NumericFilters.Count, "numeric filter");
                Check.Equal(1, ret.Options.GeoFilters.Count, "geo filter");
                Check.Equal<SearchReplyFormatEnum?>(SearchReplyFormatEnum.String, ret.Format, "format");

                SearchQueryRequest none = SearchKit.Request<SearchQueryRequest>("FT.SEARCH", "idx", "q", "RETURN", "0");
                Check.True(none.SendNoFields, "RETURN 0 sends no fields");
                Check.Equal(0, SearchKit.Request<SearchQueryRequest>("FT.SEARCH", "idx", "q").Steps.Count, "no steps by default");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-05", "FT.SEARCH option errors are deferred until after the index lookup", () =>
            {
                SearchKit.Deferred("SEARCH_PARSE_ARGS LIMIT requires two arguments", "FT.SEARCH", "idx", "q", "LIMIT", "1");
                SearchKit.Deferred("SEARCH_PARSE_ARGS LIMIT needs two numeric arguments", "FT.SEARCH", "idx", "q", "LIMIT", "a", "b");
                SearchKit.Deferred("SEARCH_LIMIT_OVER The `offset` of the LIMIT must be 0 when `num` is 0", "FT.SEARCH", "idx", "q", "LIMIT", "5", "0");
                SearchKit.Deferred("SEARCH_LIMIT_OVER LIMIT exceeds maximum of 1000000", "FT.SEARCH", "idx", "q", "LIMIT", "0", "1000001");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Need an argument for DIALECT", "FT.SEARCH", "idx", "q", "DIALECT");
                SearchKit.Deferred("SEARCH_PARSE_ARGS DIALECT requires a non negative integer >=1 and <= 4", "FT.SEARCH", "idx", "q", "DIALECT", "5");
                SearchKit.Deferred("SEARCH_PARSE_ARGS DIALECT requires a non negative integer >=1 and <= 4", "FT.SEARCH", "idx", "q", "DIALECT", "0");
                SearchKit.Deferred("SEARCH_ARG_UNRECOGNIZED Unknown argument `FOO` at position 3 for <main>", "FT.SEARCH", "idx", "q", "FOO");
                SearchKit.Deferred("SEARCH_ARG_UNRECOGNIZED Unknown argument `bar` at position 4 for <main>", "FT.SEARCH", "idx", "q", "VERBATIM", "bar");
                SearchKit.Deferred("SEARCH_PARSE_ARGS EXPLAINSCORE must be accompanied with WITHSCORES", "FT.SEARCH", "idx", "q", "EXPLAINSCORE");
                SearchKit.Deferred("SEARCH_PARSE_ARGS ADDSCORES is not supported on FT.SEARCH", "FT.SEARCH", "idx", "q", "ADDSCORES");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for SLOP: Could not convert argument to expected type", "FT.SEARCH", "idx", "q", "SLOP", "x");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for SLOP: Expected an argument, but none provided", "FT.SEARCH", "idx", "q", "SLOP");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for INFIELDS: Expected an argument, but none provided", "FT.SEARCH", "idx", "q", "INFIELDS", "3", "a");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for LANGUAGE: Expected an argument, but none provided", "FT.SEARCH", "idx", "q", "LANGUAGE");
                SearchKit.Deferred("SEARCH_QUERY_BAD No such language", "FT.SEARCH", "idx", "q", "LANGUAGE", "klingon");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Need argument for TIMEOUT", "FT.SEARCH", "idx", "q", "TIMEOUT");
                SearchKit.Deferred("SEARCH_PARSE_ARGS TIMEOUT requires a non negative integer", "FT.SEARCH", "idx", "q", "TIMEOUT", "-1");
                SearchKit.Deferred("SEARCH_VALUE_BAD Need an argument for FORMAT", "FT.SEARCH", "idx", "q", "FORMAT");
                SearchKit.Deferred("SEARCH_PARSE_ARGS FORMAT XML is not supported", "FT.SEARCH", "idx", "q", "FORMAT", "XML");
                SearchKit.Deferred("SEARCH_LIMIT_OVER EXPAND format requires dialect 3 or greater", "FT.SEARCH", "idx", "q", "FORMAT", "EXPAND", "DIALECT", "2");
                SearchKit.Clean("FT.SEARCH", "idx", "q", "FORMAT", "EXPAND", "DIALECT", "3");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad SORTBY arguments", "FT.SEARCH", "idx", "q", "SORTBY");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Multiple SORTBY steps are not allowed", "FT.SEARCH", "idx", "q", "SORTBY", "a", "SORTBY", "b");
                SearchKit.Deferred("SEARCH_PARSE_ARGS SORTBY MAX is not supported by FT.SEARCH", "FT.SEARCH", "idx", "q", "SORTBY", "a", "MAX", "3");
                SearchKit.Deferred("SEARCH_PARSE_ARGS FILTER requires 3 arguments", "FT.SEARCH", "idx", "q", "FILTER", "f", "1");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad lower range: x", "FT.SEARCH", "idx", "q", "FILTER", "f", "x", "2");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad upper range: y", "FT.SEARCH", "idx", "q", "FILTER", "f", "1", "y");
                SearchKit.Deferred("SEARCH_PARSE_ARGS GEOFILTER requires 5 arguments", "FT.SEARCH", "idx", "q", "GEOFILTER", "g", "1", "2", "3");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Unknown distance unit parsecs", "FT.SEARCH", "idx", "q", "GEOFILTER", "g", "1", "2", "3", "parsecs");
                SearchKit.Deferred("SEARCH_ADD_ARGS Parameters must be specified in PARAM VALUE pairs", "FT.SEARCH", "idx", "q", "PARAMS", "3", "a", "b", "c");
                SearchKit.Deferred("SEARCH_ADD_ARGS Parameters must be specified in PARAM VALUE pairs", "FT.SEARCH", "idx", "q", "PARAMS", "0");
                SearchKit.Deferred("SEARCH_ADD_ARGS Multiple PARAMS are not allowed. Parameters can be defined only once", "FT.SEARCH", "idx", "q", "PARAMS", "2", "a", "b", "PARAMS", "2", "c", "d");
                SearchKit.Deferred("SEARCH_ADD_ARGS Duplicate parameter `a`", "FT.SEARCH", "idx", "q", "PARAMS", "4", "a", "b", "a", "c");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for PARAMS: Could not convert argument to expected type", "FT.SEARCH", "idx", "q", "PARAMS", "x");
                SearchKit.Deferred("SEARCH_QUERY_BAD option `GROUPBY` is mutually exclusive with simple (i.e. search) options", "FT.SEARCH", "idx", "q", "GROUPBY", "1", "@a");
                SearchKit.Deferred("SEARCH_PARSE_ARGS RETURN path AS name - must be accompanied with NAME", "FT.SEARCH", "idx", "q", "RETURN", "2", "a", "AS");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Alias for RETURN cannot be `AS`", "FT.SEARCH", "idx", "q", "RETURN", "3", "a", "AS", "AS");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for SUMMARIZE", "FT.SEARCH", "idx", "q", "SUMMARIZE", "LEN", "x");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for HIGHLIGHT", "FT.SEARCH", "idx", "q", "HIGHLIGHT", "TAGS", "<b>");
                SearchKit.Deferred("SEARCH_PARSE_ARGS BM25STD_TANH_FACTOR must be between 1 and 10000 inclusive", "FT.SEARCH", "idx", "q", "BM25STD_TANH_FACTOR", "0");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Need an argument for BM25STD_TANH_FACTOR", "FT.SEARCH", "idx", "q", "BM25STD_TANH_FACTOR");
                Check.Equal("idx", SearchKit.Request<SearchQueryRequest>("FT.SEARCH", "idx", "q", "FOO").IndexName, "the index is still known");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-06", "FT.AGGREGATE builds its pipeline", () =>
            {
                SearchAggregateRequest r = SearchKit.Request<SearchAggregateRequest>("FT.AGGREGATE", "idx", "*", "VERBATIM", "ADDSCORES", "LOAD", "3", "@a", "AS", "x",
                    "GROUPBY", "1", "@a", "REDUCE", "COUNT", "0", "AS", "n", "REDUCE", "SUM", "1", "@Price",
                    "APPLY", "upper(@a)", "AS", "u", "FILTER", "@n>1", "SORTBY", "3", "@n", "DESC", "@u", "MAX", "5", "LIMIT", "0", "10",
                    "WITHCURSOR", "COUNT", "50", "MAXIDLE", "1000", "DIALECT", "3");
                Check.Equal("SEARCH_ARG_UNRECOGNIZED Unknown argument `ADDSCORES` at position 5 for <main>", SearchKit.Request<SearchAggregateRequest>("FT.AGGREGATE", "idx", "*", "LOAD", "*", "ADDSCORES").ArgumentError, "query flags end where the pipeline starts");
                Check.Equal<string?>(null, r.ArgumentError, "no error");
                Check.False(r.IsSearch, "aggregate");
                Check.True(r.Options.Verbatim && r.AddScores, "flags");
                Check.Equal(5, r.Steps.Count, "steps");
                Check.Equal(SearchPipelineStepTypeEnum.Load, r.Steps[0].Type, "load");
                Check.Equal("@a", r.Steps[0].LoadFields[0].Path, "load path stays raw (the @ is resolved at execution)");
                Check.Equal("x", r.Steps[0].LoadFields[0].Name, "load alias");
                Check.Equal(SearchPipelineStepTypeEnum.GroupBy, r.Steps[1].Type, "groupby");
                Check.Equal("@a", r.Steps[1].GroupProperties[0], "group property stays raw");
                Check.Equal(2, r.Steps[1].Reducers.Count, "reducers");
                Check.Equal("n", r.Steps[1].Reducers[0].Alias, "explicit alias");
                Check.Equal("__generated_aliassumprice", r.Steps[1].Reducers[1].Alias, "generated alias");
                Check.True(r.Steps[1].Reducers[1].AliasGenerated, "generated flag");
                Check.Equal(SearchPipelineStepTypeEnum.Apply, r.Steps[2].Type, "apply");
                Check.Equal("upper(@a)", r.Steps[2].Expression, "apply expression");
                Check.Equal("u", r.Steps[2].Alias, "apply alias");
                Check.Equal(SearchPipelineStepTypeEnum.Filter, r.Steps[3].Type, "filter");
                SearchPipelineStep arrange = r.Steps[4];
                Check.Equal(SearchPipelineStepTypeEnum.Arrange, arrange.Type, "arrange");
                Check.Equal(2, arrange.SortKeys.Count, "sort keys");
                Check.False(arrange.SortKeys[0].Ascending, "n DESC");
                Check.True(arrange.SortKeys[1].Ascending, "u ASC by default");
                Check.Equal<long?>(5L, arrange.SortMax, "MAX");
                Check.True(arrange.IsLimited, "LIMIT joins the arrange step");
                Check.Equal(10L, arrange.Limit, "limit");
                Check.Equal(50L, r.Cursor!.Count, "cursor count");
                Check.Equal(1000L, r.Cursor.MaxIdleMs, "cursor idle");
                Check.Equal(3, r.Options.Dialect, "dialect");
                Check.True(SearchKit.Request<SearchAggregateRequest>("FT.AGGREGATE", "idx", "*", "LOAD", "*").Steps[0].LoadAll, "LOAD *");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-07", "FT.AGGREGATE argument errors", () =>
            {
                SearchKit.Deferred("SEARCH_PARSE_ARGS SUMMARIZE is not supported on FT.AGGREGATE", "FT.AGGREGATE", "idx", "*", "SUMMARIZE");
                SearchKit.Deferred("SEARCH_PARSE_ARGS RETURN is not supported on FT.AGGREGATE", "FT.AGGREGATE", "idx", "*", "RETURN", "1", "a");
                SearchKit.Deferred("SEARCH_ARG_UNRECOGNIZED Unknown argument `FOO` at position 3 for <main>", "FT.AGGREGATE", "idx", "*", "FOO");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for APPLY/FILTER: Expected an argument, but none provided", "FT.AGGREGATE", "idx", "*", "LOAD", "*", "FILTER");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for GROUPBY: Unknown property `a`. Did you mean `@a`?", "FT.AGGREGATE", "idx", "*", "GROUPBY", "1", "a");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for GROUPBY: Expected an argument, but none provided", "FT.AGGREGATE", "idx", "*", "GROUPBY", "2", "@a");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for REDUCE: SUCCESS", "FT.AGGREGATE", "idx", "*", "GROUPBY", "1", "@a", "REDUCE");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for COUNT: Could not convert argument to expected type", "FT.AGGREGATE", "idx", "*", "GROUPBY", "1", "@a", "REDUCE", "COUNT", "x");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for AS: Expected an argument, but none provided", "FT.AGGREGATE", "idx", "*", "GROUPBY", "1", "@a", "REDUCE", "COUNT", "0", "AS");
                SearchKit.Deferred("SEARCH_PARSE_ARGS MISSING ASC or DESC after sort field (x)", "FT.AGGREGATE", "idx", "*", "SORTBY", "1", "x");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for SORTBY: Expected an argument, but none provided", "FT.AGGREGATE", "idx", "*", "SORTBY", "2", "@a");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for MAX: Could not convert argument to expected type", "FT.AGGREGATE", "idx", "*", "SORTBY", "1", "@a", "MAX", "x");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for MAX: Could not convert argument to expected type", "FT.AGGREGATE", "idx", "*", "SORTBY", "1", "@a", "MAX");
                SearchKit.Deferred("SEARCH_LIMIT_OVER Cannot sort by more than 8 fields", "FT.AGGREGATE", "idx", "*", "SORTBY", "9", "@a", "@b", "@c", "@d", "@e", "@f", "@g", "@h", "@i");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Multiple SORTBY steps are not allowed. Sort multiple fields in a single step", "FT.AGGREGATE", "idx", "*", "SORTBY", "1", "@a", "SORTBY", "1", "@b");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for LOAD: Expected number of fields or `*`", "FT.AGGREGATE", "idx", "*", "LOAD", "x");
                SearchKit.Deferred("SEARCH_PARSE_ARGS LOAD path AS name - must be accompanied with NAME", "FT.AGGREGATE", "idx", "*", "LOAD", "2", "@a", "AS");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for APPLY/FILTER: Expected an argument, but none provided", "FT.AGGREGATE", "idx", "*", "APPLY");
                SearchKit.Deferred("SEARCH_PARSE_ARGS AS needs argument", "FT.AGGREGATE", "idx", "*", "APPLY", "@a", "AS");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for COUNT: Value is outside acceptable bounds", "FT.AGGREGATE", "idx", "*", "WITHCURSOR", "COUNT", "0");
                SearchKit.Deferred("SEARCH_PARSE_ARGS Bad arguments for MAXIDLE: Could not convert argument to expected type", "FT.AGGREGATE", "idx", "*", "WITHCURSOR", "MAXIDLE", "x");
                SearchKit.Deferred("SEARCH_LIMIT_OVER LIMIT exceeds maximum of 2147483648", "FT.AGGREGATE", "idx", "*", "LIMIT", "0", "2147483649");
                SearchKit.Clean("FT.AGGREGATE", "idx", "*", "LIMIT", "0", "2147483648");
                SearchKit.Clean("FT.AGGREGATE", "idx", "*", "GROUPBY", "0", "REDUCE", "COUNT", "0");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-08", "FT.EXPLAIN, FT.EXPLAINCLI, FT.PROFILE, and FT.HYBRID", () =>
            {
                SearchExplainRequest e = SearchKit.Request<SearchExplainRequest>("FT.EXPLAIN", "idx", "@t:hello", "DIALECT", "2");
                Check.Equal("idx", e.IndexName, "explain index");
                Check.Equal("@t:hello", e.Query, "explain query");
                Check.Equal(2, e.Options.Dialect, "explain dialect");
                Check.False(e.Cli, "explain is not cli");
                Check.True(SearchKit.Request<SearchExplainRequest>("FT.EXPLAINCLI", "idx", "q").Cli, "explaincli");
                SearchKit.Deferred("SEARCH_ARG_UNRECOGNIZED Unknown argument `FOO` at position 3 for <main>", "FT.EXPLAINCLI", "idx", "q", "FOO");
                SearchKit.Deferred("SEARCH_PARSE_ARGS DIALECT requires a non negative integer >=1 and <= 4", "FT.EXPLAIN", "idx", "q", "DIALECT", "9");

                SearchProfileRequest p = SearchKit.Request<SearchProfileRequest>("FT.PROFILE", "idx", "search", "LIMITED", "QUERY", "hello", "WITHSCORES", "LIMIT", "0", "5");
                Check.Equal<string?>(null, p.ArgumentError, "profile parses");
                Check.True(p.Limited, "LIMITED");
                SearchQueryRequest inner = (SearchQueryRequest)p.Query!;
                Check.Equal("hello", inner.Query, "inner query");
                Check.Equal("idx", inner.IndexName, "inner index");
                Check.True(inner.WithScores, "inner flags");
                SearchProfileRequest pa = SearchKit.Request<SearchProfileRequest>("FT.PROFILE", "idx", "AGGREGATE", "QUERY", "*", "GROUPBY", "1", "@a");
                Check.False(pa.Limited, "not limited");
                Check.True(pa.Query is SearchAggregateRequest, "inner aggregate");
                Check.Equal(1, pa.Query!.Steps.Count, "inner pipeline");
                SearchProfileRequest ph = SearchKit.Request<SearchProfileRequest>("FT.PROFILE", "idx", "HYBRID", "QUERY", "SEARCH", "q", "VSIM", "@v", "$b");
                Check.Equal(5, ph.Hybrid!.Arguments.Count, "hybrid clauses");
                SearchKit.Error("FT.PROFILE does not support cursor", "FT.PROFILE", "idx", "AGGREGATE", "QUERY", "*", "WITHCURSOR");
                SearchKit.Error("FT.PROFILE does not support cursor", "FT.PROFILE", "nosuchindex", "FOO", "withcursor", "x");
                SearchKit.Deferred("No `SEARCH`, `AGGREGATE`, or `HYBRID` provided", "FT.PROFILE", "idx", "FOO", "QUERY", "q");
                SearchKit.Deferred("The QUERY keyword is expected", "FT.PROFILE", "idx", "SEARCH", "LIMITED", "q", "x");
                SearchKit.Deferred("The QUERY keyword is expected", "FT.PROFILE", "idx", "SEARCH", "QUERIES", "q");
                SearchKit.Deferred("SEARCH_ARG_UNRECOGNIZED Unknown argument `FOO` at position 3 for <main>", "FT.PROFILE", "idx", "SEARCH", "QUERY", "q", "FOO");

                SearchHybridRequest h = SearchKit.Request<SearchHybridRequest>("FT.HYBRID", "idx", "SEARCH", "q", "VSIM", "@v", "$b");
                Check.Equal("idx", h.IndexName, "hybrid index");
                Check.Equal(5, h.Arguments.Count, "hybrid raw clauses");
                Check.Equal("SEARCH", Encoding.UTF8.GetString(h.Arguments[0]), "first clause");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-09", "FT.CURSOR READ, DEL, and GC", () =>
            {
                SearchCursorRequest read = SearchKit.Request<SearchCursorRequest>("FT.CURSOR", "read", "idx", "123");
                Check.Equal("idx", read.IndexName, "index is argument 2");
                Check.Equal(123L, read.CursorId, "cursor id");
                Check.Equal<long?>(null, read.Count, "no count");
                Check.Equal<long?>(5L, SearchKit.Request<SearchCursorRequest>("FT.CURSOR", "READ", "idx", "1", "count", "5").Count, "COUNT");
                SearchKit.Clean("FT.CURSOR", "READ", "idx", "1", "COUNT");
                SearchKit.Deferred("Bad cursor ID", "FT.CURSOR", "READ", "idx", "abc");
                SearchKit.Deferred("Unknown argument `FOO`", "FT.CURSOR", "READ", "idx", "1", "FOO", "5");
                SearchKit.Deferred("Bad value for COUNT: `x`", "FT.CURSOR", "READ", "idx", "1", "COUNT", "x");
                Check.Equal(7L, SearchKit.Request<SearchCursorRequest>("FT.CURSOR", "DEL", "idx", "7").CursorId, "DEL id");
                SearchKit.Deferred("Bad cursor ID", "FT.CURSOR", "DEL", "idx", "1.5");
                Check.Equal("idx", SearchKit.Request<SearchIndexNameRequest>("FT.CURSOR", "GC", "idx", "0").IndexName, "GC index");
                Check.Equal("FT.CURSOR|READ", SearchKit.Parse("FT.CURSOR", "READ", "idx", "1").Name, "subcommand spec");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-10", "Index management: FT.DROPINDEX, FT._LIST, FT.ALTER, FT.INFO", () =>
            {
                Check.False(SearchKit.Request<SearchDropIndexRequest>("FT.DROPINDEX", "idx").DeleteDocuments, "keep documents");
                Check.True(SearchKit.Request<SearchDropIndexRequest>("FT.DROPINDEX", "idx", "dd").DeleteDocuments, "DD");
                SearchKit.Clean("FT.DROPINDEX", "idx", "_FORCEKEEPDOCS");
                SearchKit.Deferred("SEARCH_ARG_UNRECOGNIZED Unknown argument", "FT.DROPINDEX", "idx", "FOO");
                Check.False(SearchKit.Request<SearchListRequest>("FT._LIST").WithClusterState, "_LIST");
                Check.True(SearchKit.Request<SearchListRequest>("FT._LIST", "withclusterstate").WithClusterState, "WITHCLUSTERSTATE");
                SearchKit.Error("SEARCH_ARG_UNRECOGNIZED Unknown argument", "FT._LIST", "x");
                SearchAlterRequest alter = SearchKit.Request<SearchAlterRequest>("FT.ALTER", "idx", "SKIPINITIALSCAN", "SCHEMA", "ADD", "f", "TEXT");
                Check.Equal<string?>(null, alter.ArgumentError, "alter parses");
                Check.True(alter.SkipInitialScan, "SKIPINITIALSCAN");
                Check.Equal(7, alter.Arguments!.Count, "arguments kept for SearchSchemaParser.ParseAlter");
                SearchKit.Clean("FT.ALTER", "idx", "SCHEMA", "ADD", "f", "TEXT");
                SearchKit.Deferred("ALTER must be followed by SCHEMA", "FT.ALTER", "idx", "FOO", "SCHEMA", "ADD", "f");
                SearchKit.Deferred("Unknown action passed to ALTER SCHEMA", "FT.ALTER", "idx", "SCHEMA", "DROP", "f", "g");
                Check.Equal("idx", SearchKit.Request<SearchIndexNameRequest>("FT.INFO", "idx").IndexName, "INFO");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-11", "Aliases, tag values, dictionaries, and synonyms", () =>
            {
                SearchAliasRequest add = SearchKit.Request<SearchAliasRequest>("FT.ALIASADD", "al", "idx");
                Check.Equal("al", add.Alias, "alias");
                Check.Equal("idx", add.IndexName, "target");
                Check.Equal("idx", SearchKit.Request<SearchAliasRequest>("FT.ALIASUPDATE", "al", "idx").IndexName, "update target");
                Check.Equal("al", SearchKit.Request<SearchAliasRequest>("FT.ALIASDEL", "al").Alias, "del");
                Check.Equal("idx", SearchKit.Request<SearchIndexNameRequest>("FT.ALIASLIST", "idx").IndexName, "list");
                Check.Equal("tags", SearchKit.Request<SearchTagValuesRequest>("FT.TAGVALS", "idx", "tags").FieldName, "tag field");
                SearchDictionaryRequest dict = SearchKit.Request<SearchDictionaryRequest>("FT.DICTADD", "d", "a", "b");
                Check.Equal("d", dict.Dictionary, "dictionary");
                Check.Equal(2, dict.Terms.Count, "terms");
                Check.Equal(1, SearchKit.Request<SearchDictionaryRequest>("FT.DICTDEL", "d", "a").Terms.Count, "del terms");
                Check.Equal("d", SearchKit.Request<SearchDictionaryRequest>("FT.DICTDUMP", "d").Dictionary, "dump");
                SearchSynonymUpdateRequest syn = SearchKit.Request<SearchSynonymUpdateRequest>("FT.SYNUPDATE", "idx", "g1", "skipinitialscan", "a", "b");
                Check.True(syn.SkipInitialScan, "SKIPINITIALSCAN");
                Check.Equal("g1", syn.GroupId, "group");
                Check.Equal(2, syn.Terms.Count, "terms");
                SearchSynonymUpdateRequest late = SearchKit.Request<SearchSynonymUpdateRequest>("FT.SYNUPDATE", "idx", "g1", "a", "SKIPINITIALSCAN");
                Check.False(late.SkipInitialScan, "only at argument 3");
                Check.Equal(2, late.Terms.Count, "a later SKIPINITIALSCAN is a term");
                Check.Equal("idx", SearchKit.Request<SearchIndexNameRequest>("FT.SYNDUMP", "idx").IndexName, "syndump");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-12", "FT.SPELLCHECK options and errors", () =>
            {
                SearchSpellCheckRequest r = SearchKit.Request<SearchSpellCheckRequest>("FT.SPELLCHECK", "idx", "helo wrld", "DISTANCE", "2",
                    "TERMS", "INCLUDE", "d1", "TERMS", "exclude", "d2", "FULLSCOREINFO", "DIALECT", "2", "PARAMS", "2", "a", "b");
                Check.Equal<string?>(null, r.ArgumentError, "no argument error");
                Check.Equal<string?>(null, r.OptionError, "no option error");
                Check.Equal("helo wrld", r.Query, "query");
                Check.Equal(2, r.Distance, "distance");
                Check.Equal("d1", r.IncludeDictionaries[0], "include");
                Check.Equal("d2", r.ExcludeDictionaries[0], "exclude");
                Check.True(r.FullScoreInfo, "FULLSCOREINFO");
                Check.Equal(2, r.Options.Dialect, "dialect");
                Check.Equal(1, r.Options.Parameters.Count, "params");
                Check.Equal(1, SearchKit.Request<SearchSpellCheckRequest>("FT.SPELLCHECK", "idx", "q").Distance, "default distance");
                SearchKit.Deferred("SEARCH_PARSE_ARGS DIALECT requires a non negative integer >=1 and <= 4", "FT.SPELLCHECK", "idx", "q", "DIALECT", "9");
                Check.Equal("DISTANCE arg is given but no DISTANCE comes after", SearchKit.Request<SearchSpellCheckRequest>("FT.SPELLCHECK", "idx", "q", "DISTANCE").OptionError, "distance missing");
                Check.Equal("bad distance given, distance must be a natural number between 1 to 4", SearchKit.Request<SearchSpellCheckRequest>("FT.SPELLCHECK", "idx", "q", "DISTANCE", "5").OptionError, "distance 5");
                Check.Equal("bad distance given, distance must be a natural number between 1 to 4", SearchKit.Request<SearchSpellCheckRequest>("FT.SPELLCHECK", "idx", "q", "DISTANCE", "1.0").OptionError, "distance 1.0");
                Check.Equal("TERM arg is given but no TERM params comes after", SearchKit.Request<SearchSpellCheckRequest>("FT.SPELLCHECK", "idx", "q", "TERMS", "INCLUDE").OptionError, "terms missing");
                Check.Equal("bad format, exclude/include operation was not given", SearchKit.Request<SearchSpellCheckRequest>("FT.SPELLCHECK", "idx", "q", "TERMS", "FOO", "d").OptionError, "terms op");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-13", "FT.CONFIG GET, SET, and HELP", () =>
            {
                SearchConfigRequest get = SearchKit.Request<SearchConfigRequest>("FT.CONFIG", "get", "*");
                Check.Equal(SearchConfigActionEnum.Get, get.Action, "GET");
                Check.Equal("*", get.Option, "option");
                DataTypeCommand set = SearchKit.Parse("FT.CONFIG", "SET", "TIMEOUT", "100", "extra");
                Check.True(set.Spec.IsWrite, "SET writes");
                SearchConfigRequest setRequest = (SearchConfigRequest)set.Request;
                Check.Equal(SearchConfigActionEnum.Set, setRequest.Action, "SET");
                Check.Equal(2, setRequest.Values.Count, "values");
                Check.Equal(SearchConfigActionEnum.Help, SearchKit.Request<SearchConfigRequest>("FT.CONFIG", "HELP", "TIMEOUT").Action, "HELP");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-14", "FT.SUGADD, FT.SUGGET, FT.SUGDEL, and FT.SUGLEN", () =>
            {
                SearchSuggestionAddRequest add = SearchKit.Request<SearchSuggestionAddRequest>("FT.SUGADD", "k", "hello", "1.5", "incr", "PAYLOAD", "p");
                Check.Equal("k", add.Key, "key");
                Check.Equal("hello", Encoding.UTF8.GetString(add.Text), "text");
                Check.Equal(1.5, add.Score, "score");
                Check.True(add.Increment, "INCR");
                Check.Equal("p", Encoding.UTF8.GetString(add.Payload!), "payload");
                Check.Equal<string?>(null, add.ScoreError, "score ok");
                Check.Equal("ERR invalid score", SearchKit.Request<SearchSuggestionAddRequest>("FT.SUGADD", "k", "s", "abc").ScoreError, "score error is deferred past WRONGTYPE");
                SearchKit.Error("Invalid payload: Expected an argument, but none provided", "FT.SUGADD", "k", "s", "1", "PAYLOAD");
                SearchKit.Error("Unknown argument `FOO`", "FT.SUGADD", "k", "s", "1", "FOO");
                SearchSuggestionGetRequest get = SearchKit.Request<SearchSuggestionGetRequest>("FT.SUGGET", "k", "he", "FUZZY", "MAX", "3", "WITHSCORES", "WITHPAYLOADS", "TRIM", "OPTIMIZE");
                Check.True(get.Fuzzy && get.WithScores && get.WithPayloads && get.Trim && get.Optimize, "flags");
                Check.Equal(3L, get.Max, "MAX");
                Check.Equal(5L, SearchKit.Request<SearchSuggestionGetRequest>("FT.SUGGET", "k", "he").Max, "default MAX");
                Check.Equal(2L, SearchKit.Request<SearchSuggestionGetRequest>("FT.SUGGET", "k", "he", "MAX", "2.7").Max, "MAX coalesces a double");
                SearchKit.Error("SEARCH_PARSE_ARGS MAX: Value is outside acceptable bounds", "FT.SUGGET", "k", "he", "MAX", "0");
                SearchKit.Error("SEARCH_PARSE_ARGS MAX: Could not convert argument to expected type", "FT.SUGGET", "k", "he", "MAX", "x");
                SearchKit.Error("SEARCH_PARSE_ARGS MAX: Expected an argument, but none provided", "FT.SUGGET", "k", "he", "MAX");
                SearchKit.Error("SEARCH_PARSE_ARGS Unrecognized argument: BOGUS", "FT.SUGGET", "k", "he", "BOGUS");
                SearchKit.Error("Invalid query length", "FT.SUGGET", "k", new string('a', 401));
                Check.Equal(400, SearchKit.Request<SearchSuggestionGetRequest>("FT.SUGGET", "k", new string('a', 400)).Prefix.Length, "400 bytes is accepted");
                SearchSuggestionDeleteRequest del = SearchKit.Request<SearchSuggestionDeleteRequest>("FT.SUGDEL", "k", "hello");
                Check.Equal("hello", Encoding.UTF8.GetString(del.Text), "del text");
                Check.Equal("k", SearchKit.Request<KeyRequest>("FT.SUGLEN", "k").Key, "len key");
            }));

            cases.Add(SearchKit.Fixed("T-SRCH-15", "Every data type engine is an ISearchEngine (IDataTypeEngine composes it)", () =>
            {
                Check.True(typeof(ISearchEngine).IsAssignableFrom(typeof(IDataTypeEngine)), "IDataTypeEngine extends ISearchEngine");
                Check.True(typeof(ISearchEngine).IsAssignableFrom(typeof(PepperX.Core.Memory.MemoryDataTypeEngine)), "Memory engine");
                Check.True(typeof(ISearchEngine).IsAssignableFrom(typeof(PepperX.Core.Database.Postgresql.PostgresqlDataTypeEngine)), "Durable engine");
            }));

            cases.Add(new TestCaseDescriptor(SearchKit.Suite, "T-SRCH-16", "T-SRCH-16: Every ISearchEngine operation executes through its command", async ct =>
            {
                using (PepperX.Core.Memory.MemoryDataTypeEngine engine = new PepperX.Core.Memory.MemoryDataTypeEngine(TestTarget.NewStore(), null, true))
                {
                    await FtsEngineCases.EveryOperationAsync(new FtsEnv(engine, engine, false), ct).ConfigureAwait(false);
                }
            }));

            cases.Add(new TestCaseDescriptor(SearchKit.Suite, "T-SRCH-17", "T-SRCH-17: Index-first ordering: a missing index wins over a deferred argument error", async ct =>
            {
                using (PepperX.Core.Memory.MemoryDataTypeEngine engine = new PepperX.Core.Memory.MemoryDataTypeEngine(TestTarget.NewStore(), null, true))
                {
                    FtsEnv env = new FtsEnv(engine, engine, false);
                    await env.OkAsync(ct, "FT.CREATE", "ix", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
                    Check.Equal("-SEARCH_INDEX_NOT_FOUND Index not found: nosuch\r\n", await env.RunAsync(ct, "FT.SEARCH", "nosuch", "hello", "LIMIT", "x", "y").ConfigureAwait(false), "FT.SEARCH missing index first");
                    Check.Equal("-SEARCH_PARSE_ARGS LIMIT needs two numeric arguments\r\n", await env.RunAsync(ct, "FT.SEARCH", "ix", "hello", "LIMIT", "x", "y").ConfigureAwait(false), "then the argument error");
                    Check.Equal("-SEARCH_INDEX_NOT_FOUND Index not found: nosuch\r\n", await env.RunAsync(ct, "FT.AGGREGATE", "nosuch", "*", "LIMIT", "x").ConfigureAwait(false), "FT.AGGREGATE missing index first");
                }
            }));

            cases.Add(new TestCaseDescriptor(SearchKit.Suite, "T-SRCH-18", "T-SRCH-18: FT.CREATE and FT.ALTER schemas reach the engine (SearchSchemaParser)", async ct =>
            {
                using (PepperX.Core.Memory.MemoryDataTypeEngine engine = new PepperX.Core.Memory.MemoryDataTypeEngine(TestTarget.NewStore(), null, true))
                {
                    FtsEnv env = new FtsEnv(engine, engine, false);
                    await env.OkAsync(ct, "FT.CREATE", "sx", "PREFIX", "1", "s:", "SCHEMA", "t", "TEXT", "NOSTEM", "g", "TAG", "SEPARATOR", ";", "n", "NUMERIC", "SORTABLE").ConfigureAwait(false);
                    await env.OkAsync(ct, "FT.ALTER", "sx", "SCHEMA", "ADD", "loc", "GEO").ConfigureAwait(false);
                    string info = await env.OkAsync(ct, "FT.INFO", "sx").ConfigureAwait(false);
                    foreach (string expected in new string[] { "NOSTEM", "TAG", "SEPARATOR", ";", "NUMERIC", "SORTABLE", "GEO", "loc" })
                    {
                        Check.True(info.Contains("\r\n" + expected + "\r\n", StringComparison.Ordinal) || info.Contains("+" + expected + "\r\n", StringComparison.Ordinal), "FT.INFO shows " + expected);
                    }
                    await env.OkAsync(ct, "HSET", "s:1", "t", "running", "g", "a;b", "n", "4", "loc", "1,1").ConfigureAwait(false);
                    Check.Equal("s:1", await env.FindAsync("sx", "@g:{b} @n:[4 4] @loc:[1 1 10 km]", ct).ConfigureAwait(false), "every attribute indexed");
                    Check.Equal("", await env.FindAsync("sx", "run", ct).ConfigureAwait(false), "NOSTEM applies");
                }
            }));
        }
    }
}
