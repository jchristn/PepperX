namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.ExceptionServices;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// The probabilistic families of the Durable engine (D29). Each command loads the sketch from
    /// <c>sketch_meta</c> and <c>sketch_pages</c> under the key's advisory lock, runs the reference operation
    /// (<see cref="BloomOperations"/> and the others) over a <see cref="SketchKeyState"/>, and writes back only the
    /// pages the operation dirtied plus the header, in the command's transaction. The outcome is written even when
    /// the operation throws a <see cref="CommandException"/> (Redis keeps such partial changes); the error is raised
    /// once the command's transaction has committed. Merges lock the destination and every source in ascending lock
    /// order. A sketch's <c>member_count</c> is 1 and its <c>member_bytes</c> is the image length.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-Bloom

        /// <inheritdoc />
        public Task<OkResult> BloomReserveAsync(DataTypeContext context, BloomReserveRequest request, CancellationToken token = default)
        {
            BloomReserveRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, "bf.reserve", s => BloomOperations.Reserve(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> BloomAddAsync(DataTypeContext context, BloomInsertRequest request, CancellationToken token = default)
        {
            BloomInsertRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, r.Command, s => BloomOperations.Insert(s, r, ProbabilisticSettings.Default), token, r.Items);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> BloomExistsAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "bf.exists", s => BloomOperations.Exists(s, r), token, r.Items);
        }

        /// <inheritdoc />
        public Task<CountResult> BloomCardAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "bf.card", s => BloomOperations.Card(s, r), token, Array.Empty<byte[]>());
        }

        /// <inheritdoc />
        public Task<SketchInfoResult> BloomInfoAsync(DataTypeContext context, BloomInfoRequest request, CancellationToken token = default)
        {
            BloomInfoRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "bf.info", s => BloomOperations.Info(s, r), token, Array.Empty<byte[]>());
        }

        /// <inheritdoc />
        public Task<SketchTextResult> BloomDebugAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "bf.debug", s => BloomOperations.Debug(s, r), token, Array.Empty<byte[]>());
        }

        /// <inheritdoc />
        public Task<SketchDumpResult> BloomScanDumpAsync(DataTypeContext context, SketchScanDumpRequest request, CancellationToken token = default)
        {
            SketchScanDumpRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "bf.scandump", s => BloomOperations.ScanDump(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> BloomLoadChunkAsync(DataTypeContext context, SketchLoadChunkRequest request, CancellationToken token = default)
        {
            SketchLoadChunkRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, "bf.loadchunk", s => BloomOperations.LoadChunk(s, r, ProbabilisticSettings.Default), token);
        }

        #endregion

        #region Public-Methods-Cuckoo

        /// <inheritdoc />
        public Task<OkResult> CuckooReserveAsync(DataTypeContext context, CuckooReserveRequest request, CancellationToken token = default)
        {
            CuckooReserveRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, "cf.reserve", s => CuckooOperations.Reserve(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CuckooAddAsync(DataTypeContext context, CuckooInsertRequest request, CancellationToken token = default)
        {
            CuckooInsertRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, CuckooCommand(r), s => CuckooOperations.Insert(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CuckooExistsAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "cf.exists", s => CuckooOperations.Check(s, r, false), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CuckooCountAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "cf.count", s => CuckooOperations.Check(s, r, true), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CuckooDeleteAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, "cf.del", s => CuckooOperations.Delete(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> CuckooCompactAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "cf.compact", s => CuckooOperations.Compact(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchInfoResult> CuckooInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "cf.info", s => CuckooOperations.Info(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchTextResult> CuckooDebugAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "cf.debug", s => CuckooOperations.Debug(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchDumpResult> CuckooScanDumpAsync(DataTypeContext context, SketchScanDumpRequest request, CancellationToken token = default)
        {
            SketchScanDumpRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "cf.scandump", s => CuckooOperations.ScanDump(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> CuckooLoadChunkAsync(DataTypeContext context, SketchLoadChunkRequest request, CancellationToken token = default)
        {
            SketchLoadChunkRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, "cf.loadchunk", s => CuckooOperations.LoadChunk(s, r, ProbabilisticSettings.Default), token);
        }

        #endregion

        #region Public-Methods-CountMin

        /// <inheritdoc />
        public Task<OkResult> CountMinInitAsync(DataTypeContext context, CountMinInitRequest request, CancellationToken token = default)
        {
            CountMinInitRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, r.Command, s => CountMinOperations.Init(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CountMinIncrementAsync(DataTypeContext context, CountMinIncrementRequest request, CancellationToken token = default)
        {
            CountMinIncrementRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, "cms.incrby", s => CountMinOperations.IncrementBy(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CountMinQueryAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "cms.query", s => CountMinOperations.Query(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> CountMinMergeAsync(DataTypeContext context, CountMinMergeRequest request, CancellationToken token = default)
        {
            CountMinMergeRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchMergeAsync(context, r.Destination, r.Sources, "cms.merge", (d, src) => CountMinOperations.Merge(d, src, r), token);
        }

        /// <inheritdoc />
        public Task<SketchInfoResult> CountMinInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "cms.info", s => CountMinOperations.Info(s, r), token);
        }

        #endregion

        #region Public-Methods-TopK

        /// <inheritdoc />
        public Task<OkResult> TopKReserveAsync(DataTypeContext context, TopKReserveRequest request, CancellationToken token = default)
        {
            TopKReserveRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, "topk.reserve", s => TopKOperations.Reserve(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<TopKItemsResult> TopKAddAsync(DataTypeContext context, TopKAddRequest request, CancellationToken token = default)
        {
            TopKAddRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, r.Increments == null ? "topk.add" : "topk.incrby", s => TopKOperations.Add(s, r, null), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> TopKQueryAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "topk.query", s => TopKOperations.Query(s, r, false), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> TopKCountAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "topk.count", s => TopKOperations.Query(s, r, true), token);
        }

        /// <inheritdoc />
        public Task<TopKListResult> TopKListAsync(DataTypeContext context, TopKListRequest request, CancellationToken token = default)
        {
            TopKListRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "topk.list", s => TopKOperations.List(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchInfoResult> TopKInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "topk.info", s => TopKOperations.Info(s, r), token);
        }

        #endregion

        #region Public-Methods-TDigest

        /// <inheritdoc />
        public Task<OkResult> TDigestCreateAsync(DataTypeContext context, TDigestCreateRequest request, CancellationToken token = default)
        {
            TDigestCreateRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, "tdigest.create", s => TDigestOperations.Create(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TDigestResetAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, "tdigest.reset", s => TDigestOperations.Reset(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TDigestAddAsync(DataTypeContext context, TDigestAddRequest request, CancellationToken token = default)
        {
            TDigestAddRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, true, "tdigest.add", s => TDigestOperations.Add(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TDigestMergeAsync(DataTypeContext context, TDigestMergeRequest request, CancellationToken token = default)
        {
            TDigestMergeRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchMergeAsync(context, r.Destination, r.Sources, "tdigest.merge", (d, src) => TDigestOperations.Merge(d, src, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestMinAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "tdigest.min", s => TDigestOperations.MinMax(s, r, false), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestMaxAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "tdigest.max", s => TDigestOperations.MinMax(s, r, true), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestQuantileAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "tdigest.quantile", s => TDigestOperations.Quantile(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestCdfAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "tdigest.cdf", s => TDigestOperations.Cdf(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> TDigestRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "tdigest.rank", s => TDigestOperations.Rank(s, r, false), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> TDigestRevRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "tdigest.revrank", s => TDigestOperations.Rank(s, r, true), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestByRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "tdigest.byrank", s => TDigestOperations.ByRank(s, r, false), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestByRevRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "tdigest.byrevrank", s => TDigestOperations.ByRank(s, r, true), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestTrimmedMeanAsync(DataTypeContext context, TDigestTrimmedMeanRequest request, CancellationToken token = default)
        {
            TDigestTrimmedMeanRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "tdigest.trimmed_mean", s => TDigestOperations.TrimmedMean(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchInfoResult> TDigestInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return SketchOneAsync(context, r.Key, false, "tdigest.info", s => TDigestOperations.Info(s, r), token);
        }

        #endregion

        #region Internal-Methods-Sketches

        /// <summary>
        /// The sketch a value holds, loaded with page tracking (envelope reads).
        /// </summary>
        /// <param name="s">Session.</param>
        /// <param name="e">Row of a sketch value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sketch.</returns>
        internal static async Task<ProbabilisticSketch> LoadSketchAsync(PostgresqlEngineSession s, Extent e, CancellationToken token)
        {
            ProbabilisticSketch? sketch = await PostgresqlSketchMethods.LoadAsync(s.Connection, s.Transaction, e.Id, e.ValueType, token).ConfigureAwait(false);
            if (sketch == null) throw MissingHeader(e);
            return sketch;
        }

        /// <summary>
        /// Store a new sketch value's rows and return its member counters (envelope replace).
        /// </summary>
        /// <param name="s">Session.</param>
        /// <param name="e">New row.</param>
        /// <param name="sketch">Sketch.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count 1 and the image length.</returns>
        internal static async Task<MemberCountResult> InsertSketchAsync(PostgresqlEngineSession s, Extent e, ProbabilisticSketch sketch, CancellationToken token)
        {
            await PostgresqlSketchMethods.WriteAllAsync(s.Connection, s.Transaction, e.Id, sketch, token).ConfigureAwait(false);
            return new MemberCountResult(1, sketch.ImageLength);
        }

        #endregion

        #region Private-Methods-Sketches

        /// <summary>
        /// Run an operation on one sketch. With <paramref name="bloomItems"/>, the operation needs no more of a Bloom filter
        /// than its header and the bits of those items, and only their pages are read.
        /// </summary>
        private async Task<T> SketchOneAsync<T>(DataTypeContext context, string key, bool write, string command, Func<SketchKeyState, T> operation, CancellationToken token, IReadOnlyList<byte[]>? bloomItems = null)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            SketchOutcome<T> outcome = await RunAsync(context, new string[] { key }, async s =>
            {
                Extent? e = await s.GetAsync(context.Container, key, token).ConfigureAwait(false);
                if (write && e == null) await s.RequireContainerAsync(context.Container, token).ConfigureAwait(false);
                SketchKeyState state;
                if (bloomItems != null && e != null && e.ValueType == ValueTypeEnum.BloomFilter)
                {
                    state = SketchKeyState.ForSketch(key, await PostgresqlSketchMethods.LoadBloomAsync(s.Connection, s.Transaction, e.Id, bloomItems, write, token).ConfigureAwait(false) ?? throw MissingHeader(e));
                }
                else
                {
                    state = await LoadStateAsync(s, key, e, token).ConfigureAwait(false);
                }
                long previousLength = state.Sketch != null ? state.Sketch.ImageLength : 0;
                SketchOutcome<T> o = new SketchOutcome<T>();
                try
                {
                    o.Result = operation(state);
                }
                catch (CommandException ex)
                {
                    o.Error = ExceptionDispatchInfo.Capture(ex);
                }
                await PersistSketchAsync(s, context, e, state, previousLength, command, token).ConfigureAwait(false);
                return o;
            }, token).ConfigureAwait(false);
            outcome.Error?.Throw();
            return outcome.Result;
        }

        private async Task<T> SketchMergeAsync<T>(DataTypeContext context, string destination, IReadOnlyList<string> sources, string command, Func<SketchKeyState, IReadOnlyList<SketchKeyState>, T> operation, CancellationToken token)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            List<string> keys = new List<string>(sources.Count + 1);
            keys.Add(destination);
            keys.AddRange(sources);
            SketchOutcome<T> outcome = await RunAsync(context, keys, async s =>
            {
                Dictionary<string, SketchKeyState> states = new Dictionary<string, SketchKeyState>(StringComparer.Ordinal);
                Dictionary<string, Extent?> rows = new Dictionary<string, Extent?>(StringComparer.Ordinal);
                Dictionary<string, long> lengths = new Dictionary<string, long>(StringComparer.Ordinal);
                List<string> order = new List<string>();
                List<SketchKeyState> sourceStates = new List<SketchKeyState>(sources.Count);
                foreach (string k in keys)
                {
                    if (states.ContainsKey(k)) continue;
                    Extent? e = await s.GetAsync(context.Container, k, token).ConfigureAwait(false);
                    SketchKeyState st = await LoadStateAsync(s, k, e, token).ConfigureAwait(false);
                    states[k] = st;
                    rows[k] = e;
                    lengths[k] = st.Sketch != null ? st.Sketch.ImageLength : 0;
                    order.Add(k);
                }
                foreach (string k in sources) sourceStates.Add(states[k]);

                SketchOutcome<T> o = new SketchOutcome<T>();
                try
                {
                    o.Result = operation(states[destination], sourceStates);
                }
                catch (CommandException ex)
                {
                    o.Error = ExceptionDispatchInfo.Capture(ex);
                }
                foreach (string k in order) await PersistSketchAsync(s, context, rows[k], states[k], lengths[k], command, token).ConfigureAwait(false);
                return o;
            }, token).ConfigureAwait(false);
            outcome.Error?.Throw();
            return outcome.Result;
        }

        private static InvalidOperationException MissingHeader(Extent e)
        {
            return new InvalidOperationException("The sketch header of extent " + e.Id + " is missing.");
        }

        private static async Task<SketchKeyState> LoadStateAsync(PostgresqlEngineSession s, string key, Extent? e, CancellationToken token)
        {
            if (e == null) return SketchKeyState.Missing(key);
            if (!SketchStorage.IsSketchType(e.ValueType)) return SketchKeyState.OtherType(key);
            ProbabilisticSketch sketch = await LoadSketchAsync(s, e, token).ConfigureAwait(false);
            return SketchKeyState.ForSketch(key, sketch);
        }

        /// <summary>
        /// Write an operation's outcome: a created value gets a new row and every page; a replaced sketch is rewritten
        /// whole; an in-place change writes its dirty pages. The change is recorded (version, counters, the
        /// <c>Modified</c> event for a logical write, and the snapshot) when the command ends.
        /// </summary>
        private static async Task PersistSketchAsync(PostgresqlEngineSession s, DataTypeContext context, Extent? e, SketchKeyState state, long previousLength, string command, CancellationToken token)
        {
            ProbabilisticSketch? sketch = state.Sketch;
            if (sketch == null || !state.StateChanged) return;

            Extent target;
            long countDelta = 0;
            long oldBytes = 0;
            if (e == null || e.ValueType != sketch.ValueType)
            {
                if (e != null) await s.DeleteAsync(context.Container, e, false, token).ConfigureAwait(false);
                target = await s.CreateAsync(context.Container, state.Key, sketch.ValueType, null, true, token).ConfigureAwait(false);
                countDelta = 1;
                await PostgresqlSketchMethods.WriteAllAsync(s.Connection, s.Transaction, target.Id, sketch, token).ConfigureAwait(false);
            }
            else
            {
                target = e;
                oldBytes = e.MemberBytes;
                await s.PrepareChangeAsync(context.Container, target, token).ConfigureAwait(false);
                if (state.Replaced) await PostgresqlSketchMethods.WriteAllAsync(s.Connection, s.Transaction, target.Id, sketch, token).ConfigureAwait(false);
                else await PostgresqlSketchMethods.WriteChangedAsync(s.Connection, s.Transaction, target.Id, sketch, previousLength, token).ConfigureAwait(false);
            }

            long bytesDelta = sketch.ImageLength - oldBytes;
            if (state.Written || countDelta != 0 || bytesDelta != 0)
            {
                s.Changed(context.Container, target, countDelta, bytesDelta, state.Written ? command : null);
            }
        }

        private static string CuckooCommand(CuckooInsertRequest request)
        {
            if (request.Multi) return request.NotExisting ? "cf.insertnx" : "cf.insert";
            return request.NotExisting ? "cf.addnx" : "cf.add";
        }

        #endregion

        #region Private-Classes-Sketches

        private sealed class SketchOutcome<T>
        {
            internal T Result { get; set; } = default!;

            internal ExceptionDispatchInfo? Error { get; set; } = null;
        }

        #endregion
    }
}
