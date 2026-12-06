namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using Test.Shared.Suites.Vectors;
    using Touchstone.Core;

    /// <summary>
    /// T-VEC: vector sets (M11D). Library cases (HNSW graph, quantization, projection, filter grammar), the command
    /// contract (parser, reference operations, RESP2 and RESP3 replies) replayed against replies captured from the
    /// reference Redis 8.12.1, Durable row storage and graph cache, envelopes and snapshots, and recall. Cases that
    /// need the engines or the RESP server are skipped until M11D-02.
    /// </summary>
    public static class VectorSetSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            AddQuantizationCases(cases);
            AddFilterCases(cases);
            AddGraphCases(cases);
            AddContractCases(cases);
            AddStorageCases(cases);
            AddParityCases(cases);
            AddSkippedCases(cases);
            return new TestSuiteDescriptor(VectorKit.Suite, "Vector sets (T-VEC)", cases);
        }

        #region Quantization

        private static void AddQuantizationCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(VectorKit.Fixed("T-VEC-01", "Q8 quantization: range is the largest magnitude, components round to 127ths, VEMB error within half a step", () =>
            {
                Random rnd = new Random(1);
                for (int n = 0; n < 200; n++)
                {
                    int dim = 1 + rnd.Next(70);
                    float[] v = VectorKit.RandomVector(rnd, dim);
                    float[] normalized = (float[])v.Clone();
                    float l2 = VectorQuantizer.Normalize(normalized);
                    float range;
                    byte[] q = VectorQuantizer.Quantize(VectorQuantizationEnum.Q8, normalized, out range);
                    Check.Equal(dim, q.Length, "Q8 bytes");
                    float max = 0;
                    foreach (float f in normalized) max = Math.Max(max, Math.Abs(f));
                    Check.Equal(max, range, "range");
                    float[] back = VectorQuantizer.Dequantize(VectorQuantizationEnum.Q8, dim, q, l2, range);
                    for (int i = 0; i < dim; i++)
                    {
                        Check.True(Math.Abs(back[i] - v[i]) <= (range / 127f / 2f + 1e-5f) * l2 * 1.001f, "component " + i + " error");
                    }
                    Check.True(VectorQuantizer.Distance(VectorQuantizationEnum.Q8, dim, q, range, q, range) < 0.02f, "self distance");
                }
            }));

            cases.Add(VectorKit.Fixed("T-VEC-02", "BIN quantization: one bit per component, distance is twice the differing fraction, VEMB is +1 or -1", () =>
            {
                float[] a = new float[] { 1, -1, 2, -2, 0.5f, -0.5f, 3, -3, 1, 1 };
                float[] b = new float[] { 1, 1, 2, 2, 0.5f, -0.5f, 3, -3, 1, -1 };
                float ra;
                float rb;
                byte[] qa = VectorQuantizer.Quantize(VectorQuantizationEnum.Bin, a, out ra);
                byte[] qb = VectorQuantizer.Quantize(VectorQuantizationEnum.Bin, b, out rb);
                Check.Equal(8, qa.Length, "BIN bytes for 10 components");
                Check.Equal(VectorQuantizer.QuantBytes(VectorQuantizationEnum.Bin, 65), 16, "BIN bytes for 65 components");
                Check.Equal(3 * 2f / 10f, VectorQuantizer.Distance(VectorQuantizationEnum.Bin, 10, qa, ra, qb, rb), "distance");
                float[] back = VectorQuantizer.Dequantize(VectorQuantizationEnum.Bin, 10, qa, 5, 0);
                Check.Equal("1,-1,1,-1,1,-1,1,-1,1,1", String.Join(",", back.Select(f => f.ToString(CultureInfo.InvariantCulture))), "VEMB");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-03", "NOQUANT keeps floats; VEMB returns the normalized vector times its norm", () =>
            {
                float[] v = new float[] { 3, 4, 0, 0, 1, 2, 3 };
                float[] n = (float[])v.Clone();
                float l2 = VectorQuantizer.Normalize(n);
                float range;
                byte[] q = VectorQuantizer.Quantize(VectorQuantizationEnum.NoQuant, n, out range);
                Check.Equal(28, q.Length, "4 bytes per component");
                Check.Equal(0f, range, "no range");
                float[] back = VectorQuantizer.Dequantize(VectorQuantizationEnum.NoQuant, 7, q, l2, range);
                for (int i = 0; i < 7; i++) Check.True(Math.Abs(back[i] - v[i]) < 1e-5, "component " + i);
            }));

            cases.Add(VectorKit.Fixed("T-VEC-04", "Zero vectors keep norm 1 and range 0 and score 0.5 against anything", () =>
            {
                VectorSet set = new VectorSet(3, VectorQuantizationEnum.Q8, 16, 0, 1);
                set.Upsert(new float[] { 0, 0, 0 }, VectorKit.Name("z"), null, 200);
                set.Upsert(new float[] { 1, 2, 3 }, VectorKit.Name("a"), null, 200);
                HnswNode? z;
                set.TryGet(VectorKit.Name("z"), out z);
                Check.Equal(1f, z!.L2, "l2");
                Check.Equal(0f, z.QuantsRange, "range");
                VectorSimilarityResult r = VectorSetOperations.Similarity(set, new VectorSimilarityRequest { Vector = new float[] { 1, 0, 0 }, Truth = true, WithScores = true });
                VectorSimilarityItem zi = r.Items.First(i => VectorKit.Text(i.Element) == "z");
                Check.Equal(0.5, zi.Score, "score of the zero vector");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-05", "REDUCE projection is Redis's scaled Hadamard pattern and maps dimension n to m", () =>
            {
                RandomProjection p = RandomProjection.Create(10, 4);
                float scale = (float)(1.0 / Math.Sqrt(10));
                ReadOnlySpan<float> m = p.Matrix.Span;
                for (int i = 0; i < 4; i++)
                {
                    for (int j = 0; j < 10; j++)
                    {
                        int bits = System.Numerics.BitOperations.PopCount((uint)(i & j));
                        float expected = (bits % 2 == 0 ? 1 : -1) * scale;
                        Check.Equal(expected, m[i * 10 + j], "matrix " + i + "," + j);
                    }
                }
                float[] o = p.Apply(new float[] { 1, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
                Check.Equal(4, o.Length, "output dimension");
                Check.Equal(scale, o[0], "first output");
            }));
        }

        #endregion

        #region Filters

        private static bool Matches(string expression, string json)
        {
            return VectorFilterExpression.Compile(expression).Matches(Encoding.UTF8.GetBytes(json));
        }

        private static int? ErrorAt(string expression)
        {
            VectorFilterExpression? f;
            int position;
            if (VectorFilterExpression.TryCompile(Encoding.UTF8.GetBytes(expression), out f, out position)) return null;
            return position;
        }

        private static void AddFilterCases(List<TestCaseDescriptor> cases)
        {
            const string doc = "{\"year\":1999,\"genre\":\"drama\",\"rating\":7.5,\"ok\":true,\"no\":false,\"tags\":[\"a\",\"b\",3],\"nul\":null,\"obj\":{\"x\":1},\"s\":\"12\",\"e\":\"\",\"q\":\"a\\\"b\"}";

            cases.Add(VectorKit.Fixed("T-VEC-06", "FILTER arithmetic and precedence: ** right-associative, * / % before + -, unary minus on numbers", () =>
            {
                Check.True(Matches("2 ** 3 ** 2 == 512", doc), "** right assoc");
                Check.True(Matches("2 * 3 + 4 == 10", doc), "* before +");
                Check.True(Matches("10 - 2 - 3 == 5", doc), "- left assoc");
                Check.True(Matches(".year % 4 == 3", doc), "%");
                Check.True(Matches(".rating * 2 == 15", doc), "number field");
                Check.True(Matches("-3 + 5 == 2", doc), "negative literal");
                Check.True(Matches("(1 + 2) * 3 == 9", doc), "parentheses");
                Check.True(Matches(".year / 0 > 1", doc), "division by zero is +inf");
                Check.True(Matches("1e3 == 1000", doc), "exponent literal");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-07", "FILTER comparison and logic: and/&&, or/||, not/!, chained comparisons evaluate left to right", () =>
            {
                Check.True(Matches(".year >= 1999 and .genre == \"drama\"", doc), "and");
                Check.True(Matches(".year > 2000 || .rating > 7", doc), "||");
                Check.False(Matches("!.ok", doc), "!");
                Check.True(Matches("not .no", doc), "not");
                Check.True(Matches("5 > 3 > 0", doc), "(5 > 3) > 0");
                Check.False(Matches("5 > 3 > 1", doc), "(5 > 3) > 1 is false");
                Check.True(Matches(".year>1990and.year<2000", doc), "operators without spaces");
                Check.True(Matches(".ok == 1 and .no == 0", doc), "JSON true and false are 1 and 0");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-08", "FILTER strings, in, null: byte equality, tuple membership, substring, null equals only null", () =>
            {
                Check.True(Matches(".genre == 'drama'", doc), "single quotes");
                Check.True(Matches(".genre != \"dramas\"", doc), "!=");
                Check.True(Matches(".genre in [\"action\", \"drama\"]", doc), "in tuple");
                Check.True(Matches("3 in .tags", doc), "number in JSON array");
                Check.True(Matches("\"a\" in .tags", doc), "string in JSON array");
                Check.True(Matches("\"ram\" in .genre", doc), "substring");
                Check.False(Matches("\"x\" in .genre", doc), "not a substring");
                Check.True(Matches(".s == 12", doc), "string compared with number converts");
                Check.True(Matches(".nul == null", doc), "null == null");
                Check.False(Matches(".nul == 0", doc), "null != 0");
                Check.False(Matches(".nul", doc), "null is false");
                Check.False(Matches(".e", doc), "empty string is false");
                Check.True(Matches(".tags", doc), "a tuple is true");
                Check.True(Matches(".q == 'a\"b'", doc), "JSON escapes are decoded");
                Check.False(Matches(".q == \"a\\\"b\"", doc), "expression escapes are not decoded (Redis quirk)");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-09", "FILTER missing attributes: unknown field, nested object, invalid JSON, or no attributes make the element fail", () =>
            {
                Check.False(Matches(".missing == 1 or 1", doc), "a missing field fails the whole expression");
                Check.False(Matches(".obj", doc), "nested objects are not values");
                Check.True(Matches("1", "not json"), "an expression without selectors does not read the attributes");
                Check.False(Matches(".a == 1 or 1", "not json"), "a selector over invalid JSON fails");
                Check.False(VectorFilterExpression.Compile("1").Matches(null), "no attributes never match");
                Check.True(VectorFilterExpression.Compile("1").Matches(Array.Empty<byte>()), "empty attributes match a constant");
                Check.False(Matches(".year == 1999", "[1,2]"), "a non-object document has no fields");
                Check.True(Matches(".a == 1", "{ \"b\" : [ {\"x\": \"}\"} ], \"a\" : 1 }"), "skips nested values with braces in strings");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-10", "FILTER syntax errors report Redis's position: tokenizer errors where they stop, others at 0", () =>
            {
                Check.Equal(0, ErrorAt(".year >"), "missing operand");
                Check.Equal(0, ErrorAt("(.year > 1"), "unclosed parenthesis");
                Check.Equal(0, ErrorAt(".year > 1)"), "stray parenthesis");
                Check.Equal(15, ErrorAt("(.year == null)"), "null followed by ) is not the null literal (Redis quirk); the tokenizer stops at the end, which VSIM reports as the whole expression");
                Check.Equal(0, ErrorAt("-.5"), "minus is not a number before a dot");
                Check.Equal(6, ErrorAt(".year @ 1"), "unknown character");
                Check.Equal(0, ErrorAt(""), "empty expression");
                Check.Equal(null, ErrorAt("."), "a dot at the end is an empty selector that never matches (Redis quirk: strchr also finds the NUL)");
                Check.False(Matches(".", doc), "the empty selector fails");
                Check.Equal(null, ErrorAt("1"), "constant compiles");
                Check.Equal(null, ErrorAt(".a-b == 1"), "selectors may contain dashes");
            }));
        }

        #endregion

        #region Graph

        private static void CheckInvariants(VectorSet set)
        {
            HnswGraph g = set.Graph;
            long links = 0;
            long count = 0;
            int maxLevel = 0;
            foreach (HnswNode n in g.Nodes)
            {
                count++;
                maxLevel = Math.Max(maxLevel, n.Level);
                for (int l = 0; l <= n.Level; l++)
                {
                    IReadOnlyList<HnswNode> ls = n.GetLinks(l);
                    links += ls.Count;
                    Check.True(ls.Count <= (l == 0 ? g.M * 3 : g.M * 2), "link limit");
                    HashSet<HnswNode> seen = new HashSet<HnswNode>();
                    foreach (HnswNode o in ls)
                    {
                        Check.True(seen.Add(o), "duplicate link");
                        Check.False(ReferenceEquals(o, n), "self link");
                        Check.True(o.Level >= l, "link to a node without the level");
                        Check.True(o.GetLinks(l).Contains(n), "links are bidirectional");
                        HnswNode? found;
                        Check.True(set.TryGet(o.Element, out found) && ReferenceEquals(found, o), "link to a deleted node");
                    }
                }
            }
            Check.Equal(set.Count, count, "node count");
            Check.Equal(links, g.LinkCount, "link count");
            Check.Equal(maxLevel, g.MaxLevel, "max level");
            Check.True(g.EntryPoint != null && g.EntryPoint.Level == maxLevel, "entry point on the top level");
        }

        private static VectorSet RandomSet(int n, int dim, VectorQuantizationEnum q, int seed, out List<float[]> vectors)
        {
            Random rnd = new Random(seed);
            VectorSet set = new VectorSet(dim, q, 16, 0, seed);
            vectors = new List<float[]>(n);
            for (int i = 0; i < n; i++)
            {
                float[] v = VectorKit.RandomVector(rnd, dim);
                vectors.Add(v);
                set.Upsert(v, VectorKit.Name("e" + i), null, 200);
            }
            return set;
        }

        private static void AddGraphCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(VectorKit.Fixed("T-VEC-11", "HNSW invariants hold after 3,000 inserts, 1,000 deletes, and 500 updates (bidirectional links, limits, entry point)", () =>
            {
                List<float[]> vectors;
                VectorSet set = RandomSet(3000, 12, VectorQuantizationEnum.Q8, 11, out vectors);
                CheckInvariants(set);
                Random rnd = new Random(12);
                for (int i = 0; i < 1000; i++) set.Remove(VectorKit.Name("e" + rnd.Next(3000)));
                CheckInvariants(set);
                for (int i = 0; i < 500; i++) set.Upsert(VectorKit.RandomVector(rnd, 12), VectorKit.Name("e" + rnd.Next(3000)), null, 200);
                CheckInvariants(set);
                Check.Equal(16, set.M, "default M");
                Check.True(set.Graph.MaxLevel < 16, "at most 16 levels");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-12", "Levels follow Redis's distribution: about 3/4 of nodes on level 0 only", () =>
            {
                HnswGraph g = new HnswGraph(2, VectorQuantizationEnum.Q8, 16, 5);
                int[] hist = new int[16];
                for (int i = 0; i < 100000; i++) hist[g.RandomLevel()]++;
                Check.True(Math.Abs(hist[0] / 100000.0 - 0.75) < 0.01, "level 0 fraction " + hist[0]);
                Check.True(Math.Abs(hist[1] / 100000.0 - 0.1875) < 0.01, "level 1 fraction " + hist[1]);
            }));

            cases.Add(VectorKit.Fixed("T-VEC-13", "Search with EF at least the set size equals the exact scan on small sets, each quantization", () =>
            {
                foreach (VectorQuantizationEnum q in new VectorQuantizationEnum[] { VectorQuantizationEnum.Q8, VectorQuantizationEnum.NoQuant, VectorQuantizationEnum.Bin })
                {
                    List<float[]> vectors;
                    VectorSet set = RandomSet(60, 20, q, 13, out vectors);
                    Random rnd = new Random(14);
                    for (int t = 0; t < 20; t++)
                    {
                        float[] query = VectorKit.RandomVector(rnd, 20);
                        VectorSimilarityResult a = VectorSetOperations.Similarity(set, new VectorSimilarityRequest { Vector = query, Count = 10, WithScores = true });
                        VectorSimilarityResult e = VectorSetOperations.Similarity(set, new VectorSimilarityRequest { Vector = query, Count = 10, WithScores = true, Truth = true });
                        Check.Equal(String.Join(",", e.Items.Select(i => i.Score)), String.Join(",", a.Items.Select(i => i.Score)), q + " scores");
                    }
                }
            }));

            cases.Add(VectorKit.Fixed("T-VEC-14", "TRUTH orders equal distances oldest first: the scan runs newest first and the queue puts later equal distances nearer", () =>
            {
                VectorSet set = new VectorSet(2, VectorQuantizationEnum.Q8, 16, 0, 1);
                set.Upsert(new float[] { 1, 0 }, VectorKit.Name("a"), null, 200);
                set.Upsert(new float[] { 2, 0 }, VectorKit.Name("b"), null, 200);
                set.Upsert(new float[] { 3, 0 }, VectorKit.Name("c"), null, 200);
                set.Upsert(new float[] { 1, 0 }, VectorKit.Name("a"), null, 200);
                VectorSimilarityResult r = VectorSetOperations.Similarity(set, new VectorSimilarityRequest { Vector = new float[] { 1, 0 }, Truth = true });
                Check.Equal("b,c,a", String.Join(",", r.Items.Select(i => VectorKit.Text(i.Element))), "order");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-15", "VREM relinking keeps recall: removing half of 6,000 elements keeps recall at least 0.95", () =>
            {
                List<float[]> vectors;
                VectorSet set = RandomSet(6000, 16, VectorQuantizationEnum.Q8, 15, out vectors);
                for (int i = 0; i < 6000; i += 2) set.Remove(VectorKit.Name("e" + i));
                CheckInvariants(set);
                Random rnd = new Random(16);
                List<float[]> queries = new List<float[]>();
                for (int i = 0; i < 100; i++) queries.Add(VectorKit.RandomVector(rnd, 16));
                double recall = VectorKit.Recall(set, queries, 10);
                Check.True(recall >= 0.95, "recall " + recall.ToString("F4", CultureInfo.InvariantCulture));
            }));

            cases.Add(VectorKit.Fixed("T-VEC-16", "Removing every element in random order leaves an empty graph; a removed entry point is replaced", () =>
            {
                List<float[]> vectors;
                VectorSet set = RandomSet(500, 8, VectorQuantizationEnum.NoQuant, 17, out vectors);
                Random rnd = new Random(18);
                List<int> order = Enumerable.Range(0, 500).OrderBy(_ => rnd.Next()).ToList();
                int n = 0;
                foreach (int i in order)
                {
                    Check.True(set.Remove(VectorKit.Name("e" + i)), "removed");
                    if (++n % 100 == 0 && set.Count > 0) CheckInvariants(set);
                }
                Check.Equal(0L, set.Count, "empty");
                Check.True(set.Graph.EntryPoint == null, "no entry point");
                Check.Equal(0L, set.Graph.LinkCount, "no links");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-17", "Filtered search returns only matching elements, and FILTER-EF bounds the effort", () =>
            {
                Random rnd = new Random(19);
                VectorSet set = new VectorSet(8, VectorQuantizationEnum.Q8, 16, 0, 19);
                for (int i = 0; i < 2000; i++)
                {
                    set.Upsert(VectorKit.RandomVector(rnd, 8), VectorKit.Name("e" + i), Encoding.UTF8.GetBytes("{\"i\":" + i + "}"), 200);
                }
                VectorFilterExpression f = VectorFilterExpression.Compile(".i % 10 == 0");
                float[] q = VectorKit.RandomVector(rnd, 8);
                VectorSimilarityResult r = VectorSetOperations.Similarity(set, new VectorSimilarityRequest { Vector = q, Count = 20, Filter = f, WithAttributes = true });
                Check.Equal(20, r.Items.Count, "found 20");
                foreach (VectorSimilarityItem item in r.Items) Check.True(f.Matches(item.Attributes), "matches");
                VectorSimilarityResult exact = VectorSetOperations.Similarity(set, new VectorSimilarityRequest { Vector = q, Count = 20, Filter = f, Truth = true });
                int common = r.Items.Count(i => exact.Items.Any(e => VectorKit.Text(e.Element) == VectorKit.Text(i.Element)));
                Check.True(common >= 18, "filtered recall " + common + "/20");
                VectorSimilarityResult limited = VectorSetOperations.Similarity(set, new VectorSimilarityRequest { Vector = q, Count = 20, Filter = f, FilterEf = 3 });
                Check.True(limited.Items.Count < 20, "FILTER-EF 3 stops early: " + limited.Items.Count);
            }));

            cases.Add(VectorKit.Fixed("T-VEC-18", "Recall at the default EF is at least 0.95 on a 100,000-element set", () =>
            {
                List<float[]> vectors;
                VectorSet set = RandomSet(100000, 16, VectorQuantizationEnum.Q8, 20, out vectors);
                Random rnd = new Random(21);
                List<float[]> queries = new List<float[]>();
                for (int i = 0; i < 100; i++) queries.Add(VectorKit.RandomVector(rnd, 16));
                double recall = VectorKit.Recall(set, queries, 10);
                Check.True(recall >= 0.95, "recall " + recall.ToString("F4", CultureInfo.InvariantCulture));
            }));
        }

        #endregion

        #region Contract

        private static void AddContractCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(VectorKit.Fixed("T-VEC-19", "Parser: every V* command, Redis's arity and flags, upper-case names in arity errors", () =>
            {
                string[] names = new string[] { "VADD", "VREM", "VSIM", "VDIM", "VCARD", "VEMB", "VLINKS", "VINFO", "VSETATTR", "VGETATTR", "VRANDMEMBER", "VISMEMBER", "VRANGE" };
                int[] arity = new int[] { -5, 3, -4, 2, 2, -3, -3, 2, 4, 3, -2, 3, -4 };
                Check.Equal(names.Length, VectorSetCommandParser.Specs.Count, "command count");
                for (int i = 0; i < names.Length; i++)
                {
                    PepperX.Core.DataTypes.Parsing.DataTypeCommandSpec? spec = VectorSetCommandParser.FindSpec(names[i].ToLowerInvariant());
                    Check.NotNull(spec, names[i]);
                    Check.Equal(arity[i], spec!.Arity, names[i] + " arity");
                    Check.Equal(DataTypeFamilyEnum.VectorSet, spec.Family, names[i] + " family");
                    try
                    {
                        DataTypeCommand? cmd;
                        VectorSetCommandParser.TryParse(VectorKit.Args(names[i].ToLowerInvariant()), out cmd);
                        Check.True(false, names[i] + " with no arguments parsed");
                    }
                    catch (CommandException e)
                    {
                        Check.Equal("ERR wrong number of arguments for '" + names[i] + "' command", e.Message, names[i] + " arity error");
                    }
                }
                DataTypeCommand? none;
                Check.False(VectorSetCommandParser.TryParse(VectorKit.Args("GET", "x"), out none), "not a vector command");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-20", "Parser: VADD and VSIM requests carry every option; VSIM argument errors are deferred to the engine", () =>
            {
                DataTypeCommand? c;
                VectorSetCommandParser.TryParse(VectorKit.Args("VADD", "k", "REDUCE", "2", "FP32", "@f:1,2,3", "el", "NOQUANT", "EF", "50", "M", "8", "SETATTR", "{}", "CAS"), out c);
                VectorAddRequest a = (VectorAddRequest)c!.Request;
                Check.Equal(2, a.ReduceDimension, "reduce");
                Check.Equal("1,2,3", String.Join(",", a.Vector), "vector");
                Check.Equal(VectorQuantizationEnum.NoQuant, a.Quantization, "quant");
                Check.Equal(50, a.Ef, "ef");
                Check.Equal(8, a.M, "m");
                Check.Equal("{}", VectorKit.Text(a.Attributes!), "attrs");
                Check.True(a.Cas, "cas");
                Check.Equal("el", VectorKit.Text(a.Element), "element");
                Check.Equal("k", a.GetKeys()[0], "key");

                VectorSimilarityRequest s = (VectorSimilarityRequest)VectorSetCommandParser.Parse("VSIM", "k", "VALUES", "2", "1", "0", "WITHSCORES", "WITHATTRIBS", "COUNT", "3", "EPSILON", "0.5", "EF", "20", "FILTER", ".a > 1", "FILTER-EF", "9", "TRUTH", "NOTHREAD").Request;
                Check.True(s.WithScores && s.WithAttributes && s.Truth && s.NoThread, "flags");
                Check.Equal(3L, s.Count, "count");
                Check.Equal(0.5, s.Epsilon, "epsilon");
                Check.Equal(20L, s.Ef, "ef");
                Check.Equal(9L, s.FilterEf, "filter-ef");
                Check.NotNull(s.Filter, "filter");
                VectorSimilarityRequest bad = (VectorSimilarityRequest)VectorSetCommandParser.Parse("VSIM", "k", "VALUES", "2", "1", "0", "COUNT", "0").Request;
                Check.Equal(VectorSetErrors.InvalidCount, bad.OptionError, "deferred option error");
                VectorSimilarityRequest badVec = (VectorSimilarityRequest)VectorSetCommandParser.Parse("VSIM", "k", "VALUES", "x").Request;
                Check.Equal(VectorSetErrors.InvalidVectorSpecification, badVec.VectorSpecificationError, "deferred vector error");
                VectorSimilarityRequest filterErr = (VectorSimilarityRequest)VectorSetCommandParser.Parse("VSIM", "k", "ELE", "e", "FILTER", ".a @ 1").Request;
                Check.Equal("ERR syntax error in FILTER expression near: @ 1", filterErr.OptionError, "filter error text");
            }));

            cases.Add(VectorKit.Async("T-VEC-21", "Replies: VSIM maps in RESP3 with scores or attributes, VLINKS WITHSCORES maps per level, VINFO null array when missing", async () =>
            {
                VectorTestEngine engine = new VectorTestEngine { Seed = 3 };
                await VectorKit.OkAsync(engine, "VADD", "k", "VALUES", "2", "1", "0", "a", "SETATTR", "{\"x\":1}");
                await VectorKit.OkAsync(engine, "VADD", "k", "VALUES", "2", "0", "1", "b");
                Check.Equal("%2\r\n$1\r\na\r\n*2\r\n,1\r\n$7\r\n{\"x\":1}\r\n$1\r\nb\r\n*2\r\n,0.5\r\n_\r\n",
                    await VectorKit.RunAsync(engine, ReplyProtocolEnum.Resp3, "VSIM", "k", "VALUES", "2", "1", "0", "WITHSCORES", "WITHATTRIBS", "TRUTH"), "RESP3 both");
                Check.Equal("*6\r\n$1\r\na\r\n$1\r\n1\r\n$7\r\n{\"x\":1}\r\n$1\r\nb\r\n$3\r\n0.5\r\n$-1\r\n",
                    await VectorKit.RunAsync(engine, ReplyProtocolEnum.Resp2, "VSIM", "k", "VALUES", "2", "1", "0", "WITHSCORES", "WITHATTRIBS", "TRUTH"), "RESP2 flat");
                string links = await VectorKit.RunAsync(engine, ReplyProtocolEnum.Resp3, "VLINKS", "k", "a", "WITHSCORES");
                Check.True(links.EndsWith("%1\r\n$1\r\nb\r\n,0.5\r\n", StringComparison.Ordinal), "VLINKS level 0 map: " + CommandReplyWire.Escape(links));
                Check.Equal("_\r\n", await VectorKit.RunAsync(engine, ReplyProtocolEnum.Resp3, "VINFO", "none"), "VINFO missing RESP3");
                Check.Equal("*-1\r\n", await VectorKit.RunAsync(engine, ReplyProtocolEnum.Resp2, "VINFO", "none"), "VINFO missing RESP2");
                Check.Equal("#t\r\n", await VectorKit.RunAsync(engine, ReplyProtocolEnum.Resp3, "VISMEMBER", "k", "a"), "bool RESP3");
                Check.Equal(":0\r\n", await VectorKit.RunAsync(engine, ReplyProtocolEnum.Resp2, "VISMEMBER", "k", "z"), "bool RESP2");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-22", "Accounting: element + stored vector + attribute bytes + 64 per element, plus 16 per directed link", () =>
            {
                List<float[]> vectors;
                VectorSet set = RandomSet(300, 10, VectorQuantizationEnum.NoQuant, 22, out vectors);
                set.SetAttributes(VectorKit.Name("e1"), Encoding.UTF8.GetBytes("{\"a\":1}"));
                set.Remove(VectorKit.Name("e2"));
                set.Upsert(vectors[3], VectorKit.Name("e3"), Encoding.UTF8.GetBytes("xyz"), 200);
                long expected = 0;
                long links = 0;
                foreach (HnswNode n in set.Graph.Nodes)
                {
                    expected += n.Element.Length + n.Vector.Length + (n.Attributes != null ? n.Attributes.Length : 0) + 64;
                    for (int l = 0; l <= n.Level; l++) links += n.GetLinkCount(l);
                }
                expected += 16 * links;
                Check.Equal(expected, set.AccountedBytes, "accounted bytes");
                Check.Equal(links, set.Graph.LinkCount, "link count");
            }));
        }

        #endregion

        #region Storage

        private static void AddStorageCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(VectorKit.Fixed("T-VEC-23", "Durable rows: rebuild from rows keeps ids, order, VEMB values, attributes; exact row scan equals TRUTH", () =>
            {
                foreach (VectorQuantizationEnum q in new VectorQuantizationEnum[] { VectorQuantizationEnum.Q8, VectorQuantizationEnum.NoQuant, VectorQuantizationEnum.Bin })
                {
                    Random rnd = new Random(23);
                    VectorSet set = new VectorSet(4, q, 8, 9, 23);
                    for (int i = 0; i < 200; i++)
                    {
                        float[] v = VectorKit.RandomVector(rnd, 9);
                        set.Upsert(set.Projection!.Apply(v), VectorKit.Name("e" + rnd.Next(150)), i % 3 == 0 ? Encoding.UTF8.GetBytes("{\"i\":" + i + "}") : null, 200);
                    }
                    VectorSetMetaRow meta = VectorSetRowCodec.ToMetaRow("x1", set);
                    Check.Equal(9, meta.Dimensions, "input dimensions");
                    Check.Equal(4, meta.ReducedDimensions, "reduced");
                    List<VectorSetElementRow> rows = VectorSetRowCodec.ToElementRows(set);
                    rows.Reverse();
                    VectorSet rebuilt = VectorSetRowCodec.FromRows(meta, rows, 5);
                    Check.Equal(set.Count, rebuilt.Count, "count");
                    Check.Equal(set.Graph.LastId >= rebuilt.Graph.LastId, true, "ids");
                    Check.Equal(String.Join(",", set.Graph.Nodes.Select(n => n.Id)), String.Join(",", rebuilt.Graph.Nodes.Select(n => n.Id)), "node order");
                    foreach (HnswNode n in set.Graph.Nodes)
                    {
                        HnswNode? r;
                        Check.True(rebuilt.TryGet(n.Element, out r), "element");
                        Check.Equal(String.Join(",", set.Graph.GetVector(n)), String.Join(",", rebuilt.Graph.GetVector(r!)), "VEMB");
                        Check.Equal(n.Attributes == null ? "-" : VectorKit.Text(n.Attributes), r!.Attributes == null ? "-" : VectorKit.Text(r.Attributes), "attributes");
                    }
                    CheckInvariants(rebuilt);
                    for (int t = 0; t < 10; t++)
                    {
                        VectorSimilarityRequest req = new VectorSimilarityRequest { Vector = VectorKit.RandomVector(rnd, 9), Count = 15, WithScores = true, WithAttributes = true, Truth = true, Filter = t % 2 == 0 ? null : VectorFilterExpression.Compile(".i > 50") };
                        string a = Describe(VectorSetOperations.Similarity(set, req));
                        string b = Describe(VectorSetRowCodec.ExactSimilarity(meta, rows, req));
                        string c = Describe(VectorSetOperations.Similarity(rebuilt, req, 1000));
                        Check.Equal(a, b, q + " exact row scan");
                        Check.Equal(a, c, q + " below the exact-scan threshold");
                    }
                    VectorSimilarityRequest ele = new VectorSimilarityRequest { Element = rows[0].Element, Count = 5, Truth = true, WithScores = true };
                    Check.Equal(Describe(VectorSetOperations.Similarity(set, ele)), Describe(VectorSetRowCodec.ExactSimilarity(meta, rows, ele)), "ELE");
                    Check.Throws<CommandException>(() => VectorSetRowCodec.ExactSimilarity(meta, rows, new VectorSimilarityRequest { Element = VectorKit.Name("nope") }), "missing ELE");
                    Check.False(VectorSetRowCodec.ExactSimilarity(null, rows, ele).Exists, "missing key");
                }
            }));

            cases.Add(VectorKit.Fixed("T-VEC-24", "Graph cache: hit at the same version, miss after another node's write, advance after a local write, LRU eviction", () =>
            {
                VectorSetGraphCache cache = new VectorSetGraphCache { MaxEntries = 2 };
                VectorSet a = new VectorSet(2, VectorQuantizationEnum.Q8, 16);
                VectorSet b = new VectorSet(2, VectorQuantizationEnum.Q8, 16);
                VectorSet c = new VectorSet(2, VectorQuantizationEnum.Q8, 16);
                VectorSet? got;
                cache.Put("a", 1, a);
                Check.True(cache.TryGet("a", 1, out got) && ReferenceEquals(got, a), "hit");
                Check.False(cache.TryGet("a", 2, out got), "another version misses");
                Check.False(cache.TryGet("a", 1, out got), "a stale entry is dropped");
                cache.Put("a", 1, a);
                Check.True(cache.Advance("a", 1, 2), "advance");
                Check.True(cache.TryGet("a", 2, out got), "hit after advance");
                Check.False(cache.Advance("a", 1, 3), "advance from the wrong version");
                cache.Put("a", 1, a);
                cache.Put("b", 1, b);
                cache.TryGet("a", 1, out got);
                cache.Put("c", 1, c);
                Check.Equal(2, cache.Count, "bounded");
                Check.False(cache.TryGet("b", 1, out got), "least recently used evicted");
                cache.Remove("a");
                Check.Equal(1, cache.Count, "removed");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-25", "Envelope round trip: JSON members, quantization error within bounds, AttributesText, Base64 elements", () =>
            {
                Random rnd = new Random(25);
                VectorSet set = new VectorSet(6, VectorQuantizationEnum.Q8, 12, 0, 25);
                for (int i = 0; i < 30; i++)
                {
                    byte[]? attrs = i % 3 == 0 ? Encoding.UTF8.GetBytes("{\"i\": " + i + "}") : (i % 3 == 1 ? Encoding.UTF8.GetBytes("plain " + i) : null);
                    set.Upsert(VectorKit.RandomVector(rnd, 6), VectorKit.Name("e" + i), attrs, 200);
                }
                set.Upsert(VectorKit.RandomVector(rnd, 6), new byte[] { 0xff, 0x01 }, null, 200);
                VectorSetEnvelope env = VectorSetEnvelopeCodec.ToEnvelope(set);
                byte[] json = ValueEnvelopeWriter.Write(env);
                string text = Encoding.UTF8.GetString(json);
                Check.True(text.StartsWith("{\"Type\":\"VectorSet\",\"Encoding\":\"Base64\",\"Count\":31,\"Dimensions\":6,\"Quantization\":\"Q8\",\"M\":12,\"Value\":[", StringComparison.Ordinal), text.Substring(0, 120));
                VectorSetEnvelope read = (VectorSetEnvelope)ValueEnvelopeReader.Read(json, 1 << 24);
                Check.Equal(31, read.Entries.Count, "entries");
                VectorSet back = VectorSetEnvelopeCodec.FromEnvelope(read, 1)!;
                Check.Equal(set.AttributeCount, back.AttributeCount, "attributes count");
                foreach (HnswNode n in set.Graph.Nodes)
                {
                    HnswNode? r;
                    Check.True(back.TryGet(n.Element, out r), "element");
                    float[] x = set.Graph.GetVector(n);
                    float[] y = back.Graph.GetVector(r!);
                    for (int i = 0; i < 6; i++) Check.True(Math.Abs(x[i] - y[i]) <= n.QuantsRange * n.L2 / 127f + 1e-5f, "requantization error");
                    Check.Equal(n.Attributes == null ? "-" : Convert.ToBase64String(n.Attributes), r!.Attributes == null ? "-" : Convert.ToBase64String(r.Attributes), "attributes");
                }

                VectorSet plain = new VectorSet(2, VectorQuantizationEnum.NoQuant, 16, 0, 1);
                plain.Upsert(new float[] { 0.5f, -0.25f }, VectorKit.Name("doc:1"), Encoding.UTF8.GetBytes("{\"year\":1999}"), 200);
                Check.Equal("{\"Type\":\"VectorSet\",\"Encoding\":\"Utf8\",\"Count\":1,\"Dimensions\":2,\"Quantization\":\"NOQUANT\",\"M\":16,\"Value\":[{\"Element\":\"doc:1\",\"Vector\":[0.5,-0.25],\"Attributes\":{\"year\":1999}}]}",
                    Encoding.UTF8.GetString(ValueEnvelopeWriter.Write(VectorSetEnvelopeCodec.ToEnvelope(plain))), "plain envelope");
                ValueEnvelope paged = ValueEnvelopePager.Page(env, 1, 2, 100);
                Check.Equal(2L, paged.PresentCount(), "paged");
                Check.Equal(31L, paged.Count, "count kept");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-26", "Envelope reader rejects missing dimensions, wrong vector lengths, duplicates, bad quantization", () =>
            {
                string[] bad = new string[]
                {
                    "{\"Type\":\"VectorSet\",\"Value\":[{\"Element\":\"a\",\"Vector\":[1]}]}",
                    "{\"Type\":\"VectorSet\",\"Dimensions\":2,\"Value\":[{\"Element\":\"a\",\"Vector\":[1]}]}",
                    "{\"Type\":\"VectorSet\",\"Dimensions\":1,\"Value\":[{\"Element\":\"a\",\"Vector\":[1]},{\"Element\":\"a\",\"Vector\":[2]}]}",
                    "{\"Type\":\"VectorSet\",\"Dimensions\":1,\"Quantization\":\"F16\",\"Value\":[]}",
                    "{\"Type\":\"VectorSet\",\"Dimensions\":1,\"M\":2,\"Value\":[]}",
                    "{\"Type\":\"VectorSet\",\"Dimensions\":1,\"Value\":[{\"Element\":\"a\"}]}",
                    "{\"Type\":\"VectorSet\",\"Dimensions\":1,\"Value\":[{\"Element\":\"a\",\"Vector\":[1],\"X\":1}]}"
                };
                foreach (string b in bad)
                {
                    Check.Throws<InvalidValueEnvelopeException>(() => ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes(b), 1 << 20), b);
                }
                VectorSetEnvelope ok = (VectorSetEnvelope)ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes("{\"Type\":\"VectorSet\",\"Dimensions\":2,\"Quantization\":\"BIN\",\"M\":4,\"ProjectionInputDimension\":3,\"Value\":[{\"Element\":\"a\",\"Vector\":[1,\"-inf\"],\"AttributesText\":\"t\"}]}"), 1 << 20);
                Check.Equal(VectorQuantizationEnum.Bin, ok.Quantization, "quant");
                Check.Equal(3, ok.ProjectionInputDimension, "projection");
                Check.Equal("t", VectorKit.Text(ok.Entries[0].Attributes!), "attributes text");
                Check.True(Single.IsNegativeInfinity(ok.Entries[0].Vector[1]), "-inf");
            }));

            cases.Add(VectorKit.Fixed("T-VEC-27", "Snapshot round trip is exact: stored bytes, norms, ranges, ids, order, and attributes", () =>
            {
                List<float[]> vectors;
                VectorSet set = RandomSet(500, 13, VectorQuantizationEnum.Q8, 27, out vectors);
                set.SetAttributes(VectorKit.Name("e5"), Encoding.UTF8.GetBytes("{\"a\":5}"));
                set.Upsert(vectors[0], VectorKit.Name("e9"), Array.Empty<byte>(), 200);
                byte[] bytes = ValueSnapshotCodec.Encode(VectorSetEnvelopeCodec.ToEnvelope(set));
                VectorSetEnvelope env = (VectorSetEnvelope)ValueSnapshotCodec.Decode(bytes);
                VectorSet back = VectorSetEnvelopeCodec.FromEnvelope(env, 2)!;
                Check.Equal(String.Join(",", set.Graph.Nodes.Select(n => n.Id)), String.Join(",", back.Graph.Nodes.Select(n => n.Id)), "ids and order");
                foreach (HnswNode n in set.Graph.Nodes)
                {
                    HnswNode? r;
                    back.TryGet(n.Element, out r);
                    Check.Equal(Convert.ToBase64String(n.Vector), Convert.ToBase64String(r!.Vector), "stored bytes");
                    Check.Equal(n.L2, r.L2, "l2");
                    Check.Equal(n.QuantsRange, r.QuantsRange, "range");
                    Check.Equal(n.Attributes == null ? "-" : Convert.ToBase64String(n.Attributes), r.Attributes == null ? "-" : Convert.ToBase64String(r.Attributes), "attributes");
                }
                Check.Equal(set.AttributeCount, back.AttributeCount, "attribute count with an empty attribute");
            }));
        }

        private static string Describe(VectorSimilarityResult r)
        {
            return String.Join(";", r.Items.Select(i => VectorKit.Text(i.Element) + "=" + i.Score.ToString("R", CultureInfo.InvariantCulture) + "/" + (i.Attributes == null ? "-" : VectorKit.Text(i.Attributes))));
        }

        #endregion

        #region Parity

        private static void AddParityCases(List<TestCaseDescriptor> cases)
        {
            int n = 0;
            foreach (VectorCaptureCase capture in VectorCaptures.Cases)
            {
                n++;
                string id = "T-VEC-P" + n.ToString("D2", CultureInfo.InvariantCulture);
                VectorCaptureCase c = capture;
                cases.Add(VectorKit.Async(id, "Redis 8.12.1 parity, RESP2 and RESP3: " + c.Name, async () =>
                {
                    await VectorKit.ReplayAsync(c, ReplyProtocolEnum.Resp2).ConfigureAwait(false);
                    await VectorKit.ReplayAsync(c, ReplyProtocolEnum.Resp3).ConfigureAwait(false);
                }));
            }
        }

        #endregion

        #region Skipped

        private static void AddSkippedCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(VectorKit.Skipped("T-VEC-40", "Memory engine: V* commands over RESP2 and RESP3 match the captured Redis replies"));
            cases.Add(VectorKit.Skipped("T-VEC-41", "Durable engine: V* commands over RESP2 and RESP3 match the captured Redis replies"));
            cases.Add(VectorKit.Skipped("T-VEC-42", "Durable graph cache rebuilt after a write on another node (2N)"));
            cases.Add(VectorKit.Skipped("T-VEC-43", "Durable exact scan below Storage.VectorExactScanThreshold"));
            cases.Add(VectorKit.Skipped("T-VEC-44", "Concurrent VADD from 200 connections (2N)"));
            cases.Add(VectorKit.Skipped("T-VEC-45", "Keyspace events and object notifications for VADD, VREM, VSETATTR"));
            cases.Add(VectorKit.Skipped("T-VEC-46", "WRONGTYPE across types and TYPE replies vectorset"));
            cases.Add(VectorKit.Skipped("T-VEC-47", "Memory accounting and eviction of vector sets"));
            cases.Add(VectorKit.Skipped("T-VEC-48", "REST envelope read and write of a vector set in both modes"));
        }

        #endregion
    }
}
