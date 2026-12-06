namespace PepperX.Core.Memory
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.Memory.Engine;

    /// <summary>
    /// The probabilistic families of the Memory engine (D29): Bloom, Cuckoo, count-min, Top-K, and t-digest over
    /// native sketch objects held in <see cref="MemorySketchValue"/>, each command a reference operation run under the
    /// key's stripe by <see cref="MemorySketchOperations"/> (merges under every key's stripe, in ascending order).
    /// </summary>
    public sealed partial class MemoryDataTypeEngine
    {
        #region Private-Members-Probabilistic

        private MemorySketchOperations? _SketchOperations = null;

        #endregion

        #region Private-Properties-Probabilistic

        private MemorySketchOperations Sketches
        {
            get
            {
                if (_SketchOperations == null) _SketchOperations = new MemorySketchOperations(_Core);
                return _SketchOperations;
            }
        }

        #endregion

        #region Public-Methods-Bloom

        /// <inheritdoc />
        public Task<OkResult> BloomReserveAsync(DataTypeContext context, BloomReserveRequest request, CancellationToken token = default)
        {
            BloomReserveRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, "bf.reserve", s => BloomOperations.Reserve(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> BloomAddAsync(DataTypeContext context, BloomInsertRequest request, CancellationToken token = default)
        {
            BloomInsertRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, r.Command, s => BloomOperations.Insert(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> BloomExistsAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "bf.exists", s => BloomOperations.Exists(s, r), token);
        }

        /// <inheritdoc />
        public Task<CountResult> BloomCardAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "bf.card", s => BloomOperations.Card(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchInfoResult> BloomInfoAsync(DataTypeContext context, BloomInfoRequest request, CancellationToken token = default)
        {
            BloomInfoRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "bf.info", s => BloomOperations.Info(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchTextResult> BloomDebugAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "bf.debug", s => BloomOperations.Debug(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchDumpResult> BloomScanDumpAsync(DataTypeContext context, SketchScanDumpRequest request, CancellationToken token = default)
        {
            SketchScanDumpRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "bf.scandump", s => BloomOperations.ScanDump(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> BloomLoadChunkAsync(DataTypeContext context, SketchLoadChunkRequest request, CancellationToken token = default)
        {
            SketchLoadChunkRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, "bf.loadchunk", s => BloomOperations.LoadChunk(s, r, ProbabilisticSettings.Default), token);
        }

        #endregion

        #region Public-Methods-Cuckoo

        /// <inheritdoc />
        public Task<OkResult> CuckooReserveAsync(DataTypeContext context, CuckooReserveRequest request, CancellationToken token = default)
        {
            CuckooReserveRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, "cf.reserve", s => CuckooOperations.Reserve(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CuckooAddAsync(DataTypeContext context, CuckooInsertRequest request, CancellationToken token = default)
        {
            CuckooInsertRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, CuckooCommand(r), s => CuckooOperations.Insert(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CuckooExistsAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "cf.exists", s => CuckooOperations.Check(s, r, false), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CuckooCountAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "cf.count", s => CuckooOperations.Check(s, r, true), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CuckooDeleteAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, "cf.del", s => CuckooOperations.Delete(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> CuckooCompactAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "cf.compact", s => CuckooOperations.Compact(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchInfoResult> CuckooInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "cf.info", s => CuckooOperations.Info(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchTextResult> CuckooDebugAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "cf.debug", s => CuckooOperations.Debug(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchDumpResult> CuckooScanDumpAsync(DataTypeContext context, SketchScanDumpRequest request, CancellationToken token = default)
        {
            SketchScanDumpRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "cf.scandump", s => CuckooOperations.ScanDump(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> CuckooLoadChunkAsync(DataTypeContext context, SketchLoadChunkRequest request, CancellationToken token = default)
        {
            SketchLoadChunkRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, "cf.loadchunk", s => CuckooOperations.LoadChunk(s, r, ProbabilisticSettings.Default), token);
        }

        #endregion

        #region Public-Methods-CountMin

        /// <inheritdoc />
        public Task<OkResult> CountMinInitAsync(DataTypeContext context, CountMinInitRequest request, CancellationToken token = default)
        {
            CountMinInitRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, r.Command, s => CountMinOperations.Init(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CountMinIncrementAsync(DataTypeContext context, CountMinIncrementRequest request, CancellationToken token = default)
        {
            CountMinIncrementRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, "cms.incrby", s => CountMinOperations.IncrementBy(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> CountMinQueryAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "cms.query", s => CountMinOperations.Query(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> CountMinMergeAsync(DataTypeContext context, CountMinMergeRequest request, CancellationToken token = default)
        {
            CountMinMergeRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.MergeAsync(Checked(context), r.Destination, r.Sources, "cms.merge", (d, src) => CountMinOperations.Merge(d, src, r), token);
        }

        /// <inheritdoc />
        public Task<SketchInfoResult> CountMinInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "cms.info", s => CountMinOperations.Info(s, r), token);
        }

        #endregion

        #region Public-Methods-TopK

        /// <inheritdoc />
        public Task<OkResult> TopKReserveAsync(DataTypeContext context, TopKReserveRequest request, CancellationToken token = default)
        {
            TopKReserveRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, "topk.reserve", s => TopKOperations.Reserve(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<TopKItemsResult> TopKAddAsync(DataTypeContext context, TopKAddRequest request, CancellationToken token = default)
        {
            TopKAddRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, r.Increments == null ? "topk.add" : "topk.incrby", s => TopKOperations.Add(s, r, null), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> TopKQueryAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "topk.query", s => TopKOperations.Query(s, r, false), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> TopKCountAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default)
        {
            SketchItemsRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "topk.count", s => TopKOperations.Query(s, r, true), token);
        }

        /// <inheritdoc />
        public Task<TopKListResult> TopKListAsync(DataTypeContext context, TopKListRequest request, CancellationToken token = default)
        {
            TopKListRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "topk.list", s => TopKOperations.List(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchInfoResult> TopKInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "topk.info", s => TopKOperations.Info(s, r), token);
        }

        #endregion

        #region Public-Methods-TDigest

        /// <inheritdoc />
        public Task<OkResult> TDigestCreateAsync(DataTypeContext context, TDigestCreateRequest request, CancellationToken token = default)
        {
            TDigestCreateRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, "tdigest.create", s => TDigestOperations.Create(s, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TDigestResetAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, "tdigest.reset", s => TDigestOperations.Reset(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TDigestAddAsync(DataTypeContext context, TDigestAddRequest request, CancellationToken token = default)
        {
            TDigestAddRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, true, "tdigest.add", s => TDigestOperations.Add(s, r), token);
        }

        /// <inheritdoc />
        public Task<OkResult> TDigestMergeAsync(DataTypeContext context, TDigestMergeRequest request, CancellationToken token = default)
        {
            TDigestMergeRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.MergeAsync(Checked(context), r.Destination, r.Sources, "tdigest.merge", (d, src) => TDigestOperations.Merge(d, src, r, ProbabilisticSettings.Default), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestMinAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "tdigest.min", s => TDigestOperations.MinMax(s, r, false), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestMaxAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "tdigest.max", s => TDigestOperations.MinMax(s, r, true), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestQuantileAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "tdigest.quantile", s => TDigestOperations.Quantile(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestCdfAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "tdigest.cdf", s => TDigestOperations.Cdf(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> TDigestRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "tdigest.rank", s => TDigestOperations.Rank(s, r, false), token);
        }

        /// <inheritdoc />
        public Task<SketchItemsResult> TDigestRevRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "tdigest.revrank", s => TDigestOperations.Rank(s, r, true), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestByRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "tdigest.byrank", s => TDigestOperations.ByRank(s, r, false), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestByRevRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default)
        {
            TDigestValuesRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "tdigest.byrevrank", s => TDigestOperations.ByRank(s, r, true), token);
        }

        /// <inheritdoc />
        public Task<SketchDoublesResult> TDigestTrimmedMeanAsync(DataTypeContext context, TDigestTrimmedMeanRequest request, CancellationToken token = default)
        {
            TDigestTrimmedMeanRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "tdigest.trimmed_mean", s => TDigestOperations.TrimmedMean(s, r), token);
        }

        /// <inheritdoc />
        public Task<SketchInfoResult> TDigestInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            KeyRequest r = request ?? throw new ArgumentNullException(nameof(request));
            return Sketches.OneAsync(Checked(context), r.Key, false, "tdigest.info", s => TDigestOperations.Info(s, r), token);
        }

        #endregion

        #region Private-Methods-Probabilistic

        private static string CuckooCommand(CuckooInsertRequest request)
        {
            if (request.Multi) return request.NotExisting ? "cf.insertnx" : "cf.insert";
            return request.NotExisting ? "cf.addnx" : "cf.add";
        }

        #endregion
    }
}
