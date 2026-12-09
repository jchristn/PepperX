namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.DataTypes.Search.Index;
    using PepperX.Core.DataTypes.Search.Scoring;
    using Touchstone.Core;

    /// <summary>
    /// T-SSC: the RediSearch scorers (BM25STD, BM25, TFIDF, TFIDF.DOCNORM, DISMAX, DOCSCORE, HAMMING, BM25STD.TANH,
    /// BM25STD.NORM) and their EXPLAINSCORE trees, run on <see cref="MemorySearchIndex"/> with hand-built query trees.
    /// Expected scores and explanation texts were captured from Redis 8.12.1 (FT.SEARCH ... WITHSCORES EXPLAINSCORE)
    /// on the same documents and are embedded here; scores are compared to six significant digits and explanations
    /// exactly.
    /// </summary>
    public static class SearchScoringSuite
    {
        private const string Suite = "SearchScoring";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            AddFormatCases(cases);
            AddStatisticCases(cases);
            AddRedisCapturedCases(cases);
            AddScorerUnitCases(cases);
            AddEvaluatorCases(cases);
            Test.Shared.Suites.Search.SearchTopHitsCases.Add(cases);
            Test.Shared.Suites.Search.SearchHybridFilterCases.Add(cases);
            cases.Add(Test.Shared.Suites.Search.FtsParity.Case(Suite, "T-SSC-90", "FT.SEARCH WITHSCORES EXPLAINSCORE reply through the engine equals Redis 8.12.1 for every scorer (RESP2 and RESP3)", RedisScript.Parse("T-SSC-90",
                "FT.CREATE {p}s PREFIX 1 {p}s: SCORE_FIELD sc PAYLOAD_FIELD pl SCHEMA t TEXT WEIGHT 2 b TEXT n NUMERIC\n" +
                "HSET {p}s:1 t \"hello world\" b foo n 1\n" +
                "HSET {p}s:2 t \"hello hello there running\" n 2 sc 0.5 pl abcd\n" +
                "HSET {p}s:3 t \"world peace and love\" b hello n 3\n" +
                "HSET {p}s:4 t \"something else entirely\" b \"bar baz\" n 4\n" +
                "FT.SEARCH {p}s hello WITHSCORES EXPLAINSCORE NOCONTENT\n" +
                "FT.SEARCH {p}s \"hello|world\" WITHSCORES EXPLAINSCORE NOCONTENT\n" +
                "FT.SEARCH {p}s hello WITHSCORES EXPLAINSCORE NOCONTENT SCORER TFIDF\n" +
                "FT.SEARCH {p}s hello WITHSCORES EXPLAINSCORE NOCONTENT SCORER TFIDF.DOCNORM\n" +
                "FT.SEARCH {p}s hello WITHSCORES EXPLAINSCORE NOCONTENT SCORER BM25\n" +
                "FT.SEARCH {p}s hello WITHSCORES EXPLAINSCORE NOCONTENT SCORER BM25STD.TANH\n" +
                "FT.SEARCH {p}s hello WITHSCORES EXPLAINSCORE NOCONTENT SCORER DISMAX\n" +
                "FT.SEARCH {p}s hello WITHSCORES EXPLAINSCORE NOCONTENT SCORER DOCSCORE\n" +
                "FT.SEARCH {p}s hello WITHSCORES NOCONTENT SCORER HAMMING PAYLOAD abcd\n" +
                "FT.SEARCH {p}s \"@n:[1 3]\" WITHSCORES EXPLAINSCORE NOCONTENT\n")));
            return new TestSuiteDescriptor(Suite, "Search scoring and EXPLAINSCORE (T-SSC)", cases);
        }

        #region Fixtures

        /// <summary>
        /// Index m11eb_s: t TEXT WEIGHT 2, b TEXT, n NUMERIC.
        /// </summary>
        private static MemorySearchIndex SimpleIndex()
        {
            SearchIndexDefinition def = new SearchIndexDefinition();
            def.Name = "m11eb_s";
            def.Prefixes.Add("m11eb:s:");
            def.Fields.Add(Text("t", 0, 0, 2.0));
            def.Fields.Add(Text("b", 1, 1, 1.0));
            def.Fields.Add(Field("n", 2, SearchFieldTypeEnum.Numeric));
            MemorySearchIndex idx = new MemorySearchIndex(def);
            Add(idx, "m11eb:s:1", "t", "hello world", "b", "foo", "n", "1");
            Add(idx, "m11eb:s:2", "t", "hello hello there running", "n", "2");
            Add(idx, "m11eb:s:3", "t", "world peace and love", "b", "hello", "n", "3");
            Add(idx, "m11eb:s:4", "t", "something else entirely", "b", "bar baz", "n", "4");
            return idx;
        }

        private static SearchFieldDefinition Text(string name, int index, int textId, double weight)
        {
            SearchFieldDefinition f = Field(name, index, SearchFieldTypeEnum.Text);
            f.TextFieldId = textId;
            f.Weight = weight;
            return f;
        }

        private static SearchFieldDefinition Field(string name, int index, SearchFieldTypeEnum type)
        {
            SearchFieldDefinition f = new SearchFieldDefinition();
            f.Name = name;
            f.Path = name;
            f.Index = index;
            f.Type = type;
            return f;
        }

        private static void Add(MemorySearchIndex idx, string key, params string[] fv)
        {
            HashSearchDocument doc = new HashSearchDocument(key);
            for (int i = 0; i + 1 < fv.Length; i += 2) doc.Set(fv[i], fv[i + 1]);
            string? error;
            long id = idx.Upsert(doc, out error);
            if (id == 0) throw new InvalidOperationException("indexing " + key + " failed: " + error);
        }

        private static QueryNode Tok(string term)
        {
            QueryNode n = new QueryNode(QueryNodeTypeEnum.Token);
            n.Term = term;
            return n;
        }

        private static QueryNode Node(QueryNodeTypeEnum type, params QueryNode[] children)
        {
            QueryNode n = new QueryNode(type);
            n.Children.AddRange(children);
            return n;
        }

        private static List<MemorySearchHit> Run(MemorySearchIndex idx, QueryNode root, string scorer, byte[]? payload = null)
        {
            MemorySearchRequest req = new MemorySearchRequest();
            req.Scorer = scorer;
            req.ExplainScore = true;
            req.Payload = payload;
            QueryNode expanded = SearchQueryExpander.Expand(root, idx.Definition, null);
            return idx.Search(expanded, req);
        }

        private static void ExpectHit(MemorySearchHit hit, string key, string score, string explain, string label)
        {
            Check.Equal(key, hit.Document.Key, label + " key");
            double expected = Double.Parse(score, CultureInfo.InvariantCulture);
            Check.True(SixDigits(expected, hit.Score), label + " score " + RedisDouble.Format(hit.Score) + " vs " + score);
            Check.Equal(explain, hit.Explanation!.ToString(), label + " explain");
        }

        private static bool SixDigits(double expected, double actual)
        {
            if (expected == actual) return true;
            return Math.Abs(expected - actual) <= 5e-7 * Math.Max(Math.Abs(expected), 1e-300);
        }

        private static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        #endregion

        #region Format

        private static void AddFormatCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-SSC-01", "%.2f rounds the exact binary value half to even, as glibc does", () =>
            {
                Check.Equal("0.36", SearchFormat.Fixed(0.35667494393873245, 2), "0.3567");
                Check.Equal("0.12", SearchFormat.Fixed(0.125, 2), "0.125 is exact, ties to even");
                Check.Equal("0.38", SearchFormat.Fixed(0.375, 2), "0.375 exact, ties to even");
                Check.Equal("0.14", SearchFormat.Fixed(0.135, 2), "0.135 is above the tie in binary");
                Check.Equal("2.67", SearchFormat.Fixed(2.675, 2), "2.675 is below the tie in binary... rounds per exact value");
                Check.Equal("1.00", SearchFormat.Fixed(0.999, 2), "carry");
                Check.Equal("-0.50", SearchFormat.Fixed(-0.5, 2), "negative");
                Check.Equal("-0.00", SearchFormat.Fixed(-0.001, 2), "negative zero keeps its sign");
                Check.Equal("6.50", SearchFormat.Fixed(6.5, 2), "6.50");
                Check.Equal("100", SearchFormat.Fixed(99.5, 0), "99.5 ties to even");
                Check.Equal("inf", SearchFormat.Fixed(Double.PositiveInfinity, 2), "inf");
            }));
            cases.Add(Fixed("T-SSC-02", "%g formats as glibc does", () =>
            {
                Check.Equal("0.1", SearchFormat.General(0.1), "0.1");
                Check.Equal("100000", SearchFormat.General(100000), "1e5");
                Check.Equal("1e+06", SearchFormat.General(1000000), "1e6");
                Check.Equal("0.0001", SearchFormat.General(0.0001), "1e-4");
                Check.Equal("1e-05", SearchFormat.General(0.00001), "1e-5");
                Check.Equal("3.14159", SearchFormat.General(Math.PI), "pi");
                Check.Equal("-2.5", SearchFormat.General(-2.5), "-2.5");
                Check.Equal("1.23457e+08", SearchFormat.General(123456789), "123456789");
                Check.Equal("0", SearchFormat.General(0), "0");
                Check.Equal("1.5e+300", SearchFormat.General(1.5e300), "1.5e300");
                Check.Equal("1.00e+03", SearchFormat.Exponential(999.999, 2), "%.2e carry");
            }));
        }

        #endregion

        #region Statistics

        private static void AddStatisticCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-SSC-03", "Document lengths, frequencies, and IDFs match Redis (weighted fields, stop words, stems)", () =>
            {
                MemorySearchIndex idx = SimpleIndex();
                Check.Equal(4, idx.DocumentCount, "documents");
                Check.Equal(5, idx.GetDocument("m11eb:s:1")!.DocLength, "doc 1 length (2*2 + 1)");
                Check.Equal(6, idx.GetDocument("m11eb:s:2")!.DocLength, "doc 2 length (stop word 'there' not counted)");
                Check.Equal(7, idx.GetDocument("m11eb:s:3")!.DocLength, "doc 3 length");
                Check.Equal(8, idx.GetDocument("m11eb:s:4")!.DocLength, "doc 4 length");
                Check.Equal("6.50", SearchFormat.Fixed(idx.AverageDocLength, 2), "average length");
                Check.Equal(3, idx.DocumentFrequency("hello"), "df hello");
                Check.Equal(2, idx.DocumentFrequency("world"), "df world");
                Check.Equal(1, idx.DocumentFrequency("+run"), "stem of running");
                Check.Equal(0, idx.DocumentFrequency("+hello"), "no stem when the stem equals the word");
                Check.Equal(0, idx.DocumentFrequency("there"), "stop word not indexed");
                Check.Equal(4, idx.GetDocument("m11eb:s:2")!.MaxTermFrequency, "max term frequency");
            }));
            cases.Add(Fixed("T-SSC-04", "Positions continue across fields; stop words take no position", () =>
            {
                MemorySearchIndex idx = SimpleIndex();
                MemorySearchRequest req = new MemorySearchRequest();
                SortedDictionary<long, SearchIndexResult> world = idx.Evaluate(Tok("world"), req);
                SortedDictionary<long, SearchIndexResult> hello = idx.Evaluate(Tok("hello"), req);
                Check.Equal("1", String.Join(",", world[3].Offsets!), "world at 1 in doc 3");
                Check.Equal("4", String.Join(",", hello[3].Offsets!), "hello at 4 in doc 3 (b after t's 3 tokens)");
                Check.Equal("1,2", String.Join(",", hello[2].Offsets!), "hello hello");
                Check.Equal(4, hello[2].Frequency, "weight 2 per occurrence");
                Check.Equal(1, hello[3].Frequency, "weight 1 in b");
            }));
        }

        #endregion

        #region Redis-Captured

        private static void AddRedisCapturedCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-SSC-10", "BM25STD single term: scores, order, and explanation as Redis 8.12.1", () =>
            {
                List<MemorySearchHit> hits = Run(SimpleIndex(), Tok("hello"), "BM25STD");
                Check.Equal(3, hits.Count, "count");
                ExpectHit(hits[0], "m11eb:s:2", "0.6117483375359472",
                    "[Final BM25 : words BM25 0.61 * document score 1.00, [hello: (0.61 = Weight 1.00 * IDF 0.36 * (F 4.00 * (k1 1.2 + 1)) / (F 4.00 + k1 1.2 * (1 - b 0.75 + b 0.75 * Doc Len 6 / Average Doc Len 6.50)))]]", "doc 2");
                ExpectHit(hits[1], "m11eb:s:1", "0.5244680454151788",
                    "[Final BM25 : words BM25 0.52 * document score 1.00, [hello: (0.52 = Weight 1.00 * IDF 0.36 * (F 2.00 * (k1 1.2 + 1)) / (F 2.00 + k1 1.2 * (1 - b 0.75 + b 0.75 * Doc Len 5 / Average Doc Len 6.50)))]]", "doc 1");
                ExpectHit(hits[2], "m11eb:s:3", "0.3457933352890371",
                    "[Final BM25 : words BM25 0.35 * document score 1.00, [hello: (0.35 = Weight 1.00 * IDF 0.36 * (F 1.00 * (k1 1.2 + 1)) / (F 1.00 + k1 1.2 * (1 - b 0.75 + b 0.75 * Doc Len 7 / Average Doc Len 6.50)))]]", "doc 3");
            }));
            cases.Add(Fixed("T-SSC-11", "BM25STD intersection: children sorted by estimated size (world before hello)", () =>
            {
                List<MemorySearchHit> hits = Run(SimpleIndex(), Node(QueryNodeTypeEnum.Phrase, Tok("hello"), Tok("world")), "BM25STD");
                Check.Equal(2, hits.Count, "count");
                ExpectHit(hits[0], "m11eb:s:1", "1.54369732728972",
                    "[Final BM25 : words BM25 1.54 * document score 1.00, [[(Weight 1.00 * children BM25 1.54), [world: (1.02 = Weight 1.00 * IDF 0.69 * (F 2.00 * (k1 1.2 + 1)) / (F 2.00 + k1 1.2 * (1 - b 0.75 + b 0.75 * Doc Len 5 / Average Doc Len 6.50))), hello: (0.52 = Weight 1.00 * IDF 0.36 * (F 2.00 * (k1 1.2 + 1)) / (F 2.00 + k1 1.2 * (1 - b 0.75 + b 0.75 * Doc Len 5 / Average Doc Len 6.50)))]]]]", "doc 1");
                ExpectHit(hits[1], "m11eb:s:3", "1.2786878994237005",
                    "[Final BM25 : words BM25 1.28 * document score 1.00, [[(Weight 1.00 * children BM25 1.28), [world: (0.93 = Weight 1.00 * IDF 0.69 * (F 2.00 * (k1 1.2 + 1)) / (F 2.00 + k1 1.2 * (1 - b 0.75 + b 0.75 * Doc Len 7 / Average Doc Len 6.50))), hello: (0.35 = Weight 1.00 * IDF 0.36 * (F 1.00 * (k1 1.2 + 1)) / (F 1.00 + k1 1.2 * (1 - b 0.75 + b 0.75 * Doc Len 7 / Average Doc Len 6.50)))]]]]", "doc 3");
            }));
            cases.Add(Fixed("T-SSC-12", "TFIDF union: max-frequency norm and slop from position distance", () =>
            {
                List<MemorySearchHit> hits = Run(SimpleIndex(), Node(QueryNodeTypeEnum.Union, Tok("hello"), Tok("world")), "TFIDF");
                Check.Equal(3, hits.Count, "count");
                ExpectHit(hits[0], "m11eb:s:1", "2",
                    "[Final TFIDF : words TFIDF 4.00 * document score 1.00 / norm 2 / slop 1, [[(Weight 1.00 * total children TFIDF 4.00), [(TFIDF 2.00 = Weight 1.00 * TF 2 * IDF 1.00), (TFIDF 2.00 = Weight 1.00 * TF 2 * IDF 1.00)]]]]", "doc 1");
                ExpectHit(hits[1], "m11eb:s:2", "1",
                    "[Final TFIDF : words TFIDF 4.00 * document score 1.00 / norm 4 / slop 1, [[(Weight 1.00 * total children TFIDF 4.00), [(TFIDF 4.00 = Weight 1.00 * TF 4 * IDF 1.00)]]]]", "doc 2");
                ExpectHit(hits[2], "m11eb:s:3", "0.5",
                    "[Final TFIDF : words TFIDF 3.00 * document score 1.00 / norm 2 / slop 3, [[(Weight 1.00 * total children TFIDF 3.00), [(TFIDF 1.00 = Weight 1.00 * TF 1 * IDF 1.00), (TFIDF 2.00 = Weight 1.00 * TF 2 * IDF 1.00)]]]]", "doc 3");
            }));
        }

        #endregion

        #region Scorer-Units

        private static SearchIndexResult TermResult(string term, int freq, double idf, double bm25Idf, double weight, params int[] offsets)
        {
            SearchIndexResult r = new SearchIndexResult();
            r.Kind = SearchResultKindEnum.Term;
            r.Term = term;
            r.Frequency = freq;
            r.Idf = idf;
            r.Bm25Idf = bm25Idf;
            r.Weight = weight;
            r.Offsets = new List<int>(offsets);
            return r;
        }

        private static SearchIndexResult Aggregate(SearchResultKindEnum kind, double weight, params SearchIndexResult[] children)
        {
            SearchIndexResult r = new SearchIndexResult();
            r.Kind = kind;
            r.Weight = weight;
            foreach (SearchIndexResult c in children)
            {
                r.Children.Add(c);
                r.Frequency += c.Frequency;
            }
            return r;
        }

        private static string Explain(SearchScorer scorer, SearchScoringContext ctx, SearchIndexResult r, SearchDocumentMetadata md, out double score)
        {
            SearchScoreExplanation? exp = new SearchScoreExplanation();
            score = scorer.Score(ctx, r, md, 0, ref exp);
            return exp!.ToString();
        }

        private static void AddScorerUnitCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-SSC-20", "Every registered scorer name resolves; unknown names do not", () =>
            {
                foreach (string name in SearchScorer.Names)
                {
                    SearchScorer? s = SearchScorer.Get(name);
                    Check.NotNull(s, name);
                    Check.Equal(name, s!.Name, "name round trip");
                }
                Check.True(SearchScorer.Get("bm25") == null, "names are case-sensitive");
                Check.Equal("BM25STD", SearchScorer.DefaultName, "default");
            }));
            cases.Add(Fixed("T-SSC-21", "DISMAX: sum for intersections, max for unions, texts as ext/default.c", () =>
            {
                SearchIndexResult u = Aggregate(SearchResultKindEnum.Union, 1.0, TermResult("a", 3, 0, 0, 1.0), TermResult("b", 5, 0, 0, 1.0));
                SearchIndexResult i = Aggregate(SearchResultKindEnum.Intersection, 2.0, u, TermResult("c", 1, 0, 0, 1.0));
                double score;
                string text = Explain(new DisMaxScorer(), new SearchScoringContext(), i, new SearchDocumentMetadata(), out score);
                Check.Equal(12.0, score, "2 * (max(3,5) + 1)");
                Check.Equal("[12.00 = Weight 2.00 * children DISMAX 6.00, [[5.00 = Weight 1.00 * children DISMAX 5.00, [DISMAX 3.00 = Weight 1.00 * Frequency 3, DISMAX 5.00 = Weight 1.00 * Frequency 5]], DISMAX 1.00 = Weight 1.00 * Frequency 1]]", text, "explain");
            }));
            cases.Add(Fixed("T-SSC-22", "DOCSCORE and HAMMING", () =>
            {
                SearchDocumentMetadata md = new SearchDocumentMetadata();
                md.Score = 0.25;
                md.Payload = new byte[] { 0x61, 0x62, 0x63, 0x64 };
                double score;
                Check.Equal("Document's score is 0.25", Explain(new DocScoreScorer(), new SearchScoringContext(), new SearchIndexResult(), md, out score), "docscore");
                Check.Equal(0.25, score, "docscore value");
                SearchScoringContext ctx = new SearchScoringContext();
                ctx.QueryPayload = new byte[] { 0x61, 0x62, 0x63, 0x66 };
                Check.Equal("String length is 4. Bit count is 1. Result is (1 / count + 1) = 0.50", Explain(new HammingScorer(), ctx, new SearchIndexResult(), md, out score), "hamming");
                Check.Equal(0.5, score, "hamming value");
                ctx.QueryPayload = new byte[] { 1 };
                Check.Equal("Payloads provided to scorer vary in length", Explain(new HammingScorer(), ctx, new SearchIndexResult(), md, out score), "length mismatch");
                Check.Equal(0.0, score, "mismatch value");
            }));
            cases.Add(Fixed("T-SSC-23", "TFIDF.DOCNORM divides by document length; zero score and zero norm texts", () =>
            {
                SearchDocumentMetadata md = new SearchDocumentMetadata();
                md.DocLength = 8;
                md.MaxTermFrequency = 4;
                double score;
                string text = Explain(new TfIdfScorer(true), new SearchScoringContext(), TermResult("x", 4, 2, 0, 1.0, 1), md, out score);
                Check.Equal(1.0, score, "4*2/8");
                Check.Equal("[Final TFIDF : words TFIDF 8.00 * document score 1.00 / norm 8 / slop 1, [(TFIDF 8.00 = Weight 1.00 * TF 4 * IDF 2.00)]]", text, "explain");
                md.Score = 0;
                Check.Equal("Document score is 0", Explain(new TfIdfScorer(false), new SearchScoringContext(), TermResult("x", 4, 2, 0, 1.0, 1), md, out score), "zero score");
                md.Score = 1;
                md.DocLength = 0;
                Check.Equal("Document length is 0", Explain(new TfIdfScorer(true), new SearchScoringContext(), TermResult("x", 4, 2, 0, 1.0, 1), md, out score), "zero length");
                md.MaxTermFrequency = 0;
                Check.Equal("Document max frequency is 0", Explain(new TfIdfScorer(false), new SearchScoringContext(), TermResult("x", 4, 2, 0, 1.0, 1), md, out score), "zero max freq");
            }));
            cases.Add(Fixed("T-SSC-24", "BM25 (legacy) and BM25STD.TANH formulas and texts", () =>
            {
                SearchDocumentMetadata md = new SearchDocumentMetadata();
                md.DocLength = 5;
                SearchScoringContext ctx = new SearchScoringContext();
                ctx.AverageDocLength = 6.5;
                double score;
                string text = Explain(new Bm25Scorer(), ctx, TermResult("hello", 2, 1, 0.36, 1.0, 1), md, out score);
                double expected = 1.0 * 1 * 2 / (2 + 1.2f * (1.0f - 0.5f + 0.5f * 6.5));
                Check.True(SixDigits(expected, score), "bm25 value");
                Check.Equal("[Final BM25 : words BM25 0.31 * document score 1.00 / slop 1, [(0.31 = Weight 1.00 * IDF 1.00 * F 2 / (F 2 + k1 1.2 * (1 - b 0.5 + b 0.5 * Average Len 6.50)))]]", text, "bm25 explain");
                SearchIndexResult wildcard = new SearchIndexResult();
                wildcard.Kind = SearchResultKindEnum.Virtual;
                wildcard.Frequency = 1;
                wildcard.Weight = 1;
                text = Explain(new Bm25StdScorer(Bm25StdModeEnum.Tanh), ctx, wildcard, md, out score);
                Check.Equal("[Final Normalized BM25 : tanh(stretch factor 1/4 * Final BM25 1.10), [[Final BM25 : words BM25 1.10 * document score 1.00, [*: (1.10 = Weight 1.00 * IDF 1.00 * (F 1.00 * (k1 1.2 + 1)) / (F 1.00 + k1 1.2 * (1 - b 0.75 + b 0.75 * Doc Len 5 / Average Doc Len 6.50)))]]]]", text, "tanh explain");
            }));
            cases.Add(Fixed("T-SSC-25", "MinOffsetDelta: slop from the closest positions of consecutive children", () =>
            {
                SearchIndexResult r = Aggregate(SearchResultKindEnum.Intersection, 1, TermResult("a", 1, 0, 0, 1, 1, 10), TermResult("b", 1, 0, 0, 1, 7), TermResult("c", 1, 0, 0, 1, 9));
                Check.Equal(3, r.MinOffsetDelta(), "a-b distance 3, b-c distance 2: sqrt(9 + 4) = 3");
                Check.Equal(1, TermResult("a", 1, 0, 0, 1, 1).MinOffsetDelta(), "term");
                SearchIndexResult n = Aggregate(SearchResultKindEnum.Intersection, 1, Aggregate(SearchResultKindEnum.Virtual, 1), Aggregate(SearchResultKindEnum.Virtual, 1));
                Check.Equal(1, n.MinOffsetDelta(), "no offsets: children minus one");
            }));
        }

        #endregion

        #region Evaluator

        private static void AddEvaluatorCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-SSC-30", "Exact phrase and slop", () =>
            {
                MemorySearchIndex idx = SimpleIndex();
                QueryNode exact = Node(QueryNodeTypeEnum.Phrase, Tok("hello"), Tok("world"));
                exact.Exact = true;
                List<MemorySearchHit> hits = Run(idx, exact, "BM25STD");
                Check.Equal(1, hits.Count, "only doc 1 has 'hello world' adjacent");
                Check.Equal("m11eb:s:1", hits[0].Document.Key, "doc 1");
                QueryNode slop = Node(QueryNodeTypeEnum.Phrase, Tok("world"), Tok("hello"));
                slop.MaxSlop = 1;
                Check.Equal(1, Run(idx, slop, "BM25STD").Count, "slop 1 leaves doc 3 (span 2) out");
                slop.MaxSlop = 2;
                Check.Equal(2, Run(idx, slop, "BM25STD").Count, "slop 2 admits doc 3");
                slop.InOrder = true;
                Check.Equal(1, Run(idx, slop, "BM25STD").Count, "in order: world before hello only in doc 3");
            }));
            cases.Add(Fixed("T-SSC-31", "NOT, OPTIONAL, wildcard, numeric, prefix, fuzzy", () =>
            {
                MemorySearchIndex idx = SimpleIndex();
                Check.Equal(1, Run(idx, Node(QueryNodeTypeEnum.Not, Tok("hello")), "BM25STD").Count, "-hello");
                Check.Equal(4, Run(idx, Node(QueryNodeTypeEnum.Wildcard), "BM25STD").Count, "*");
                List<MemorySearchHit> opt = Run(idx, Node(QueryNodeTypeEnum.Phrase, Tok("world"), Node(QueryNodeTypeEnum.Optional, Tok("love"))), "BM25STD");
                Check.Equal(2, opt.Count, "world ~love");
                Check.Equal("m11eb:s:3", opt[0].Document.Key, "optional match ranks first");
                QueryNode num = new QueryNode(QueryNodeTypeEnum.Numeric);
                num.Numeric = new QueryNumericFilter();
                num.Numeric.FieldName = "n";
                num.Numeric.Min = 2;
                num.Numeric.Max = 3;
                Check.Equal(2, Run(idx, num, "BM25STD").Count, "@n:[2 3]");
                QueryNode pfx = new QueryNode(QueryNodeTypeEnum.Prefix);
                pfx.Term = "wor";
                pfx.Prefix = true;
                Check.Equal(2, Run(idx, pfx, "BM25STD").Count, "wor*");
                QueryNode fz = new QueryNode(QueryNodeTypeEnum.Fuzzy);
                fz.Term = "helo";
                fz.MaxDistance = 1;
                Check.Equal(3, Run(idx, fz, "BM25STD").Count, "%helo%");
                pfx.Term = "w";
                Check.Equal(0, Run(idx, pfx, "BM25STD").Count, "prefix shorter than MINPREFIX");
            }));
            cases.Add(Fixed("T-SSC-32", "Tags, INKEYS, missing fields, and re-indexing", () =>
            {
                SearchIndexDefinition def = new SearchIndexDefinition();
                def.Name = "m11eb_tag";
                def.Fields.Add(Field("tags", 0, SearchFieldTypeEnum.Tag));
                SearchFieldDefinition opt = Field("opt", 1, SearchFieldTypeEnum.Tag);
                opt.IndexMissing = true;
                def.Fields.Add(opt);
                MemorySearchIndex idx = new MemorySearchIndex(def);
                Add(idx, "k1", "tags", "Sport, Shoes", "opt", "x");
                Add(idx, "k2", "tags", "fashion");
                Add(idx, "k3", "tags", "sport,winter");
                QueryNode tag = new QueryNode(QueryNodeTypeEnum.Tag);
                tag.FieldName = "tags";
                tag.Children.Add(Tok("SPORT"));
                Check.Equal(2, Run(idx, tag, "BM25STD").Count, "case-insensitive tag");
                QueryNode ids = new QueryNode(QueryNodeTypeEnum.Ids);
                ids.Keys = new List<string> { "k3", "nope" };
                Check.Equal(1, Run(idx, ids, "BM25STD").Count, "INKEYS");
                QueryNode missing = new QueryNode(QueryNodeTypeEnum.Missing);
                missing.FieldName = "opt";
                Check.Equal(2, Run(idx, missing, "BM25STD").Count, "ismissing(@opt)");
                Add(idx, "k1", "tags", "winter");
                Check.Equal(1, Run(idx, tag, "BM25STD").Count, "re-indexed document drops old tags");
                Check.Equal(4L, idx.GetDocument("k1")!.DocId, "re-indexed document gets a new id");
            }));
            cases.Add(Fixed("T-SSC-33", "Vector brute force: L2 (squared), IP, COSINE", () =>
            {
                double[] a = new double[] { 1, 0 };
                double[] b = new double[] { 0, 1 };
                Check.Equal(2.0, SearchVectorDistance.Compute("L2", a, b, true), "L2 squared");
                Check.Equal(1.0, SearchVectorDistance.Compute("IP", a, b, true), "IP");
                Check.Equal(1.0, SearchVectorDistance.Compute("COSINE", a, b, false), "COSINE");
                SearchIndexDefinition def = new SearchIndexDefinition();
                SearchFieldDefinition v = Field("v", 0, SearchFieldTypeEnum.Vector);
                v.VectorType = "FLOAT32";
                v.VectorDimension = 2;
                v.VectorDistanceMetric = "L2";
                def.Fields.Add(v);
                MemorySearchIndex idx = new MemorySearchIndex(def);
                for (int i = 0; i < 5; i++)
                {
                    byte[] blob = new byte[8];
                    BitConverter.GetBytes((float)i).CopyTo(blob, 0);
                    BitConverter.GetBytes(0f).CopyTo(blob, 4);
                    HashSearchDocument doc = new HashSearchDocument("v" + i.ToString(CultureInfo.InvariantCulture));
                    doc.Set("v", blob);
                    string? error;
                    idx.Upsert(doc, out error);
                }
                QueryNode knn = new QueryNode(QueryNodeTypeEnum.Vector);
                knn.Vector = new QueryVectorFilter();
                knn.Vector.FieldName = "v";
                knn.Vector.K = 2;
                byte[] q = new byte[8];
                BitConverter.GetBytes(3.2f).CopyTo(q, 0);
                knn.Vector.Vector = q;
                SortedDictionary<long, SearchIndexResult> res = idx.Evaluate(knn, new MemorySearchRequest());
                Check.Equal("4,5", String.Join(",", res.Keys), "two nearest: 3 and 4 (doc ids 4 and 5)");
            }));
        }

        #endregion
    }
}
