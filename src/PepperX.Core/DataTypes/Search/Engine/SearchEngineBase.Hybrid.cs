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
    using PepperX.Core.DataTypes.Search.Index;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// <c>FT.HYBRID</c> (best effort): a full-text <c>SEARCH</c> and a <c>VSIM</c> vector similarity (KNN or RANGE)
    /// fused with <c>COMBINE RRF</c> (default: constant 60, window 20) or <c>COMBINE LINEAR</c>, then <c>LOAD</c> and
    /// <c>LIMIT</c>. The reply is RediSearch's map: <c>total_results</c>, <c>results</c>, <c>warnings</c>,
    /// <c>execution_time</c>.
    /// </summary>
    internal abstract partial class SearchEngineBase
    {
        #region Public-Methods-Hybrid

        /// <inheritdoc/>
        public async Task<SearchValueResult> SearchHybridAsync(DataTypeContext context, SearchHybridRequest request, CancellationToken token = default)
        {
            long started = SearchTelemetry.QueriesEnabled() ? Stopwatch.GetTimestamp() : 0;
            bool ok = false;
            try
            {
                SearchValueResult result = await SearchHybridCoreAsync(context, request, token).ConfigureAwait(false);
                ok = true;
                return result;
            }
            finally
            {
                if (started != 0) SearchTelemetry.RecordQuery(SearchTelemetry.CommandHybrid, started, ok);
            }
        }

        private async Task<SearchValueResult> SearchHybridCoreAsync(DataTypeContext context, SearchHybridRequest request, CancellationToken token)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            SearchContainerState state = await StateAsync(context, token).ConfigureAwait(false);
            SearchIndexHandle handle = Require(state, request.IndexName);
            request.ThrowIfArgumentError();
            Stopwatch sw = Stopwatch.StartNew();
            HybridArguments h = HybridArguments.Parse(request.Arguments);
            SearchAggregateRequest text = new SearchAggregateRequest { IndexName = request.IndexName, Query = h.Query };
            text.Options.Parameters = h.Parameters;
            text.Options.Dialect = 2;
            if (h.Scorer != null) text.Options.Scorer = h.Scorer;
            List<SearchQueryHit> textHits = (await MatchAsync(context, state, handle, text, null, -1, token).ConfigureAwait(false)).Hits;
            SearchFieldDefinition? field = handle.Definition.GetField(h.VectorField);
            if (field == null || (field.Type & SearchFieldTypeEnum.Vector) == 0) throw new CommandException("SEARCH_PROP_NOT_FOUND Unknown field `" + h.VectorField + "`");
            byte[] blob = h.VectorBlob ?? Array.Empty<byte>();
            if (h.VectorParam != null)
            {
                byte[]? p;
                if (!h.Parameters.TryGetValue(h.VectorParam, out p)) throw new CommandException(SearchErrors.ParameterNotFound(h.VectorParam));
                blob = p;
            }
            double[]? query = MemorySearchIndex.DecodeVector(blob, field.VectorType, field.VectorDimension);
            if (query == null) throw new CommandException("SEARCH_QUERY_BAD Error parsing vector similarity query: query vector blob size (" + blob.Length.ToString(CultureInfo.InvariantCulture) + ") does not match index's expected size");
            bool single = !String.Equals(field.VectorType, "FLOAT64", StringComparison.OrdinalIgnoreCase);
            List<KeyValuePair<string, double>> vectorHits = handle.Read(index =>
            {
                List<KeyValuePair<string, double>> list = new List<KeyValuePair<string, double>>();
                foreach (SearchDocumentMetadata md in index.Documents())
                {
                    IReadOnlyList<SearchFieldValue>? vals;
                    if (!md.Values.TryGetValue(field.Name, out vals) || vals == null || vals.Count == 0 || vals[0].Bytes == null) continue;
                    double[]? v = MemorySearchIndex.DecodeVector(vals[0].Bytes!, field.VectorType, field.VectorDimension);
                    if (v == null) continue;
                    double d = SearchVectorDistance.Compute(field.VectorDistanceMetric, query, v, single);
                    if (h.Radius.HasValue && d > h.Radius.Value) continue;
                    list.Add(new KeyValuePair<string, double>(md.Key, d));
                }
                list.Sort((a, b) => a.Value.CompareTo(b.Value));
                return list;
            });
            if (!h.Radius.HasValue && vectorHits.Count > h.K) vectorHits.RemoveRange(h.K, vectorHits.Count - h.K);

            Dictionary<string, double> fused = new Dictionary<string, double>(StringComparer.Ordinal);
            List<string> order = new List<string>();
            int textWindow = Math.Min(h.Window, textHits.Count);
            int vectorWindow = Math.Min(h.Window, vectorHits.Count);
            for (int i = 0; i < textWindow; i++)
            {
                string key = textHits[i].Key;
                double s = h.Linear ? h.Alpha * textHits[i].Score : 1.0 / (h.Constant + i + 1);
                if (!fused.ContainsKey(key)) order.Add(key);
                fused[key] = (fused.ContainsKey(key) ? fused[key] : 0) + s;
            }
            for (int i = 0; i < vectorWindow; i++)
            {
                string key = vectorHits[i].Key;
                double s = h.Linear ? h.Beta * (1.0 / (1.0 + vectorHits[i].Value)) : 1.0 / (h.Constant + i + 1);
                if (!fused.ContainsKey(key)) order.Add(key);
                fused[key] = (fused.ContainsKey(key) ? fused[key] : 0) + s;
            }
            List<KeyValuePair<int, string>> ranked = new List<KeyValuePair<int, string>>();
            for (int i = 0; i < order.Count; i++) ranked.Add(new KeyValuePair<int, string>(i, order[i]));
            ranked.Sort((a, b) =>
            {
                int c = fused[b.Value].CompareTo(fused[a.Value]);
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            List<string> page = new List<string>();
            for (long i = h.Offset; i < ranked.Count && page.Count < h.Limit; i++) page.Add(ranked[(int)i].Value);
            Dictionary<string, SearchLoadedDocument> docs = new Dictionary<string, SearchLoadedDocument>(StringComparer.Ordinal);
            if (h.Load != null && page.Count > 0) docs = await LoadManyAsync(context, page, token).ConfigureAwait(false);
            List<SearchValue> results = new List<SearchValue>();
            foreach (string key in page)
            {
                List<KeyValuePair<string, SearchValue>> row = new List<KeyValuePair<string, SearchValue>>();
                if (h.Load == null)
                {
                    row.Add(new KeyValuePair<string, SearchValue>("__key", SearchValues.Bulk(key)));
                    row.Add(new KeyValuePair<string, SearchValue>("__score", SearchValues.Number(fused[key])));
                }
                else
                {
                    SearchLoadedDocument? doc;
                    docs.TryGetValue(key, out doc);
                    foreach (string f in h.Load)
                    {
                        if (f == "__key") row.Add(new KeyValuePair<string, SearchValue>(f, SearchValues.Bulk(key)));
                        else if (f == "__score") row.Add(new KeyValuePair<string, SearchValue>(f, SearchValues.Number(fused[key])));
                        else if (doc != null)
                        {
                            SearchFieldDefinition? lf = handle.Definition.GetField(f);
                            byte[]? b = doc.Field(lf != null ? lf.Path : f);
                            if (b != null) row.Add(new KeyValuePair<string, SearchValue>(f, SearchValues.Bulk(b)));
                        }
                    }
                }
                SearchValue map = new SearchValue { Kind = SearchValueKindEnum.Map };
                foreach (KeyValuePair<string, SearchValue> e in row) map.Entries.Add(new KeyValuePair<SearchValue, SearchValue>(SearchValues.Bulk(e.Key), e.Value));
                results.Add(map);
            }
            List<KeyValuePair<string, SearchValue>> reply = new List<KeyValuePair<string, SearchValue>>
            {
                new KeyValuePair<string, SearchValue>("total_results", SearchValues.Int(ranked.Count)),
                new KeyValuePair<string, SearchValue>("results", SearchValues.Array(results)),
                new KeyValuePair<string, SearchValue>("warnings", SearchValues.Array(new List<SearchValue>())),
                new KeyValuePair<string, SearchValue>("execution_time", SearchValues.InfoDouble(Math.Round(sw.Elapsed.TotalMilliseconds, 6)))
            };
            return new SearchValueResult { Value = SearchValues.Map(reply) };
        }

        #endregion
    }
}
