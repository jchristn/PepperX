namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.DataTypes.Search.Index;
    using Touchstone.Core;

    /// <summary>
    /// T-SSC-50 to T-SSC-56 (PF8): the hybrid query pre-filter tested inside the KNN scan, and numeric range counts
    /// from a sorted snapshot. Each query runs twice on the same index, with the filter probed per document during the scan and with the filter evaluated in full
    /// first (the path before PF8), and the hits must be the same hit for hit: key, document id, exact score,
    /// explanation, and the whole record tree (so yields and scorer inputs match). The hits are also checked against
    /// a brute-force ground truth: the K nearest of the filter's documents by distance, ties by document id.
    /// Vectors are drawn from a small grid, so equal distances are common and tie-breaking is exercised throughout.
    /// </summary>
    internal static class SearchHybridFilterCases
    {
        #region Private-Members

        private const string Suite = "SearchScoring";

        private static readonly string[] _Words = new string[] { "alpha", "beta", "gamma", "delta" };

        private static readonly string[] _Scorers = new string[] { "BM25STD", "DISMAX", "TFIDF" };

        private static readonly string[] _Selective = new string[]
        {
            "(@c:{c3} @p:[10 30])=>[KNN 5 @v $B]",
            "(@c:{c3})=>[KNN 10 @v $B]",
            "(@c:{c3} @p:[10 12])=>[KNN 50 @v $B]",
            "(alpha @c:{c2})=>[KNN 7 @v $B]",
            "(@t:(beta|gamma) @p:[0 50])=>[KNN 7 @v $B]",
            "(@c:{c4} -alpha)=>[KNN 8 @v $B]",
            "(@g:{G1})=>[KNN 6 @v $B]",
            "(@c:{c1|c7} @p:[(20 60])=>[KNN 9 @v $B]"
        };

        private static readonly string[] _NonSelective = new string[]
        {
            "(@p:[20 60])=>[KNN 10 @v $B]",
            "(@p:[(20 60])=>[KNN 10 @v $B]",
            "(-@c:{c3})=>[KNN 10 @v $B]",
            "(alpha)=>[KNN 7 @v $B]",
            "(alpha ~beta)=>[KNN 7 @v $B]",
            "(@c:{c4} | @p:[90 99])=>[KNN 8 @v $B]",
            "(alpha | @c:{c5})=>[KNN 12 @v $B]",
            "(@c:{c3})=>[KNN 6 @v $B EF_RUNTIME 50]",
            "(@c:{c3})=>[KNN 6 @v $B AS dist]",
            "(@c:{c3})=>[KNN 0 @v $B]"
        };

        private static readonly string[] _EmptyFilters = new string[]
        {
            "(@c:{nosuch})=>[KNN 10 @v $B]",
            "(@p:[1000 2000])=>[KNN 10 @v $B]",
            "(@c:{c1} @c:{nosuch})=>[KNN 10 @v $B]",
            "(@g:{g1})=>[KNN 10 @v $B]",
            "(nosuchword)=>[KNN 10 @v $B]",
            "(@p:[(50 (50])=>[KNN 10 @v $B]"
        };

        private static readonly string[] _AllDocuments = new string[]
        {
            "(*)=>[KNN 10 @v $B]",
            "(@p:[-inf +inf])=>[KNN 10 @v $B]",
            "(@c:{c0|c1|c2|c3|c4|c5|c6|c7|c8|c9|cx})=>[KNN 10 @v $B]",
            "(-@c:{nosuch})=>[KNN 10 @v $B]",
            "(~alpha)=>[KNN 10 @v $B]",
            "(*)=>[KNN 2000 @v $B]"
        };

        // Shapes the probe leaves to the full evaluation (prefix, exact phrase): they must still agree.
        private static readonly string[] _NotProbed = new string[]
        {
            "(al*)=>[KNN 6 @v $B]",
            "(\"alpha beta\")=>[KNN 6 @v $B]",
            "(@c:{c1*})=>[KNN 6 @v $B]"
        };

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add the cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-SSC-50", "Hybrid KNN with a selective prefilter: the probed scan returns the same hits, scores, explanations, and records as the full prefilter evaluation, and the brute-force K nearest", () => Compare(_Selective)));
            cases.Add(Fixed("T-SSC-51", "Hybrid KNN with a non-selective prefilter (numeric alone, negation, optional, unions, EF_RUNTIME, AS, K 0): the same as the full evaluation and the ground truth", () => Compare(_NonSelective)));
            cases.Add(Fixed("T-SSC-52", "Hybrid KNN with a prefilter that matches nothing: no hits on either path", () => Compare(_EmptyFilters)));
            cases.Add(Fixed("T-SSC-53", "Hybrid KNN with a prefilter that matches every document, and K above the document count: the same as an unfiltered KNN", AllDocuments));
            cases.Add(Fixed("T-SSC-54", "Hybrid KNN after updates and deletes: both paths and the ground truth agree, and moved or deleted documents leave the filter", Churn));
            cases.Add(Fixed("T-SSC-55", "Hybrid KNN prefilters the probe does not cover (prefix, exact phrase, tag prefix, SLOP, INORDER) take the full evaluation and agree", NotProbed));
            cases.Add(Fixed("T-SSC-56", "Numeric range counts from a sorted snapshot equal the counted range walk (bounds, duplicates, signed zeros, infinities, NaN), and records are unchanged before and after a write drops it", NumericSnapshot));
        }

        #endregion

        #region Cases

        private static void Compare(string[] queries)
        {
            // With one numeric value per document an intersection evaluates its numeric range against its other
            // children's documents; with two values in some documents it evaluates the range in full.
            foreach (bool multiValued in new bool[] { true, false })
            {
                HybridTestCorpus corpus = new HybridTestCorpus(500, 17, multiValued);
                foreach (string q in queries) CheckQuery(corpus, q, -1, false, -1);
            }
        }

        private static void NumericSnapshot()
        {
            // The snapshot counts what QueryNumericFilter.Matches accepts, over duplicates, signed zeros, and
            // infinities, for inclusive, exclusive, infinite, and NaN bounds.
            Random random = new Random(5);
            double[] pool = new double[] { Double.NegativeInfinity, -3, -1.5, -0.0, 0.0, 1, 2, 2, 2, 3.25, 7, 7, 1e9, Double.PositiveInfinity };
            for (int round = 0; round < 40; round++)
            {
                SortedSet<KeyValuePair<double, long>> numbers = new SortedSet<KeyValuePair<double, long>>(Comparer<KeyValuePair<double, long>>.Create((a, b) =>
                {
                    int c = a.Key.CompareTo(b.Key);
                    return c != 0 ? c : a.Value.CompareTo(b.Value);
                }));
                int n = random.Next(30);
                for (int i = 0; i < n; i++) numbers.Add(new KeyValuePair<double, long>(pool[random.Next(pool.Length)], i + 1));
                SearchNumericSnapshot snapshot = new SearchNumericSnapshot(numbers);
                Check.Equal(numbers.Count, snapshot.Count, "snapshot size");
                double[] bounds = new double[] { Double.NegativeInfinity, -2, -0.0, 0.0, 1, 2, 2.5, 7, 1e9, Double.PositiveInfinity, Double.NaN };
                foreach (double min in bounds)
                {
                    foreach (double max in bounds)
                    {
                        foreach (int flags in new int[] { 0, 1, 2, 3 })
                        {
                            QueryNumericFilter nf = new QueryNumericFilter();
                            nf.Min = min;
                            nf.Max = max;
                            nf.MinInclusive = (flags & 1) == 0;
                            nf.MaxInclusive = (flags & 2) == 0;
                            long expected = 0;
                            foreach (KeyValuePair<double, long> kv in numbers) if (nf.Matches(kv.Key)) expected++;
                            Check.Equal(expected, snapshot.CountMatching(nf), "count in " + (nf.MinInclusive ? "[" : "(") + min.ToString("R", CultureInfo.InvariantCulture) + " " + max.ToString("R", CultureInfo.InvariantCulture) + (nf.MaxInclusive ? "]" : ")"));
                        }
                    }
                }
            }

            // Through the index: an intersection's records (child order follows the numeric count) are the same
            // whether the count walks the range or reads a snapshot, before and after updates and deletes.
            string[] filters = new string[]
            {
                "@c:{c3} @p:[10 30]", "@c:{c3} @p:[(10 30]", "@c:{c3} @p:[10 (30]", "@c:{c1|c2} @p:[-inf 50]",
                "@c:{c1} @p:[(50 +inf]", "@p:[20 20] @c:{c4}", "alpha @p:[0 99]", "@c:{c5} @p:[0 3]", "@c:{cx} @p:[-inf +inf]", "@p:[0 9] @c:{c1|c2|c3}", "alpha @p:[0 20]", "@c:{c0|c1|c2|c3|c4|c5} @p:[(40 (50]"
            };
            foreach (bool churn in new bool[] { false, true })
            {
                foreach (string filter in filters)
                {
                    // Each walked count runs on a fresh corpus, which has no snapshot yet.
                    string label = filter + (churn ? " after churn" : "");
                    HybridTestCorpus snapped = SnapshotCorpus(churn);
                    // A full-range count walks every value of the field, which builds its snapshot.
                    Evaluate(snapped.Index, "@c:{c1} @p:[-inf +inf]");
                    Check.Equal(Evaluate(SnapshotCorpus(churn).Index, filter), Evaluate(snapped.Index, filter), label + ": records");
                    string hybrid = "(" + filter + ")=>[KNN 5 @v $B]";
                    Check.Equal(Evaluate(SnapshotCorpus(churn).Index, hybrid), Evaluate(snapped.Index, hybrid), label + ": hybrid records");
                    // A write drops the snapshot: the next count walks again and still agrees.
                    snapped.PutFixed(2000, "alpha", "c3", "15", new float[] { 1, 1, 1, 1 });
                    HybridTestCorpus walked = SnapshotCorpus(churn);
                    walked.PutFixed(2000, "alpha", "c3", "15", new float[] { 1, 1, 1, 1 });
                    Check.Equal(Evaluate(walked.Index, filter), Evaluate(snapped.Index, filter), label + ": records after a write");
                }
            }
        }

        private static void AllDocuments()
        {
            HybridTestCorpus corpus = new HybridTestCorpus(400, 23);
            foreach (string q in _AllDocuments) CheckQuery(corpus, q, -1, false, -1);

            // A filter matching every document ranks as no filter, apart from the record tree.
            foreach (string q in new string[] { "(*)=>[KNN 10 @v $B]", "(@p:[-inf +inf])=>[KNN 10 @v $B]" })
            {
                for (int v = 0; v < 4; v++)
                {
                    byte[] blob = HybridTestCorpus.Blob(new float[] { v % 3, 1, (v + 1) % 3, 2 });
                    string filtered = Ids(corpus.Index, Parse(corpus.Index, q, blob), Request("BM25STD", false, -1), true);
                    string plain = Ids(corpus.Index, Parse(corpus.Index, "*=>[KNN 10 @v $B]", blob), Request("BM25STD", false, -1), true);
                    if (q.StartsWith("(*)", StringComparison.Ordinal)) Check.Equal(plain, filtered, q + " ranks as an unfiltered KNN");
                    else Check.True(filtered.Length > 0, q + " has hits");
                }
            }
        }

        private static void Churn()
        {
            HybridTestCorpus corpus = new HybridTestCorpus(400, 31);
            Random random = new Random(77);
            for (int step = 0; step < 1500; step++)
            {
                int i = random.Next(440);
                if (random.Next(4) == 0) corpus.Remove(i);
                else corpus.Put(i, random);
            }
            List<string> all = new List<string>();
            all.AddRange(_Selective);
            all.AddRange(_NonSelective);
            all.AddRange(_EmptyFilters);
            all.AddRange(_AllDocuments);
            foreach (string q in all) CheckQuery(corpus, q, -1, false, -1);

            // A document moved out of c3 and a deleted one are no longer returned; a document moved in is.
            MemorySearchIndex idx = corpus.Index;
            byte[] at = HybridTestCorpus.Blob(new float[] { 0.3f, 0.3f, 0.3f, 0.3f });
            string q3 = "(@c:{c3})=>[KNN 3 @v $B]";
            corpus.PutFixed(1000, "alpha", "c3", "5", new float[] { 0.3f, 0.3f, 0.3f, 0.3f });
            corpus.PutFixed(1001, "alpha", "c3", "5", new float[] { 0.3f, 0.3f, 0.3f, 0.3f });
            corpus.PutFixed(1002, "alpha", "c3", "5", new float[] { 0.3f, 0.3f, 0.3f, 0.3f });
            Check.Equal(HybridTestCorpus.Key(1000) + "," + HybridTestCorpus.Key(1001) + "," + HybridTestCorpus.Key(1002), Ids(idx, Parse(idx, q3, at), Request("BM25STD", false, -1), false), "three exact matches in id order");
            corpus.PutFixed(1001, "alpha", "c4", "5", new float[] { 0.3f, 0.3f, 0.3f, 0.3f });
            corpus.Remove(1000);
            string after = Ids(idx, Parse(idx, q3, at), Request("BM25STD", false, -1), false);
            Check.True(after.StartsWith(HybridTestCorpus.Key(1002) + ",", StringComparison.Ordinal), "the remaining exact match first: " + after);
            Check.False(after.Contains(HybridTestCorpus.Key(1000), StringComparison.Ordinal), "the deleted document is gone");
            Check.False(after.Contains(HybridTestCorpus.Key(1001), StringComparison.Ordinal), "the document moved to c4 is gone");
            corpus.PutFixed(1001, "alpha", "c3", "5", new float[] { 0.3f, 0.3f, 0.3f, 0.3f });
            Check.Equal(HybridTestCorpus.Key(1002) + "," + HybridTestCorpus.Key(1001), Ids(idx, Parse(idx, "(@c:{c3})=>[KNN 2 @v $B]", at), Request("BM25STD", false, -1), false), "moved back in, it ranks behind its tie (a new id)");
            CheckQuery(corpus, q3, -1, false, -1);
        }

        private static void NotProbed()
        {
            HybridTestCorpus corpus = new HybridTestCorpus(400, 41);
            foreach (string q in _NotProbed) CheckQuery(corpus, q, -1, false, -1);
            CheckQuery(corpus, "(alpha @c:{c2})=>[KNN 7 @v $B]", 2, false, -1);
            CheckQuery(corpus, "(alpha @c:{c2})=>[KNN 7 @v $B]", -1, true, -1);
            CheckQuery(corpus, "(@c:{c2} @p:[0 50])=>[KNN 7 @v $B]", -1, true, 3);
        }

        #endregion

        #region Helpers

        private static HybridTestCorpus SnapshotCorpus(bool churn)
        {
            HybridTestCorpus corpus = new HybridTestCorpus(300, 61, false);
            if (!churn) return corpus;
            Random random = new Random(62);
            for (int step = 0; step < 600; step++)
            {
                int i = random.Next(320);
                if (random.Next(3) == 0) corpus.Remove(i);
                else corpus.Put(i, random);
            }
            return corpus;
        }

        /// <summary>
        /// Every record of a query (the plan's root evaluated without scoring), described in id order.
        /// </summary>
        private static string Evaluate(MemorySearchIndex idx, string query)
        {
            QueryPlan plan = Parse(idx, query, HybridTestCorpus.Blob(new float[] { 1, 0, 2, 1 }));
            MemorySearchRequest req = new MemorySearchRequest();
            req.FieldMask = plan.FieldMask;
            StringBuilder sb = new StringBuilder();
            foreach (SearchIndexResult r in idx.Evaluate(plan.Root, req).Values) sb.Append(Describe(r)).Append('\n');
            return sb.ToString();
        }

        /// <summary>
        /// Run a query for several query vectors, scorers, EXPLAINSCORE, and tops, with the probe on and off, and
        /// against the ground truth.
        /// </summary>
        private static void CheckQuery(HybridTestCorpus corpus, string query, int slop, bool inOrder, int onlyTop)
        {
            MemorySearchIndex idx = corpus.Index;
            List<float[]> probes = new List<float[]>
            {
                new float[] { 0, 0, 0, 0 },
                new float[] { 1, 1, 1, 1 },
                new float[] { 2, 0, 1, 2 },
                new float[] { 0.5f, 1.5f, 0.25f, 2 }
            };
            foreach (float[] probe in probes)
            {
                byte[] blob = HybridTestCorpus.Blob(probe);
                QueryPlan plan = Parse(idx, query, blob);
                string label = query + " at [" + String.Join(" ", Array.ConvertAll(probe, f => f.ToString("R", CultureInfo.InvariantCulture))) + "]";
                foreach (string scorer in _Scorers)
                {
                    foreach (bool explain in new bool[] { false, true })
                    {
                        foreach (int top in new int[] { -1, 0, 1, 3, 1000 })
                        {
                            if (onlyTop >= 0 && top != onlyTop) continue;
                            MemorySearchRequest req = Request(scorer, explain, top);
                            req.FieldMask = plan.FieldMask;
                            req.Slop = slop;
                            req.InOrder = inOrder;
                            CompareProbe(idx, plan, req, label + " " + scorer + (explain ? " explain" : "") + " top " + top.ToString(CultureInfo.InvariantCulture));
                        }
                    }
                }
                MemorySearchRequest truthReq = Request("BM25STD", false, -1);
                truthReq.FieldMask = plan.FieldMask;
                truthReq.Slop = slop;
                truthReq.InOrder = inOrder;
                CheckTruth(corpus, plan, truthReq, probe, label);
            }
        }

        private static void CompareProbe(MemorySearchIndex idx, QueryPlan plan, MemorySearchRequest req, string label)
        {
            long probedTotal;
            long fullTotal;
            idx.ProbeVectorFilters = true;
            List<MemorySearchHit> probed = idx.Search(plan.Root, req, out probedTotal);
            idx.ProbeVectorFilters = false;
            List<MemorySearchHit> full;
            try
            {
                full = idx.Search(plan.Root, req, out fullTotal);
            }
            finally
            {
                idx.ProbeVectorFilters = true;
            }
            Check.Equal(fullTotal, probedTotal, label + ": total");
            Check.Equal(full.Count, probed.Count, label + ": hits");
            for (int i = 0; i < Math.Min(full.Count, probed.Count); i++)
            {
                string each = label + ", hit " + i.ToString(CultureInfo.InvariantCulture);
                Check.Equal(full[i].Document.Key, probed[i].Document.Key, each + " key");
                Check.Equal(full[i].Document.DocId, probed[i].Document.DocId, each + " id");
                Check.True(full[i].Score == probed[i].Score, each + " score " + full[i].Score.ToString("R", CultureInfo.InvariantCulture) + " vs " + probed[i].Score.ToString("R", CultureInfo.InvariantCulture));
                Check.Equal(Describe(full[i].Result), Describe(probed[i].Result), each + " record");
                if (req.ExplainScore) Check.Equal(full[i].Explanation!.ToString(), probed[i].Explanation!.ToString(), each + " explanation");
            }
        }

        /// <summary>
        /// The K nearest (or, for a range, every document within the radius) of the filter's documents by distance,
        /// ties by document id, computed here from the filter's full evaluation and the stored vectors.
        /// </summary>
        private static void CheckTruth(HybridTestCorpus corpus, QueryPlan plan, MemorySearchRequest req, float[] probe, string label)
        {
            MemorySearchIndex idx = corpus.Index;
            QueryNode? vector = FindVector(plan.Root);
            Check.True(vector != null && vector.Vector != null, label + ": a vector node");
            QueryVectorFilter vf = vector!.Vector!;
            SearchFieldDefinition field = idx.Definition.GetField("v")!;
            double[] query = MemorySearchIndex.DecodeVector(HybridTestCorpus.Blob(probe), field.VectorType, field.VectorDimension)!;
            List<long> ids = new List<long>();
            if (vector.Children.Count > 0)
            {
                MemorySearchRequest filterReq = new MemorySearchRequest();
                filterReq.FieldMask = req.FieldMask;
                filterReq.Slop = req.Slop;
                filterReq.InOrder = req.InOrder;
                ids.AddRange(idx.Evaluate(vector.Children[0], filterReq).Keys);
            }
            else
            {
                foreach (SearchDocumentMetadata md in idx.Documents()) ids.Add(md.DocId);
            }
            List<KeyValuePair<long, double>> expected = new List<KeyValuePair<long, double>>();
            foreach (long id in ids)
            {
                SearchDocumentMetadata md = idx.GetDocument(id)!;
                byte[]? blob;
                if (!corpus.Vectors.TryGetValue(md.Key, out blob)) continue;
                double[] v = MemorySearchIndex.DecodeVector(blob, field.VectorType, field.VectorDimension)!;
                expected.Add(new KeyValuePair<long, double>(id, SearchVectorDistance.Compute(field.VectorDistanceMetric, query, v, true)));
            }
            expected.Sort(Nearest);
            if (vf.Knn && expected.Count > vf.K) expected.RemoveRange((int)vf.K, expected.Count - (int)vf.K);

            idx.ProbeVectorFilters = true;
            List<MemorySearchHit> hits = idx.Search(plan.Root, req);
            List<KeyValuePair<long, double>> actual = new List<KeyValuePair<long, double>>();
            foreach (MemorySearchHit h in hits)
            {
                SearchIndexResult? metric = FindMetric(h.Result);
                Check.True(metric != null, label + ": hit " + h.Document.Key + " has a distance");
                actual.Add(new KeyValuePair<long, double>(h.Document.DocId, metric!.Value));
            }
            actual.Sort(Nearest);
            Check.Equal(Pairs(expected), Pairs(actual), label + ": the brute-force nearest (recall 1)");
        }

        private static int Nearest(KeyValuePair<long, double> a, KeyValuePair<long, double> b)
        {
            int c = a.Value.CompareTo(b.Value);
            return c != 0 ? c : a.Key.CompareTo(b.Key);
        }

        private static string Pairs(List<KeyValuePair<long, double>> list)
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<long, double> kv in list)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(kv.Key.ToString(CultureInfo.InvariantCulture)).Append('@').Append(kv.Value.ToString("R", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Keys of a query's hits, sorted by distance then document id when <paramref name="byDistance"/> is set,
        /// otherwise in that order too (KNN hits all score alike under BM25STD, ties by id).
        /// </summary>
        private static string Ids(MemorySearchIndex idx, QueryPlan plan, MemorySearchRequest req, bool byDistance)
        {
            req.FieldMask = plan.FieldMask;
            List<MemorySearchHit> hits = idx.Search(plan.Root, req);
            List<KeyValuePair<long, double>> ranked = new List<KeyValuePair<long, double>>();
            Dictionary<long, string> keys = new Dictionary<long, string>();
            foreach (MemorySearchHit h in hits)
            {
                SearchIndexResult? metric = FindMetric(h.Result);
                ranked.Add(new KeyValuePair<long, double>(h.Document.DocId, metric != null ? metric.Value : 0));
                keys[h.Document.DocId] = h.Document.Key;
            }
            ranked.Sort(Nearest);
            List<string> list = new List<string>();
            foreach (KeyValuePair<long, double> kv in ranked) list.Add(byDistance ? keys[kv.Key] + "@" + kv.Value.ToString("R", CultureInfo.InvariantCulture) : keys[kv.Key]);
            return String.Join(",", list);
        }

        private static QueryNode? FindVector(QueryNode node)
        {
            if (node.Type == QueryNodeTypeEnum.Vector) return node;
            foreach (QueryNode c in node.Children)
            {
                QueryNode? found = FindVector(c);
                if (found != null) return found;
            }
            return null;
        }

        private static SearchIndexResult? FindMetric(SearchIndexResult r)
        {
            if (r.Kind == SearchResultKindEnum.Metric) return r;
            if (!r.HasChildren) return null;
            foreach (SearchIndexResult c in r.Children)
            {
                SearchIndexResult? found = FindMetric(c);
                if (found != null) return found;
            }
            return null;
        }

        private static string Describe(SearchIndexResult r)
        {
            StringBuilder sb = new StringBuilder();
            Describe(r, sb);
            return sb.ToString();
        }

        private static void Describe(SearchIndexResult r, StringBuilder sb)
        {
            sb.Append('(').Append(r.Kind.ToString()).Append(' ').Append(r.DocId.ToString(CultureInfo.InvariantCulture))
                .Append(" f=").Append(r.Frequency.ToString(CultureInfo.InvariantCulture))
                .Append(" w=").Append(r.Weight.ToString("R", CultureInfo.InvariantCulture))
                .Append(" m=").Append(r.FieldMask.ToString(CultureInfo.InvariantCulture))
                .Append(" t=").Append(r.Term ?? "-")
                .Append(" idf=").Append(r.Idf.ToString("R", CultureInfo.InvariantCulture))
                .Append(" bidf=").Append(r.Bm25Idf.ToString("R", CultureInfo.InvariantCulture))
                .Append(" v=").Append(r.Value.ToString("R", CultureInfo.InvariantCulture))
                .Append(" y=").Append(r.YieldName ?? "-");
            if (r.Offsets != null)
            {
                sb.Append(" o=");
                foreach (int o in r.Offsets) sb.Append(o.ToString(CultureInfo.InvariantCulture)).Append(';');
            }
            if (r.HasChildren) foreach (SearchIndexResult c in r.Children) Describe(c, sb);
            sb.Append(')');
        }

        private static QueryPlan Parse(MemorySearchIndex idx, string query, byte[] blob)
        {
            SearchQueryOptions o = new SearchQueryOptions();
            o.Dialect = 2;
            o.Parameters["B"] = blob;
            return QueryParser.Parse(query, idx.Definition, o);
        }

        private static MemorySearchRequest Request(string scorer, bool explain, int top)
        {
            MemorySearchRequest req = new MemorySearchRequest();
            req.Scorer = scorer;
            req.ExplainScore = explain;
            req.Top = top;
            return req;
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
    }
}
