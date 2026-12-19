namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Reference implementation of the single-series time series commands over <see cref="ITimeSeriesKeyspace"/>,
    /// shared by the Memory and Durable engines, ported from RedisTimeSeries 8.12.1: <c>TS.CREATE</c>,
    /// <c>TS.ALTER</c>, <c>TS.ADD</c>, <c>TS.MADD</c>, <c>TS.INCRBY</c>, <c>TS.DECRBY</c>, <c>TS.DEL</c>,
    /// <c>TS.GET</c>, <c>TS.INFO</c>, <c>TS.RANGE</c>, <c>TS.REVRANGE</c>, <c>TS.READ</c>, <c>TS.CREATERULE</c>, and
    /// <c>TS.DELETERULE</c>. Compaction runs inside the write that feeds it (bucket close, upserts into the open or
    /// an older bucket, and deletes), as in Redis. Errors are thrown as <see cref="CommandException"/> with Redis's
    /// text. The caller holds the keys' lock or transaction.
    /// </summary>
    public static class TimeSeriesOperations
    {
        #region Public-Methods

        /// <summary>
        /// <c>TS.CREATE</c>.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>OK.</returns>
        public static async Task<OkResult> CreateAsync(ITimeSeriesKeyspace ks, TimeSeriesCreateRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            if (request.Options.Error != null) throw new CommandException(request.Options.Error);
            TimeSeriesHandle h = await ks.OpenAsync(request.Key, token).ConfigureAwait(false);
            if (h.Status != TimeSeriesKeyStatusEnum.Missing) throw new CommandException(TimeSeriesErrors.KeyExists);
            await ks.CreateAsync(request.Key, request.Options.ToMeta(), token).ConfigureAwait(false);
            ks.Notify("ts.create", request.Key);
            return new OkResult();
        }

        /// <summary>
        /// <c>TS.ALTER</c>: only the options given change; <c>LABELS</c> replaces every label.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>OK.</returns>
        public static async Task<OkResult> AlterAsync(ITimeSeriesKeyspace ks, TimeSeriesCreateRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            if (request.Options.Error != null) throw new CommandException(request.Options.Error);
            TimeSeriesHandle h = await OpenSeriesAsync(ks, request.Key, false, token).ConfigureAwait(false);
            TimeSeriesMeta meta = h.RequireMeta();
            TimeSeriesCreateOptions o = request.Options;
            if (o.RetentionMs != null) meta.RetentionMs = o.RetentionMs.Value;
            if (o.ChunkSizeBytes != null) meta.ChunkSizeBytes = o.ChunkSizeBytes.Value;
            if (o.DuplicatePolicy != null) meta.DuplicatePolicy = o.DuplicatePolicy;
            bool labels = false;
            if (o.Labels != null)
            {
                meta.Labels = new List<TimeSeriesLabel>();
                foreach (TimeSeriesLabel l in o.Labels) meta.Labels.Add(new TimeSeriesLabel(l.Name, l.Value));
                labels = true;
            }
            if (o.HasIgnore)
            {
                meta.IgnoreMaxTimeDiff = o.IgnoreMaxTimeDiff;
                meta.IgnoreMaxValDiff = o.IgnoreMaxValDiff;
            }
            await ks.SaveAsync(h, labels, token).ConfigureAwait(false);
            ks.Notify("ts.alter", request.Key);
            return new OkResult();
        }

        /// <summary>
        /// <c>TS.ADD</c>. The <c>ts.add</c> event is published even when the write fails, as Redis does.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The timestamp stored (the last timestamp when <c>IGNORE</c> drops the sample).</returns>
        public static async Task<TimeSeriesTimestampResult> AddAsync(ITimeSeriesKeyspace ks, TimeSeriesAddRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            try
            {
                long ts = request.Timestamp ?? ks.NowUnixMs();
                TimeSeriesHandle h = await ks.OpenAsync(request.Key, token).ConfigureAwait(false);
                if (h.Status == TimeSeriesKeyStatusEnum.Missing)
                {
                    if (request.Options.Error != null) throw new CommandException(request.Options.Error);
                    h = await ks.CreateAsync(request.Key, request.Options.ToMeta(), token).ConfigureAwait(false);
                }
                else if (!h.IsSeries)
                {
                    throw new CommandException(TimeSeriesErrors.NotTsdbKey);
                }
                else if (request.OnDuplicateError != null)
                {
                    throw new CommandException(request.OnDuplicateError);
                }
                TimeSeriesMAddOutcome outcome = await InternalAddAsync(ks, h, ts, request.Value, request.OnDuplicate, token).ConfigureAwait(false);
                if (outcome.Error != null) throw new CommandException(outcome.Error);
                return new TimeSeriesTimestampResult { Timestamp = outcome.Timestamp };
            }
            finally
            {
                ks.Notify("ts.add", request.Key);
            }
        }

        /// <summary>
        /// <c>TS.MADD</c>: each entry succeeds or fails on its own; a missing key fails
        /// (<c>TSDB: the key is not a TSDB key</c>). One <c>*</c> time is shared by every entry.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Outcomes.</returns>
        public static async Task<TimeSeriesMAddResult> MAddAsync(ITimeSeriesKeyspace ks, TimeSeriesMAddRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            TimeSeriesMAddResult result = new TimeSeriesMAddResult();
            long? now = null;
            foreach (TimeSeriesMAddEntry e in request.Entries)
            {
                if (e.Error != null)
                {
                    result.Outcomes.Add(new TimeSeriesMAddOutcome { Error = e.Error });
                    continue;
                }
                long ts;
                if (e.Timestamp != null)
                {
                    ts = e.Timestamp.Value;
                }
                else
                {
                    if (now == null) now = ks.NowUnixMs();
                    ts = now.Value;
                }
                TimeSeriesHandle h = await ks.OpenAsync(e.Key, token).ConfigureAwait(false);
                if (!h.IsSeries)
                {
                    result.Outcomes.Add(new TimeSeriesMAddOutcome { Error = TimeSeriesErrors.NotTsdbKey });
                    continue;
                }
                result.Outcomes.Add(await InternalAddAsync(ks, h, ts, e.Value, null, token).ConfigureAwait(false));
            }
            foreach (TimeSeriesMAddEntry e in request.Entries) ks.Notify("ts.add", e.Key);
            return result;
        }

        /// <summary>
        /// <c>TS.INCRBY</c> and <c>TS.DECRBY</c>.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The timestamp stored.</returns>
        public static async Task<TimeSeriesTimestampResult> IncrByAsync(ITimeSeriesKeyspace ks, TimeSeriesIncrByRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            TimeSeriesHandle h = await ks.OpenAsync(request.Key, token).ConfigureAwait(false);
            if (h.Status == TimeSeriesKeyStatusEnum.WrongType) throw new CommandException(TimeSeriesErrors.ErrWrongType);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            long ts = request.Timestamp ?? ks.NowUnixMs();
            if (h.Status == TimeSeriesKeyStatusEnum.Missing)
            {
                if (request.Options.Error != null) throw new CommandException(request.Options.Error);
                h = await ks.CreateAsync(request.Key, request.Options.ToMeta(), token).ConfigureAwait(false);
            }
            TimeSeriesMeta meta = h.RequireMeta();
            if ((ulong)ts < (ulong)meta.LastTimestamp && meta.LastTimestamp != 0)
            {
                throw new CommandException(TimeSeriesErrors.IncrementTimestampTooOld);
            }
            double result = meta.LastValue;
            if (Double.IsNaN(result)) throw new CommandException(TimeSeriesErrors.IncrementNaN);
            result = request.Decrement ? result - request.Delta : result + request.Delta;
            TimeSeriesMAddOutcome outcome = await InternalAddAsync(ks, h, ts, result, TimeSeriesDuplicatePolicyEnum.Last, token).ConfigureAwait(false);
            if (outcome.Error != null) throw new CommandException(outcome.Error);
            ks.Notify(request.Decrement ? "ts.decrby" : "ts.incrby", request.Key);
            return new TimeSeriesTimestampResult { Timestamp = outcome.Timestamp };
        }

        /// <summary>
        /// <c>TS.DEL</c>.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Samples deleted.</returns>
        public static async Task<CountResult> DeleteAsync(ITimeSeriesKeyspace ks, TimeSeriesDeleteRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            TimeSeriesHandle h = await OpenSeriesAsync(ks, request.Key, false, token).ConfigureAwait(false);
            TimeSeriesMeta meta = h.RequireMeta();
            if (meta.Rules.Count > 0 && meta.RetentionMs != 0)
            {
                bool valid = !IsObsolete(request.From, meta.LastTimestamp, meta.RetentionMs);
                foreach (CompactionRule rule in meta.Rules)
                {
                    long start = TimeSeriesQuery.NormalizeBucketStart(TimeSeriesQuery.BucketStart(request.From, rule.BucketDurationMs, rule.AlignmentMs));
                    if (IsObsolete(start, meta.LastTimestamp, meta.RetentionMs)) valid = false;
                }
                if (!valid) throw new CommandException(TimeSeriesErrors.DeleteBeyondRetention);
            }
            long deleted = await DeleteRangeInternalAsync(ks, h, request.From, request.To, token).ConfigureAwait(false);
            ks.Notify("ts.del", request.Key);
            return new CountResult { Count = deleted };
        }

        /// <summary>
        /// <c>TS.GET</c>.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The last sample (or the open bucket with <c>LATEST</c>).</returns>
        public static async Task<TimeSeriesGetResult> GetAsync(ITimeSeriesKeyspace ks, TimeSeriesGetRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            TimeSeriesHandle h = await OpenSeriesAsync(ks, request.Key, false, token).ConfigureAwait(false);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            return new TimeSeriesGetResult { Sample = await LastSampleAsync(ks, h, request.Latest, token).ConfigureAwait(false) };
        }

        /// <summary>
        /// <c>TS.INFO</c>.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Info.</returns>
        public static async Task<TimeSeriesInfoResult> InfoAsync(ITimeSeriesKeyspace ks, TimeSeriesInfoRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            TimeSeriesHandle h = await OpenSeriesAsync(ks, request.Key, true, token).ConfigureAwait(false);
            TimeSeriesMeta meta = h.RequireMeta();
            ITimeSeriesSampleStore store = h.RequireStore();
            IReadOnlyList<TimeSeriesChunkInfo> chunks = await store.GetChunksAsync(meta, token).ConfigureAwait(false);
            long stored = 0;
            foreach (TimeSeriesChunkInfo c in chunks) stored += c.Samples;

            long skipped = 0;
            long first = 0;
            if (meta.TotalSamples != 0)
            {
                long min = 0;
                if (meta.RetentionMs != 0 && meta.RetentionMs < meta.LastTimestamp) min = meta.LastTimestamp - meta.RetentionMs;
                if (min > 0) skipped = await store.CountAsync(0, min - 1, token).ConfigureAwait(false);
                IReadOnlyList<TimeSeriesSample> f = await store.RangeAsync(min, meta.LastTimestamp, false, 1, token).ConfigureAwait(false);
                if (f.Count > 0) first = f[0].Timestamp;
            }

            TimeSeriesInfoResult info = new TimeSeriesInfoResult();
            info.TotalSamples = meta.TotalSamples - skipped;
            info.MemoryUsage = TimeSeriesAccounting.Bytes(meta, stored, chunks.Count);
            info.FirstTimestamp = first;
            info.LastTimestamp = meta.LastTimestamp;
            info.RetentionTime = meta.RetentionMs;
            info.ChunkCount = chunks.Count;
            info.ChunkSize = meta.ChunkSizeBytes;
            info.Uncompressed = meta.Uncompressed;
            info.DuplicatePolicy = meta.DuplicatePolicy ?? TimeSeriesDuplicatePolicyEnum.Block;
            foreach (TimeSeriesLabel l in meta.Labels) info.Labels.Add(new TimeSeriesLabel(l.Name, l.Value));
            info.SourceKey = meta.SourceKey;
            foreach (CompactionRule r in meta.Rules) info.Rules.Add(r.Clone());
            info.IgnoreMaxTimeDiff = meta.IgnoreMaxTimeDiff;
            info.IgnoreMaxValDiff = meta.IgnoreMaxValDiff;
            info.Debug = request.Debug;
            if (request.Debug)
            {
                info.KeySelfName = request.Key;
                info.Chunks.AddRange(chunks);
            }
            return info;
        }

        /// <summary>
        /// <c>TS.RANGE</c> and <c>TS.REVRANGE</c>.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        public static async Task<TimeSeriesRangeResult> RangeAsync(ITimeSeriesKeyspace ks, TimeSeriesRangeRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            TimeSeriesHandle h = await OpenSeriesAsync(ks, request.Key, false, token).ConfigureAwait(false);
            if (request.ArgumentError != null) throw new CommandException(request.ArgumentError);
            List<TimeSeriesRow> rows = await QuerySeriesAsync(ks, h, request.Options, request.Reverse, request.Options.Count, token).ConfigureAwait(false);
            return new TimeSeriesRangeResult { Rows = ApplyCount(rows, request.Options.Count) };
        }

        /// <summary>
        /// <c>TS.READ</c> without blocking: the samples from the cursor on (at most <c>MAX_COUNT</c>). With
        /// <c>BLOCK</c>, fewer than <c>min_count</c> samples (or a missing key) set
        /// <see cref="TimeSeriesRangeResult.Pending"/> so the engine parks the client and retries on writes to the
        /// key; on timeout it calls again with <paramref name="flush"/> set.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="flush">Reply whatever is available (the block timed out or the key was deleted).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows, or pending.</returns>
        public static async Task<TimeSeriesRangeResult> ReadAsync(ITimeSeriesKeyspace ks, TimeSeriesReadRequest request, bool flush = false, CancellationToken token = default)
        {
            Check(ks, request);
            bool requireFull = request.BlockMs != null && !flush;
            TimeSeriesHandle h = await ks.OpenAsync(request.Key, token).ConfigureAwait(false);
            if (h.Status == TimeSeriesKeyStatusEnum.WrongType) throw new CommandException(TimeSeriesErrors.WrongType);
            if (!h.IsSeries) return new TimeSeriesRangeResult { Pending = requireFull };
            TimeSeriesMeta meta = h.RequireMeta();
            long cursor = request.Cursor;
            if (meta.LastTimestamp < cursor) return new TimeSeriesRangeResult { Pending = requireFull };
            long start = TimeSeriesQuery.ClampedStart(meta, cursor);
            if (requireFull)
            {
                long available = await h.RequireStore().CountAsync(start, Int64.MaxValue, token).ConfigureAwait(false);
                if (available < request.MinCount) return new TimeSeriesRangeResult { Pending = true };
            }
            int limit = request.MaxCount == null ? 0 : (int)Math.Min(request.MaxCount.Value, Int32.MaxValue);
            IReadOnlyList<TimeSeriesSample> samples = await h.RequireStore().RangeAsync(start, Int64.MaxValue, false, limit, token).ConfigureAwait(false);
            TimeSeriesRangeResult result = new TimeSeriesRangeResult();
            foreach (TimeSeriesSample s in samples) result.Rows.Add(new TimeSeriesRow(s.Timestamp, s.Value));
            return result;
        }

        /// <summary>
        /// Resolve the <c>+</c> and <c>$</c> cursors of <c>TS.READ</c> (the last timestamp, or one past it; 0 for a
        /// missing or empty series). Call once when the command starts, before any blocking.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request; <see cref="TimeSeriesReadRequest.Cursor"/> is set.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task ResolveReadCursorAsync(ITimeSeriesKeyspace ks, TimeSeriesReadRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            if (request.CursorSymbol != '+' && request.CursorSymbol != '$') return;
            TimeSeriesHandle h = await ks.OpenAsync(request.Key, token).ConfigureAwait(false);
            if (h.Status == TimeSeriesKeyStatusEnum.WrongType) throw new CommandException(TimeSeriesErrors.WrongType);
            if (!h.IsSeries || h.RequireMeta().TotalSamples == 0)
            {
                request.Cursor = 0;
            }
            else
            {
                long last = h.RequireMeta().LastTimestamp;
                request.Cursor = request.CursorSymbol == '+' ? last : last + 1;
            }
            request.CursorSymbol = '\0';
        }

        /// <summary>
        /// <c>TS.CREATERULE</c>.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>OK.</returns>
        public static async Task<OkResult> CreateRuleAsync(ITimeSeriesKeyspace ks, TimeSeriesCreateRuleRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            TimeSeriesHandle src = await OpenSeriesAsync(ks, request.SourceKey, true, token).ConfigureAwait(false);
            if (src.RequireMeta().SourceKey != null) throw new CommandException(TimeSeriesErrors.SourceHasSourceRule);
            TimeSeriesHandle dest = await OpenSeriesAsync(ks, request.DestinationKey, true, token).ConfigureAwait(false);
            if (dest.RequireMeta().Rules.Count > 0) throw new CommandException(TimeSeriesErrors.DestinationHasDestinationRule);
            if (dest.RequireMeta().SourceKey != null) throw new CommandException(TimeSeriesErrors.DestinationHasSourceRule);
            dest.RequireMeta().SourceKey = request.SourceKey;
            src.RequireMeta().Rules.Add(new CompactionRule(request.DestinationKey, request.Aggregation, request.BucketDurationMs, request.AlignTimestamp));
            await ks.SaveAsync(dest, false, token).ConfigureAwait(false);
            await ks.SaveAsync(src, false, token).ConfigureAwait(false);
            ks.Notify("ts.createrule:src", request.SourceKey);
            ks.Notify("ts.createrule:dest", request.DestinationKey);
            return new OkResult();
        }

        /// <summary>
        /// <c>TS.DELETERULE</c>. As in Redis, the rule is removed from the source before the destination is
        /// opened, so a missing destination still removes it.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>OK.</returns>
        public static async Task<OkResult> DeleteRuleAsync(ITimeSeriesKeyspace ks, TimeSeriesDeleteRuleRequest request, CancellationToken token = default)
        {
            Check(ks, request);
            TimeSeriesHandle src = await OpenSeriesAsync(ks, request.SourceKey, true, token).ConfigureAwait(false);
            CompactionRule? rule = src.RequireMeta().GetRule(request.DestinationKey);
            if (rule == null) throw new CommandException(TimeSeriesErrors.RuleDoesNotExist);
            src.RequireMeta().Rules.Remove(rule);
            await ks.SaveAsync(src, false, token).ConfigureAwait(false);
            TimeSeriesHandle dest = await OpenSeriesAsync(ks, request.DestinationKey, true, token).ConfigureAwait(false);
            if (String.Equals(dest.RequireMeta().SourceKey, request.SourceKey, StringComparison.Ordinal))
            {
                dest.RequireMeta().SourceKey = null;
                await ks.SaveAsync(dest, false, token).ConfigureAwait(false);
            }
            ks.Notify("ts.deleterule:src", request.SourceKey);
            ks.Notify("ts.deleterule:dest", request.DestinationKey);
            return new OkResult();
        }

        /// <summary>
        /// Open a key that must hold a series (Redis <c>GetSeries</c>): <c>TSDB: the key does not exist</c> or
        /// <c>ERR WRONGTYPE ...</c> otherwise. With <paramref name="deleteReferences"/>, rules whose destination
        /// is gone and a source key that no longer feeds the series are dropped first.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="key">Key.</param>
        /// <param name="deleteReferences">Drop dangling rule references.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Handle.</returns>
        public static async Task<TimeSeriesHandle> OpenSeriesAsync(ITimeSeriesKeyspace ks, string key, bool deleteReferences, CancellationToken token = default)
        {
            if (ks == null) throw new ArgumentNullException(nameof(ks));
            TimeSeriesHandle h = await ks.OpenAsync(key, token).ConfigureAwait(false);
            if (h.Status == TimeSeriesKeyStatusEnum.Missing) throw new CommandException(TimeSeriesErrors.KeyDoesNotExist);
            if (!h.IsSeries) throw new CommandException(TimeSeriesErrors.ErrWrongType);
            if (deleteReferences) await DeleteDanglingReferencesAsync(ks, h, token).ConfigureAwait(false);
            return h;
        }

        /// <summary>
        /// The last sample of a series, or with <paramref name="latest"/> on a compaction destination the open
        /// bucket of its source rule (Redis <c>calculate_latest_sample</c>). Null for an empty series.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="h">Series handle.</param>
        /// <param name="latest">Whether <c>LATEST</c> was given.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sample.</returns>
        public static async Task<TimeSeriesSample?> LastSampleAsync(ITimeSeriesKeyspace ks, TimeSeriesHandle h, bool latest, CancellationToken token = default)
        {
            if (h == null) throw new ArgumentNullException(nameof(h));
            TimeSeriesMeta meta = h.RequireMeta();
            if (latest && meta.SourceKey != null)
            {
                TimeSeriesSample? open = await OpenBucketAsync(ks, h, token).ConfigureAwait(false);
                if (open != null) return open;
            }
            if (meta.TotalSamples == 0) return null;
            return new TimeSeriesSample(meta.LastTimestamp, meta.LastValue);
        }

        /// <summary>
        /// The open bucket of the rule feeding a compaction destination, finalized on a copy of its context, or
        /// null when the source is missing or empty or the rule has no bucket yet.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="destination">Destination handle.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sample.</returns>
        public static async Task<TimeSeriesSample?> OpenBucketAsync(ITimeSeriesKeyspace ks, TimeSeriesHandle destination, CancellationToken token = default)
        {
            if (ks == null) throw new ArgumentNullException(nameof(ks));
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            string? sourceKey = destination.RequireMeta().SourceKey;
            if (sourceKey == null) return null;
            TimeSeriesHandle src = await ks.OpenAsync(sourceKey, token).ConfigureAwait(false);
            if (!src.IsSeries || src.RequireMeta().TotalSamples == 0) return null;
            CompactionRule? rule = src.RequireMeta().GetRule(destination.Key);
            if (rule == null || rule.StartCurrentTimeBucket == -1) return null;
            double value = rule.Context.Clone().Finalize();
            return new TimeSeriesSample(rule.StartCurrentTimeBucket, value);
        }

        /// <summary>
        /// Range query over one opened series, with <c>LATEST</c> resolved (rows before <c>COUNT</c>).
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="h">Series handle.</param>
        /// <param name="options">Options.</param>
        /// <param name="reverse">Newest first.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        public static Task<List<TimeSeriesRow>> QuerySeriesAsync(ITimeSeriesKeyspace ks, TimeSeriesHandle h, TimeSeriesRangeOptions options, bool reverse, CancellationToken token = default)
        {
            return QuerySeriesAsync(ks, h, options, reverse, null, token);
        }

        /// <summary>
        /// Range query over one opened series whose rows the caller cuts to <paramref name="count"/> with
        /// <see cref="ApplyCount"/>; a raw query reads only that many samples.
        /// </summary>
        /// <param name="ks">Keyspace.</param>
        /// <param name="h">Series handle.</param>
        /// <param name="options">Options.</param>
        /// <param name="reverse">Newest first.</param>
        /// <param name="count">Rows the caller keeps, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        public static async Task<List<TimeSeriesRow>> QuerySeriesAsync(ITimeSeriesKeyspace ks, TimeSeriesHandle h, TimeSeriesRangeOptions options, bool reverse, long? count, CancellationToken token = default)
        {
            if (h == null) throw new ArgumentNullException(nameof(h));
            if (options == null) throw new ArgumentNullException(nameof(options));
            TimeSeriesMeta meta = h.RequireMeta();
            TimeSeriesSample? latest = null;
            if (options.Latest && meta.SourceKey != null && options.To > meta.LastTimestamp)
            {
                latest = await OpenBucketAsync(ks, h, token).ConfigureAwait(false);
            }
            return await TimeSeriesQuery.RunAsync(meta, h.RequireStore(), options, reverse, latest, count, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Keep at most <paramref name="count"/> rows.
        /// </summary>
        /// <param name="rows">Rows.</param>
        /// <param name="count">Count, or null.</param>
        /// <returns>Rows.</returns>
        public static List<TimeSeriesRow> ApplyCount(List<TimeSeriesRow> rows, long? count)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            if (count == null || count.Value >= rows.Count) return rows;
            return rows.GetRange(0, (int)count.Value);
        }

        #endregion

        #region Private-Methods

        private static void Check(ITimeSeriesKeyspace ks, DataTypeRequest request)
        {
            if (ks == null) throw new ArgumentNullException(nameof(ks));
            if (request == null) throw new ArgumentNullException(nameof(request));
        }

        private static bool IsObsolete(long timestamp, long lastTimestamp, long retention)
        {
            return (ulong)lastTimestamp > (ulong)retention && (ulong)timestamp < (ulong)(lastTimestamp - retention);
        }

        private static async Task DeleteDanglingReferencesAsync(ITimeSeriesKeyspace ks, TimeSeriesHandle h, CancellationToken token)
        {
            TimeSeriesMeta meta = h.RequireMeta();
            bool changed = false;
            if (meta.SourceKey != null)
            {
                TimeSeriesHandle src = await ks.OpenAsync(meta.SourceKey, token).ConfigureAwait(false);
                if (!src.IsSeries || src.RequireMeta().GetRule(h.Key) == null)
                {
                    meta.SourceKey = null;
                    changed = true;
                }
            }
            foreach (CompactionRule rule in new List<CompactionRule>(meta.Rules))
            {
                TimeSeriesHandle dest = await ks.OpenAsync(rule.DestinationKey, token).ConfigureAwait(false);
                if (!dest.IsSeries || !String.Equals(dest.RequireMeta().SourceKey, h.Key, StringComparison.Ordinal))
                {
                    meta.Rules.Remove(rule);
                    changed = true;
                }
            }
            if (changed) await ks.SaveAsync(h, false, token).ConfigureAwait(false);
        }

        private static async Task<TimeSeriesMAddOutcome> InternalAddAsync(ITimeSeriesKeyspace ks, TimeSeriesHandle h, long timestamp, double value, TimeSeriesDuplicatePolicyEnum? overridePolicy, CancellationToken token)
        {
            TimeSeriesMeta meta = h.RequireMeta();
            ITimeSeriesSampleStore store = h.RequireStore();
            long lastTs = meta.LastTimestamp;
            long retention = meta.RetentionMs;
            if (retention != 0 && (ulong)timestamp < (ulong)lastTs && (ulong)retention < (ulong)(lastTs - timestamp))
            {
                return new TimeSeriesMAddOutcome { Error = TimeSeriesErrors.OlderThanRetention };
            }
            TimeSeriesDuplicatePolicyEnum policy = overridePolicy ?? meta.DuplicatePolicy ?? TimeSeriesDuplicatePolicyEnum.Block;
            if (FilterCloseSample(policy, meta, timestamp, value))
            {
                return new TimeSeriesMAddOutcome { Timestamp = meta.LastTimestamp };
            }
            if ((ulong)timestamp <= (ulong)meta.LastTimestamp && meta.TotalSamples != 0)
            {
                TimeSeriesUpsertResult up = await store.UpsertAsync(meta, new TimeSeriesSample(timestamp, value), policy, token).ConfigureAwait(false);
                if (up.Rejected) return new TimeSeriesMAddOutcome { Error = TimeSeriesErrors.UpsertRejected };
                if (up.Added) meta.TotalSamples++;
                if (timestamp == meta.LastTimestamp) meta.LastValue = up.Value;
                await UpsertCompactionAsync(ks, h, timestamp, token).ConfigureAwait(false);
            }
            else
            {
                await AddSampleAsync(h, new TimeSeriesSample(timestamp, value), token).ConfigureAwait(false);
                if (meta.Rules.Count > 0) await DeleteDanglingReferencesAsync(ks, h, token).ConfigureAwait(false);
                foreach (CompactionRule rule in new List<CompactionRule>(meta.Rules))
                {
                    await HandleCompactionAsync(ks, rule, timestamp, value, token).ConfigureAwait(false);
                }
            }
            await ks.SaveAsync(h, false, token).ConfigureAwait(false);
            return new TimeSeriesMAddOutcome { Timestamp = timestamp };
        }

        private static async Task AddSampleAsync(TimeSeriesHandle h, TimeSeriesSample sample, CancellationToken token)
        {
            TimeSeriesMeta meta = h.RequireMeta();
            long trimmed = await h.RequireStore().AppendAsync(meta, sample, token).ConfigureAwait(false);
            meta.TotalSamples = meta.TotalSamples - trimmed + 1;
            meta.LastTimestamp = sample.Timestamp;
            meta.LastValue = sample.Value;
        }

        private static bool FilterCloseSample(TimeSeriesDuplicatePolicyEnum policy, TimeSeriesMeta meta, long timestamp, double value)
        {
            if (Double.IsNaN(value) || Double.IsNaN(meta.LastValue)) return false;
            return policy == TimeSeriesDuplicatePolicyEnum.Last
                && meta.TotalSamples != 0
                && (ulong)timestamp >= (ulong)meta.LastTimestamp
                && (ulong)(timestamp - meta.LastTimestamp) <= (ulong)meta.IgnoreMaxTimeDiff
                && Math.Abs(value - meta.LastValue) <= meta.IgnoreMaxValDiff;
        }

        private static async Task HandleCompactionAsync(ITimeSeriesKeyspace ks, CompactionRule rule, long timestamp, double value, CancellationToken token)
        {
            long current = TimeSeriesQuery.BucketStart(timestamp, rule.BucketDurationMs, rule.AlignmentMs);
            long normalized = TimeSeriesQuery.NormalizeBucketStart(current);
            bool twa = rule.Aggregation == TimeSeriesAggregationEnum.Twa;
            if (rule.StartCurrentTimeBucket == -1)
            {
                rule.StartCurrentTimeBucket = normalized;
                if (twa) rule.Context.AddBucketParams(normalized, unchecked(current + rule.BucketDurationMs));
            }
            if (normalized > rule.StartCurrentTimeBucket)
            {
                TimeSeriesHandle dest = await ks.OpenAsync(rule.DestinationKey, token).ConfigureAwait(false);
                if (!dest.IsSeries) return;
                if (twa && rule.Context.IsValueValid(value)) rule.Context.AddNextBucketFirstSample(value, timestamp);
                bool hadValid = rule.ValidSamplesInBucket;
                if (hadValid)
                {
                    double aggregated = rule.Context.Finalize();
                    await InternalAddAsync(ks, dest, rule.StartCurrentTimeBucket, aggregated, TimeSeriesDuplicatePolicyEnum.Last, token).ConfigureAwait(false);
                    ks.Notify("ts.add:dest", rule.DestinationKey);
                }
                TimeSeriesSample last = default(TimeSeriesSample);
                if (twa) last = rule.Context.GetLastSample();
                rule.Context.Reset();
                rule.ValidSamplesInBucket = false;
                if (twa) rule.Context.AddBucketParams(normalized, unchecked(current + rule.BucketDurationMs));
                if (twa && hadValid && rule.Context.IsValueValid(last.Value)) rule.Context.AddPrevBucketLastSample(last.Value, last.Timestamp);
                rule.StartCurrentTimeBucket = normalized;
            }
            if (rule.Context.IsValueValid(value))
            {
                rule.Context.Append(value, timestamp);
                rule.ValidSamplesInBucket = true;
            }
        }

        private static async Task UpsertCompactionAsync(ITimeSeriesKeyspace ks, TimeSeriesHandle h, long upsertTimestamp, CancellationToken token)
        {
            TimeSeriesMeta meta = h.RequireMeta();
            if (meta.Rules.Count == 0) return;
            await DeleteDanglingReferencesAsync(ks, h, token).ConfigureAwait(false);
            long seriesLast = meta.LastTimestamp;
            foreach (CompactionRule rule in new List<CompactionRule>(meta.Rules))
            {
                long d = rule.BucketDurationMs;
                long current = TimeSeriesQuery.BucketStart(seriesLast, d, rule.AlignmentMs);
                long currentN = TimeSeriesQuery.NormalizeBucketStart(current);
                if ((ulong)upsertTimestamp >= (ulong)currentN)
                {
                    await CalcRangeAsync(h, currentN, unchecked(current + d - 1), rule, true, token).ConfigureAwait(false);
                }
                else
                {
                    long start = TimeSeriesQuery.BucketStart(upsertTimestamp, d, rule.AlignmentMs);
                    long startN = TimeSeriesQuery.NormalizeBucketStart(start);
                    double? value = await CalcRangeAsync(h, startN, unchecked(start + d - 1), rule, false, token).ConfigureAwait(false);
                    await RuleSeriesUpsertAsync(ks, rule, startN, value ?? 0, token).ConfigureAwait(false);
                }
            }
        }

        private static async Task<double?> CalcRangeAsync(TimeSeriesHandle h, long start, long end, CompactionRule rule, bool replaceContext, CancellationToken token)
        {
            TimeSeriesMeta meta = h.RequireMeta();
            ITimeSeriesSampleStore store = h.RequireStore();
            TimeSeriesAggregator context = new TimeSeriesAggregator(rule.Aggregation, false);
            bool twa = rule.Aggregation == TimeSeriesAggregationEnum.Twa;
            if (twa) context.AddBucketParams(start, unchecked(end + 1));
            if (twa && start != 0)
            {
                IReadOnlyList<TimeSeriesSample> prev = await RangeWithRetentionAsync(meta, store, 0, start - 1, true, 1, token).ConfigureAwait(false);
                if (prev.Count > 0) context.AddPrevBucketLastSample(prev[0].Value, prev[0].Timestamp);
            }
            IReadOnlyList<TimeSeriesSample> samples = await RangeWithRetentionAsync(meta, store, start, end, false, 0, token).ConfigureAwait(false);
            CommandBudget.Work(samples.Count);
            foreach (TimeSeriesSample s in samples) context.Append(s.Value, s.Timestamp);
            bool empty = samples.Count == 0;
            if (twa)
            {
                long nextFrom = end == Int64.MaxValue ? 0 : end + 1;
                IReadOnlyList<TimeSeriesSample> next = await RangeWithRetentionAsync(meta, store, nextFrom, Int64.MaxValue, false, 1, token).ConfigureAwait(false);
                if (next.Count > 0) context.AddNextBucketFirstSample(next[0].Value, next[0].Timestamp);
            }
            if (replaceContext)
            {
                rule.Context = context;
                return empty ? (double?)null : 0;
            }
            if (empty) return null;
            return context.Finalize();
        }

        private static Task<IReadOnlyList<TimeSeriesSample>> RangeWithRetentionAsync(TimeSeriesMeta meta, ITimeSeriesSampleStore store, long from, long to, bool reverse, int limit, CancellationToken token)
        {
            if (to < 0) to = Int64.MaxValue;
            from = TimeSeriesQuery.ClampedStart(meta, from);
            if (from > to) return Task.FromResult<IReadOnlyList<TimeSeriesSample>>(new List<TimeSeriesSample>());
            return store.RangeAsync(from, to, reverse, limit, token);
        }

        private static async Task<bool> RuleSeriesUpsertAsync(ITimeSeriesKeyspace ks, CompactionRule rule, long start, double value, CancellationToken token)
        {
            TimeSeriesHandle dest = await ks.OpenAsync(rule.DestinationKey, token).ConfigureAwait(false);
            if (!dest.IsSeries) return false;
            TimeSeriesMeta meta = dest.RequireMeta();
            if (meta.TotalSamples == 0)
            {
                await AddSampleAsync(dest, new TimeSeriesSample(start, value), token).ConfigureAwait(false);
            }
            else
            {
                TimeSeriesUpsertResult up = await dest.RequireStore().UpsertAsync(meta, new TimeSeriesSample(start, value), TimeSeriesDuplicatePolicyEnum.Last, token).ConfigureAwait(false);
                if (!up.Rejected)
                {
                    if (up.Added) meta.TotalSamples++;
                    if (start == meta.LastTimestamp) meta.LastValue = up.Value;
                }
            }
            await ks.SaveAsync(dest, false, token).ConfigureAwait(false);
            return true;
        }

        private static async Task<long> DeleteRangeInternalAsync(ITimeSeriesKeyspace ks, TimeSeriesHandle h, long from, long to, CancellationToken token)
        {
            TimeSeriesMeta meta = h.RequireMeta();
            ITimeSeriesSampleStore store = h.RequireStore();
            long deleted = await store.DeleteRangeAsync(meta, from, to, token).ConfigureAwait(false);
            meta.TotalSamples -= deleted;
            long lastBefore = meta.LastTimestamp;
            if ((ulong)to >= (ulong)meta.LastTimestamp && (ulong)from <= (ulong)meta.LastTimestamp)
            {
                IReadOnlyList<TimeSeriesSample> last = await store.RangeAsync(0, Int64.MaxValue, true, 1, token).ConfigureAwait(false);
                if (last.Count == 0)
                {
                    meta.LastTimestamp = 0;
                    meta.LastValue = 0;
                }
                else
                {
                    meta.LastTimestamp = last[0].Timestamp;
                    meta.LastValue = last[0].Value;
                }
            }
            await CompactionDeleteRangeAsync(ks, h, from, to, lastBefore, token).ConfigureAwait(false);
            await ks.SaveAsync(h, false, token).ConfigureAwait(false);
            return deleted;
        }

        private static async Task CompactionDeleteRangeAsync(ITimeSeriesKeyspace ks, TimeSeriesHandle h, long from, long to, long lastBefore, CancellationToken token)
        {
            TimeSeriesMeta meta = h.RequireMeta();
            if (meta.Rules.Count == 0) return;
            await DeleteDanglingReferencesAsync(ks, h, token).ConfigureAwait(false);
            foreach (CompactionRule rule in new List<CompactionRule>(meta.Rules))
            {
                long d = rule.BucketDurationMs;
                long a = rule.AlignmentMs;
                long current = TimeSeriesQuery.BucketStart(lastBefore, d, a);
                long currentN = TimeSeriesQuery.NormalizeBucketStart(current);
                bool latestDeleted = false;
                if ((ulong)from >= (ulong)currentN)
                {
                    double? r = await CalcRangeAsync(h, currentN, unchecked(current + d - 1), rule, true, token).ConfigureAwait(false);
                    if (r == null) latestDeleted = true;
                }
                else
                {
                    long startW = TimeSeriesQuery.BucketStart(from, d, a);
                    long startWN = TimeSeriesQuery.NormalizeBucketStart(startW);
                    long endW = TimeSeriesQuery.BucketStart(to, d, a);
                    long endWN = TimeSeriesQuery.NormalizeBucketStart(endW);
                    long contStart;
                    long contEnd;
                    double? first = await CalcRangeAsync(h, startWN, unchecked(startW + d - 1), rule, false, token).ConfigureAwait(false);
                    if (first == null)
                    {
                        contStart = startWN;
                    }
                    else
                    {
                        contStart = unchecked(startW + d);
                        if (!await RuleSeriesUpsertAsync(ks, rule, startWN, first.Value, token).ConfigureAwait(false)) continue;
                    }
                    if ((ulong)to >= (ulong)currentN)
                    {
                        double? r = await CalcRangeAsync(h, currentN, Int64.MaxValue, rule, true, token).ConfigureAwait(false);
                        if (r == null) latestDeleted = true;
                        contEnd = TimeSeriesQuery.NormalizeBucketStart(unchecked(endW - d));
                    }
                    else
                    {
                        double? last = await CalcRangeAsync(h, endWN, unchecked(endW + d - 1), rule, false, token).ConfigureAwait(false);
                        if (last == null)
                        {
                            contEnd = endWN;
                        }
                        else
                        {
                            contEnd = TimeSeriesQuery.NormalizeBucketStart(unchecked(endW - d));
                            if (!await RuleSeriesUpsertAsync(ks, rule, endWN, last.Value, token).ConfigureAwait(false)) continue;
                        }
                    }
                    if ((ulong)contEnd >= (ulong)contStart)
                    {
                        TimeSeriesHandle dest = await ks.OpenAsync(rule.DestinationKey, token).ConfigureAwait(false);
                        if (dest.IsSeries) await DeleteRangeInternalAsync(ks, dest, contStart, contEnd, token).ConfigureAwait(false);
                    }
                }
                if (latestDeleted)
                {
                    long lastTs = await DeleteSampleBeforeAsync(ks, rule.DestinationKey, lastBefore, token).ConfigureAwait(false);
                    long window = TimeSeriesQuery.NormalizeBucketStart(TimeSeriesQuery.BucketStart(lastTs, d, a));
                    double? r = await CalcRangeAsync(h, window, unchecked(window + d - 1), rule, true, token).ConfigureAwait(false);
                    rule.StartCurrentTimeBucket = r == null ? -1 : window;
                }
            }
        }

        private static async Task<long> DeleteSampleBeforeAsync(ITimeSeriesKeyspace ks, string destinationKey, long timestamp, CancellationToken token)
        {
            TimeSeriesHandle dest = await ks.OpenAsync(destinationKey, token).ConfigureAwait(false);
            if (!dest.IsSeries) return 0;
            IReadOnlyList<TimeSeriesChunkInfo> chunks = await dest.RequireStore().GetChunksAsync(dest.RequireMeta(), token).ConfigureAwait(false);
            TimeSeriesChunkInfo? candidate = null;
            foreach (TimeSeriesChunkInfo c in chunks)
            {
                long key = c.Samples == 0 ? 0 : c.StartTimestamp;
                if ((ulong)key < (ulong)timestamp) candidate = c;
            }
            if (candidate == null || candidate.Samples == 0) return 0;
            long deleted = candidate.EndTimestamp;
            await DeleteRangeInternalAsync(ks, dest, deleted, deleted, token).ConfigureAwait(false);
            return deleted;
        }

        #endregion
    }
}
