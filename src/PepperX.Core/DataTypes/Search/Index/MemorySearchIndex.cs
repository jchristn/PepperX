namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes.Search.Scoring;

    /// <summary>
    /// An in-memory reference index for one <see cref="SearchIndexDefinition"/>: an inverted index of text terms
    /// (weighted frequencies, field masks, positions, document lengths) and per-document numeric, tag, geo, geoshape,
    /// vector, and missing-field data. <see cref="Search(QueryNode, MemorySearchRequest)"/> evaluates a <see cref="QueryNode"/> tree the way RediSearch
    /// 8.12.1's iterators do (including their reductions and child ordering, which the score explanations expose) and
    /// scores the matches with a <see cref="SearchScorer"/>. Documents get ids in insertion order; re-indexing a key
    /// gives it a new id, as in Redis.
    /// </summary>
    public sealed partial class MemorySearchIndex
    {
        #region Public-Members

        /// <summary>
        /// Definition.
        /// </summary>
        public SearchIndexDefinition Definition { get; }

        /// <summary>
        /// Number of indexed documents.
        /// </summary>
        public int DocumentCount => _Docs.Count;

        /// <summary>
        /// The highest document id assigned so far.
        /// </summary>
        public long MaxDocId { get; private set; } = 0;

        /// <summary>
        /// Sum of the indexed documents' lengths.
        /// </summary>
        public long TotalDocLength { get; private set; } = 0;

        /// <summary>
        /// Average document length (0 when empty).
        /// </summary>
        public double AverageDocLength => _Docs.Count == 0 ? 0 : (double)TotalDocLength / _Docs.Count;

        /// <summary>
        /// Estimated bytes held for the indexed documents (postings, field values, and 48 per document), the figure
        /// Memory mode charges against <c>maxmemory</c> and <c>FT.INFO</c> reports.
        /// </summary>
        public long EstimatedBytes { get; private set; } = 0;

        /// <summary>
        /// Number of distinct text terms.
        /// </summary>
        public int TermCount => _Terms.Count;

        /// <summary>
        /// Number of term postings (one per term per document), RediSearch's <c>num_records</c> for text.
        /// </summary>
        public long RecordCount { get; private set; } = 0;

        /// <summary>
        /// Shortest prefix, suffix, or infix pattern expanded (<c>MINPREFIX</c>, default 2).
        /// </summary>
        public int MinTermPrefix
        {
            get => _MinTermPrefix;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MinTermPrefix));
                _MinTermPrefix = value;
            }
        }

        /// <summary>
        /// Most terms a prefix, suffix, infix, fuzzy, or wildcard pattern expands to (<c>MAXEXPANSIONS</c>, default
        /// 200).
        /// </summary>
        public int MaxPrefixExpansions
        {
            get => _MaxPrefixExpansions;
            set
            {
                if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxPrefixExpansions));
                _MaxPrefixExpansions = value;
            }
        }

        /// <summary>
        /// Position gap between the values of a multi-value text field (<c>MULTI_TEXT_SLOP</c>, default 100).
        /// </summary>
        public int MultiTextOffsetDelta
        {
            get => _MultiTextOffsetDelta;
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MultiTextOffsetDelta));
                _MultiTextOffsetDelta = value;
            }
        }

        /// <summary>
        /// Whether each document's <see cref="SearchDocumentMetadata.Source"/> keeps the indexed document (default
        /// true). The engines turn this off so an index does not hold a second copy of every value.
        /// </summary>
        public bool RetainSources { get; set; } = true;

        /// <summary>
        /// Synonym lookup used while indexing: the group terms (<c>~id</c>) a token belongs to, each indexed at the
        /// token's position with its weight (as RediSearch's forward index does), or null when the index has no
        /// synonyms.
        /// </summary>
        public Func<string, IReadOnlyList<string>?>? Synonyms
        {
            get
            {
                return _Synonyms;
            }
            set
            {
                _Synonyms = value;
                _SynonymsVersion++;
            }
        }

        /// <summary>
        /// Whether a hybrid query's prefilter is tested per document inside the vector scan (PF8, default true).
        /// Off, the prefilter is evaluated in full first, as before; tests compare the two.
        /// </summary>
        internal bool ProbeVectorFilters { get; set; } = true;

        /// <summary>
        /// Whether re-indexing a document keeps what was read from values that did not change (default true). Off, every value
        /// is read again; tests compare the two.
        /// </summary>
        internal bool ReusesUnchanged { get; set; } = true;

        #endregion

        #region Private-Members

        private int _MinTermPrefix = 2;
        private int _MaxPrefixExpansions = 200;
        private int _MultiTextOffsetDelta = 100;
        private Func<string, IReadOnlyList<string>?>? _Synonyms = null;
        private int _SynonymsVersion = 0;

        // The id given last. While its document is in the index no other is behind it.
        private long _LastDocId = 0;
        private readonly SortedDictionary<long, SearchDocumentEntry> _Docs = new SortedDictionary<long, SearchDocumentEntry>();

        // The same documents by id, for point lookups: _Docs keeps id order for scans, but a lookup in it walks a
        // tree of every document, which dominated scoring a query's matches (one lookup each).
        private readonly Dictionary<long, SearchDocumentEntry> _DocsById = new Dictionary<long, SearchDocumentEntry>();
        private readonly Dictionary<string, long> _KeyToId = new Dictionary<string, long>(StringComparer.Ordinal);
        // Each term's postings in a sorted array (PF6.1); see SearchPostingList for the update strategy.
        private readonly Dictionary<string, SearchPostingList> _Terms = new Dictionary<string, SearchPostingList>(StringComparer.Ordinal);
        private readonly SortedSet<string> _TermList = new SortedSet<string>(StringComparer.Ordinal);
        // The terms of the document being built; reused, since documents are indexed under the write lock.
        private readonly Dictionary<string, SearchTermPosting> _BuildTerms = new Dictionary<string, SearchTermPosting>(StringComparer.Ordinal);
        private readonly Dictionary<int, SortedDictionary<string, SortedSet<long>>> _TagIndex = new Dictionary<int, SortedDictionary<string, SortedSet<long>>>();
        private readonly Dictionary<int, SortedSet<KeyValuePair<double, long>>> _NumericIndex = new Dictionary<int, SortedSet<KeyValuePair<double, long>>>();

        // Documents holding more than one indexed value in a numeric field, per field; while a field has none, the
        // documents matching a range can be counted from the sorted values without looking them up (M21).
        private readonly Dictionary<int, int> _NumericMultiValued = new Dictionary<int, int>();
        // Sorted-array snapshots of numeric fields for range counts (PF8), built once the range walks a field has
        // paid since it last changed add up to its size, and dropped when it changes. Queries share the index's read
        // lock, so these are guarded by their own lock; writes hold the write lock.
        private readonly object _NumericSnapshotSync = new object();
        private readonly Dictionary<int, SearchNumericSnapshot> _NumericSnapshots = new Dictionary<int, SearchNumericSnapshot>();
        private readonly Dictionary<int, long> _NumericWalked = new Dictionary<int, long>();

        // Sorted-array copies of tag values' document ids, walked by a hybrid query's KNN scan (PF8): built once
        // the walks of a set since it last changed add up to its size, dropped when it changes. Guarded as above.
        private readonly object _TagIdsSync = new object();
        private readonly Dictionary<SortedSet<long>, long[]> _TagIdArrays = new Dictionary<SortedSet<long>, long[]>(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<SortedSet<long>, long> _TagIdsWalked = new Dictionary<SortedSet<long>, long>(ReferenceEqualityComparer.Instance);
        private static readonly Comparer<KeyValuePair<long, double>> _FarthestFirst = Comparer<KeyValuePair<long, double>>.Create((a, b) => CompareDistance(b, a));

        private static readonly IComparer<KeyValuePair<double, long>> _NumericOrder = Comparer<KeyValuePair<double, long>>.Create((a, b) =>
        {
            int c = a.Key.CompareTo(b.Key);
            return c != 0 ? c : a.Value.CompareTo(b.Value);
        });

        private const double _StemTokenFactor = 0.2;

        // The record of every hit scored without one (MemorySearchRequest.KeepRecords off): a virtual record, which
        // yields nothing and holds no terms. Never changed.
        private static readonly SearchIndexResult _NoRecord = new SearchIndexResult();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="definition">Index definition.</param>
        public MemorySearchIndex(SearchIndexDefinition definition)
        {
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a key falls under the index's prefixes (every key when there are none).
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>True when covered.</returns>
        public bool CoversKey(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return Definition.CoversKey(key);
        }

        /// <summary>
        /// Index (or re-index) a document. On failure (for example a value that is not a number in a NUMERIC field)
        /// the document is left out of the index, as Redis does, and the reason is returned.
        /// </summary>
        /// <param name="document">Document.</param>
        /// <param name="error">Failure reason, or null.</param>
        /// <returns>The new document id, or 0 on failure.</returns>
        public long Upsert(ISearchDocument document, out string? error)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            SearchDocumentEntry? old = null;
            long oldId;
            if (_KeyToId.TryGetValue(document.Key, out oldId) && ReusesUnchanged) old = _DocsById[oldId];
            SearchDocumentEntry entry = new SearchDocumentEntry();
            _BuildTerms.Clear();
            bool sameText;
            if (!Build(document, entry, old, out sameText, out error))
            {
                _BuildTerms.Clear();
                Remove(document.Key);
                return 0;
            }
            MaxDocId++;
            if (sameText && old != null) return Replace(old, oldId, entry);
            Remove(document.Key);
            long id = MaxDocId;
            _LastDocId = id;
            entry.Metadata.DocId = id;
            entry.SynonymsVersion = _SynonymsVersion;
            string[] termKeys = new string[_BuildTerms.Count];
            SearchTermPosting[] termPostings = new SearchTermPosting[_BuildTerms.Count];
            int termIndex = 0;
            foreach (KeyValuePair<string, SearchTermPosting> kv in _BuildTerms)
            {
                kv.Value.DocId = id;
                kv.Value.Document = entry;
                kv.Value.TrimOffsets();
                SearchPostingList? postings;
                if (!_Terms.TryGetValue(kv.Key, out postings))
                {
                    postings = new SearchPostingList(kv.Key);
                    _Terms[kv.Key] = postings;
                    _TermList.Add(kv.Key);
                }
                postings.Append(kv.Value);
                // The posting list's own copy of the term, so every document holding it shares one string.
                termKeys[termIndex] = postings.Term;
                termPostings[termIndex] = kv.Value;
                termIndex++;
            }
            _BuildTerms.Clear();
            entry.SetTerms(termKeys, termPostings);
            AddValues(entry, id);
            _Docs[id] = entry;
            _DocsById[id] = entry;
            _KeyToId[document.Key] = id;
            TotalDocLength += entry.Metadata.DocLength;
            entry.TermBytes = EstimateTermBytes(entry);
            entry.Bytes = EstimateBytes(entry);
            EstimatedBytes += entry.Bytes;
            RecordCount += entry.TermCount;
            return id;
        }

        /// <summary>
        /// Remove a document.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>True when it was indexed.</returns>
        public bool Remove(string key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            long id;
            if (!_KeyToId.TryGetValue(key, out id)) return false;
            SearchDocumentEntry entry = _DocsById[id];
            foreach (string term in entry.TermKeys)
            {
                SearchPostingList postings = _Terms[term];
                postings.Remove(id);
                if (postings.Count == 0)
                {
                    _Terms.Remove(term);
                    _TermList.Remove(term);
                }
            }
            RemoveValues(entry, id);
            TotalDocLength -= entry.Metadata.DocLength;
            EstimatedBytes -= entry.Bytes;
            RecordCount -= entry.TermCount;
            _Docs.Remove(id);
            _DocsById.Remove(id);
            _KeyToId.Remove(key);
            return true;
        }

        /// <summary>
        /// A document's metadata by key, or null.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Metadata or null.</returns>
        public SearchDocumentMetadata? GetDocument(string key)
        {
            long id;
            if (key == null || !_KeyToId.TryGetValue(key, out id)) return null;
            return _DocsById[id].Metadata;
        }

        /// <summary>
        /// A document's metadata by id, or null.
        /// </summary>
        /// <param name="docId">Document id.</param>
        /// <returns>Metadata or null.</returns>
        public SearchDocumentMetadata? GetDocument(long docId)
        {
            SearchDocumentEntry? entry;
            return _DocsById.TryGetValue(docId, out entry) ? entry.Metadata : null;
        }

        /// <summary>
        /// Every indexed document in id order.
        /// </summary>
        /// <returns>Metadata.</returns>
        public IEnumerable<SearchDocumentMetadata> Documents()
        {
            foreach (SearchDocumentEntry e in _Docs.Values) yield return e.Metadata;
        }

        /// <summary>
        /// Every text term in the index (stems with <c>+</c> and phonetic codes with <c>&lt;</c> included), sorted.
        /// </summary>
        /// <returns>Terms.</returns>
        public IReadOnlyCollection<string> Terms()
        {
            return _TermList;
        }

        /// <summary>
        /// Number of documents holding a text term.
        /// </summary>
        /// <param name="term">Term.</param>
        /// <returns>Document frequency.</returns>
        public int DocumentFrequency(string term)
        {
            SearchPostingList? postings;
            return term != null && _Terms.TryGetValue(term, out postings) ? postings.Count : 0;
        }

        /// <summary>
        /// Whether the tag field at a schema position has a tag index: true once a document with a value in the field
        /// has been indexed, and still true after that document is removed, as in Redis.
        /// </summary>
        /// <param name="fieldIndex">Field position in the schema.</param>
        /// <returns>True when the field has a tag index.</returns>
        public bool HasTagIndex(int fieldIndex)
        {
            return _TagIndex.ContainsKey(fieldIndex);
        }

        /// <summary>
        /// The values of a tag field, sorted, with their document counts.
        /// </summary>
        /// <param name="fieldName">Tag field name.</param>
        /// <returns>Values.</returns>
        public IReadOnlyList<KeyValuePair<string, int>> TagValues(string fieldName)
        {
            List<KeyValuePair<string, int>> list = new List<KeyValuePair<string, int>>();
            SearchFieldDefinition? f = Definition.GetField(fieldName);
            SortedDictionary<string, SortedSet<long>>? values;
            if (f == null || !_TagIndex.TryGetValue(f.Index, out values)) return list;
            foreach (KeyValuePair<string, SortedSet<long>> kv in values) list.Add(new KeyValuePair<string, int>(kv.Key, kv.Value.Count));
            return list;
        }

        /// <summary>
        /// Evaluate a query tree without scoring: the match record per document id, in id order.
        /// </summary>
        /// <param name="root">Query root (already expanded, see <see cref="SearchQueryExpander"/>).</param>
        /// <param name="request">Options (slop, order, field mask).</param>
        /// <returns>Records by document id.</returns>
        public SortedDictionary<long, SearchIndexResult> Evaluate(QueryNode root, MemorySearchRequest request)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchEvalSet set = Eval(root, request, request.FieldMask, false);
            return set.Results;
        }

        /// <summary>
        /// Evaluate and score a query: hits by score descending, ties by document id ascending (Redis's default
        /// order without <c>SORTBY</c>).
        /// </summary>
        /// <param name="root">Query root (already expanded, see <see cref="SearchQueryExpander"/>).</param>
        /// <param name="request">Options.</param>
        /// <returns>Hits (the first <see cref="MemorySearchRequest.Top"/> when it is set).</returns>
        public List<MemorySearchHit> Search(QueryNode root, MemorySearchRequest request)
        {
            long total;
            return Search(root, request, out total);
        }

        /// <summary>
        /// Evaluate and score a query: hits by score descending, ties by document id ascending (Redis's default
        /// order without <c>SORTBY</c>). With <see cref="MemorySearchRequest.Top"/> set, only that many hits are
        /// kept, in a bounded heap, and the rest are counted without being kept or sorted; the hits returned are
        /// exactly the first of the full order. A query of one term is scored straight from the term's postings,
        /// without building a tree of results first.
        /// </summary>
        /// <param name="root">Query root (already expanded, see <see cref="SearchQueryExpander"/>).</param>
        /// <param name="request">Options.</param>
        /// <param name="total">Number of matching documents, whatever <see cref="MemorySearchRequest.Top"/> is.</param>
        /// <returns>Hits.</returns>
        public List<MemorySearchHit> Search(QueryNode root, MemorySearchRequest request, out long total)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchScorer scorer = SearchScorer.Get(request.Scorer) ?? throw new ArgumentException("Scoring function `" + request.Scorer + "` not found");
            SearchScoringContext ctx = new SearchScoringContext();
            ctx.DocumentCount = _Docs.Count;
            ctx.AverageDocLength = AverageDocLength;
            ctx.QueryPayload = request.Payload;
            ctx.TanhFactor = request.TanhFactor;

            // BM25STD.NORM divides every score by the highest, known only once all are scored, so it keeps them all.
            int top = scorer.NormalizeByMax ? -1 : request.Top;
            List<MemorySearchHit> hits;
            UInt128 mask;
            QueryNode? term = SingleTerm(root, request.FieldMask, out mask);
            if (term != null)
            {
                if (top >= 0) return SearchTermTop(term.Term, term.Weight, mask, request, scorer, ctx, top, out total);
                if (!request.KeepRecords)
                {
                    hits = ScoreTermAll(term.Term, term.Weight, mask, request, scorer, ctx);
                    total = hits.Count;
                }
                else
                {
                    List<SearchIndexResult> records = TermRecords(term.Term, term.Weight, mask);
                    total = records.Count;
                    hits = ScoreAll(records, request, scorer, ctx);
                }
            }
            else
            {
                SortedDictionary<long, SearchIndexResult> matched = Evaluate(root, request);
                total = matched.Count;
                if (top >= 0) return ScoreTop(matched.Values, request, scorer, ctx, top);
                hits = ScoreAll(matched.Values, request, scorer, ctx);
            }
            if (request.Top >= 0 && hits.Count > request.Top) hits.RemoveRange(request.Top, hits.Count - request.Top);
            return hits;
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The indexed keys.
        /// </summary>
        /// <returns>Keys.</returns>
        internal List<string> Keys()
        {
            return new List<string>(_KeyToId.Keys);
        }

        /// <summary>
        /// Whether a key is indexed.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>True when it is.</returns>
        internal bool Contains(string key)
        {
            return _KeyToId.ContainsKey(key);
        }

        #endregion

        #region Private-Methods-Indexing

        // Re-index a document whose text is the same: its terms stay. It gets behind all others, as every re-indexed document
        // does. If it is there already it keeps its id, and then its postings need no change at all.
        private long Replace(SearchDocumentEntry old, long oldId, SearchDocumentEntry entry)
        {
            long id = oldId == _LastDocId ? oldId : MaxDocId;
            RemoveValues(old, oldId);
            TotalDocLength += entry.Metadata.DocLength - old.Metadata.DocLength;
            entry.Metadata.DocId = id;
            old.TakeValues(entry);
            if (id != oldId)
            {
                _LastDocId = id;
                for (int i = 0; i < old.TermCount; i++)
                {
                    SearchPostingList postings = _Terms[old.TermKeys[i]];
                    postings.Remove(oldId);
                    old.TermPostings[i].DocId = id;
                    postings.Append(old.TermPostings[i]);
                }
                _Docs.Remove(oldId);
                _DocsById.Remove(oldId);
                _Docs[id] = old;
                _DocsById[id] = old;
                _KeyToId[old.Metadata.Key] = id;
            }
            AddValues(old, id);
            long bytes = EstimateBytes(old);
            EstimatedBytes += bytes - old.Bytes;
            old.Bytes = bytes;
            return id;
        }

        private void AddValues(SearchDocumentEntry entry, long id)
        {
            foreach (KeyValuePair<int, object> slot in entry.Slots())
            {
                string[]? tags = TagsOf(entry, slot.Key);
                if (tags == null) continue;
                SortedDictionary<string, SortedSet<long>>? values;
                if (!_TagIndex.TryGetValue(slot.Key, out values))
                {
                    values = new SortedDictionary<string, SortedSet<long>>(StringComparer.Ordinal);
                    _TagIndex[slot.Key] = values;
                }
                foreach (string tag in tags)
                {
                    SortedSet<long>? ids;
                    if (!values.TryGetValue(tag, out ids))
                    {
                        ids = new SortedSet<long>();
                        values[tag] = ids;
                    }
                    ids.Add(id);
                    InvalidateTagIds(ids);
                }
            }
            foreach (KeyValuePair<int, object> slot in entry.Slots())
            {
                double[]? nums = NumericsOf(entry, slot.Key);
                if (nums == null) continue;
                SortedSet<KeyValuePair<double, long>>? numbers;
                if (!_NumericIndex.TryGetValue(slot.Key, out numbers))
                {
                    numbers = new SortedSet<KeyValuePair<double, long>>(_NumericOrder);
                    _NumericIndex[slot.Key] = numbers;
                }
                foreach (double d in nums) if (!Double.IsNaN(d)) numbers.Add(new KeyValuePair<double, long>(d, id));
                InvalidateNumeric(slot.Key);
                if (IndexedValueCount(nums) > 1) _NumericMultiValued[slot.Key] = _NumericMultiValued.GetValueOrDefault(slot.Key) + 1;
            }
        }

        private void RemoveValues(SearchDocumentEntry entry, long id)
        {
            foreach (KeyValuePair<int, object> slot in entry.Slots())
            {
                string[]? tags = TagsOf(entry, slot.Key);
                if (tags == null) continue;
                SortedDictionary<string, SortedSet<long>> values = _TagIndex[slot.Key];
                foreach (string tag in tags)
                {
                    SortedSet<long>? ids;
                    if (values.TryGetValue(tag, out ids))
                    {
                        ids.Remove(id);
                        InvalidateTagIds(ids);
                        if (ids.Count == 0) values.Remove(tag);
                    }
                }
            }
            foreach (KeyValuePair<int, object> slot in entry.Slots())
            {
                double[]? nums = NumericsOf(entry, slot.Key);
                if (nums == null) continue;
                SortedSet<KeyValuePair<double, long>>? numbers;
                if (!_NumericIndex.TryGetValue(slot.Key, out numbers)) continue;
                foreach (double d in nums) numbers.Remove(new KeyValuePair<double, long>(d, id));
                InvalidateNumeric(slot.Key);
                if (IndexedValueCount(nums) > 1)
                {
                    int multi = _NumericMultiValued.GetValueOrDefault(slot.Key) - 1;
                    if (multi > 0) _NumericMultiValued[slot.Key] = multi;
                    else _NumericMultiValued.Remove(slot.Key);
                }
            }
        }

        // Whether a field has the value it had when the document was indexed last. Only for hash fields, which are bytes.
        private static bool IsSame(SearchDocumentEntry? old, int index, bool present, IReadOnlyList<SearchFieldValue> vals)
        {
            if (old == null) return false;
            byte[]? before = old.Metadata.FieldBytes(index);
            if (!present) return !old.Metadata.HasValues(index);
            byte[]? now = vals.Count == 1 && vals[0].IsFromBytes ? vals[0].Bytes : null;
            return before != null && now != null && (ReferenceEquals(before, now) || before.AsSpan().SequenceEqual(now));
        }

        // Whether the terms of a document can stay: they come from the text fields, all of them together, because their positions
        // run on from one field to the next.
        private bool HasSameText(ISearchDocument doc, SearchDocumentMetadata md, SearchDocumentEntry? old)
        {
            if (old == null || old.SynonymsVersion != _SynonymsVersion || old.Metadata.Language != md.Language) return false;
            foreach (SearchFieldDefinition f in Definition.Fields)
            {
                if (f.NoIndex || (f.Type & SearchFieldTypeEnum.Text) == 0) continue;
                IReadOnlyList<SearchFieldValue> vals;
                bool present = doc.TryGetValues(f.Path, out vals);
                if (!IsSame(old, f.Index, present, vals)) return false;
            }
            return true;
        }

        private static long EstimateTermBytes(SearchDocumentEntry entry)
        {
            long bytes = 0;
            for (int i = 0; i < entry.TermCount; i++) bytes += 40 + 2L * entry.TermKeys[i].Length + 4L * entry.TermPostings[i].Offsets.Length;
            return bytes;
        }

        private long EstimateBytes(SearchDocumentEntry entry)
        {
            // The figure FT.INFO reports and maxmemory charges: a model of the data, unchanged by the compact layout.
            long bytes = 48 + 2L * entry.Metadata.Key.Length + entry.TermBytes;
            foreach (KeyValuePair<int, object> slot in entry.Slots())
            {
                double[]? nums = NumericsOf(entry, slot.Key);
                if (nums != null) bytes += 16 + 8L * nums.Length;
                string[]? tags = TagsOf(entry, slot.Key);
                if (tags != null)
                {
                    bytes += 16;
                    foreach (string t in tags) bytes += 32 + 2L * t.Length;
                }
                double[][]? pts = GeoPointsOf(entry, slot.Key);
                if (pts != null) bytes += 16 + 24L * pts.Length;
                double[]? v = VectorOf(entry, slot.Key);
                if (v != null) bytes += 24 + 8L * v.Length;
                SearchGeometry[]? g = GeometriesOf(entry, slot.Key);
                if (g != null) bytes += 64L * g.Length;
            }
            bytes += entry.Metadata.EstimateValueBytes();
            return bytes;
        }

        private bool FieldIs(int index, SearchFieldTypeEnum type)
        {
            return index >= 0 && index < Definition.Fields.Count && (Definition.Fields[index].Type & type) != 0;
        }

        private double[]? NumericsOf(SearchDocumentEntry e, int index)
        {
            return FieldIs(index, SearchFieldTypeEnum.Numeric) ? e.Slot(index) as double[] : null;
        }

        private string[]? TagsOf(SearchDocumentEntry e, int index)
        {
            return FieldIs(index, SearchFieldTypeEnum.Tag) ? e.Slot(index) as string[] : null;
        }

        private double[][]? GeoPointsOf(SearchDocumentEntry e, int index)
        {
            return FieldIs(index, SearchFieldTypeEnum.Geo) ? e.Slot(index) as double[][] : null;
        }

        private SearchGeometry[]? GeometriesOf(SearchDocumentEntry e, int index)
        {
            return FieldIs(index, SearchFieldTypeEnum.Geometry) ? e.Slot(index) as SearchGeometry[] : null;
        }

        private double[]? VectorOf(SearchDocumentEntry e, int index)
        {
            return FieldIs(index, SearchFieldTypeEnum.Vector) ? e.Slot(index) as double[] : null;
        }

        private static bool IsMissing(SearchDocumentEntry e, int index)
        {
            return ReferenceEquals(e.Slot(index), SearchDocumentEntry.MissingMarker);
        }

        private static int CastWeight(double w)
        {
            uint u = w <= 0 || Double.IsNaN(w) ? 0u : (w >= UInt32.MaxValue ? UInt32.MaxValue : (uint)w);
            return (int)Math.Max(1u, Math.Min(u, (uint)Int32.MaxValue));
        }

        private void AddTerm(string term, int freq, int position, UInt128 fieldBit)
        {
            SearchTermPosting? p;
            if (!_BuildTerms.TryGetValue(term, out p))
            {
                p = new SearchTermPosting();
                _BuildTerms[term] = p;
            }
            p.Frequency += Definition.NoFrequencies ? 0 : freq;
            if (Definition.NoFrequencies) p.Frequency = 1;
            p.FieldMask |= Definition.NoFields ? UInt128.MaxValue : fieldBit;
            if (!Definition.NoOffsets) p.AddOffset(position);
        }

        private bool Build(ISearchDocument doc, SearchDocumentEntry entry, SearchDocumentEntry? old, out bool sameText, out string? error)
        {
            error = null;
            sameText = false;
            SearchDocumentMetadata md = entry.Metadata;
            md.Key = doc.Key;
            if (RetainSources) md.Source = doc;
            md.Score = Definition.Score;
            md.Language = Definition.Language;
            IReadOnlyList<SearchFieldValue> vals;
            if (Definition.LanguageField != null && doc.TryGetValues(Definition.LanguageField, out vals) && vals.Count > 0 && vals[0].Text != null)
            {
                SearchLanguageEnum lang;
                if (!SnowballStemmer.TryParseLanguage(vals[0].Text, out lang))
                {
                    error = "Unsupported language: " + vals[0].Text;
                    return false;
                }
                md.Language = lang;
            }
            string scoreField = Definition.ScoreField ?? "__score";
            if (doc.TryGetValues(scoreField, out vals) && vals.Count > 0 && vals[0].Text != null)
            {
                double s;
                if (!RedisDouble.TryParseStrict(vals[0].Text!, out s) || s < 0 || s > 1)
                {
                    error = "invalid score";
                    return false;
                }
                md.Score = s;
            }
            string payloadField = Definition.PayloadField ?? "__payload";
            if (doc.TryGetValues(payloadField, out vals) && vals.Count > 0)
            {
                md.Payload = vals[0].Bytes ?? (vals[0].Text != null ? Encoding.UTF8.GetBytes(vals[0].Text!) : null);
            }

            Tokenizer tokenizer = new Tokenizer();
            tokenizer.Language = md.Language;
            tokenizer.StopWords = StopWords.For(Definition.StopWords);
            sameText = HasSameText(doc, md, old);
            int docLen = 0;
            int fieldCount = Definition.Fields.Count;
            foreach (SearchFieldDefinition f in Definition.Fields)
            {
                if (!doc.TryGetValues(f.Path, out vals))
                {
                    if (f.IndexMissing) entry.SetSlot(f.Index, fieldCount, SearchDocumentEntry.MissingMarker);
                    continue;
                }
                md.SetValues(f.Index, fieldCount, vals);
                if (f.NoIndex) continue;
                if ((f.Type & SearchFieldTypeEnum.Text) == 0 && IsSame(old, f.Index, true, vals))
                {
                    object? read = old!.Slot(f.Index);
                    if (read != null) entry.SetSlot(f.Index, fieldCount, read);
                    continue;
                }
                if ((f.Type & SearchFieldTypeEnum.Text) != 0 && !sameText)
                {
                    List<string> texts = new List<string>();
                    foreach (SearchFieldValue v in vals) if (v.Text != null) texts.Add(v.Text);
                    int delta = texts.Count > 1 && _MultiTextOffsetDelta > 0 ? _MultiTextOffsetDelta - 1 : 0;
                    UInt128 bit = f.TextFieldBit();
                    int weight = CastWeight(f.Weight);
                    int stemWeight = CastWeight(f.Weight * _StemTokenFactor);
                    foreach (string text in texts)
                    {
                        List<SearchToken> tokens = tokenizer.Tokenize(text, f.NoStem, f.Phonetic != null);
                        foreach (SearchToken t in tokens)
                        {
                            if (t.Term.Length == 0 && !f.IndexEmpty) continue;
                            AddTerm(t.Term, weight, t.Position, bit);
                            docLen += weight;
                            if (t.Stem != null) AddTerm(t.Stem, stemWeight, t.Position, bit);
                            if (t.Phonetic != null) AddTerm(t.Phonetic, weight, t.Position, bit);
                            if (Synonyms != null && t.Term.Length > 0)
                            {
                                IReadOnlyList<string>? groups = Synonyms(t.Term);
                                if (groups != null) foreach (string g in groups) AddTerm(g, weight, t.Position, bit);
                            }
                        }
                        tokenizer.LastPosition += delta;
                    }
                    tokenizer.LastPosition -= delta;
                }
                if ((f.Type & SearchFieldTypeEnum.Numeric) != 0)
                {
                    List<double> nums = new List<double>();
                    foreach (SearchFieldValue v in vals)
                    {
                        if (v.IsNull) continue;
                        double d;
                        if (v.Number.HasValue) d = v.Number.Value;
                        else if (v.Text == null || !RedisDouble.TryParseStrict(v.Text, out d))
                        {
                            error = "Invalid numeric value: '" + v.Text + "'";
                            return false;
                        }
                        nums.Add(d);
                    }
                    entry.SetSlot(f.Index, fieldCount, nums.ToArray());
                }
                if ((f.Type & SearchFieldTypeEnum.Tag) != 0)
                {
                    List<string> tags = new List<string>();
                    foreach (SearchFieldValue v in vals)
                    {
                        if (v.Text == null) continue;
                        char sep = Definition.Target == SearchIndexTargetEnum.Json && v.Number.HasValue ? '\0' : f.Separator;
                        foreach (string tag in TagTokenizer.Split(v.Text, sep, f.CaseSensitive, f.IndexEmpty))
                        {
                            if (!tags.Contains(tag)) tags.Add(tag);
                        }
                    }
                    entry.SetSlot(f.Index, fieldCount, tags.ToArray());
                }
                if ((f.Type & SearchFieldTypeEnum.Geo) != 0)
                {
                    List<double[]> points = new List<double[]>();
                    foreach (SearchFieldValue v in vals)
                    {
                        if (v.Text == null) continue;
                        double[]? pt = ParseGeo(v.Text);
                        if (pt == null)
                        {
                            error = "Invalid geo string";
                            return false;
                        }
                        points.Add(pt);
                    }
                    entry.SetSlot(f.Index, fieldCount, points.ToArray());
                }
                if ((f.Type & SearchFieldTypeEnum.Geometry) != 0)
                {
                    List<SearchGeometry> shapes = new List<SearchGeometry>();
                    foreach (SearchFieldValue v in vals)
                    {
                        if (v.Text == null) continue;
                        SearchGeometry? g;
                        if (!SearchGeometry.TryParse(v.Text, out g) || g == null)
                        {
                            error = "Invalid geometry";
                            return false;
                        }
                        shapes.Add(g);
                    }
                    entry.SetSlot(f.Index, fieldCount, shapes.ToArray());
                }
                if ((f.Type & SearchFieldTypeEnum.Vector) != 0)
                {
                    if (vals.Count > 0 && vals[0].Bytes != null)
                    {
                        double[]? vec = DecodeVector(vals[0].Bytes!, f.VectorType, f.VectorDimension);
                        if (vec == null)
                        {
                            error = "Could not add vector with blob size " + vals[0].Bytes!.Length.ToString(CultureInfo.InvariantCulture);
                            return false;
                        }
                        entry.SetSlot(f.Index, fieldCount, vec);
                    }
                    else if (vals.Count > 0)
                    {
                        List<double> comps = new List<double>();
                        foreach (SearchFieldValue v in vals) if (v.Number.HasValue) comps.Add(v.Number.Value);
                        if (comps.Count != f.VectorDimension)
                        {
                            error = "Invalid vector length";
                            return false;
                        }
                        entry.SetSlot(f.Index, fieldCount, comps.ToArray());
                    }
                }
            }
            if (sameText)
            {
                md.DocLength = old!.Metadata.DocLength;
                md.MaxTermFrequency = old.Metadata.MaxTermFrequency;
                return true;
            }
            md.DocLength = docLen;
            int maxFreq = 0;
            foreach (SearchTermPosting p in _BuildTerms.Values) maxFreq = Math.Max(maxFreq, p.Frequency);
            md.MaxTermFrequency = maxFreq;
            return true;
        }

        private static double[]? ParseGeo(string text)
        {
            string[] parts = text.Split(new char[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) return null;
            double lon;
            double lat;
            if (!RedisDouble.TryParseStrict(parts[0], out lon) || !RedisDouble.TryParseStrict(parts[1], out lat)) return null;
            if (lon < -180 || lon > 180 || lat < -85.05112878 || lat > 85.05112878) return null;
            return new double[] { lon, lat };
        }

        /// <summary>
        /// Bytes per vector component for a vector TYPE.
        /// </summary>
        /// <param name="type">Vector type.</param>
        /// <returns>Size in bytes.</returns>
        internal static int VectorElementSize(string? type)
        {
            switch ((type ?? "FLOAT32").ToUpperInvariant())
            {
                case "FLOAT64": return 8;
                case "FLOAT16":
                case "BFLOAT16": return 2;
                case "INT8":
                case "UINT8": return 1;
                default: return 4;
            }
        }

        /// <summary>
        /// Decode a vector blob (little-endian) of the given type.
        /// </summary>
        /// <param name="blob">Bytes.</param>
        /// <param name="type">FLOAT32, FLOAT64, FLOAT16, BFLOAT16, INT8, or UINT8.</param>
        /// <param name="dim">Dimension.</param>
        /// <returns>Components, or null when the size does not match.</returns>
        internal static double[]? DecodeVector(byte[] blob, string? type, int dim)
        {
            string t = (type ?? "FLOAT32").ToUpperInvariant();
            int size = VectorElementSize(t);
            if (dim > 0 && blob.Length != size * dim) return null;
            if (blob.Length % size != 0) return null;
            int n = blob.Length / size;
            double[] v = new double[n];
            for (int i = 0; i < n; i++)
            {
                int o = i * size;
                switch (t)
                {
                    case "FLOAT64": v[i] = BitConverter.ToDouble(blob, o); break;
                    case "FLOAT16": v[i] = (double)BitConverter.ToHalf(blob, o); break;
                    case "BFLOAT16": v[i] = BitConverter.Int32BitsToSingle((blob[o] | (blob[o + 1] << 8)) << 16); break;
                    case "INT8": v[i] = (sbyte)blob[o]; break;
                    case "UINT8": v[i] = blob[o]; break;
                    default: v[i] = BitConverter.ToSingle(blob, o); break;
                }
            }
            return v;
        }

        #endregion

        #region Private-Methods-Evaluation

        /// <summary>
        /// The one term a query evaluates to, or null. A bare term qualifies, and so does a union of terms of which
        /// exactly one has postings: the expander turns a term into such a union with its stem form (<c>w5</c> becomes
        /// <c>w5 | +w5</c>), and when the stem form is not indexed <see cref="BuildUnion"/> drops its empty child and
        /// returns the other child's set as is (no union record, the child's own weight). <paramref name="mask"/>
        /// gets the field mask <see cref="Eval(QueryNode, MemorySearchRequest, UInt128, bool)"/> would pass to <see cref="TermSet(string, double, UInt128)"/>.
        /// </summary>
        private QueryNode? SingleTerm(QueryNode root, UInt128 requestMask, out UInt128 mask)
        {
            mask = UInt128.Zero;
            if (root.Type == QueryNodeTypeEnum.Token)
            {
                mask = root.FieldMask & requestMask;
                return root;
            }
            if (root.Type != QueryNodeTypeEnum.Union || root.Children.Count == 0) return null;
            QueryNode? found = null;
            foreach (QueryNode c in root.Children)
            {
                if (c.Type != QueryNodeTypeEnum.Token) return null;
                SearchPostingList? postings;
                if (!_Terms.TryGetValue(c.Term, out postings) || postings.Count == 0) continue;
                if (found != null) return null;
                found = c;
            }
            if (found == null) return null;
            mask = found.FieldMask & root.FieldMask & requestMask;
            return found;
        }

        /// <summary>
        /// Score every match and sort them all; normalizes by the highest score for <c>BM25STD.NORM</c>.
        /// </summary>
        private List<MemorySearchHit> ScoreAll(IEnumerable<SearchIndexResult> matched, MemorySearchRequest request, SearchScorer scorer, SearchScoringContext ctx)
        {
            List<MemorySearchHit> hits = new List<MemorySearchHit>();
            double max = 0;
            foreach (SearchIndexResult result in matched)
            {
                SearchDocumentMetadata md = _DocsById[result.DocId].Metadata;
                SearchScoreExplanation? exp = request.ExplainScore ? new SearchScoreExplanation() : null;
                double score = scorer.Score(ctx, result, md, 0, ref exp);
                MemorySearchHit hit = new MemorySearchHit(md, result);
                hit.Score = score;
                hit.Explanation = exp;
                hits.Add(hit);
                max = Math.Max(max, score);
            }
            if (scorer.NormalizeByMax)
            {
                foreach (MemorySearchHit h in hits)
                {
                    double old = h.Score;
                    if (max != 0) h.Score = h.Score / max;
                    if (h.Explanation != null)
                    {
                        h.Explanation.Text = "Final BM25STD.NORM: " + SearchFormat.Fixed(h.Score, 2) + " = Original Score: " + SearchFormat.Fixed(old, 2)
                            + " / Max Score: " + SearchFormat.Fixed(max, 2);
                    }
                }
            }
            hits.Sort(SearchHitCollector.Compare);
            return hits;
        }

        /// <summary>
        /// Score every match but keep only the first <paramref name="top"/> (PF6.3): a hit is built only for a match
        /// that enters the bounded heap. Not for scorers that normalize by the highest score.
        /// </summary>
        private List<MemorySearchHit> ScoreTop(IEnumerable<SearchIndexResult> matched, MemorySearchRequest request, SearchScorer scorer, SearchScoringContext ctx, int top)
        {
            SearchHitCollector collector = new SearchHitCollector(top);
            if (top == 0) return collector.Drain();
            foreach (SearchIndexResult result in matched)
            {
                SearchDocumentMetadata md = _DocsById[result.DocId].Metadata;
                SearchScoreExplanation? exp = request.ExplainScore ? new SearchScoreExplanation() : null;
                double score = scorer.Score(ctx, result, md, 0, ref exp);
                if (!collector.Accepts(score, result.DocId)) continue;
                MemorySearchHit hit = new MemorySearchHit(md, result);
                hit.Score = score;
                hit.Explanation = exp;
                collector.Add(hit);
            }
            return collector.Drain();
        }

        /// <summary>
        /// A one-term query scored straight from the term's postings (PF6.2) into a bounded heap (PF6.3). Each
        /// posting is scored through one reused record; a record of its own is built only for a posting that enters
        /// the heap, so a term with 1,000 matches and <c>LIMIT 0 10</c> builds a few records instead of 1,000
        /// records, a tree of them, and 1,000 hits to sort.
        /// </summary>
        private List<MemorySearchHit> SearchTermTop(string term, double weight, UInt128 mask, MemorySearchRequest request, SearchScorer scorer, SearchScoringContext ctx, int top, out long total)
        {
            total = 0;
            SearchHitCollector collector = new SearchHitCollector(top);
            SearchPostingList? postings;
            if (!_Terms.TryGetValue(term, out postings) || postings.Count == 0) return collector.Drain();
            double idf;
            double bm25Idf;
            TermIdf(postings.Count, out idf, out bm25Idf);
            SearchIndexResult scratch = TermRecord(term, weight, idf, bm25Idf, null);
            foreach (SearchPostingSlot slot in postings.Slots)
            {
                SearchTermPosting? p = slot.Posting;
                if (p == null || (p.FieldMask & mask) == UInt128.Zero) continue;
                total++;
                if (top == 0) continue;
                SearchDocumentMetadata md = (p.Document ?? _DocsById[p.DocId]).Metadata;
                scratch.DocId = p.DocId;
                scratch.Frequency = p.Frequency;
                scratch.FieldMask = p.FieldMask;
                scratch.Offsets = p.Offsets;
                SearchScoreExplanation? exp = request.ExplainScore ? new SearchScoreExplanation() : null;
                double score = scorer.Score(ctx, scratch, md, 0, ref exp);
                if (!collector.Accepts(score, p.DocId)) continue;
                MemorySearchHit hit = new MemorySearchHit(md, TermRecord(term, weight, idf, bm25Idf, p));
                hit.Score = score;
                hit.Explanation = exp;
                collector.Add(hit);
            }
            return collector.Drain();
        }

        /// <summary>
        /// A one-term query scored straight from the term's postings, every hit kept and sorted as
        /// <see cref="ScoreAll"/> sorts them, for a caller that reads no match records
        /// (<see cref="MemorySearchRequest.KeepRecords"/>): each posting is scored through one reused record and
        /// every hit shares an empty one (PF7: an aggregate over 1,000 matches built 1,000 records it never read).
        /// </summary>
        private List<MemorySearchHit> ScoreTermAll(string term, double weight, UInt128 mask, MemorySearchRequest request, SearchScorer scorer, SearchScoringContext ctx)
        {
            SearchPostingList? postings;
            if (!_Terms.TryGetValue(term, out postings) || postings.Count == 0) return new List<MemorySearchHit>();
            double idf;
            double bm25Idf;
            TermIdf(postings.Count, out idf, out bm25Idf);
            SearchIndexResult scratch = TermRecord(term, weight, idf, bm25Idf, null);
            List<MemorySearchHit> hits = new List<MemorySearchHit>(postings.Count);
            double max = 0;
            foreach (SearchPostingSlot slot in postings.Slots)
            {
                SearchTermPosting? p = slot.Posting;
                if (p == null || (p.FieldMask & mask) == UInt128.Zero) continue;
                SearchDocumentMetadata md = (p.Document ?? _DocsById[p.DocId]).Metadata;
                scratch.DocId = p.DocId;
                scratch.Frequency = p.Frequency;
                scratch.FieldMask = p.FieldMask;
                scratch.Offsets = p.Offsets;
                SearchScoreExplanation? exp = null;
                double score = scorer.Score(ctx, scratch, md, 0, ref exp);
                MemorySearchHit hit = new MemorySearchHit(md, _NoRecord);
                hit.Score = score;
                hits.Add(hit);
                max = Math.Max(max, score);
            }
            if (scorer.NormalizeByMax && max != 0)
            {
                foreach (MemorySearchHit h in hits) h.Score = h.Score / max;
            }
            hits.Sort(SearchHitCollector.Compare);
            return hits;
        }

        /// <summary>
        /// A one-term query's records in document id order, in a list rather than a tree (PF6.2).
        /// </summary>
        private List<SearchIndexResult> TermRecords(string term, double weight, UInt128 mask)
        {
            SearchPostingList? postings;
            if (!_Terms.TryGetValue(term, out postings) || postings.Count == 0) return new List<SearchIndexResult>();
            double idf;
            double bm25Idf;
            TermIdf(postings.Count, out idf, out bm25Idf);
            List<SearchIndexResult> records = new List<SearchIndexResult>(postings.Count);
            foreach (SearchPostingSlot slot in postings.Slots)
            {
                SearchTermPosting? p = slot.Posting;
                if (p == null || (p.FieldMask & mask) == UInt128.Zero) continue;
                records.Add(TermRecord(term, weight, idf, bm25Idf, p));
            }
            return records;
        }

        /// <summary>
        /// A term's inverse document frequencies (<c>calculate_idf</c> and <c>calculate_idf_bm25</c>) from its document
        /// frequency.
        /// </summary>
        private void TermIdf(int documentFrequency, out double idf, out double bm25Idf)
        {
            idf = Math.ILogB(1.0 + (_Docs.Count + 1) / (double)documentFrequency);
            long n = Math.Max(_Docs.Count, documentFrequency);
            bm25Idf = Math.Log(1.0 + (n - documentFrequency + 0.5) / (documentFrequency + 0.5));
        }

        private static SearchIndexResult TermRecord(string term, double weight, double idf, double bm25Idf, SearchTermPosting? posting)
        {
            SearchIndexResult r = new SearchIndexResult();
            r.Kind = SearchResultKindEnum.Term;
            r.Weight = weight;
            r.Term = term;
            r.Idf = idf;
            r.Bm25Idf = bm25Idf;
            if (posting != null)
            {
                r.DocId = posting.DocId;
                r.Frequency = posting.Frequency;
                r.FieldMask = posting.FieldMask;
                r.Offsets = posting.Offsets;
            }
            return r;
        }

        private SearchEvalSet Eval(QueryNode node, MemorySearchRequest req, UInt128 mask, bool inNot)
        {
            return Eval(node, req, mask, inNot, null);
        }

        /// <summary>
        /// Evaluate a query node. With <paramref name="only"/> (document ids, ascending), the token, tag, numeric,
        /// wildcard, phrase, union, not, and optional nodes build records only for those documents: each record and
        /// each set's emptiness and estimate are what the full evaluation gives, so the records of those documents
        /// are the same (PF8: the records of a hybrid query's nearest documents). Other nodes ignore it and build
        /// every record, which is still correct.
        /// </summary>
        private SearchEvalSet Eval(QueryNode node, MemorySearchRequest req, UInt128 mask, bool inNot, long[]? only)
        {
            UInt128 effective = node.FieldMask & mask;
            switch (node.Type)
            {
                case QueryNodeTypeEnum.Token:
                    return TermSet(node.Term, node.Weight, effective & req.FieldMask, only);
                case QueryNodeTypeEnum.Phrase:
                    return EvalPhrase(node, req, effective, inNot, only);
                case QueryNodeTypeEnum.Union:
                    {
                        List<SearchEvalSet> children = new List<SearchEvalSet>();
                        foreach (QueryNode c in node.Children) children.Add(Eval(c, req, effective, inNot, only));
                        return BuildUnion(children, inNot || node.Weight == 0, node.Weight);
                    }
                case QueryNodeTypeEnum.Not:
                    return EvalNot(node, req, effective, only);
                case QueryNodeTypeEnum.Optional:
                    return EvalOptional(node, req, effective, inNot, only);
                case QueryNodeTypeEnum.Wildcard:
                    return WildcardSet(node.Weight, 1, only);
                case QueryNodeTypeEnum.Null:
                    return SearchEvalSet.Empty();
                case QueryNodeTypeEnum.Numeric:
                    return EvalNumeric(node, only);
                case QueryNodeTypeEnum.Geo:
                    return EvalGeo(node);
                case QueryNodeTypeEnum.Geometry:
                    return EvalGeometry(node);
                case QueryNodeTypeEnum.Tag:
                    return EvalTag(node, inNot, only);
                case QueryNodeTypeEnum.Prefix:
                    return EvalPattern(node, effective & req.FieldMask, PatternKindEnum.Affix);
                case QueryNodeTypeEnum.Fuzzy:
                    return EvalPattern(node, effective & req.FieldMask, PatternKindEnum.Fuzzy);
                case QueryNodeTypeEnum.WildcardQuery:
                    return EvalPattern(node, effective & req.FieldMask, PatternKindEnum.Glob);
                case QueryNodeTypeEnum.Ids:
                    return EvalIds(node);
                case QueryNodeTypeEnum.Missing:
                    return EvalMissing(node);
                case QueryNodeTypeEnum.Vector:
                    return EvalVector(node, req, effective, inNot);
                default:
                    return SearchEvalSet.Empty();
            }
        }

        private SearchEvalSet TermSet(string term, double weight, UInt128 mask)
        {
            return TermSet(term, weight, mask, null);
        }

        private SearchEvalSet TermSet(string term, double weight, UInt128 mask, long[]? only)
        {
            SearchPostingList? postings;
            if (!_Terms.TryGetValue(term, out postings) || postings.Count == 0) return SearchEvalSet.Empty();
            SearchEvalSet set = new SearchEvalSet();
            set.Estimate = postings.Count;
            double idf;
            double bm25Idf;
            TermIdf(postings.Count, out idf, out bm25Idf);
            if (only != null)
            {
                foreach (long id in only)
                {
                    SearchTermPosting? p = postings.Get(id);
                    if (p == null || (p.FieldMask & mask) == UInt128.Zero) continue;
                    set.Results[id] = TermRecord(term, weight, idf, bm25Idf, p);
                }
                return set;
            }
            foreach (SearchPostingSlot slot in postings.Slots)
            {
                SearchTermPosting? p = slot.Posting;
                if (p == null || (p.FieldMask & mask) == UInt128.Zero) continue;
                set.Results[p.DocId] = TermRecord(term, weight, idf, bm25Idf, p);
            }
            return set;
        }

        private SearchEvalSet WildcardSet(double weight, int freq, long[]? only)
        {
            SearchEvalSet set = new SearchEvalSet();
            set.IsWildcard = true;
            set.Estimate = _Docs.Count;
            foreach (long id in DocumentIds(only)) set.Results[id] = Virtual(id, weight, freq);
            return set;
        }

        private static SearchIndexResult Virtual(long id, double weight, int freq)
        {
            SearchIndexResult r = new SearchIndexResult();
            r.Kind = SearchResultKindEnum.Virtual;
            r.DocId = id;
            r.Weight = weight;
            r.Frequency = freq;
            r.FieldMask = UInt128.MaxValue;
            return r;
        }

        private static SearchEvalSet BuildUnion(List<SearchEvalSet> children, bool quickExit, double weight)
        {
            List<SearchEvalSet> kept = new List<SearchEvalSet>();
            foreach (SearchEvalSet c in children)
            {
                if (c.IsEmpty) continue;
                if (quickExit && c.IsWildcard) return c;
                kept.Add(c);
            }
            if (kept.Count == 0) return SearchEvalSet.Empty();
            if (kept.Count == 1) return kept[0];
            SearchEvalSet set = new SearchEvalSet();
            SortedSet<long> ids = new SortedSet<long>();
            foreach (SearchEvalSet c in kept)
            {
                set.Estimate += c.Estimate;
                foreach (long id in c.Results.Keys) ids.Add(id);
            }
            foreach (long id in ids)
            {
                SearchIndexResult r = new SearchIndexResult();
                r.Kind = SearchResultKindEnum.Union;
                r.DocId = id;
                r.Weight = weight;
                foreach (SearchEvalSet c in kept)
                {
                    SearchIndexResult? child;
                    if (!c.Results.TryGetValue(id, out child)) continue;
                    r.Children.Add(child);
                    r.Frequency += child.Frequency;
                    r.FieldMask |= child.FieldMask;
                    if (quickExit) break;
                }
                set.Results[id] = r;
            }
            return set;
        }

        private static SearchEvalSet BuildIntersection(List<SearchEvalSet> children, double weight, int maxSlop, bool inOrder)
        {
            foreach (SearchEvalSet c in children) if (c.IsEmpty) return SearchEvalSet.Empty();
            List<SearchEvalSet> kept = new List<SearchEvalSet>();
            foreach (SearchEvalSet c in children) if (!c.IsWildcard) kept.Add(c);
            if (kept.Count == 0 && children.Count > 0) kept.Add(children[0]);
            if (kept.Count == 0) return SearchEvalSet.Empty();
            if (kept.Count == 1) return kept[0];
            if (!inOrder)
            {
                List<SearchEvalSet> sorted = new List<SearchEvalSet>();
                foreach (SearchEvalSet c in kept)
                {
                    int pos = sorted.Count;
                    while (pos > 0 && sorted[pos - 1].Estimate > c.Estimate) pos--;
                    sorted.Insert(pos, c);
                }
                kept = sorted;
            }
            SearchEvalSet set = new SearchEvalSet();
            set.Estimate = Int64.MaxValue;
            foreach (SearchEvalSet c in kept) set.Estimate = Math.Min(set.Estimate, c.Estimate);
            bool check = maxSlop >= 0 || inOrder;
            foreach (KeyValuePair<long, SearchIndexResult> first in kept[0].Results)
            {
                // Membership first: a result is built only for a document every child holds (M21).
                bool all = true;
                for (int k = 1; k < kept.Count; k++)
                {
                    if (!kept[k].Results.ContainsKey(first.Key))
                    {
                        all = false;
                        break;
                    }
                }
                if (!all) continue;
                SearchIndexResult r = new SearchIndexResult();
                r.Kind = SearchResultKindEnum.Intersection;
                r.DocId = first.Key;
                r.Weight = weight;
                foreach (SearchEvalSet c in kept)
                {
                    SearchIndexResult? child;
                    if (!c.Results.TryGetValue(first.Key, out child))
                    {
                        all = false;
                        break;
                    }
                    r.Children.Add(child);
                    r.Frequency += child.Frequency;
                    r.FieldMask |= child.FieldMask;
                }
                if (!all) continue;
                if (check && !SearchProximity.IsWithinRange(r, maxSlop, inOrder)) continue;
                set.Results[first.Key] = r;
            }
            return set;
        }

        private SearchEvalSet EvalPhrase(QueryNode node, MemorySearchRequest req, UInt128 mask, bool inNot, long[]? only)
        {
            if (node.Children.Count == 0) return SearchEvalSet.Empty();
            if (node.Children.Count == 1) return Eval(node.Children[0], req, mask, inNot, only);
            int slop;
            bool inOrder;
            if (node.Exact)
            {
                slop = 0;
                inOrder = true;
            }
            else
            {
                slop = node.MaxSlop == -1 ? req.Slop : node.MaxSlop;
                inOrder = req.InOrder || node.InOrder;
            }
            List<SearchEvalSet> children = new List<SearchEvalSet>();
            int deferred = -1;
            for (int i = 0; i < node.Children.Count; i++)
            {
                QueryNode c = node.Children[i];
                if (deferred < 0 && CanRestrictNumeric(c))
                {
                    // Evaluated after its siblings, against the smallest of them (EvalNumericWithin).
                    deferred = i;
                    children.Add(SearchEvalSet.Empty());
                    continue;
                }
                children.Add(Eval(c, req, mask, inNot, only));
            }
            if (deferred >= 0) children[deferred] = EvalDeferredNumeric(node.Children[deferred], children, deferred, only);
            return BuildIntersection(children, node.Weight, slop, inOrder);
        }

        private bool CanRestrictNumeric(QueryNode node)
        {
            if (node.Type != QueryNodeTypeEnum.Numeric || node.Numeric == null) return false;
            int fieldIndex = ResolveField(node.Numeric.FieldName, node.Numeric.FieldIndex);
            return !_NumericMultiValued.ContainsKey(fieldIndex);
        }

        /// <summary>
        /// A numeric child of an intersection, evaluated once its siblings are known. Only the documents of the
        /// smallest sibling can survive the intersection, so only they are checked; the set reports the same
        /// emptiness and, for the order <see cref="BuildIntersection"/> sorts children in, an estimate that compares
        /// with every sibling's as the full count would (the count stops one past the largest sibling's). Without a
        /// non-wildcard sibling the numeric filter is evaluated in full (M21: a tag and price prefilter built a result
        /// for each of 200,000 documents in the price range).
        /// </summary>
        private SearchEvalSet EvalDeferredNumeric(QueryNode node, List<SearchEvalSet> children, int position, long[]? only)
        {
            SearchEvalSet? smallest = null;
            long largestEstimate = 0;
            for (int i = 0; i < children.Count; i++)
            {
                if (i == position) continue;
                SearchEvalSet c = children[i];
                if (c.IsEmpty) return SearchEvalSet.Empty(); // The intersection is empty whatever this child holds.
                if (c.IsWildcard) continue;
                if (smallest == null || c.Results.Count < smallest.Results.Count) smallest = c;
                if (c.Estimate > largestEstimate) largestEstimate = c.Estimate;
            }
            if (smallest == null) return EvalNumeric(node, only);

            QueryNumericFilter nf = node.Numeric!;
            int fieldIndex = ResolveField(nf.FieldName, nf.FieldIndex);
            long cap = largestEstimate == Int64.MaxValue ? Int64.MaxValue : largestEstimate + 1;
            long count = CountNumericMatches(fieldIndex, nf, cap);
            if (count == 0) return SearchEvalSet.Empty();

            SearchEvalSet set = new SearchEvalSet();
            foreach (long id in smallest.Results.Keys)
            {
                SearchDocumentEntry? e;
                if (!_DocsById.TryGetValue(id, out e)) continue;
                double[]? nums = NumericsOf(e, fieldIndex);
                if (nums == null) continue;
                foreach (double d in nums)
                {
                    if (!nf.Matches(d)) continue;
                    SearchIndexResult r = new SearchIndexResult();
                    r.Kind = SearchResultKindEnum.Numeric;
                    r.DocId = e.Metadata.DocId;
                    r.Value = d;
                    r.Frequency = 1;
                    r.Weight = 1.0;
                    r.FieldMask = UInt128.MaxValue;
                    set.Results[r.DocId] = r;
                    break;
                }
            }
            set.Estimate = count;
            return set;
        }

        /// <summary>
        /// Documents with a value matching a numeric filter in a field whose documents hold one indexed value each,
        /// counted up to <paramref name="cap"/>.
        /// </summary>
        private long CountNumericMatches(int fieldIndex, QueryNumericFilter nf, long cap)
        {
            SortedSet<KeyValuePair<double, long>>? numbers;
            if (!_NumericIndex.TryGetValue(fieldIndex, out numbers) || numbers.Count == 0) return 0;
            double lo = Double.IsNaN(nf.Min) ? Double.NegativeInfinity : nf.Min;
            double hi = Double.IsNaN(nf.Max) ? Double.PositiveInfinity : nf.Max;
            if (lo > hi) return 0;
            SearchNumericSnapshot? snapshot = NumericSnapshot(fieldIndex);
            if (snapshot != null)
            {
                long matching = snapshot.CountMatching(nf);
                return matching == 0 ? 0 : Math.Min(matching, Math.Max(cap, 1));
            }
            SortedSet<KeyValuePair<double, long>> view = numbers.GetViewBetween(new KeyValuePair<double, long>(lo, Int64.MinValue), new KeyValuePair<double, long>(hi, Int64.MaxValue));
            NoteNumericWalk(fieldIndex, numbers, view.Count);
            long count = 0;
            foreach (KeyValuePair<double, long> kv in view)
            {
                if (!nf.Matches(kv.Key) || !_DocsById.ContainsKey(kv.Value)) continue;
                count++;
                if (count >= cap) break;
            }
            return count;
        }

        private static int IndexedValueCount(double[] values)
        {
            int n = 0;
            foreach (double d in values) if (!Double.IsNaN(d)) n++;
            return n;
        }

        private SearchEvalSet EvalNot(QueryNode node, MemorySearchRequest req, UInt128 mask, long[]? only)
        {
            SearchEvalSet child = node.Children.Count > 0 ? Eval(node.Children[0], req, mask, true, only) : SearchEvalSet.Empty();
            if (child.IsEmpty) return WildcardSet(node.Weight, 0, only);
            if (child.IsWildcard) return SearchEvalSet.Empty();
            SearchEvalSet set = new SearchEvalSet();
            set.Estimate = MaxDocId;
            foreach (long id in DocumentIds(only))
            {
                if (child.Results.ContainsKey(id)) continue;
                set.Results[id] = Virtual(id, node.Weight, 0);
            }
            return set;
        }

        private SearchEvalSet EvalOptional(QueryNode node, MemorySearchRequest req, UInt128 mask, bool inNot, long[]? only)
        {
            SearchEvalSet child = node.Children.Count > 0 ? Eval(node.Children[0], req, mask, inNot, only) : SearchEvalSet.Empty();
            if (child.IsEmpty) return WildcardSet(0, 1, only);
            if (child.IsWildcard)
            {
                foreach (SearchIndexResult r in child.Results.Values) r.Weight = node.Weight;
                return child;
            }
            SearchEvalSet set = new SearchEvalSet();
            set.Estimate = MaxDocId;
            foreach (long id in DocumentIds(only))
            {
                SearchIndexResult? r;
                if (child.Results.TryGetValue(id, out r))
                {
                    r.Weight = node.Weight;
                    set.Results[id] = r;
                }
                else
                {
                    set.Results[id] = Virtual(id, 0, 1);
                }
            }
            return set;
        }

        private SearchEvalSet EvalNumeric(QueryNode node, long[]? only)
        {
            QueryNumericFilter? nf = node.Numeric;
            if (nf == null) return SearchEvalSet.Empty();
            int fieldIndex = ResolveField(nf.FieldName, nf.FieldIndex);
            if (only != null) return EvalNumericOnly(fieldIndex, nf, only);
            SearchEvalSet set = new SearchEvalSet();
            IEnumerable<SearchDocumentEntry> candidates = NumericCandidates(fieldIndex, nf);
            foreach (SearchDocumentEntry e in candidates)
            {
                double[]? nums = NumericsOf(e, fieldIndex);
                if (nums == null) continue;
                foreach (double d in nums)
                {
                    if (!nf.Matches(d)) continue;
                    SearchIndexResult r = new SearchIndexResult();
                    r.Kind = SearchResultKindEnum.Numeric;
                    r.DocId = e.Metadata.DocId;
                    r.Value = d;
                    r.Frequency = 1;
                    r.Weight = 1.0;
                    r.FieldMask = UInt128.MaxValue;
                    set.Results[r.DocId] = r;
                    break;
                }
            }
            if (set.Results.Count == 0) return SearchEvalSet.Empty();
            set.Estimate = set.Results.Count;
            return set;
        }

        /// <summary>
        /// The documents that can match a numeric range: the range's slice of the attribute's sorted values (the
        /// filter itself still decides each value, so exclusive bounds and multi-value documents behave as a scan).
        /// </summary>
        private IEnumerable<SearchDocumentEntry> NumericCandidates(int fieldIndex, QueryNumericFilter nf)
        {
            SortedSet<KeyValuePair<double, long>>? numbers;
            if (!_NumericIndex.TryGetValue(fieldIndex, out numbers) || numbers.Count == 0) return Array.Empty<SearchDocumentEntry>();
            double lo = Double.IsNaN(nf.Min) ? Double.NegativeInfinity : nf.Min;
            double hi = Double.IsNaN(nf.Max) ? Double.PositiveInfinity : nf.Max;
            if (lo > hi) return Array.Empty<SearchDocumentEntry>();
            SortedSet<KeyValuePair<double, long>> view = numbers.GetViewBetween(new KeyValuePair<double, long>(lo, Int64.MinValue), new KeyValuePair<double, long>(hi, Int64.MaxValue));
            NoteNumericWalk(fieldIndex, numbers, view.Count);
            List<long> ids = new List<long>();
            foreach (KeyValuePair<double, long> kv in view) ids.Add(kv.Value);
            ids.Sort();
            List<SearchDocumentEntry> entries = new List<SearchDocumentEntry>(ids.Count);
            for (int i = 0; i < ids.Count; i++)
            {
                if (i > 0 && ids[i] == ids[i - 1]) continue;
                SearchDocumentEntry? e;
                if (_DocsById.TryGetValue(ids[i], out e)) entries.Add(e);
            }
            return entries;
        }

        private SearchEvalSet EvalGeo(QueryNode node)
        {
            QueryGeoFilter? gf = node.Geo;
            if (gf == null) return SearchEvalSet.Empty();
            int fieldIndex = ResolveField(gf.FieldName, gf.FieldIndex);
            double radius = gf.RadiusMeters();
            SearchEvalSet set = new SearchEvalSet();
            foreach (SearchDocumentEntry e in _Docs.Values)
            {
                double[][]? points = GeoPointsOf(e, fieldIndex);
                if (points == null) continue;
                foreach (double[] p in points)
                {
                    double dist = GeoMath.Distance(gf.Longitude, gf.Latitude, p[0], p[1]);
                    if (dist > radius) continue;
                    SearchIndexResult r = new SearchIndexResult();
                    r.Kind = SearchResultKindEnum.Numeric;
                    r.DocId = e.Metadata.DocId;
                    r.Value = dist;
                    r.Frequency = 1;
                    r.FieldMask = UInt128.MaxValue;
                    set.Results[r.DocId] = r;
                    break;
                }
            }
            if (set.Results.Count == 0) return SearchEvalSet.Empty();
            set.Estimate = set.Results.Count;
            return set;
        }

        private SearchEvalSet EvalGeometry(QueryNode node)
        {
            QueryGeometryFilter? gf = node.Geometry;
            if (gf == null) return SearchEvalSet.Empty();
            int fieldIndex = ResolveField(gf.FieldName.Length > 0 ? gf.FieldName : node.FieldName, gf.FieldIndex >= 0 ? gf.FieldIndex : node.FieldIndex);
            SearchGeometry? query;
            if (!SearchGeometry.TryParse(gf.Wkt, out query) || query == null) return SearchEvalSet.Empty();
            SearchEvalSet set = new SearchEvalSet();
            foreach (SearchDocumentEntry e in _Docs.Values)
            {
                SearchGeometry[]? shapes = GeometriesOf(e, fieldIndex);
                if (shapes == null) continue;
                foreach (SearchGeometry g in shapes)
                {
                    bool match;
                    switch (gf.Predicate)
                    {
                        case 1: match = g.Contains(query); break;
                        case 2: match = g.Within(query); break;
                        case 3: match = g.Disjoint(query); break;
                        default: match = g.Intersects(query); break;
                    }
                    if (!match) continue;
                    SearchIndexResult r = new SearchIndexResult();
                    r.Kind = SearchResultKindEnum.Metric;
                    r.DocId = e.Metadata.DocId;
                    r.Weight = 1.0;
                    r.FieldMask = UInt128.MaxValue;
                    set.Results[r.DocId] = r;
                    break;
                }
            }
            set.Estimate = set.Results.Count;
            return set;
        }

        private SearchEvalSet EvalIds(QueryNode node)
        {
            SearchEvalSet set = new SearchEvalSet();
            if (node.Keys != null)
            {
                foreach (string key in node.Keys)
                {
                    long id;
                    if (_KeyToId.TryGetValue(key, out id)) set.Results[id] = Virtual(id, 1.0, 0);
                }
            }
            set.Estimate = set.Results.Count;
            return set;
        }

        private SearchEvalSet EvalMissing(QueryNode node)
        {
            int fieldIndex = ResolveField(node.FieldName, node.FieldIndex);
            SearchEvalSet set = new SearchEvalSet();
            foreach (SearchDocumentEntry e in _Docs.Values)
            {
                if (IsMissing(e, fieldIndex)) set.Results[e.Metadata.DocId] = Virtual(e.Metadata.DocId, 1.0, 1);
            }
            if (set.Results.Count == 0) return SearchEvalSet.Empty();
            set.Estimate = set.Results.Count;
            return set;
        }

        private SearchEvalSet EvalTag(QueryNode node, bool inNot, long[]? only)
        {
            int fieldIndex = ResolveField(node.FieldName, node.FieldIndex);
            SearchFieldDefinition? field = fieldIndex >= 0 && fieldIndex < Definition.Fields.Count ? Definition.Fields[fieldIndex] : null;
            SortedDictionary<string, SortedSet<long>>? values;
            if (field == null || !_TagIndex.TryGetValue(fieldIndex, out values)) values = new SortedDictionary<string, SortedSet<long>>(StringComparer.Ordinal);
            bool caseSensitive = field != null && field.CaseSensitive;
            if (node.Children.Count == 1) return EvalTagChild(node.Children[0], values, node.Weight, caseSensitive, only);
            List<SearchEvalSet> children = new List<SearchEvalSet>();
            foreach (QueryNode c in node.Children) children.Add(EvalTagChild(c, values, node.Weight, caseSensitive, only));
            return BuildUnion(children, inNot || node.Weight == 0, node.Weight);
        }

        private SearchEvalSet EvalTagChild(QueryNode child, SortedDictionary<string, SortedSet<long>> values, double weight, bool caseSensitive, long[]? only)
        {
            string value;
            switch (child.Type)
            {
                case QueryNodeTypeEnum.Token:
                    return TagSet(values, NormalizeTag(child.Term, caseSensitive), weight, only);
                case QueryNodeTypeEnum.Phrase:
                    {
                        List<string> parts = new List<string>();
                        foreach (QueryNode c in child.Children) parts.Add(c.Term);
                        return TagSet(values, NormalizeTag(String.Join(" ", parts), caseSensitive), weight, only);
                    }
                case QueryNodeTypeEnum.Prefix:
                case QueryNodeTypeEnum.WildcardQuery:
                    {
                        value = NormalizeTag(child.Term, caseSensitive);
                        bool glob = child.Type == QueryNodeTypeEnum.WildcardQuery;
                        if (!glob && Encoding.UTF8.GetByteCount(value) < _MinTermPrefix) return SearchEvalSet.Empty();
                        List<SearchEvalSet> sets = new List<SearchEvalSet>();
                        if (glob && value.Length == 0)
                        {
                            sets.Add(TagSet(values, "", 1.0, only));
                        }
                        else
                        {
                            foreach (string candidate in values.Keys)
                            {
                                bool match = glob ? GlobMatch(value, candidate) : AffixMatch(candidate, value, child.Prefix || !child.Suffix, child.Suffix);
                                if (!match) continue;
                                if (sets.Count == _MaxPrefixExpansions) break;
                                sets.Add(TagSet(values, candidate, 1.0, only));
                            }
                        }
                        return BuildUnion(sets, true, weight);
                    }
                default:
                    return SearchEvalSet.Empty();
            }
        }

        private static string NormalizeTag(string value, bool caseSensitive)
        {
            return caseSensitive ? value : SearchText.ToLower(value);
        }

        private SearchEvalSet TagSet(SortedDictionary<string, SortedSet<long>> values, string value, double weight, long[]? only)
        {
            SortedSet<long>? ids;
            if (!values.TryGetValue(value, out ids) || ids.Count == 0) return SearchEvalSet.Empty();
            SearchEvalSet set = new SearchEvalSet();
            set.Estimate = ids.Count;
            double idf = Math.ILogB(1.0 + (_Docs.Count + 1) / (double)ids.Count);
            long n = Math.Max(_Docs.Count, ids.Count);
            double bm25Idf = Math.Log(1.0 + (n - ids.Count + 0.5) / (ids.Count + 0.5));
            IEnumerable<long> members = only != null ? TagIdsWithin(ids, only) : ids;
            foreach (long id in members)
            {
                SearchIndexResult r = new SearchIndexResult();
                r.Kind = SearchResultKindEnum.Term;
                r.DocId = id;
                r.Frequency = 1;
                r.Weight = weight;
                r.Term = value;
                r.Idf = idf;
                r.Bm25Idf = bm25Idf;
                r.FieldMask = UInt128.Zero;
                set.Results[id] = r;
            }
            return set;
        }

        private enum PatternKindEnum
        {
            Affix,
            Fuzzy,
            Glob
        }

        private SearchEvalSet EvalPattern(QueryNode node, UInt128 mask, PatternKindEnum kind)
        {
            string pattern = SearchText.ToLower(node.Term);
            if (kind == PatternKindEnum.Affix && Encoding.UTF8.GetByteCount(pattern) < _MinTermPrefix) return SearchEvalSet.Empty();
            bool prefix = node.Prefix || !node.Suffix;
            bool suffix = node.Suffix;
            List<SearchEvalSet> children = new List<SearchEvalSet>();
            foreach (string term in _TermList)
            {
                bool match;
                switch (kind)
                {
                    case PatternKindEnum.Fuzzy:
                        match = term.Length > 0 && !IsSpecialTerm(term) && Levenshtein(pattern, term, node.MaxDistance) <= node.MaxDistance;
                        break;
                    case PatternKindEnum.Glob:
                        match = !IsSpecialTerm(term) && GlobMatch(pattern, term);
                        break;
                    default:
                        match = AffixMatch(term, pattern, prefix, suffix) && (!suffix || !IsSpecialTerm(term));
                        break;
                }
                if (!match) continue;
                if (children.Count == _MaxPrefixExpansions) break;
                children.Add(TermSet(term, 1.0, mask));
            }
            if (kind == PatternKindEnum.Fuzzy && Encoding.UTF8.GetByteCount(pattern) <= node.MaxDistance) children.Add(TermSet("", 1.0, mask));
            return BuildUnion(children, true, node.Weight);
        }

        private static bool IsSpecialTerm(string term)
        {
            return term.Length > 0 && (term[0] == '+' || term[0] == '<');
        }

        private static bool AffixMatch(string candidate, string pattern, bool prefix, bool suffix)
        {
            if (prefix && suffix) return candidate.Contains(pattern, StringComparison.Ordinal);
            if (suffix) return candidate.EndsWith(pattern, StringComparison.Ordinal);
            return candidate.StartsWith(pattern, StringComparison.Ordinal);
        }

        /// <summary>
        /// Wildcard pattern match: <c>*</c> any run, <c>?</c> one character, backslash escapes.
        /// </summary>
        /// <param name="pattern">Pattern.</param>
        /// <param name="text">Text.</param>
        /// <returns>True when it matches.</returns>
        internal static bool GlobMatch(string pattern, string text)
        {
            return GlobAt(pattern, 0, text, 0);
        }

        private static bool GlobAt(string p, int pi, string t, int ti)
        {
            while (pi < p.Length)
            {
                char c = p[pi];
                if (c == '*')
                {
                    while (pi < p.Length && p[pi] == '*') pi++;
                    if (pi == p.Length) return true;
                    for (int k = ti; k <= t.Length; k++)
                    {
                        if (GlobAt(p, pi, t, k)) return true;
                    }
                    return false;
                }
                if (ti >= t.Length) return false;
                if (c == '?')
                {
                    pi++;
                    ti++;
                    continue;
                }
                if (c == '\\' && pi + 1 < p.Length)
                {
                    pi++;
                    c = p[pi];
                }
                if (c != t[ti]) return false;
                pi++;
                ti++;
            }
            return ti == t.Length;
        }

        private static int Levenshtein(string a, string b, int cap)
        {
            if (Math.Abs(a.Length - b.Length) > cap) return cap + 1;
            int[] prev = new int[b.Length + 1];
            int[] cur = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) prev[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                cur[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + cost);
                }
                int[] tmp = prev;
                prev = cur;
                cur = tmp;
            }
            return prev[b.Length];
        }

        private SearchEvalSet EvalVector(QueryNode node, MemorySearchRequest req, UInt128 mask, bool inNot)
        {
            QueryVectorFilter? vf = node.Vector;
            if (vf == null) return SearchEvalSet.Empty();
            int fieldIndex = ResolveField(vf.FieldName, vf.FieldIndex);
            if (fieldIndex < 0) return SearchEvalSet.Empty();
            SearchFieldDefinition field = Definition.Fields[fieldIndex];
            double[]? query = DecodeVector(vf.Vector, field.VectorType, field.VectorDimension);
            if (query == null)
            {
                int expected = VectorElementSize(field.VectorType) * field.VectorDimension;
                throw new PepperX.Core.Exceptions.CommandException("SEARCH_QUERY_BAD Error parsing vector similarity query: query vector blob size ("
                    + vf.Vector.Length.ToString(CultureInfo.InvariantCulture) + ") does not match index's expected size ("
                    + expected.ToString(CultureInfo.InvariantCulture) + ").");
            }
            QueryNode? filterNode = node.Children.Count > 0 ? node.Children[0] : null;
            bool f32 = !String.Equals(field.VectorType, "FLOAT64", StringComparison.OrdinalIgnoreCase);
            // KNN keeps only the K nearest (M21: a hybrid query with a 1-in-2,500 prefilter scanned all 1M documents
            // and sorted every distance).
            List<KeyValuePair<long, double>> candidates = new List<KeyValuePair<long, double>>();
            PriorityQueue<KeyValuePair<long, double>, KeyValuePair<long, double>>? nearest = null;
            if (vf.Knn && vf.K > 0 && vf.K < 4096) nearest = new PriorityQueue<KeyValuePair<long, double>, KeyValuePair<long, double>>(_FarthestFirst);
            SearchEvalSet? filter = null;
            if (filterNode != null && ProbeVectorFilters && CanProbe(filterNode, req))
            {
                // PF8: the prefilter is tested per document inside the scan, which walks the filter's smallest
                // posting list (or every document); records are built for the filter only for the documents kept.
                SearchFilterProbe probe = PrepareProbe(filterNode, req);
                long size;
                QueryNode? implied;
                IEnumerable<long>? source = ProbeSource(probe, filterNode, mask, out size, out implied);
                probe.Implied = implied;
                if (source == null)
                {
                    foreach (SearchDocumentEntry e in _Docs.Values)
                    {
                        if (ProbeMatches(probe, filterNode, e, mask)) OfferVector(e, fieldIndex, field, query, f32, vf.K, nearest, candidates);
                    }
                }
                else
                {
                    foreach (long id in source)
                    {
                        SearchDocumentEntry? e;
                        if (!_DocsById.TryGetValue(id, out e) || !ProbeMatches(probe, filterNode, e, mask)) continue;
                        OfferVector(e, fieldIndex, field, query, f32, vf.K, nearest, candidates);
                    }
                }
            }
            else
            {
                // A prefilter the probe does not cover is evaluated first and its documents are walked.
                if (filterNode != null) filter = Eval(filterNode, req, mask, inNot);
                IEnumerable<SearchDocumentEntry> scan = filter != null ? FilteredDocuments(filter) : _Docs.Values;
                foreach (SearchDocumentEntry e in scan) OfferVector(e, fieldIndex, field, query, f32, vf.K, nearest, candidates);
            }
            if (nearest != null) while (nearest.Count > 0) candidates.Add(nearest.Dequeue());
            candidates.Sort(CompareDistance);
            List<KeyValuePair<long, double>> kept = new List<KeyValuePair<long, double>>();
            foreach (KeyValuePair<long, double> c in candidates)
            {
                if (vf.Knn)
                {
                    if (kept.Count >= vf.K) break;
                }
                else if (c.Value > vf.Radius)
                {
                    continue;
                }
                kept.Add(c);
            }
            if (filterNode != null && filter == null && kept.Count > 0) filter = ProbeRecords(filterNode, req, mask, inNot, kept);
            SearchEvalSet set = new SearchEvalSet();
            foreach (KeyValuePair<long, double> c in kept)
            {
                SearchIndexResult r = new SearchIndexResult();
                r.Kind = SearchResultKindEnum.Metric;
                r.DocId = c.Key;
                r.Value = c.Value;
                r.Weight = node.Weight;
                r.FieldMask = UInt128.MaxValue;
                r.YieldName = vf.Knn ? (vf.ScoreField ?? "__" + field.Name + "_score") : node.DistanceField;
                if (filter != null)
                {
                    SearchIndexResult h = new SearchIndexResult();
                    h.Kind = SearchResultKindEnum.HybridMetric;
                    h.DocId = c.Key;
                    h.Weight = node.Weight;
                    h.Value = c.Value;
                    h.Children.Add(r);
                    h.Children.Add(filter.Results[c.Key]);
                    set.Results[c.Key] = h;
                }
                else
                {
                    set.Results[c.Key] = r;
                }
            }
            set.Estimate = set.Results.Count;
            return set;
        }

        private static void OfferVector(SearchDocumentEntry e, int fieldIndex, SearchFieldDefinition field, double[] query, bool f32, long k,
            PriorityQueue<KeyValuePair<long, double>, KeyValuePair<long, double>>? nearest, List<KeyValuePair<long, double>> candidates)
        {
            // A NUMERIC field's slot is a double[] too: only a VECTOR field's slot is a vector.
            if ((field.Type & SearchFieldTypeEnum.Vector) == 0) return;
            double[]? v = e.Slot(fieldIndex) as double[];
            if (v == null) return;
            double d = SearchVectorDistance.Compute(field.VectorDistanceMetric, query, v, f32);
            KeyValuePair<long, double> c = new KeyValuePair<long, double>(e.Metadata.DocId, d);
            if (nearest == null)
            {
                candidates.Add(c);
            }
            else if (nearest.Count < k)
            {
                nearest.Enqueue(c, c);
            }
            else if (CompareDistance(c, nearest.Peek()) < 0)
            {
                nearest.EnqueueDequeue(c, c);
            }
        }

        private IEnumerable<SearchDocumentEntry> FilteredDocuments(SearchEvalSet filter)
        {
            foreach (long id in filter.Results.Keys)
            {
                SearchDocumentEntry? e;
                if (_DocsById.TryGetValue(id, out e)) yield return e;
            }
        }

        private static int CompareDistance(KeyValuePair<long, double> a, KeyValuePair<long, double> b)
        {
            int c = a.Value.CompareTo(b.Value);
            return c != 0 ? c : a.Key.CompareTo(b.Key);
        }

        private int ResolveField(string name, int index)
        {
            if (index >= 0) return index;
            SearchFieldDefinition? f = Definition.GetField(name);
            return f == null ? -1 : f.Index;
        }

        #endregion
    }
}
