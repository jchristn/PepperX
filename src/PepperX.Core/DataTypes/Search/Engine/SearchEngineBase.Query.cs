namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Search.Aggregate;
    using PepperX.Core.DataTypes.Search.Index;
    using PepperX.Core.DataTypes.Search.Scoring;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Telemetry;
    using SearchValue = PepperX.Core.DataTypes.Search.SearchValue;
    using SearchValueKindEnum = PepperX.Core.DataTypes.Search.SearchValueKindEnum;

    /// <summary>
    /// Queries: <c>FT.SEARCH</c>, <c>FT.AGGREGATE</c>, cursors, <c>FT.EXPLAIN</c>/<c>FT.EXPLAINCLI</c>,
    /// <c>FT.PROFILE</c>, and <c>FT.SPELLCHECK</c>.
    /// </summary>
    internal abstract partial class SearchEngineBase
    {
        #region Public-Methods-Query

        /// <inheritdoc/>
        public async Task<SearchQueryResult> SearchQueryAsync(DataTypeContext context, SearchQueryRequest request, CancellationToken token = default)
        {
            long started = SearchTelemetry.QueriesEnabled() ? Stopwatch.GetTimestamp() : 0;
            bool ok = false;
            try
            {
                SearchQueryResult result = await SearchQueryCoreAsync(context, request, token).ConfigureAwait(false);
                ok = true;
                return result;
            }
            finally
            {
                if (started != 0) SearchTelemetry.RecordQuery(SearchTelemetry.CommandSearch, started, ok);
            }
        }

        private async Task<SearchQueryResult> SearchQueryCoreAsync(DataTypeContext context, SearchQueryRequest request, CancellationToken token)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            return await RunSearchAsync(context, state, handle, request, null, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public async Task<SearchQueryResult> SearchAggregateAsync(DataTypeContext context, SearchAggregateRequest request, CancellationToken token = default)
        {
            long started = SearchTelemetry.QueriesEnabled() ? Stopwatch.GetTimestamp() : 0;
            bool ok = false;
            try
            {
                SearchQueryResult result = await SearchAggregateCoreAsync(context, request, token).ConfigureAwait(false);
                ok = true;
                return result;
            }
            finally
            {
                if (started != 0) SearchTelemetry.RecordQuery(SearchTelemetry.CommandAggregate, started, ok);
            }
        }

        private async Task<SearchQueryResult> SearchAggregateCoreAsync(DataTypeContext context, SearchAggregateRequest request, CancellationToken token)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            return await RunAggregateAsync(context, state, handle, request, null, token).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public async Task<SearchQueryResult> SearchCursorReadAsync(DataTypeContext context, SearchCursorRequest request, CancellationToken token = default)
        {
            long started = SearchTelemetry.QueriesEnabled() ? Stopwatch.GetTimestamp() : 0;
            bool ok = false;
            try
            {
                SearchQueryResult result = await SearchCursorReadCoreAsync(context, request, token).ConfigureAwait(false);
                ok = true;
                return result;
            }
            finally
            {
                if (started != 0) SearchTelemetry.RecordQuery(SearchTelemetry.CommandCursor, started, ok);
            }
        }

        private async Task<SearchQueryResult> SearchCursorReadCoreAsync(DataTypeContext context, SearchCursorRequest request, CancellationToken token)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            request.ThrowIfArgumentError();
            state.Cursors.Collect();
            SearchCursor? cursor = state.Cursors.Take(request.CursorId, request.IndexName);
            if (cursor == null) throw new CommandException(SearchErrors.CursorNotFound(request.CursorId));
            long count = request.Count.HasValue && request.Count.Value > 0 ? request.Count.Value : cursor.Count;
            SearchQueryResult result = new SearchQueryResult { Origin = cursor.Origin, IsSearch = false, TotalResults = cursor.TotalResults };
            while (cursor.Rows.Count > 0 && result.Rows.Count < count) result.Rows.Add(cursor.Rows.Dequeue());
            bool exhausted = cursor.Rows.Count == 0;
            state.Cursors.Release(cursor, exhausted);
            result.CursorId = exhausted ? 0 : cursor.Id;
            return result;
        }

        /// <inheritdoc/>
        public async Task<OkResult> SearchCursorDeleteAsync(DataTypeContext context, SearchCursorRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            request.ThrowIfArgumentError();
            if (!state.Cursors.Delete(request.CursorId, request.IndexName)) throw new CommandException(SearchErrors.CursorDoesNotExist);
            return new OkResult();
        }

        /// <inheritdoc/>
        public async Task<CountResult> SearchCursorGcAsync(DataTypeContext context, SearchIndexNameRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            request.ThrowIfArgumentError();
            return new CountResult { Count = state.Cursors.Collect() };
        }

        /// <inheritdoc/>
        public async Task<SearchExplainResult> SearchExplainAsync(DataTypeContext context, SearchExplainRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            string text = handle.Read(index =>
            {
                QueryPlan plan = QueryParser.Parse(request.Query, index.Definition, request.Options, ParseContext(handle, index));
                return QueryExplainer.Explain(plan, index.Definition);
            });
            return new SearchExplainResult { Text = text };
        }

        /// <inheritdoc/>
        public Task<SearchExplainResult> SearchExplainCliAsync(DataTypeContext context, SearchExplainRequest request, CancellationToken token = default)
        {
            return SearchExplainAsync(context, request, token);
        }

        /// <inheritdoc/>
        public async Task<SearchQueryResult> SearchProfileAsync(DataTypeContext context, SearchProfileRequest request, CancellationToken token = default)
        {
            long started = SearchTelemetry.QueriesEnabled() ? Stopwatch.GetTimestamp() : 0;
            bool ok = false;
            try
            {
                SearchQueryResult result = await SearchProfileCoreAsync(context, request, token).ConfigureAwait(false);
                ok = true;
                return result;
            }
            finally
            {
                if (started != 0) SearchTelemetry.RecordQuery(SearchTelemetry.CommandProfile, started, ok);
            }
        }

        private async Task<SearchQueryResult> SearchProfileCoreAsync(DataTypeContext context, SearchProfileRequest request, CancellationToken token)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            if (request.Query == null) throw new CommandException(SearchErrors.ProfileNoQueryType);
            SearchProfile profile = new SearchProfile();
            Stopwatch total = Stopwatch.StartNew();
            SearchQueryResult result;
            SearchQueryRequest? search = request.Query as SearchQueryRequest;
            if (search != null) result = await RunSearchAsync(context, state, handle, search, profile, token).ConfigureAwait(false);
            else result = await RunAggregateAsync(context, state, handle, (SearchAggregateRequest)request.Query, profile, token).ConfigureAwait(false);
            profile.TotalMs = total.Elapsed.TotalMilliseconds;
            result.Profile = profile.Build(request.Limited, search != null);
            return result;
        }

        /// <inheritdoc/>
        public async Task<SearchSpellCheckResult> SearchSpellCheckAsync(DataTypeContext context, SearchSpellCheckRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            if (request.OptionError != null) throw new CommandException(request.OptionError);
            List<SortedSet<string>> include = new List<SortedSet<string>>();
            List<SortedSet<string>> exclude = new List<SortedSet<string>>();
            lock (state.Sync)
            {
                foreach (string d in request.IncludeDictionaries)
                {
                    SortedSet<string>? set = state.DictionaryLocked(d, false);
                    if (set == null) throw new CommandException(SearchErrors.DictionaryDoesNotExist(d));
                    include.Add(new SortedSet<string>(set, StringComparer.Ordinal));
                }
                foreach (string d in request.ExcludeDictionaries)
                {
                    SortedSet<string>? set = state.DictionaryLocked(d, false);
                    if (set == null) throw new CommandException(SearchErrors.DictionaryDoesNotExist(d));
                    exclude.Add(new SortedSet<string>(set, StringComparer.Ordinal));
                }
            }
            await PrepareAsync(context, state, handle, token).ConfigureAwait(false);
            return handle.Read(index => SearchSpellChecker.Check(handle, index, request, include, exclude));
        }

        #endregion

        #region Internal-Methods-Query

        /// <summary>
        /// The parse context for an index (synonyms, <c>INKEYS</c> lookups); call under the index's read lock.
        /// </summary>
        /// <param name="handle">Index.</param>
        /// <param name="index">The locked index.</param>
        /// <returns>Context.</returns>
        internal static QueryParseContext ParseContext(SearchIndexHandle handle, MemorySearchIndex index)
        {
            QueryParseContext ctx = new QueryParseContext();
            ctx.DefaultDialect = SearchCommandParser.DefaultDialect;
            SearchSynonymMap synonyms = handle.Synonyms;
            if (synonyms.TermCount > 0) ctx.Synonyms = synonyms.GroupTerms;
            ctx.DocumentIdLookup = key =>
            {
                SearchDocumentMetadata? md = index.GetDocument(key);
                return md == null ? 0UL : (ulong)md.DocId;
            };
            ctx.TagIndexExists = index.HasTagIndex;
            return ctx;
        }

        #endregion

        #region Private-Members-Query

        // A hit with its row, and what the collections around it need.
        private const long _HitSize = 320;
        private const long _FieldSize = 112;

        #endregion

        #region Private-Methods-Query

        /// <summary>
        /// Run a query's match and scoring step. <paramref name="top"/> keeps only the first that many hits in the
        /// default order (FT.SEARCH without SORTBY, PF6.3), or -1 keeps every hit; the total counts every match.
        /// </summary>
        private async Task<SearchMatches> MatchAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, SearchQueryRequestBase request, SearchProfile? profile, int top, CancellationToken token)
        {
            await PrepareAsync(context, state, handle, token).ConfigureAwait(false);
            int dialect = request.Options.Dialect ?? SearchCommandParser.DefaultDialect;
            handle.CountUse(dialect);
            string scorer = request.Options.Scorer ?? SearchConfiguration.DefaultScorer;
            if (SearchScorer.Get(scorer) == null) throw new CommandException(SearchErrors.InvalidPrefix + "Could not find scorer `" + scorer + "`");
            int tanh = request.Bm25StdTanhFactor.HasValue ? (int)request.Bm25StdTanhFactor.Value : SearchConfiguration.TanhFactor;
            return handle.Read(index =>
            {
                Stopwatch sw = Stopwatch.StartNew();
                QueryPlan plan = QueryParser.Parse(request.Query, index.Definition, request.Options, ParseContext(handle, index));
                if (profile != null)
                {
                    profile.ParseMs = sw.Elapsed.TotalMilliseconds;
                    profile.Root = plan.Root;
                }
                sw.Restart();
                MemorySearchRequest msr = new MemorySearchRequest
                {
                    Scorer = scorer,
                    Slop = request.Options.Slop,
                    InOrder = request.Options.InOrder,
                    FieldMask = plan.FieldMask,
                    ExplainScore = request.ExplainScore,
                    Payload = request.Payload,
                    TanhFactor = tanh,
                    Top = top,
                    KeepRecords = !(request is SearchAggregateRequest) || request.ExplainScore
                };
                long total;
                List<MemorySearchHit> hits = index.Search(plan.Root, msr, out total);
                List<SearchQueryHit> ret = new List<SearchQueryHit>(hits.Count);
                CommandBudget.Hold(hits.Count * _HitSize);
                foreach (MemorySearchHit h in hits)
                {
                    SearchQueryHit hit = new SearchQueryHit
                    {
                        Key = h.Document.Key,
                        DocId = h.Document.DocId,
                        Score = h.Score,
                        Explanation = h.Explanation,
                        Payload = h.Document.Payload,
                        Document = h.Document,
                        Result = h.Result
                    };
                    List<KeyValuePair<string, double>>? yields = null;
                    CollectYields(h.Result, ref yields);
                    if (yields != null) hit.Yields = yields;
                    ret.Add(hit);
                }
                if (profile != null)
                {
                    profile.IteratorMs = sw.Elapsed.TotalMilliseconds;
                    profile.Matches = total;
                }
                return new SearchMatches { Hits = ret, Total = total };
            });
        }

        private async Task<SearchQueryResult> RunSearchAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, SearchQueryRequest request, SearchProfile? profile, CancellationToken token)
        {
            SearchPipelineStep? arrange = null;
            foreach (SearchPipelineStep s in request.Steps) if (s.Type == SearchPipelineStepTypeEnum.Arrange) arrange = s;
            long offset = arrange != null && arrange.IsLimited ? arrange.Offset : 0;
            long limit = arrange != null && arrange.IsLimited ? arrange.Limit : 10;

            // Without SORTBY the page is the first offset plus limit hits in score order, so only those are kept
            // (PF6.3); NOCONTENT LIMIT 0 0 keeps none and only counts.
            int top = -1;
            if (arrange == null || arrange.SortKeys.Count == 0)
            {
                if (request.NoRows) top = 0;
                else if (offset >= 0 && limit >= 0 && offset < Int32.MaxValue && limit < Int32.MaxValue - offset) top = (int)(offset + limit);
            }
            SearchMatches matches = await MatchAsync(context, state, handle, request, profile, top, token).ConfigureAwait(false);
            List<SearchQueryHit> hits = matches.Hits;
            SearchIndexDefinition def = handle.Definition;
            int dialect = request.Options.Dialect ?? SearchCommandParser.DefaultDialect;
            SearchFieldDefinition? sortField = null;
            string? sortYield = null;
            bool ascending = true;
            Stopwatch sw = Stopwatch.StartNew();
            if (arrange != null && arrange.SortKeys.Count > 0)
            {
                string name = arrange.SortKeys[0].Name;
                if (name.StartsWith("@", StringComparison.Ordinal)) name = name.Substring(1);
                sortField = def.GetField(name);
                if (sortField == null && IsYield(hits, name)) sortYield = name;
                if (sortField == null && sortYield == null) throw new CommandException("SEARCH_PROP_NOT_FOUND Property `" + name + "` not loaded nor in schema");
                ascending = arrange.SortKeys[0].Ascending;
                SearchFieldDefinition? f = sortField;
                string? y = sortYield;
                bool asc = ascending;
                List<KeyValuePair<int, SearchQueryHit>> indexed = new List<KeyValuePair<int, SearchQueryHit>>();
                for (int i = 0; i < hits.Count; i++) indexed.Add(new KeyValuePair<int, SearchQueryHit>(i, hits[i]));
                Dictionary<long, SearchValue?> keys = new Dictionary<long, SearchValue?>();
                foreach (SearchQueryHit h in hits) keys[h.DocId] = f != null ? SortKeyOf(h, f) : YieldOf(h, y!);
                indexed.Sort((a, b) =>
                {
                    SearchValue? ka = keys[a.Value.DocId];
                    SearchValue? kb = keys[b.Value.DocId];
                    int c;
                    if (ka == null && kb == null) c = 0;
                    else if (ka == null) return 1;
                    else if (kb == null) return -1;
                    else c = CompareSortKeys(ka, kb);
                    if (c != 0) return asc ? c : -c;
                    return a.Value.DocId.CompareTo(b.Value.DocId);
                });
                hits = new List<SearchQueryHit>(indexed.Count);
                foreach (KeyValuePair<int, SearchQueryHit> kv in indexed) hits.Add(kv.Value);
            }
            SearchQueryResult result = new SearchQueryResult { IsSearch = true, TotalResults = matches.Total, Origin = request };
            if (request.NoRows) return result;
            List<SearchQueryHit> page = new List<SearchQueryHit>();
            for (long i = offset; i < hits.Count && page.Count < limit; i++) page.Add(hits[(int)i]);
            Dictionary<string, SearchLoadedDocument> docs = new Dictionary<string, SearchLoadedDocument>(StringComparer.Ordinal);
            if (!request.SendNoFields && page.Count > 0)
            {
                List<string> keys = new List<string>(page.Count);
                foreach (SearchQueryHit h in page) keys.Add(h.Key);
                docs = await LoadManyAsync(context, keys, token).ConfigureAwait(false);
            }
            List<string> lookup = new List<string>();
            HashSet<string> inLookup = new HashSet<string>(StringComparer.Ordinal);
            if (page.Count > 0) foreach (KeyValuePair<string, double> yv in page[0].Yields) if (inLookup.Add(yv.Key)) lookup.Add(yv.Key);
            if (sortField != null && inLookup.Add(sortField.Name)) lookup.Add(sortField.Name);
            if (sortYield != null && inLookup.Add(sortYield)) lookup.Add(sortYield);
            HashSet<string> highlightTerms = request.Highlight != null || request.Summarize != null ? SearchHighlighter.QueryTerms(handle, request) : new HashSet<string>(StringComparer.Ordinal);
            foreach (SearchQueryHit h in page)
            {
                token.ThrowIfCancellationRequested();
                SearchResultRow row = new SearchResultRow();
                row.Key = RedisKeyCodec.Encode(h.Key);
                row.Score = h.Score;
                if (request.ExplainScore && h.Explanation != null) row.ScoreExplanation = ExplanationValue(h.Explanation);
                row.Payload = h.Payload;
                if (request.WithSortKeys && sortField != null) row.SortKey = SortKeyOf(h, sortField);
                else if (request.WithSortKeys && sortYield != null) row.SortKey = YieldOf(h, sortYield);
                if (!request.SendNoFields)
                {
                    SearchLoadedDocument? doc;
                    if (docs.TryGetValue(h.Key, out doc))
                    {
                        row.Fields = ContentFields(def, doc, h, request, dialect, lookup, inLookup);
                        if (request.Highlight != null || request.Summarize != null) SearchHighlighter.Apply(def, request, row.Fields, highlightTerms);
                    }
                }
                result.Rows.Add(row);
            }
            if (profile != null) profile.SortMs = sw.Elapsed.TotalMilliseconds;
            return result;
        }

        private async Task<SearchQueryResult> RunAggregateAsync(DataTypeContext context, SearchContainerState state, SearchIndexHandle handle, SearchAggregateRequest request, SearchProfile? profile, CancellationToken token)
        {
            if (profile != null && request.Cursor != null) throw new CommandException(SearchErrors.ProfileNoCursor);
            List<SearchQueryHit> hits = (await MatchAsync(context, state, handle, request, profile, -1, token).ConfigureAwait(false)).Hits;
            hits.Sort((a, b) => a.DocId.CompareTo(b.DocId));
            SearchIndexDefinition def = handle.Definition;
            int dialect = request.Options.Dialect ?? SearchCommandParser.DefaultDialect;
            Dictionary<long, SearchQueryHit> byId = new Dictionary<long, SearchQueryHit>(hits.Count);
            foreach (SearchQueryHit h in hits) byId[h.DocId] = h;
            Dictionary<string, SearchLoadedDocument> docs = new Dictionary<string, SearchLoadedDocument>(StringComparer.Ordinal);
            if (hits.Count > 0 && SearchPipelineRunner.NeedsDocuments(request.Steps))
            {
                // Only the fields the pipeline can read are loaded (M21: a GROUPBY over a non-sortable tag on
                // 1,000 matches read every field of every document from PostgreSQL; PF7.1: the Memory engine too),
                // and no document at all when every property it reads is SORTABLE or made by the pipeline.
                HashSet<string>? fields = SearchPipelineRunner.DocumentFields(def, request.Steps);
                if (fields == null || fields.Count > 0)
                {
                    List<string> keys = new List<string>(hits.Count);
                    foreach (SearchQueryHit h in hits) keys.Add(h.Key);
                    docs = await LoadManyAsync(context, keys, fields, token).ConfigureAwait(false);
                }
            }
            Stopwatch sw = Stopwatch.StartNew();
            SearchPipelineRunner runner = new SearchPipelineRunner(def, byId, docs, dialect);
            List<AggregateRow> rows = runner.Run(request, hits);
            SearchQueryResult result = new SearchQueryResult { IsSearch = false, TotalResults = runner.Total, Origin = request };
            List<SearchResultRow> all = new List<SearchResultRow>(rows.Count);
            foreach (AggregateRow r in rows)
            {
                token.ThrowIfCancellationRequested();
                SearchResultRow row = new SearchResultRow();
                row.Key = r.Key != null ? RedisKeyCodec.Encode(r.Key) : null;
                row.Score = r.Score;
                row.Fields = runner.Fields(r);
                all.Add(row);
            }
            if (profile != null) profile.SortMs = sw.Elapsed.TotalMilliseconds;
            if (request.Cursor == null)
            {
                if (!request.NoRows) result.Rows = all;
                return result;
            }
            long count = request.Cursor.Count.HasValue && request.Cursor.Count.Value > 0 ? request.Cursor.Count.Value : 1000;
            int first = (int)Math.Min(count, all.Count);
            for (int i = 0; i < first; i++) result.Rows.Add(all[i]);
            if (first >= all.Count)
            {
                result.CursorId = 0;
                return result;
            }
            SearchCursor cursor = new SearchCursor();
            cursor.IndexName = handle.Name;
            cursor.Origin = request;
            cursor.TotalResults = result.TotalResults;
            cursor.Count = count;
            long maxIdle = request.Cursor.MaxIdleMs ?? SearchConfiguration.CursorMaxIdleMs;
            cursor.MaxIdleMs = Math.Min(maxIdle, SearchConfiguration.CursorMaxIdleMs);
            for (int i = first; i < all.Count; i++) cursor.Rows.Enqueue(all[i]);
            state.Cursors.Collect();
            if (!state.Cursors.Add(cursor)) throw new CommandException(SearchErrors.LimitPrefix + "Too many cursors allocated for index");
            result.CursorId = cursor.Id;
            return result;
        }

        private static SearchValue ExplanationValue(SearchScoreExplanation e)
        {
            if (e.Children.Count == 0) return SearchValues.Simple(e.Text);
            List<SearchValue> children = new List<SearchValue>();
            foreach (SearchScoreExplanation c in e.Children) children.Add(ExplanationValue(c));
            return SearchValues.Arr(SearchValues.Simple(e.Text), SearchValues.Array(children));
        }

        /// <summary>
        /// Collect the yielded vector distances of a matched result tree.
        /// </summary>
        internal static void CollectYields(SearchIndexResult? result, ref List<KeyValuePair<string, double>>? yields)
        {
            if (result == null) return;
            if (result.Kind == SearchResultKindEnum.Metric && result.YieldName != null)
            {
                if (yields == null) yields = new List<KeyValuePair<string, double>>();
                foreach (KeyValuePair<string, double> kv in yields) if (kv.Key == result.YieldName) return;
                yields.Add(new KeyValuePair<string, double>(result.YieldName, result.Value));
                return;
            }
            if (!result.HasChildren) return;
            foreach (SearchIndexResult c in result.Children) CollectYields(c, ref yields);
        }

        private static bool IsYield(List<SearchQueryHit> hits, string name)
        {
            foreach (SearchQueryHit h in hits)
            {
                foreach (KeyValuePair<string, double> kv in h.Yields) if (kv.Key == name) return true;
            }
            return false;
        }

        private static SearchValue? YieldOf(SearchQueryHit hit, string name)
        {
            foreach (KeyValuePair<string, double> kv in hit.Yields) if (kv.Key == name) return SearchValues.Number(kv.Value);
            return null;
        }

        private static SearchValue? SortKeyOf(SearchQueryHit hit, SearchFieldDefinition field)
        {
            IReadOnlyList<SearchFieldValue> values;
            if (hit.Document == null || !hit.Document.TryGetValues(field, out values) || values.Count == 0) return null;
            SearchFieldValue v = values[0];
            if ((field.Type & SearchFieldTypeEnum.Numeric) != 0)
            {
                if (v.Number.HasValue) return SearchValues.Number(v.Number.Value);
                string? t = SearchValues.FieldText(v);
                double d;
                if (t != null && Double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return SearchValues.Number(d);
                return null;
            }
            string? text = SearchValues.FieldText(v);
            if (text == null) return null;
            if (!field.Unf) text = SearchText.ToLower(text);
            return SearchValues.Bulk(text);
        }

        private static int CompareSortKeys(SearchValue a, SearchValue b)
        {
            if (a.Kind == SearchValueKindEnum.Number && b.Kind == SearchValueKindEnum.Number) return a.Number.CompareTo(b.Number);
            if (a.Kind == SearchValueKindEnum.Number) return -1;
            if (b.Kind == SearchValueKindEnum.Number) return 1;
            byte[] x = a.Bytes ?? Array.Empty<byte>();
            byte[] y = b.Bytes ?? Array.Empty<byte>();
            return x.AsSpan().SequenceCompareTo(y);
        }

        /// <summary>
        /// The returned fields of one row. Redis keeps one lookup table for the whole reply: the sort key first, then
        /// fields in the order first seen across the page (or the RETURN order), and every row lists its fields in
        /// that table order.
        /// </summary>
        private static List<SearchResultField> ContentFields(SearchIndexDefinition def, SearchLoadedDocument doc, SearchQueryHit hit, SearchQueryRequest request, int dialect, List<string> lookup, HashSet<string> inLookup)
        {
            List<SearchResultField> fields = new List<SearchResultField>();
            Dictionary<string, SearchResultField> byName = new Dictionary<string, SearchResultField>(StringComparer.Ordinal);
            Dictionary<string, SearchResultField> yields = new Dictionary<string, SearchResultField>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, double> yv in hit.Yields)
            {
                yields[yv.Key] = new SearchResultField { Name = Utf8(yv.Key), Value = SearchValues.Number(yv.Value) };
            }
            if (request.Return == null)
            {
                foreach (KeyValuePair<string, SearchResultField> yf in yields) byName[yf.Key] = yf.Value;
                if (doc.ValueType == ValueTypeEnum.Hash)
                {
                    foreach (KeyValuePair<byte[], byte[]> f in doc.Fields)
                    {
                        string name = Encoding.UTF8.GetString(f.Key);
                        if (inLookup.Add(name)) lookup.Add(name);
                        byName[name] = new SearchResultField { Name = f.Key, Value = SearchValues.Bulk(f.Value) };
                    }
                }
                else if (doc.Json != null)
                {
                    string text = dialect >= 3 ? "[" + JsonFormatter.Serialize(doc.Json) + "]" : JsonFormatter.Serialize(doc.Json);
                    if (inLookup.Add("$")) lookup.Add("$");
                    byName["$"] = new SearchResultField { Name = Utf8("$"), Value = SearchValues.Bulk(text) };
                }
            }
            else
            {
                // A path that is returned under several names is read once.
                Dictionary<string, SearchValue?> read = new Dictionary<string, SearchValue?>(StringComparer.Ordinal);
                foreach (SearchReturnField rf in request.Return)
                {
                    if (inLookup.Add(rf.Name)) lookup.Add(rf.Name);
                    CommandBudget.Hold(_FieldSize + rf.Name.Length);
                    CommandBudget.Work(64);
                    SearchResultField? yf;
                    if (yields.TryGetValue(rf.Path, out yf))
                    {
                        byName[rf.Name] = new SearchResultField { Name = Utf8(rf.Name), Value = yf.Value };
                        continue;
                    }
                    SearchValue? v;
                    if (!read.TryGetValue(rf.Path, out v))
                    {
                        v = ReturnValue(def, doc, rf.Path, dialect);
                        read[rf.Path] = v;
                    }
                    if (v != null) byName[rf.Name] = new SearchResultField { Name = Utf8(rf.Name), Value = v };
                }
            }
            foreach (string name in lookup)
            {
                SearchResultField? f;
                if (byName.TryGetValue(name, out f)) fields.Add(f);
            }
            return fields;
        }

        private static SearchValue? ReturnValue(SearchIndexDefinition def, SearchLoadedDocument doc, string path, int dialect)
        {
            SearchFieldDefinition? field = def.GetField(path);
            string source = field != null ? field.Path : path;
            if (doc.ValueType == ValueTypeEnum.Hash)
            {
                byte[]? b = doc.Field(source);
                return b == null ? null : SearchValues.Bulk(b);
            }
            if (doc.Json == null) return null;
            if (!source.StartsWith("$", StringComparison.Ordinal)) return null;
            IReadOnlyList<JsonValue> matches = JsonSearchDocument.Select(doc.Json, source);
            if (matches.Count == 0) return null;
            if (dialect >= 3)
            {
                List<JsonValue?> list = new List<JsonValue?>(matches.Count);
                foreach (JsonValue m in matches) list.Add(m);
                return SearchValues.Bulk(JsonFormatter.SerializeList(list));
            }
            JsonValue first = matches[0];
            if (first.Kind == JsonValueKindEnum.String) return SearchValues.Bulk(first.String);
            return SearchValues.Bulk(JsonFormatter.Serialize(first));
        }

        #endregion
    }
}
