namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Range queries over one series as RedisTimeSeries runs them (<c>SeriesQuery</c>): the range start is clamped
    /// to retention, the open bucket of a compaction destination is added for <c>LATEST</c>, <c>FILTER_BY_TS</c> and
    /// <c>FILTER_BY_VALUE</c> apply, and <c>AGGREGATION</c> groups the samples into aligned buckets, including empty
    /// buckets (<c>EMPTY</c>), <c>BUCKETTIMESTAMP</c>, last-value carry for <c>last</c>, and the neighbor-based values
    /// of <c>twa</c>. <c>COUNT</c> is applied by the caller to the rows replied.
    /// </summary>
    public static class TimeSeriesQuery
    {
        #region Public-Methods

        /// <summary>
        /// Run a range query.
        /// </summary>
        /// <param name="meta">Series metadata.</param>
        /// <param name="store">Series samples.</param>
        /// <param name="options">Range options.</param>
        /// <param name="reverse">Newest first.</param>
        /// <param name="latest">The open bucket of a compaction destination for <c>LATEST</c>, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows (before <c>COUNT</c>).</returns>
        public static Task<List<TimeSeriesRow>> RunAsync(TimeSeriesMeta meta, ITimeSeriesSampleStore store, TimeSeriesRangeOptions options, bool reverse, TimeSeriesSample? latest, CancellationToken token = default)
        {
            return RunAsync(meta, store, options, reverse, latest, null, token);
        }

        /// <summary>
        /// Run a range query whose rows the caller cuts to <paramref name="count"/> (<c>TS.RANGE</c>,
        /// <c>TS.REVRANGE</c>, and <c>TS.MRANGE</c> without <c>GROUPBY</c>). A raw query (no aggregation, no filter,
        /// no <c>LATEST</c> bucket) then reads only the first <paramref name="count"/> samples in the requested order
        /// instead of the whole range (M21: <c>TS.REVRANGE - + COUNT 10</c> copied every sample of the series).
        /// </summary>
        /// <param name="meta">Series metadata.</param>
        /// <param name="store">Series samples.</param>
        /// <param name="options">Range options.</param>
        /// <param name="reverse">Newest first.</param>
        /// <param name="latest">The open bucket of a compaction destination for <c>LATEST</c>, or null.</param>
        /// <param name="count">Rows the caller keeps, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows (at least the first <paramref name="count"/> of the full result, in order).</returns>
        public static async Task<List<TimeSeriesRow>> RunAsync(TimeSeriesMeta meta, ITimeSeriesSampleStore store, TimeSeriesRangeOptions options, bool reverse, TimeSeriesSample? latest, long? count, CancellationToken token = default)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (options == null) throw new ArgumentNullException(nameof(options));
            long start = ClampedStart(meta, options.From);
            bool latestApplies = latest != null && options.Latest && meta.SourceKey != null && options.To > meta.LastTimestamp;
            if (count.HasValue && count.Value > 0 && count.Value <= Int32.MaxValue && options.Aggregations.Count == 0
                && options.FilterByTimestamps == null && options.FilterByValueMin == null && options.FilterByValueMax == null && !latestApplies)
            {
                List<TimeSeriesRow> limited = new List<TimeSeriesRow>();
                if (start > options.To) return limited;
                IReadOnlyList<TimeSeriesSample> first = await store.RangeAsync(start, options.To, reverse, (int)count.Value, token).ConfigureAwait(false);
                foreach (TimeSeriesSample s in first) limited.Add(new TimeSeriesRow(s.Timestamp, s.Value));
                return limited;
            }
            // The samples are there up to three times, until the rows are complete.
            long samplesBytes = 0;
            List<TimeSeriesSample> samples = new List<TimeSeriesSample>();
            if (start <= options.To)
            {
                IReadOnlyList<TimeSeriesSample> raw = await store.RangeAsync(start, options.To, false, 0, token).ConfigureAwait(false);
                samplesBytes = raw.Count * 48L;
                CommandBudget.Hold(samplesBytes);
                samples.AddRange(raw);
            }
            if (latest != null && options.Latest && meta.SourceKey != null && options.To > meta.LastTimestamp)
            {
                TimeSeriesSample l = latest.Value;
                if (l.Timestamp <= options.To && l.Timestamp >= start) samples.Add(l);
            }
            List<TimeSeriesSample> filtered = new List<TimeSeriesSample>(samples.Count);
            foreach (TimeSeriesSample s in samples)
            {
                if (PassesFilters(options, s)) filtered.Add(s);
            }
            if (reverse) filtered.Reverse();
            if (options.Aggregations.Count == 0)
            {
                CommandBudget.Hold(filtered.Count * 80L);
                List<TimeSeriesRow> rows = new List<TimeSeriesRow>(filtered.Count);
                foreach (TimeSeriesSample s in filtered) rows.Add(new TimeSeriesRow(s.Timestamp, s.Value));
                CommandBudget.Release(samplesBytes);
                return rows;
            }
            TimeSeriesAggregationRun run = new TimeSeriesAggregationRun(meta, store, options, reverse, AlignmentOf(options), count > 0 ? count : null);
            List<TimeSeriesRow> buckets = await run.RunAsync(filtered, token).ConfigureAwait(false);
            CommandBudget.Release(samplesBytes);
            return buckets;
        }

        /// <summary>
        /// Start of the bucket holding a timestamp (Redis <c>CalcBucketStart</c>); may be negative.
        /// </summary>
        /// <param name="timestamp">Timestamp.</param>
        /// <param name="bucketDuration">Bucket duration.</param>
        /// <param name="alignment">Alignment.</param>
        /// <returns>Bucket start.</returns>
        public static long BucketStart(long timestamp, long bucketDuration, long alignment)
        {
            long diff = unchecked(timestamp - alignment);
            long mod = ((diff % bucketDuration) + bucketDuration) % bucketDuration;
            return unchecked(timestamp - mod);
        }

        /// <summary>
        /// A bucket start with negative values raised to 0 (Redis <c>BucketStartNormalize</c>).
        /// </summary>
        /// <param name="bucketStart">Bucket start.</param>
        /// <returns>Normalized start.</returns>
        public static long NormalizeBucketStart(long bucketStart)
        {
            return bucketStart < 0 ? 0 : bucketStart;
        }

        /// <summary>
        /// The range start after retention: <c>max(from, lastTimestamp - retention)</c> when retention is set and the
        /// last timestamp exceeds it.
        /// </summary>
        /// <param name="meta">Series metadata.</param>
        /// <param name="from">Requested start.</param>
        /// <returns>Start.</returns>
        public static long ClampedStart(TimeSeriesMeta meta, long from)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            if (meta.RetentionMs > 0 && meta.LastTimestamp > meta.RetentionMs)
            {
                long min = meta.LastTimestamp - meta.RetentionMs;
                return from > min ? from : min;
            }
            return from;
        }

        /// <summary>
        /// Whether a sample passes <c>FILTER_BY_TS</c> and <c>FILTER_BY_VALUE</c>.
        /// </summary>
        /// <param name="options">Options.</param>
        /// <param name="sample">Sample.</param>
        /// <returns>True when kept.</returns>
        public static bool PassesFilters(TimeSeriesRangeOptions options, TimeSeriesSample sample)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.FilterByTimestamps != null && options.FilterByTimestamps.BinarySearch(sample.Timestamp) < 0) return false;
            if (options.FilterByValueMin != null && options.FilterByValueMax != null)
            {
                if (!(sample.Value >= options.FilterByValueMin.Value && sample.Value <= options.FilterByValueMax.Value)) return false;
            }
            return true;
        }

        /// <summary>
        /// The bucket alignment a query uses: the range start for <c>ALIGN start</c>, the range end for
        /// <c>ALIGN end</c>, the given timestamp, or 0.
        /// </summary>
        /// <param name="options">Options.</param>
        /// <returns>Alignment.</returns>
        public static long AlignmentOf(TimeSeriesRangeOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            switch (options.Alignment)
            {
                case TimeSeriesAlignmentEnum.Start: return options.From;
                case TimeSeriesAlignmentEnum.End: return options.To;
                case TimeSeriesAlignmentEnum.Timestamp: return options.AlignTimestamp;
                default: return 0;
            }
        }

        #endregion
    }
}
