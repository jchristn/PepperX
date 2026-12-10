namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Reflection;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// T-FTS (query): the query parser and <c>FT.EXPLAIN</c> printer for every dialect, compared with replies captured
    /// once from Redis 8.12.1 (<c>Fixtures/search/explain_vectors.json</c>, index <c>m11e_qx</c>), plus fixed cases.
    /// </summary>
    public static class SearchQuerySuite
    {
        private const string Suite = "SearchQuery";
        private const string FixtureResource = "Fixtures/search/explain_vectors.json";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            AddFixedCases(cases);
            AddFixtureCases(cases);
            return new TestSuiteDescriptor(Suite, "Search query parser and FT.EXPLAIN (T-FTS)", cases);
        }

        #region Index-Definitions

        /// <summary>
        /// The <c>m11e_ix</c> index: <c>t TEXT n NUMERIC g TAG</c>.
        /// </summary>
        /// <returns>Definition.</returns>
        internal static SearchIndexDefinition SmallIndex()
        {
            SearchIndexDefinition ix = new SearchIndexDefinition();
            ix.Name = "m11e_ix";
            ix.Fields.Add(Field("t", SearchFieldTypeEnum.Text, 0));
            ix.Fields.Add(Field("n", SearchFieldTypeEnum.Numeric, -1));
            ix.Fields.Add(Field("g", SearchFieldTypeEnum.Tag, -1));
            return ix;
        }

        /// <summary>
        /// The <c>m11e_qx</c> index of the captured vectors.
        /// </summary>
        /// <returns>Definition.</returns>
        internal static SearchIndexDefinition QueryIndex()
        {
            SearchIndexDefinition ix = new SearchIndexDefinition();
            ix.Name = "m11e_qx";
            ix.Fields.Add(Field("t", SearchFieldTypeEnum.Text, 0));
            SearchFieldDefinition body = Field("body", SearchFieldTypeEnum.Text, 1);
            body.NoStem = true;
            ix.Fields.Add(body);
            SearchFieldDefinition ph = Field("ph", SearchFieldTypeEnum.Text, 2);
            ph.Phonetic = "dm:en";
            ix.Fields.Add(ph);
            ix.Fields.Add(Field("n", SearchFieldTypeEnum.Numeric, -1));
            ix.Fields.Add(Field("g", SearchFieldTypeEnum.Tag, -1));
            SearchFieldDefinition tc = Field("tc", SearchFieldTypeEnum.Tag, -1);
            tc.CaseSensitive = true;
            ix.Fields.Add(tc);
            ix.Fields.Add(Field("loc", SearchFieldTypeEnum.Geo, -1));
            ix.Fields.Add(Field("shp", SearchFieldTypeEnum.Geometry, -1));
            SearchFieldDefinition v = Field("v", SearchFieldTypeEnum.Vector, -1);
            v.VectorAlgorithm = "FLAT";
            v.VectorType = "FLOAT32";
            v.VectorDimension = 2;
            v.VectorDistanceMetric = "L2";
            ix.Fields.Add(v);
            SearchFieldDefinition miss = Field("miss", SearchFieldTypeEnum.Text, 3);
            miss.IndexMissing = true;
            ix.Fields.Add(miss);
            SearchFieldDefinition e = Field("e", SearchFieldTypeEnum.Tag, -1);
            e.IndexEmpty = true;
            ix.Fields.Add(e);
            SearchFieldDefinition w = Field("w", SearchFieldTypeEnum.Text, 4);
            w.Weight = 2;
            ix.Fields.Add(w);
            return ix;
        }

        private static SearchFieldDefinition Field(string name, SearchFieldTypeEnum type, int textId)
        {
            SearchFieldDefinition f = new SearchFieldDefinition();
            f.Name = name;
            f.Path = name;
            f.Type = type;
            f.TextFieldId = textId;
            return f;
        }

        #endregion

        #region Fixed-Cases

        private static void AddFixedCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-FTS-Q01", "Terms expand with the English stemmer as Redis prints them", () =>
            {
                SearchIndexDefinition ix = SmallIndex();
                Check.Equal("UNION {\n  hello\n  +hello(expanded)\n}\n", Explain(ix, "hello", 2), "hello");
                Check.Equal("UNION {\n  informer\n  +inform(expanded)\n  inform(expanded)\n}\n", Explain(ix, "informer", 2), "informer");
                Check.Equal("<empty>\n", Explain(ix, "the", 2), "stop word");
                Check.Equal("hello\n", Explain(ix, "hello", 2, o => o.Verbatim = true), "verbatim");
            }));

            cases.Add(Fixed("T-FTS-Q02", "Numeric operators and ranges", () =>
            {
                SearchIndexDefinition ix = SmallIndex();
                Check.Equal("NUMERIC {5.000000 <= @n <= inf}\n", Explain(ix, "@n>=5", 2), ">=");
                Check.Equal("NOT{\n  NUMERIC {5.000000 <= @n <= 5.000000}\n}\n", Explain(ix, "@n!=5", 2), "!=");
                Check.Equal("NOT{\n  NUMERIC {5.000000 <= @n <= 5.000000}\n}\n", Explain(ix, "-@n==5", 2), "-==");
                Check.Equal("NUMERIC {-inf <= @n <= inf}\n", Explain(ix, "@n:[-inf +inf]", 2), "inf range");
            }));

            cases.Add(Fixed("T-FTS-Q03", "Field errors and parameters carry Redis's exact text", () =>
            {
                SearchIndexDefinition ix = SmallIndex();
                Check.Equal("SEARCH_SYNTAX Unknown field at offset 0 near nope", Error(ix, "@nope:foo", 2), "unknown field");
                Check.Equal("@NULL:foo\n", Explain(ix, "@nope:foo", 1), "dialect 1 unknown field");
                Check.Equal("SEARCH_SYNTAX Expected a TEXT field at offset 0 near n", Error(ix, "@n:foo", 2), "wrong type");
                Check.Equal("SEARCH_PARAM_NOT_FOUND Parameter not found `x`", Error(ix, "$x", 2), "missing param");
                Check.Equal("SEARCH_PARSE_ARGS Bad upper range: abc", Error(ix, "@n:[1 $x]", 2, o => o.Parameters["x"] = Encoding.UTF8.GetBytes("abc")), "bad range param");
            }));

            cases.Add(Fixed("T-FTS-Q04", "Dialect 2 builds the mixed query tree Redis builds", () =>
            {
                SearchIndexDefinition ix = SmallIndex();
                string got = Explain(ix, "running dogs @n:[1 (5] hello|world -foo ~bar @g:{a|b c} %fuzy% pre* *suf *inf* w'w?ld'", 2);
                Check.True(got.StartsWith("UNION {\n  INTERSECT {\n", StringComparison.Ordinal), "union of intersections: " + got);
                Check.True(got.Contains("      TAG:@g {\n        a\n        b c\n      }\n"), "tag phrase: " + got);
                Check.True(got.Contains("      INFIX{*inf*}\n      WILDCARD{w?ld}\n      SUFFIX{*suf}\n      PREFIX{pre*}\n      FUZZY{fuzy}\n"), "reversed affixes: " + got);
                Check.True(got.Contains("    NUMERIC {1.000000 <= @n < 5.000000}\n"), "numeric: " + got);
            }));

            cases.Add(Fixed("T-FTS-Q05", "EXPLAINCLI lines end with an empty element", () =>
            {
                SearchIndexDefinition ix = SmallIndex();
                QueryPlan plan = QueryParser.Parse("hello", ix, Options(2));
                List<string> lines = QueryExplainer.ExplainLines(plan, ix);
                Check.Equal(5, lines.Count, "line count");
                Check.Equal("", lines[4], "last line");
            }));

            cases.Add(Fixed("T-FTS-Q06", "Tag values are unescaped and case-folded once the field has a tag index, as Redis prints them", () =>
            {
                // Tags are not tokenized on punctuation: the backslash only tells the query parser that the hyphen,
                // space, or other punctuation belongs to the tag, so the tag looked up is the text without it.
                SearchIndexDefinition ix = SmallIndex();
                SearchFieldDefinition cs = Field("cs", SearchFieldTypeEnum.Tag, -1);
                cs.CaseSensitive = true;
                ix.Fields.Add(cs);
                QueryParseContext indexed = new QueryParseContext();
                indexed.TagIndexExists = _ => true;
                QueryParseContext empty = new QueryParseContext();
                empty.TagIndexExists = _ => false;
                foreach (int dialect in new int[] { 1, 2 })
                {
                    string d = " (dialect " + dialect + ")";
                    Check.Equal("TAG:@g {\n  cold-chain\n}\n", ExplainWith(ix, "@g:{cold\\-chain}", dialect, indexed), "escaped hyphen" + d);
                    Check.Equal("TAG:@g {\n  cold-chain\n}\n", ExplainWith(ix, "@g:{Cold\\-Chain}", dialect, indexed), "case folded" + d);
                    Check.Equal("TAG:@cs {\n  Cold-Chain\n}\n", ExplainWith(ix, "@cs:{Cold\\-Chain}", dialect, indexed), "CASESENSITIVE keeps case" + d);
                    Check.Equal("TAG:@g {\n  dry goods\n}\n", ExplainWith(ix, "@g:{Dry\\ Goods}", dialect, indexed), "escaped space" + d);
                    Check.Equal("TAG:@g {\n  dry goods\n}\n", ExplainWith(ix, "@g:{Dry Goods}", dialect, indexed), "unescaped space" + d);
                    Check.Equal("TAG:@g {\n  a.b@c:d\n  x/y+z\n}\n", ExplainWith(ix, "@g:{a\\.b\\@c\\:d | x\\/y\\+z}", dialect, indexed), "other punctuation" + d);
                    Check.Equal("TAG:@g {\n  a\\b\n}\n", ExplainWith(ix, "@g:{a\\\\b}", dialect, indexed), "escaped backslash" + d);
                    Check.Equal("TAG:@g {\n  PREFIX{cold-ch*}\n}\n", ExplainWith(ix, "@g:{Cold\\-Ch*}", dialect, indexed), "prefix" + d);
                    Check.Equal("TAG:@g {\n  SUFFIX{*-chain}\n}\n", ExplainWith(ix, "@g:{*\\-Chain}", dialect, indexed), "suffix" + d);
                    Check.Equal("TAG:@g {\n  Cold\\-Chain\n}\n", ExplainWith(ix, "@g:{Cold\\-Chain}", dialect, empty), "no tag index yet: as parsed" + d);
                    Check.Equal("TAG:@g {\n  PREFIX{Cold-Ch*}\n}\n", ExplainWith(ix, "@g:{Cold\\-Ch*}", dialect, empty), "no tag index yet: prefix as parsed" + d);
                }
                Check.Equal("TAG:@g {\n  pa-x\n}\n", ExplainWith(ix, "@g:{$p}", 2, indexed, o => o.Parameters["p"] = Encoding.UTF8.GetBytes("Pa\\-x")), "parameter value");
            }));
        }

        #endregion

        #region Fixture-Cases

        private static void AddFixtureCases(List<TestCaseDescriptor> cases)
        {
            List<ExplainVector>? vectors = LoadVectors();
            if (vectors == null)
            {
                cases.Add(new TestCaseDescriptor(Suite, "T-FTS-Q10", "T-FTS-Q10: captured FT.EXPLAIN vectors", _ => Task.CompletedTask,
                    skipReason: "Fixture " + FixtureResource + " not captured yet (reference Redis was unavailable)"));
                return;
            }
            Dictionary<int, List<ExplainVector>> byDialect = new Dictionary<int, List<ExplainVector>>();
            foreach (ExplainVector v in vectors)
            {
                if (!byDialect.ContainsKey(v.Dialect)) byDialect[v.Dialect] = new List<ExplainVector>();
                byDialect[v.Dialect].Add(v);
            }
            List<int> dialects = new List<int>(byDialect.Keys);
            dialects.Sort();
            foreach (int d in dialects)
            {
                List<ExplainVector> list = byDialect[d];
                string id = "T-FTS-Q1" + d.ToString(System.Globalization.CultureInfo.InvariantCulture);
                cases.Add(Fixed(id, list.Count + " captured FT.EXPLAIN replies, DIALECT " + d, () => RunVectors(list)));
            }
        }

        private static void RunVectors(List<ExplainVector> list)
        {
            SearchIndexDefinition ix = QueryIndex();
            QueryParseContext ctx = new QueryParseContext();
            ctx.Synonyms = term => term == "fast" || term == "quick" ? new List<string> { "~grp1" } : null;

            // The vectors were captured from an index without documents, so no tag field has a tag index and Redis
            // printed tag values as parsed, escapes and case included.
            ctx.TagIndexExists = _ => false;
            List<string> failures = new List<string>();
            foreach (ExplainVector v in list)
            {
                string got;
                try
                {
                    SearchQueryOptions o = Options(v.Dialect);
                    ApplyArgs(o, v.Args);
                    QueryPlan plan = QueryParser.Parse(v.Query, ix, o, ctx);
                    got = QueryExplainer.Explain(plan, ix);
                }
                catch (CommandException ex)
                {
                    got = "ERR:" + ex.Message;
                }
                catch (Exception ex)
                {
                    got = "EXC:" + ex.GetType().Name + ": " + ex.Message;
                }
                string want = v.Error != null ? "ERR:" + v.Error : v.Expect ?? "";
                if (got != want)
                {
                    failures.Add("[" + v.Query + "] " + String.Join(" ", v.Args) + "\n  want: " + Escape(want) + "\n  got:  " + Escape(got));
                }
            }
            Check.True(failures.Count == 0, failures.Count + " of " + list.Count + " differ:\n" + String.Join("\n", failures));
        }

        private static string Escape(string s)
        {
            return s.Replace("\n", "\\n");
        }

        private static void ApplyArgs(SearchQueryOptions o, List<string> args)
        {
            for (int i = 0; i < args.Count; i++)
            {
                string a = args[i].ToUpperInvariant();
                if (a == "LANGUAGE")
                {
                    SearchLanguageEnum lang;
                    if (SnowballStemmer.TryParseLanguage(args[++i], out lang)) o.Language = lang;
                }
                else if (a == "VERBATIM") o.Verbatim = true;
                else if (a == "NOSTOPWORDS") o.NoStopWords = true;
                else if (a == "EXPANDER") o.Expander = args[++i];
                else if (a == "INKEYS")
                {
                    int n = Int32.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                    o.InKeys = new List<string>();
                    for (int k = 0; k < n; k++) o.InKeys.Add(args[++i]);
                }
                else if (a == "PARAMS")
                {
                    int n = Int32.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
                    for (int k = 0; k < n; k += 2)
                    {
                        string name = args[++i];
                        o.Parameters[name] = Encoding.UTF8.GetBytes(args[++i]);
                    }
                }
            }
        }

        private static List<ExplainVector>? LoadVectors()
        {
            Assembly assembly = typeof(SearchQuerySuite).Assembly;
            using (Stream? stream = assembly.GetManifestResourceStream(FixtureResource))
            {
                if (stream == null) return null;
                using (JsonDocument doc = JsonDocument.Parse(stream))
                {
                    List<ExplainVector> list = new List<ExplainVector>();
                    foreach (JsonElement e in doc.RootElement.GetProperty("vectors").EnumerateArray())
                    {
                        ExplainVector v = new ExplainVector();
                        v.Query = e.GetProperty("query").GetString() ?? "";
                        v.Dialect = e.GetProperty("dialect").GetInt32();
                        foreach (JsonElement a in e.GetProperty("args").EnumerateArray()) v.Args.Add(a.GetString() ?? "");
                        JsonElement x;
                        if (e.TryGetProperty("error", out x)) v.Error = x.GetString();
                        if (e.TryGetProperty("expect", out x)) v.Expect = x.GetString();
                        list.Add(v);
                    }
                    return list;
                }
            }
        }

        #endregion

        #region Helpers

        private static SearchQueryOptions Options(int dialect)
        {
            SearchQueryOptions o = new SearchQueryOptions();
            o.Dialect = dialect;
            return o;
        }

        private static string Explain(SearchIndexDefinition ix, string query, int dialect, Action<SearchQueryOptions>? configure = null)
        {
            SearchQueryOptions o = Options(dialect);
            configure?.Invoke(o);
            QueryPlan plan = QueryParser.Parse(query, ix, o);
            return QueryExplainer.Explain(plan, ix);
        }

        private static string ExplainWith(SearchIndexDefinition ix, string query, int dialect, QueryParseContext context, Action<SearchQueryOptions>? configure = null)
        {
            SearchQueryOptions o = Options(dialect);
            configure?.Invoke(o);
            QueryPlan plan = QueryParser.Parse(query, ix, o, context);
            return QueryExplainer.Explain(plan, ix);
        }

        private static string Error(SearchIndexDefinition ix, string query, int dialect, Action<SearchQueryOptions>? configure = null)
        {
            try
            {
                string got = Explain(ix, query, dialect, configure);
                return "(no error) " + got;
            }
            catch (CommandException ex)
            {
                return ex.Message;
            }
        }

        private static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        private sealed class ExplainVector
        {
            internal string Query = "";
            internal int Dialect = 1;
            internal List<string> Args = new List<string>();
            internal string? Error = null;
            internal string? Expect = null;
        }

        #endregion
    }
}
