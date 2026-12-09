namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Search;
    using PepperX.Core.DataTypes.Search.Index;
    using Touchstone.Core;

    /// <summary>
    /// T-SSC-40 to T-SSC-48 (PF6): sorted-array postings and the bounded top-hits path of
    /// <see cref="MemorySearchIndex"/>. Each case compares the bounded result (<see cref="MemorySearchRequest.Top"/>)
    /// with the first hits of the full sort, hit for hit: key, document id, exact score, and explanation, with the
    /// total match count; ties are common by construction, so tie-breaking by document id is checked throughout.
    /// </summary>
    internal static class SearchTopHitsCases
    {
        #region Private-Members

        private const string Suite = "SearchScoring";

        private static readonly string[] _Words = new string[] { "alpha", "beta", "gamma", "delta", "omega" };

        private static readonly string[] _Scorers = new string[] { "BM25STD", "BM25", "TFIDF", "TFIDF.DOCNORM", "DISMAX", "DOCSCORE", "BM25STD.TANH", "BM25STD.NORM" };

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add the cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(Fixed("T-SSC-40", "Posting list: ascending appends only, removal leaves a cleared slot, trailing slots trim, compaction keeps order", PostingList));
            cases.Add(Fixed("T-SSC-41", "One term with LIMIT: the bounded heap returns exactly the first hits of the full sort and the full count, for every scorer and every top", SingleTerm));
            cases.Add(Fixed("T-SSC-42", "Several terms (intersection, union, phrase, negation, optional, prefix, wildcard) with LIMIT: the same hits, order, and count as the full sort", MultiTerm));
            cases.Add(Fixed("T-SSC-43", "Ties break by document id: equal scores rank in indexing order, and a re-indexed document moves behind its ties", Ties));
            cases.Add(Fixed("T-SSC-44", "Updates and deletes (enough to compact postings): every term searches as an index built fresh from the surviving documents", Churn));
            cases.Add(Fixed("T-SSC-45", "EXPLAINSCORE with LIMIT: the kept hits carry the same explanations as in the full sort", Explain));
            cases.Add(Fixed("T-SSC-46", "INFIELDS on one term: the direct postings path honors the field mask", FieldMask));
            cases.Add(Fixed("T-SSC-47", "Top 0 counts the matches and keeps no hit; an unknown term matches nothing", CountOnly));
            cases.Add(Fixed("T-SSC-48", "A term expanded to a union with an unindexed stem form takes the one-term path and ranks as the general evaluation does (weights, masks, both forms indexed)", ExpandedTerm));
        }

        #endregion

        #region Cases

        private static void PostingList()
        {
            SearchPostingList list = new SearchPostingList("t");
            for (long id = 1; id <= 40; id++) list.Append(Posting(id));
            Check.Equal(40, list.Count, "count after appends");
            Check.Equal(40, list.Length, "length after appends");
            bool threw = false;
            try
            {
                list.Append(Posting(40));
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            Check.True(threw, "an id not above the last is refused");
            threw = false;
            try
            {
                list.Append(Posting(3));
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            Check.True(threw, "an id below the last is refused");

            Check.True(list.Remove(5), "remove 5");
            Check.False(list.Remove(5), "remove 5 again");
            Check.False(list.Remove(99), "remove an unknown id");
            Check.Equal(39, list.Count, "count after one removal");
            Check.Equal(40, list.Length, "a removal in the middle leaves a cleared slot");
            Check.True(list.Get(5) == null, "5 is gone");
            Check.True(list.Get(6) != null && list.Get(6)!.DocId == 6, "6 is found");

            Check.True(list.Remove(40), "remove the last");
            Check.Equal(39, list.Length, "the last slot trims at once");
            Check.True(list.Remove(39), "remove the new last");
            Check.Equal(38, list.Length, "it trims too");

            // Clear ids 1..30 except 5 (already gone): once cleared slots outnumber live ones the list compacts.
            for (long id = 1; id <= 30; id++) if (id != 5) list.Remove(id);
            Check.Equal(8, list.Count, "ids 31 to 38 live");
            Check.True(list.Length <= 2 * list.Count, "compacted: " + list.Length.ToString(CultureInfo.InvariantCulture) + " slots for 8 postings");
            List<long> ids = new List<long>();
            foreach (SearchPostingSlot slot in list.Slots) if (slot.Posting != null) ids.Add(slot.DocId);
            Check.Equal("31,32,33,34,35,36,37,38", String.Join(",", ids), "order kept");
            list.Append(Posting(41));
            Check.True(list.Get(41) != null && list.Get(33) != null && list.Get(30) == null, "lookups after compaction");
            for (long id = 31; id <= 38; id++) list.Remove(id);
            list.Remove(41);
            Check.Equal(0, list.Count, "empty");
            Check.Equal(0, list.Length, "no slots in use");
            list.Append(Posting(50));
            Check.Equal(1, list.Count, "reusable after emptying");
        }

        private static void SingleTerm()
        {
            MemorySearchIndex idx = Corpus(400, 7);
            foreach (string word in _Words)
            {
                foreach (string scorer in _Scorers)
                {
                    CompareTops(idx, Tok(word), scorer, false, UInt128.MaxValue, word + " " + scorer);
                }
            }
        }

        private static void MultiTerm()
        {
            MemorySearchIndex idx = Corpus(400, 11);
            List<KeyValuePair<string, QueryNode>> queries = new List<KeyValuePair<string, QueryNode>>();
            queries.Add(new KeyValuePair<string, QueryNode>("alpha beta", Node(QueryNodeTypeEnum.Phrase, Tok("alpha"), Tok("beta"))));
            queries.Add(new KeyValuePair<string, QueryNode>("alpha|gamma", Node(QueryNodeTypeEnum.Union, Tok("alpha"), Tok("gamma"))));
            QueryNode exact = Node(QueryNodeTypeEnum.Phrase, Tok("beta"), Tok("delta"));
            exact.Exact = true;
            queries.Add(new KeyValuePair<string, QueryNode>("\"beta delta\"", exact));
            QueryNode slop = Node(QueryNodeTypeEnum.Phrase, Tok("omega"), Tok("alpha"));
            slop.MaxSlop = 2;
            queries.Add(new KeyValuePair<string, QueryNode>("omega alpha SLOP 2", slop));
            queries.Add(new KeyValuePair<string, QueryNode>("alpha -beta", Node(QueryNodeTypeEnum.Phrase, Tok("alpha"), Node(QueryNodeTypeEnum.Not, Tok("beta")))));
            queries.Add(new KeyValuePair<string, QueryNode>("gamma ~omega", Node(QueryNodeTypeEnum.Phrase, Tok("gamma"), Node(QueryNodeTypeEnum.Optional, Tok("omega")))));
            QueryNode prefix = new QueryNode(QueryNodeTypeEnum.Prefix);
            prefix.Term = "al";
            prefix.Prefix = true;
            queries.Add(new KeyValuePair<string, QueryNode>("al*", prefix));
            queries.Add(new KeyValuePair<string, QueryNode>("*", Node(QueryNodeTypeEnum.Wildcard)));
            foreach (KeyValuePair<string, QueryNode> q in queries)
            {
                QueryNode expanded = SearchQueryExpander.Expand(q.Value, idx.Definition, null);
                foreach (string scorer in _Scorers) CompareTops(idx, expanded, scorer, false, UInt128.MaxValue, q.Key + " " + scorer);
            }
        }

        private static void Ties()
        {
            MemorySearchIndex idx = new MemorySearchIndex(Definition());
            for (int i = 0; i < 30; i++) Add(idx, Key(i), "t", i % 3 == 0 ? "alpha alpha beta" : "alpha beta gamma");
            MemorySearchRequest req = new MemorySearchRequest();
            req.Top = 5;
            long total;
            List<MemorySearchHit> hits = idx.Search(Tok("alpha"), req, out total);
            Check.Equal(30L, total, "every document matches");
            Check.Equal(Key(0) + "," + Key(3) + "," + Key(6) + "," + Key(9) + "," + Key(12), Keys(hits), "the higher tie group first, in indexing order");

            // Re-indexing doc 3 with the same text gives it a new id: it now ranks last among its ties.
            Add(idx, Key(3), "t", "alpha alpha beta");
            req.Top = 10;
            hits = idx.Search(Tok("alpha"), req, out total);
            Check.Equal(30L, total, "still every document");
            Check.Equal(Key(0) + "," + Key(6) + "," + Key(9) + "," + Key(12) + "," + Key(15) + "," + Key(18) + "," + Key(21) + "," + Key(24) + "," + Key(27) + "," + Key(3), Keys(hits), "re-indexed document behind its ties");
            for (int k = 0; k <= 31; k++) CompareTop(idx, Tok("alpha"), "BM25STD", false, UInt128.MaxValue, k, "ties top " + k.ToString(CultureInfo.InvariantCulture));
        }

        private static void Churn()
        {
            Random random = new Random(1234);
            MemorySearchIndex idx = new MemorySearchIndex(Definition());
            Dictionary<string, string[]> live = new Dictionary<string, string[]>(StringComparer.Ordinal);
            for (int i = 0; i < 300; i++)
            {
                string[] fv = RandomFields(random);
                Add(idx, Key(i), fv);
                live[Key(i)] = fv;
            }
            for (int step = 0; step < 3000; step++)
            {
                string key = Key(random.Next(320));
                if (random.Next(4) == 0)
                {
                    idx.Remove(key);
                    live.Remove(key);
                }
                else
                {
                    string[] fv = RandomFields(random);
                    Add(idx, key, fv);
                    live[key] = fv;
                }
            }

            // A fresh index of the surviving documents, indexed in the churned index's id order, ranks the same.
            List<KeyValuePair<long, string>> order = new List<KeyValuePair<long, string>>();
            foreach (string key in live.Keys) order.Add(new KeyValuePair<long, string>(idx.GetDocument(key)!.DocId, key));
            order.Sort((a, b) => a.Key.CompareTo(b.Key));
            MemorySearchIndex fresh = new MemorySearchIndex(Definition());
            foreach (KeyValuePair<long, string> kv in order) Add(fresh, kv.Value, live[kv.Value]);
            Check.Equal(fresh.DocumentCount, idx.DocumentCount, "documents");
            Check.Equal(fresh.TermCount, idx.TermCount, "terms");
            Check.Equal(fresh.RecordCount, idx.RecordCount, "records");
            foreach (string word in _Words)
            {
                Check.Equal(fresh.DocumentFrequency(word), idx.DocumentFrequency(word), "document frequency of " + word);
                foreach (int top in new int[] { -1, 0, 1, 10, 1000 })
                {
                    MemorySearchRequest req = new MemorySearchRequest();
                    req.Top = top;
                    long totalChurned;
                    long totalFresh;
                    List<MemorySearchHit> a = idx.Search(Tok(word), req, out totalChurned);
                    List<MemorySearchHit> b = fresh.Search(Tok(word), req, out totalFresh);
                    Check.Equal(totalFresh, totalChurned, word + " total, top " + top.ToString(CultureInfo.InvariantCulture));
                    Check.Equal(Keys(b), Keys(a), word + " keys, top " + top.ToString(CultureInfo.InvariantCulture));
                    for (int i = 0; i < a.Count; i++) Check.True(a[i].Score == b[i].Score, word + " score " + i.ToString(CultureInfo.InvariantCulture));
                }
                CompareTops(idx, Tok(word), "BM25STD", false, UInt128.MaxValue, "churned " + word);
            }
            CompareTops(idx, SearchQueryExpander.Expand(Node(QueryNodeTypeEnum.Phrase, Tok("alpha"), Tok("gamma")), idx.Definition, null), "BM25STD", false, UInt128.MaxValue, "churned alpha gamma");
        }

        private static void Explain()
        {
            MemorySearchIndex idx = Corpus(120, 3);
            foreach (string scorer in _Scorers)
            {
                CompareTops(idx, Tok("beta"), scorer, true, UInt128.MaxValue, "beta " + scorer);
                CompareTops(idx, SearchQueryExpander.Expand(Node(QueryNodeTypeEnum.Union, Tok("beta"), Tok("omega")), idx.Definition, null), scorer, true, UInt128.MaxValue, "beta|omega " + scorer);
            }
        }

        private static void FieldMask()
        {
            MemorySearchIndex idx = Corpus(200, 5);
            UInt128 onlyT = idx.Definition.GetField("t")!.TextFieldBit();
            UInt128 onlyB = idx.Definition.GetField("b")!.TextFieldBit();
            foreach (string word in _Words)
            {
                CompareTops(idx, Tok(word), "BM25STD", false, onlyT, word + " in t");
                CompareTops(idx, Tok(word), "BM25STD", false, onlyB, word + " in b");
            }
            MemorySearchRequest req = new MemorySearchRequest();
            req.FieldMask = onlyB;
            long inB;
            idx.Search(Tok("alpha"), req, out inB);
            req.FieldMask = UInt128.MaxValue;
            long inAny;
            idx.Search(Tok("alpha"), req, out inAny);
            Check.True(inB > 0 && inB < inAny, "the mask narrows the matches: " + inB.ToString(CultureInfo.InvariantCulture) + " of " + inAny.ToString(CultureInfo.InvariantCulture));
        }

        private static void CountOnly()
        {
            MemorySearchIndex idx = Corpus(100, 9);
            MemorySearchRequest all = new MemorySearchRequest();
            long expected;
            List<MemorySearchHit> full = idx.Search(Tok("gamma"), all, out expected);
            Check.Equal((long)full.Count, expected, "full count");
            MemorySearchRequest none = new MemorySearchRequest();
            none.Top = 0;
            long total;
            Check.Equal(0, idx.Search(Tok("gamma"), none, out total).Count, "no hits kept");
            Check.Equal(expected, total, "one term counted");
            QueryNode both = SearchQueryExpander.Expand(Node(QueryNodeTypeEnum.Phrase, Tok("gamma"), Tok("delta")), idx.Definition, null);
            long bothFull;
            idx.Search(both, all, out bothFull);
            Check.Equal(0, idx.Search(both, none, out total).Count, "no hits kept for two terms");
            Check.Equal(bothFull, total, "two terms counted");
            none.Top = 10;
            Check.Equal(0, idx.Search(Tok("nosuchterm"), none, out total).Count, "unknown term");
            Check.Equal(0L, total, "unknown term count");
        }

        private static void ExpandedTerm()
        {
            MemorySearchIndex idx = Corpus(300, 13);
            UInt128 onlyB = idx.Definition.GetField("b")!.TextFieldBit();
            List<KeyValuePair<string, QueryNode>> queries = new List<KeyValuePair<string, QueryNode>>();
            queries.Add(new KeyValuePair<string, QueryNode>("alpha | +alpha", Node(QueryNodeTypeEnum.Union, Tok("alpha"), Tok("+alpha"))));
            queries.Add(new KeyValuePair<string, QueryNode>("+nosuch | beta", Node(QueryNodeTypeEnum.Union, Tok("+nosuch"), Tok("beta"))));
            QueryNode weighted = Node(QueryNodeTypeEnum.Union, Tok("gamma"), Tok("+gamma"));
            weighted.Children[0].Weight = 3.5;
            weighted.Weight = 0.25;
            queries.Add(new KeyValuePair<string, QueryNode>("weighted gamma", weighted));
            QueryNode masked = Node(QueryNodeTypeEnum.Union, Tok("delta"), Tok("+delta"));
            masked.FieldMask = onlyB;
            queries.Add(new KeyValuePair<string, QueryNode>("@b:(delta | +delta)", masked));
            QueryNode childMasked = Node(QueryNodeTypeEnum.Union, Tok("omega"), Tok("+omega"));
            childMasked.Children[0].FieldMask = onlyB;
            queries.Add(new KeyValuePair<string, QueryNode>("child mask omega", childMasked));
            queries.Add(new KeyValuePair<string, QueryNode>("alpha | beta (both indexed)", Node(QueryNodeTypeEnum.Union, Tok("alpha"), Tok("beta"))));
            queries.Add(new KeyValuePair<string, QueryNode>("+none | +nothing", Node(QueryNodeTypeEnum.Union, Tok("+none"), Tok("+nothing"))));
            foreach (KeyValuePair<string, QueryNode> q in queries)
            {
                // A phrase of one child evaluates to that child's set through the general path: the reference.
                QueryNode reference = Node(QueryNodeTypeEnum.Phrase, q.Value);
                foreach (string scorer in _Scorers)
                {
                    foreach (bool explain in new bool[] { false, true })
                    {
                        foreach (UInt128 mask in new UInt128[] { UInt128.MaxValue, onlyB })
                        {
                            string label = q.Key + " " + scorer + (explain ? " explain" : "") + (mask == onlyB ? " INFIELDS b" : "");
                            long fullTotal;
                            List<MemorySearchHit> full = idx.Search(reference, Request(scorer, explain, mask, -1), out fullTotal);
                            long allTotal;
                            List<MemorySearchHit> all = idx.Search(q.Value, Request(scorer, explain, mask, -1), out allTotal);
                            Check.Equal(fullTotal, allTotal, label + ": total of every hit");
                            Check.Equal(Keys(full), Keys(all), label + ": every hit");
                            foreach (int top in new int[] { 0, 1, 4, 10, full.Count, full.Count + 3 })
                            {
                                CompareTop(idx, q.Value, scorer, explain, mask, top, label, full, fullTotal);
                            }
                        }
                    }
                }
            }
        }

        #endregion

        #region Helpers

        private static void CompareTops(MemorySearchIndex idx, QueryNode root, string scorer, bool explain, UInt128 mask, string label)
        {
            MemorySearchRequest req = Request(scorer, explain, mask, -1);
            long fullTotal;
            List<MemorySearchHit> full = idx.Search(root, req, out fullTotal);
            Check.Equal((long)full.Count, fullTotal, label + ": full count");
            List<int> tops = new List<int> { 0, 1, 2, 3, 5, 10, 17, full.Count - 1, full.Count, full.Count + 1, full.Count + 50 };
            foreach (int top in tops)
            {
                if (top < 0) continue;
                CompareTop(idx, root, scorer, explain, mask, top, label, full, fullTotal);
            }
        }

        private static void CompareTop(MemorySearchIndex idx, QueryNode root, string scorer, bool explain, UInt128 mask, int top, string label)
        {
            long fullTotal;
            List<MemorySearchHit> full = idx.Search(root, Request(scorer, explain, mask, -1), out fullTotal);
            CompareTop(idx, root, scorer, explain, mask, top, label, full, fullTotal);
        }

        private static void CompareTop(MemorySearchIndex idx, QueryNode root, string scorer, bool explain, UInt128 mask, int top, string label, List<MemorySearchHit> full, long fullTotal)
        {
            string at = label + ", top " + top.ToString(CultureInfo.InvariantCulture);
            long total;
            List<MemorySearchHit> hits = idx.Search(root, Request(scorer, explain, mask, top), out total);
            Check.Equal(fullTotal, total, at + ": total");
            Check.Equal(Math.Min(top, full.Count), hits.Count, at + ": hits kept");
            for (int i = 0; i < hits.Count; i++)
            {
                string each = at + ", hit " + i.ToString(CultureInfo.InvariantCulture);
                Check.Equal(full[i].Document.Key, hits[i].Document.Key, each + " key");
                Check.Equal(full[i].Document.DocId, hits[i].Document.DocId, each + " id");
                Check.True(full[i].Score == hits[i].Score, each + " score " + full[i].Score.ToString("R", CultureInfo.InvariantCulture) + " vs " + hits[i].Score.ToString("R", CultureInfo.InvariantCulture));
                Check.Equal(full[i].Result.Frequency, hits[i].Result.Frequency, each + " frequency");
                Check.Equal(full[i].Result.Kind, hits[i].Result.Kind, each + " record kind");
                if (explain) Check.Equal(full[i].Explanation!.ToString(), hits[i].Explanation!.ToString(), each + " explanation");
                if (i > 0)
                {
                    int c = hits[i - 1].Score.CompareTo(hits[i].Score);
                    Check.True(c > 0 || (c == 0 && hits[i - 1].Document.DocId < hits[i].Document.DocId), each + " follows the default order");
                }
            }
        }

        private static MemorySearchRequest Request(string scorer, bool explain, UInt128 mask, int top)
        {
            MemorySearchRequest req = new MemorySearchRequest();
            req.Scorer = scorer;
            req.ExplainScore = explain;
            req.FieldMask = mask;
            req.Top = top;
            return req;
        }

        private static SearchIndexDefinition Definition()
        {
            SearchIndexDefinition def = new SearchIndexDefinition();
            def.Name = "pf6";
            def.Prefixes.Add("pf6:");
            def.ScoreField = "s";
            def.Fields.Add(Text("t", 0, 0, 1.0));
            def.Fields.Add(Text("b", 1, 1, 2.0));
            SearchFieldDefinition n = new SearchFieldDefinition();
            n.Name = "n";
            n.Path = "n";
            n.Index = 2;
            n.Type = SearchFieldTypeEnum.Numeric;
            def.Fields.Add(n);
            return def;
        }

        private static SearchFieldDefinition Text(string name, int index, int textId, double weight)
        {
            SearchFieldDefinition f = new SearchFieldDefinition();
            f.Name = name;
            f.Path = name;
            f.Index = index;
            f.Type = SearchFieldTypeEnum.Text;
            f.TextFieldId = textId;
            f.Weight = weight;
            return f;
        }

        /// <summary>
        /// Documents of one to four words from a five-word vocabulary in two weighted fields, with a few document
        /// scores: many documents share a score, so ties are everywhere.
        /// </summary>
        private static MemorySearchIndex Corpus(int count, int seed)
        {
            Random random = new Random(seed);
            MemorySearchIndex idx = new MemorySearchIndex(Definition());
            for (int i = 0; i < count; i++) Add(idx, Key(i), RandomFields(random));
            return idx;
        }

        private static string[] RandomFields(Random random)
        {
            List<string> fv = new List<string>();
            fv.Add("t");
            fv.Add(Words(random, 1 + random.Next(4)));
            if (random.Next(3) > 0)
            {
                fv.Add("b");
                fv.Add(Words(random, 1 + random.Next(3)));
            }
            fv.Add("n");
            fv.Add(random.Next(10).ToString(CultureInfo.InvariantCulture));
            if (random.Next(5) == 0)
            {
                fv.Add("s");
                fv.Add(random.Next(2) == 0 ? "0.5" : "0.25");
            }
            return fv.ToArray();
        }

        private static string Words(Random random, int count)
        {
            List<string> words = new List<string>();
            for (int i = 0; i < count; i++) words.Add(_Words[random.Next(_Words.Length)]);
            return String.Join(" ", words);
        }

        private static void Add(MemorySearchIndex idx, string key, params string[] fv)
        {
            HashSearchDocument doc = new HashSearchDocument(key);
            for (int i = 0; i + 1 < fv.Length; i += 2) doc.Set(fv[i], fv[i + 1]);
            string? error;
            long id = idx.Upsert(doc, out error);
            if (id == 0) throw new InvalidOperationException("indexing " + key + " failed: " + error);
        }

        private static SearchTermPosting Posting(long id)
        {
            SearchTermPosting p = new SearchTermPosting();
            p.DocId = id;
            p.Frequency = 1;
            return p;
        }

        private static string Key(int i)
        {
            return "pf6:" + i.ToString("D3", CultureInfo.InvariantCulture);
        }

        private static string Keys(List<MemorySearchHit> hits)
        {
            List<string> keys = new List<string>(hits.Count);
            foreach (MemorySearchHit h in hits) keys.Add(h.Document.Key);
            return String.Join(",", keys);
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
