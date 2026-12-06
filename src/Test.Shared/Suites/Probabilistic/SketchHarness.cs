namespace Test.Shared.Suites.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.Enums;

    /// <summary>
    /// A minimal engine for the five probabilistic families over the reference operations, standing in for the
    /// real engines until M11B-03. In Durable style every command reloads the sketch from its stored header and
    /// pages and writes back only the dirty pages, and the stored form is checked against the live sketch after
    /// each write, which exercises the page layout and dirty-page tracking the Durable engine will rely on.
    /// </summary>
    internal sealed class SketchHarness : IBloomEngine, ICuckooEngine, ICountMinEngine, ITopKEngine, ITDigestEngine
    {
        #region Internal-Members

        internal bool Durable { get; }

        internal ProbabilisticSettings Settings { get; } = new ProbabilisticSettings();

        internal int WritesPersisted { get; private set; } = 0;

        internal long PagesWritten { get; private set; } = 0;

        #endregion

        #region Private-Members

        private readonly Dictionary<string, ProbabilisticSketch> _Memory = new Dictionary<string, ProbabilisticSketch>(StringComparer.Ordinal);
        private readonly Dictionary<string, StoredSketch> _Stored = new Dictionary<string, StoredSketch>(StringComparer.Ordinal);
        private readonly HashSet<string> _Other = new HashSet<string>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        internal SketchHarness(bool durable)
        {
            Durable = durable;
        }

        #endregion

        #region Internal-Methods

        internal void SetOther(string key)
        {
            Delete(key);
            _Other.Add(key);
        }

        internal bool Delete(string key)
        {
            bool any = _Other.Remove(key);
            any |= _Memory.Remove(key);
            any |= _Stored.Remove(key);
            return any;
        }

        internal ProbabilisticSketch? Peek(string key)
        {
            SketchKeyState s = Load(key);
            return s.Sketch;
        }

        internal void Put(string key, ProbabilisticSketch sketch)
        {
            Delete(key);
            SketchKeyState s = SketchKeyState.Missing(key);
            s.Create(sketch);
            Save(s);
        }

        #endregion

        #region Bloom

        public Task<OkResult> BloomReserveAsync(DataTypeContext context, BloomReserveRequest request, CancellationToken token = default) => One(request.Key, s => BloomOperations.Reserve(s, request, Settings));
        public Task<SketchItemsResult> BloomAddAsync(DataTypeContext context, BloomInsertRequest request, CancellationToken token = default) => One(request.Key, s => BloomOperations.Insert(s, request, Settings));
        public Task<SketchItemsResult> BloomExistsAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default) => One(request.Key, s => BloomOperations.Exists(s, request));
        public Task<CountResult> BloomCardAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default) => One(request.Key, s => BloomOperations.Card(s, request));
        public Task<SketchInfoResult> BloomInfoAsync(DataTypeContext context, BloomInfoRequest request, CancellationToken token = default) => One(request.Key, s => BloomOperations.Info(s, request));
        public Task<SketchTextResult> BloomDebugAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default) => One(request.Key, s => BloomOperations.Debug(s, request));
        public Task<SketchDumpResult> BloomScanDumpAsync(DataTypeContext context, SketchScanDumpRequest request, CancellationToken token = default) => One(request.Key, s => BloomOperations.ScanDump(s, request));
        public Task<OkResult> BloomLoadChunkAsync(DataTypeContext context, SketchLoadChunkRequest request, CancellationToken token = default) => One(request.Key, s => BloomOperations.LoadChunk(s, request, Settings));

        #endregion

        #region Cuckoo

        public Task<OkResult> CuckooReserveAsync(DataTypeContext context, CuckooReserveRequest request, CancellationToken token = default) => One(request.Key, s => CuckooOperations.Reserve(s, request, Settings));
        public Task<SketchItemsResult> CuckooAddAsync(DataTypeContext context, CuckooInsertRequest request, CancellationToken token = default) => One(request.Key, s => CuckooOperations.Insert(s, request, Settings));
        public Task<SketchItemsResult> CuckooExistsAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default) => One(request.Key, s => CuckooOperations.Check(s, request, false));
        public Task<SketchItemsResult> CuckooCountAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default) => One(request.Key, s => CuckooOperations.Check(s, request, true));
        public Task<SketchItemsResult> CuckooDeleteAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default) => One(request.Key, s => CuckooOperations.Delete(s, request));
        public Task<OkResult> CuckooCompactAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default) => One(request.Key, s => CuckooOperations.Compact(s, request));
        public Task<SketchInfoResult> CuckooInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default) => One(request.Key, s => CuckooOperations.Info(s, request));
        public Task<SketchTextResult> CuckooDebugAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default) => One(request.Key, s => CuckooOperations.Debug(s, request));
        public Task<SketchDumpResult> CuckooScanDumpAsync(DataTypeContext context, SketchScanDumpRequest request, CancellationToken token = default) => One(request.Key, s => CuckooOperations.ScanDump(s, request));
        public Task<OkResult> CuckooLoadChunkAsync(DataTypeContext context, SketchLoadChunkRequest request, CancellationToken token = default) => One(request.Key, s => CuckooOperations.LoadChunk(s, request, Settings));

        #endregion

        #region CountMin

        public Task<OkResult> CountMinInitAsync(DataTypeContext context, CountMinInitRequest request, CancellationToken token = default) => One(request.Key, s => CountMinOperations.Init(s, request, Settings));
        public Task<SketchItemsResult> CountMinIncrementAsync(DataTypeContext context, CountMinIncrementRequest request, CancellationToken token = default) => One(request.Key, s => CountMinOperations.IncrementBy(s, request));
        public Task<SketchItemsResult> CountMinQueryAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default) => One(request.Key, s => CountMinOperations.Query(s, request));
        public Task<OkResult> CountMinMergeAsync(DataTypeContext context, CountMinMergeRequest request, CancellationToken token = default) => Many(request.Destination, request.Sources, (d, src) => CountMinOperations.Merge(d, src, request));
        public Task<SketchInfoResult> CountMinInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default) => One(request.Key, s => CountMinOperations.Info(s, request));

        #endregion

        #region TopK

        public Task<OkResult> TopKReserveAsync(DataTypeContext context, TopKReserveRequest request, CancellationToken token = default) => One(request.Key, s => TopKOperations.Reserve(s, request, Settings));
        public Task<TopKItemsResult> TopKAddAsync(DataTypeContext context, TopKAddRequest request, CancellationToken token = default) => One(request.Key, s => TopKOperations.Add(s, request, null));
        public Task<SketchItemsResult> TopKQueryAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default) => One(request.Key, s => TopKOperations.Query(s, request, false));
        public Task<SketchItemsResult> TopKCountAsync(DataTypeContext context, SketchItemsRequest request, CancellationToken token = default) => One(request.Key, s => TopKOperations.Query(s, request, true));
        public Task<TopKListResult> TopKListAsync(DataTypeContext context, TopKListRequest request, CancellationToken token = default) => One(request.Key, s => TopKOperations.List(s, request));
        public Task<SketchInfoResult> TopKInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default) => One(request.Key, s => TopKOperations.Info(s, request));

        #endregion

        #region TDigest

        public Task<OkResult> TDigestCreateAsync(DataTypeContext context, TDigestCreateRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.Create(s, request, Settings));
        public Task<OkResult> TDigestResetAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.Reset(s, request));
        public Task<OkResult> TDigestAddAsync(DataTypeContext context, TDigestAddRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.Add(s, request));
        public Task<OkResult> TDigestMergeAsync(DataTypeContext context, TDigestMergeRequest request, CancellationToken token = default) => Many(request.Destination, request.Sources, (d, src) => TDigestOperations.Merge(d, src, request, Settings));
        public Task<SketchDoublesResult> TDigestMinAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.MinMax(s, request, false));
        public Task<SketchDoublesResult> TDigestMaxAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.MinMax(s, request, true));
        public Task<SketchDoublesResult> TDigestQuantileAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.Quantile(s, request));
        public Task<SketchDoublesResult> TDigestCdfAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.Cdf(s, request));
        public Task<SketchItemsResult> TDigestRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.Rank(s, request, false));
        public Task<SketchItemsResult> TDigestRevRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.Rank(s, request, true));
        public Task<SketchDoublesResult> TDigestByRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.ByRank(s, request, false));
        public Task<SketchDoublesResult> TDigestByRevRankAsync(DataTypeContext context, TDigestValuesRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.ByRank(s, request, true));
        public Task<SketchDoublesResult> TDigestTrimmedMeanAsync(DataTypeContext context, TDigestTrimmedMeanRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.TrimmedMean(s, request));
        public Task<SketchInfoResult> TDigestInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default) => One(request.Key, s => TDigestOperations.Info(s, request));

        #endregion

        #region Private-Methods

        private Task<T> One<T>(string key, Func<SketchKeyState, T> op)
        {
            SketchKeyState state = Load(key);
            try
            {
                return Task.FromResult(op(state));
            }
            finally
            {
                Save(state);
            }
        }

        private Task<T> Many<T>(string destination, List<string> sources, Func<SketchKeyState, IReadOnlyList<SketchKeyState>, T> op)
        {
            Dictionary<string, SketchKeyState> states = new Dictionary<string, SketchKeyState>(StringComparer.Ordinal);
            SketchKeyState dest = Load(destination);
            states[destination] = dest;
            List<SketchKeyState> list = new List<SketchKeyState>();
            foreach (string k in sources)
            {
                SketchKeyState? s;
                if (!states.TryGetValue(k, out s))
                {
                    s = Load(k);
                    states[k] = s;
                }
                list.Add(s);
            }
            try
            {
                return Task.FromResult(op(dest, list));
            }
            finally
            {
                foreach (SketchKeyState s in states.Values) Save(s);
            }
        }

        private SketchKeyState Load(string key)
        {
            if (_Other.Contains(key)) return SketchKeyState.OtherType(key);
            if (!Durable)
            {
                ProbabilisticSketch? m;
                return _Memory.TryGetValue(key, out m) ? SketchKeyState.ForSketch(key, m) : SketchKeyState.Missing(key);
            }
            StoredSketch? stored;
            if (!_Stored.TryGetValue(key, out stored)) return SketchKeyState.Missing(key);
            ProbabilisticSketch sketch = SketchStorage.Load(stored.Kind, stored.Parameters, stored.Counters,
                SketchImageSource.FromPages(stored.Pages, stored.PageSize), stored.PageSize, Settings);
            sketch.Pages.Enabled = true;
            return SketchKeyState.ForSketch(key, sketch);
        }

        private void Save(SketchKeyState state)
        {
            if (state.Sketch == null || !state.StateChanged) return;
            WritesPersisted++;
            if (!Durable)
            {
                _Memory[state.Key] = state.Sketch;
                return;
            }
            ProbabilisticSketch sketch = state.Sketch;
            StoredSketch? stored;
            bool fresh = state.Created || state.Replaced || !_Stored.TryGetValue(state.Key, out stored);
            if (fresh)
            {
                stored = new StoredSketch { Kind = sketch.ValueType, PageSize = sketch.Pages.PageSizeBytes };
                _Stored[state.Key] = stored;
                for (long p = 0; p < sketch.PageCount; p++)
                {
                    stored.Pages[p] = sketch.GetPage(p);
                    PagesWritten++;
                }
            }
            else
            {
                stored = _Stored[state.Key];
                foreach (long p in sketch.Pages.GetDirtyPages())
                {
                    if (p >= sketch.PageCount) continue;
                    stored.Pages[p] = sketch.GetPage(p);
                    PagesWritten++;
                }
                List<long> stale = new List<long>();
                foreach (long p in stored.Pages.Keys)
                {
                    if (p >= sketch.PageCount) stale.Add(p);
                }
                foreach (long p in stale) stored.Pages.Remove(p);
            }
            sketch.Pages.Clear();
            stored!.Parameters = sketch.GetParametersJson();
            stored.Counters = sketch.GetCountersJson();

            ProbabilisticSketch reloaded = SketchStorage.Load(stored.Kind, stored.Parameters, stored.Counters,
                SketchImageSource.FromPages(stored.Pages, stored.PageSize), stored.PageSize, Settings);
            byte[] live = sketch.GetImage();
            byte[] back = reloaded.GetImage();
            if (!live.AsSpan().SequenceEqual(back)) throw new InvalidOperationException("Durable pages of " + state.Key + " differ from the live sketch (page tracking missed a write).");
        }

        #endregion

        #region Private-Types

        private sealed class StoredSketch
        {
            public ValueTypeEnum Kind { get; set; }

            public int PageSize { get; set; }

            public string Parameters { get; set; } = "{}";

            public string Counters { get; set; } = "{}";

            public Dictionary<long, byte[]> Pages { get; } = new Dictionary<long, byte[]>();
        }

        #endregion
    }
}
