namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Reference implementation of the multi-series time series commands over <see cref="ITimeSeriesKeyspace"/>
    /// and its label index, ported from RedisTimeSeries 8.12.1: <c>TS.MGET</c>, <c>TS.MRANGE</c>,
    /// <c>TS.MREVRANGE</c> (with <c>GROUPBY</c> and <c>REDUCE</c>), <c>TS.QUERYINDEX</c>, <c>TS.QUERYLABELS</c>,
    /// <c>TS.NRANGE</c>, and <c>TS.NREVRANGE</c>. Series are visited in key order.
    /// </summary>
    public static class TimeSeriesMultiOperations
    {
        #region Public-Methods

        /// <summary>
        /// <c>TS.MGET</c>.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries.</returns>
        public static async Task<TimeSeriesMultiResult> MGetAsync(ITimeSeriesKeyspace ks, TimeSeriesMGetRequest request, CancellationToken token = default)
        {
            if (ks == null) throw new ArgumentNullException(nameof(ks));
            if (request == null) throw new ArgumentNullException(nameof(request));
            TimeSeriesMultiResult result = new TimeSeriesMultiResult();
            IReadOnlyList<string> keys = await ks.QueryIndexAsync(request.Filters, token).ConfigureAwait(false);
            foreach (string key in keys)
            {
                TimeSeriesHandle h = await ks.OpenAsync(key, token).ConfigureAwait(false);
                if (!h.IsSeries) continue;
                TimeSeriesMultiEntry entry = new TimeSeriesMultiEntry { Key = key };
                entry.Labels = ReplyLabels(h.RequireMeta().Labels, request.WithLabels, request.SelectedLabels);
                entry.Sample = await TimeSeriesOperations.LastSampleAsync(ks, h, request.Latest, token).ConfigureAwait(false);
                result.Entries.Add(entry);
            }
            return result;
        }

        /// <summary>
        /// <c>TS.MRANGE</c> and <c>TS.MREVRANGE</c>.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries.</returns>
        public static async Task<TimeSeriesMultiResult> MRangeAsync(ITimeSeriesKeyspace ks, TimeSeriesMultiRangeRequest request, CancellationToken token = default)
        {
            if (ks == null) throw new ArgumentNullException(nameof(ks));
            if (request == null) throw new ArgumentNullException(nameof(request));
            TimeSeriesMultiResult result = new TimeSeriesMultiResult();
            IReadOnlyList<string> keys = await ks.QueryIndexAsync(request.Filters, token).ConfigureAwait(false);
            if (request.GroupByLabel == null)
            {
                foreach (string key in keys)
                {
                    TimeSeriesHandle h = await ks.OpenAsync(key, token).ConfigureAwait(false);
                    if (!h.IsSeries) continue;
                    List<TimeSeriesRow> rows = await TimeSeriesOperations.QuerySeriesAsync(ks, h, request.Options, request.Reverse, request.Options.Count, token).ConfigureAwait(false);
                    if (request.ExcludeEmpty && rows.Count == 0) continue;
                    TimeSeriesMultiEntry entry = new TimeSeriesMultiEntry { Key = key };
                    entry.Labels = ReplyLabels(h.RequireMeta().Labels, request.WithLabels, request.SelectedLabels);
                    entry.Aggregators.AddRange(request.Options.Aggregations);
                    entry.Rows = TimeSeriesOperations.ApplyCount(rows, request.Options.Count);
                    result.Entries.Add(entry);
                }
                return result;
            }

            SortedDictionary<string, List<string>> groups = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            Dictionary<string, List<TimeSeriesRow>> rowsByKey = new Dictionary<string, List<TimeSeriesRow>>(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                TimeSeriesHandle h = await ks.OpenAsync(key, token).ConfigureAwait(false);
                if (!h.IsSeries) continue;
                string? value = h.RequireMeta().GetLabel(request.GroupByLabel);
                if (value == null) continue;
                List<string>? members;
                if (!groups.TryGetValue(value, out members))
                {
                    members = new List<string>();
                    groups[value] = members;
                }
                members.Add(key);
                rowsByKey[key] = await TimeSeriesOperations.QuerySeriesAsync(ks, h, request.Options, false, request.Reverse ? null : request.Options.Count, token).ConfigureAwait(false);
            }
            foreach (KeyValuePair<string, List<string>> group in groups)
            {
                List<List<TimeSeriesRow>> inputs = new List<List<TimeSeriesRow>>();
                foreach (string key in group.Value) inputs.Add(rowsByKey[key]);
                List<TimeSeriesRow> reduced = Reduce(inputs, request.Reducer, token);
                if (request.Reverse) reduced.Reverse();
                List<TimeSeriesLabel> groupLabels = new List<TimeSeriesLabel>
                {
                    new TimeSeriesLabel(request.GroupByLabel, group.Key),
                    new TimeSeriesLabel("__reducer__", TimeSeriesAggregator.LowerName(request.Reducer)),
                    new TimeSeriesLabel("__source__", String.Join(",", group.Value))
                };
                TimeSeriesMultiEntry entry = new TimeSeriesMultiEntry { Key = request.GroupByLabel + "=" + group.Key };
                entry.Labels = ReplyLabels(groupLabels, request.WithLabels, request.SelectedLabels);
                entry.Reducer = request.Reducer;
                entry.Sources.AddRange(group.Value);
                entry.Aggregators.AddRange(request.Options.Aggregations);
                entry.Rows = TimeSeriesOperations.ApplyCount(reduced, request.Options.Count);
                result.Entries.Add(entry);
            }
            return result;
        }

        /// <summary>
        /// <c>TS.QUERYINDEX</c>.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sorted keys.</returns>
        public static async Task<TimeSeriesKeysResult> QueryIndexAsync(ITimeSeriesKeyspace ks, TimeSeriesQueryIndexRequest request, CancellationToken token = default)
        {
            if (ks == null) throw new ArgumentNullException(nameof(ks));
            if (request == null) throw new ArgumentNullException(nameof(request));
            IReadOnlyList<string> keys = await ks.QueryIndexAsync(request.Filters, token).ConfigureAwait(false);
            return new TimeSeriesKeysResult { Names = new List<string>(keys) };
        }

        /// <summary>
        /// <c>TS.QUERYLABELS</c>: the label names (<c>LABELS</c>) or the values of one label (<c>VALUES</c>) over
        /// the matching series, sorted and unique.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sorted names.</returns>
        public static async Task<TimeSeriesKeysResult> QueryLabelsAsync(ITimeSeriesKeyspace ks, TimeSeriesQueryLabelsRequest request, CancellationToken token = default)
        {
            if (ks == null) throw new ArgumentNullException(nameof(ks));
            if (request == null) throw new ArgumentNullException(nameof(request));
            IReadOnlyList<string> keys = request.Filters == null
                ? await ks.IndexedKeysAsync(token).ConfigureAwait(false)
                : await ks.QueryIndexAsync(request.Filters, token).ConfigureAwait(false);
            SortedSet<string> names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                TimeSeriesHandle h = await ks.OpenAsync(key, token).ConfigureAwait(false);
                if (!h.IsSeries) continue;
                foreach (TimeSeriesLabel l in h.RequireMeta().Labels)
                {
                    if (request.Subtype == TimeSeriesQueryLabelsSubtypeEnum.Labels) names.Add(l.Name);
                    else if (String.Equals(l.Name, request.Label, StringComparison.Ordinal) && l.Value != null) names.Add(l.Value);
                }
            }
            return new TimeSeriesKeysResult { Names = new List<string>(names) };
        }

        /// <summary>
        /// <c>TS.NRANGE</c> and <c>TS.NREVRANGE</c>: one range query per key (each with its own aggregations), merged
        /// by timestamp into rows holding every key's values (NaN where a key has no row).
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Merged rows.</returns>
        public static async Task<TimeSeriesRangeResult> NRangeAsync(ITimeSeriesKeyspace ks, TimeSeriesNRangeRequest request, CancellationToken token = default)
        {
            if (ks == null) throw new ArgumentNullException(nameof(ks));
            if (request == null) throw new ArgumentNullException(nameof(request));
            List<TimeSeriesHandle> handles = new List<TimeSeriesHandle>();
            foreach (string key in request.Keys)
            {
                handles.Add(await TimeSeriesOperations.OpenSeriesAsync(ks, key, false, token).ConfigureAwait(false));
            }
            List<List<TimeSeriesRow>> perKey = new List<List<TimeSeriesRow>>();
            List<int> widths = new List<int>();
            for (int i = 0; i < handles.Count; i++)
            {
                TimeSeriesRangeOptions o = CloneOptions(request.Options);
                if (i < request.KeyAggregations.Count) o.Aggregations = new List<TimeSeriesAggregationEnum>(request.KeyAggregations[i]);
                perKey.Add(await TimeSeriesOperations.QuerySeriesAsync(ks, handles[i], o, request.Reverse, o.Count, token).ConfigureAwait(false));
                widths.Add(Math.Max(1, o.Aggregations.Count));
            }
            int width = 0;
            foreach (int w in widths) width += w;
            long limit = request.Options.Count ?? Int64.MaxValue;
            int[] pos = new int[perKey.Count];
            TimeSeriesRangeResult result = new TimeSeriesRangeResult();
            while (result.Rows.Count < limit)
            {
                bool found = false;
                long target = 0;
                for (int i = 0; i < perKey.Count; i++)
                {
                    if (pos[i] >= perKey[i].Count) continue;
                    long ts = perKey[i][pos[i]].Timestamp;
                    if (!found || (request.Reverse ? (ulong)ts > (ulong)target : (ulong)ts < (ulong)target))
                    {
                        target = ts;
                        found = true;
                    }
                }
                if (!found) break;
                token.ThrowIfCancellationRequested();
                CommandBudget.Hold(80 + width * sizeof(double));
                double[] values = new double[width];
                int offset = 0;
                for (int i = 0; i < perKey.Count; i++)
                {
                    if (pos[i] < perKey[i].Count && perKey[i][pos[i]].Timestamp == target)
                    {
                        double[] v = perKey[i][pos[i]].Values;
                        for (int j = 0; j < widths[i]; j++) values[offset + j] = j < v.Length ? v[j] : Double.NaN;
                        pos[i]++;
                    }
                    else
                    {
                        for (int j = 0; j < widths[i]; j++) values[offset + j] = Double.NaN;
                    }
                    offset += widths[i];
                }
                result.Rows.Add(new TimeSeriesRow(target, values));
            }
            return result;
        }

        /// <summary>
        /// The labels a multi-series reply shows: all of them (<c>WITHLABELS</c>), the selected ones matched
        /// without regard to case with a null value when absent (<c>SELECTED_LABELS</c>), or none.
        /// </summary>
        /// <param name="labels">Series labels.</param>
        /// <param name="withLabels">WITHLABELS.</param>
        /// <param name="selected">SELECTED_LABELS.</param>
        /// <returns>Labels.</returns>
        public static List<TimeSeriesLabel> ReplyLabels(IReadOnlyList<TimeSeriesLabel> labels, bool withLabels, IReadOnlyList<string> selected)
        {
            List<TimeSeriesLabel> list = new List<TimeSeriesLabel>();
            if (labels == null) return list;
            if (withLabels)
            {
                foreach (TimeSeriesLabel l in labels) list.Add(new TimeSeriesLabel(l.Name, l.Value));
                return list;
            }
            if (selected == null) return list;
            foreach (string name in selected)
            {
                TimeSeriesLabel? match = null;
                foreach (TimeSeriesLabel l in labels)
                {
                    if (String.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        match = l;
                        break;
                    }
                }
                list.Add(match != null ? new TimeSeriesLabel(match.Name, match.Value) : new TimeSeriesLabel(name, null));
            }
            return list;
        }

        /// <summary>
        /// Merge series rows by timestamp with a reducer (Redis <c>MultiSeriesReduce</c>): NaN values are skipped, and
        /// a timestamp with no valid value gives 0 for the count reducers and NaN otherwise.
        /// </summary>
        /// <param name="inputs">Rows per series, oldest first.</param>
        /// <param name="reducer">Reducer.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reduced rows, oldest first.</returns>
        public static List<TimeSeriesRow> Reduce(List<List<TimeSeriesRow>> inputs, TimeSeriesAggregationEnum reducer, CancellationToken token = default)
        {
            if (inputs == null) throw new ArgumentNullException(nameof(inputs));
            List<TimeSeriesSample> merged = new List<TimeSeriesSample>();
            int[] pos = new int[inputs.Count];
            while (true)
            {
                int best = -1;
                for (int i = 0; i < inputs.Count; i++)
                {
                    if (pos[i] >= inputs[i].Count) continue;
                    if (best < 0 || (ulong)inputs[i][pos[i]].Timestamp < (ulong)inputs[best][pos[best]].Timestamp) best = i;
                }
                if (best < 0) break;
                // A merged sample, and the row that can come of it.
                CommandBudget.Grow(merged.Count, 24 + 80, token);
                TimeSeriesRow row = inputs[best][pos[best]];
                merged.Add(new TimeSeriesSample(row.Timestamp, row.Values.Length > 0 ? row.Values[0] : Double.NaN));
                pos[best]++;
            }
            List<TimeSeriesRow> result = new List<TimeSeriesRow>();
            TimeSeriesAggregator agg = new TimeSeriesAggregator(reducer, false);
            int k = 0;
            while (k < merged.Count)
            {
                long ts = merged[k].Timestamp;
                bool anyValid = false;
                while (k < merged.Count && merged[k].Timestamp == ts)
                {
                    if (agg.IsValueValid(merged[k].Value))
                    {
                        agg.Append(merged[k].Value, merged[k].Timestamp);
                        anyValid = true;
                    }
                    k++;
                }
                double value;
                if (anyValid) value = agg.Finalize();
                else if (reducer == TimeSeriesAggregationEnum.Count || reducer == TimeSeriesAggregationEnum.CountNan || reducer == TimeSeriesAggregationEnum.CountAll) value = agg.FinalizeEmpty();
                else value = Double.NaN;
                agg.Reset();
                result.Add(new TimeSeriesRow(ts, value));
            }
            return result;
        }

        #endregion

        #region Private-Methods

        private static TimeSeriesRangeOptions CloneOptions(TimeSeriesRangeOptions o)
        {
            return new TimeSeriesRangeOptions
            {
                From = o.From,
                To = o.To,
                Latest = o.Latest,
                Count = o.Count,
                Aggregations = new List<TimeSeriesAggregationEnum>(o.Aggregations),
                BucketDurationMs = o.BucketDurationMs,
                BucketTimestamp = o.BucketTimestamp,
                Empty = o.Empty,
                Alignment = o.Alignment,
                AlignTimestamp = o.AlignTimestamp,
                FilterByTimestamps = o.FilterByTimestamps == null ? null : new List<long>(o.FilterByTimestamps),
                FilterByValueMin = o.FilterByValueMin,
                FilterByValueMax = o.FilterByValueMax
            };
        }

        #endregion
    }
}
