namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// One aggregated range query: a port of RedisTimeSeries's <c>AggregationIterator</c> over the filtered samples
    /// of the range, in query order. Timestamps are compared unsigned where Redis compares <c>uint64</c> values, so
    /// negative bucket starts (from an alignment above the timestamp) behave as they do in Redis. Neighbor samples
    /// outside the range (for <c>twa</c>, <c>EMPTY</c> edge gaps, and the <c>last</c> carry) are read from the
    /// store with the query filters and retention applied.
    /// </summary>
    internal sealed class TimeSeriesAggregationRun
    {
        #region Private-Members

        private const int _NeighborPage = 64;
        // A row with its place in the list, and the array of its values without them.
        private const int _RowSize = 48;
        private const int _ValuesSize = 24;
        // Rows between two looks at the limits.
        private const int _Batch = 4096;
        // Empty buckets cost nothing to ask for. More of them than this would need gigabytes.
        private const int _MaxEmptyRows = 64 * 1024 * 1024;

        private readonly TimeSeriesMeta _Meta;
        private readonly ITimeSeriesSampleStore _Store;
        private readonly TimeSeriesRangeOptions _Options;
        private readonly bool _Reverse;
        private readonly long _Alignment;
        private readonly long _Delta;
        private readonly long _Start;
        private readonly long _End;
        private readonly bool _Empty;
        private readonly bool _HasTwa;
        private readonly TimeSeriesAggregator[] _Aggs;
        private readonly bool[] _ValidPerAgg;
        private readonly long _Limit;
        private readonly List<TimeSeriesRow> _Rows = new List<TimeSeriesRow>();
        private long _AggLast = 0;
        private long _ContextScope = 0;
        private bool _ValidSamplesInBucket = false;
        private bool _HandledPrefix = false;
        private bool _HandledSuffix = false;
        private CancellationToken _Token = default;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="meta">Series metadata.</param>
        /// <param name="store">Series samples.</param>
        /// <param name="options">Options.</param>
        /// <param name="reverse">Newest first.</param>
        /// <param name="alignment">Bucket alignment.</param>
        /// <param name="count">Rows that the caller keeps, or null for all. The result can have more.</param>
        internal TimeSeriesAggregationRun(TimeSeriesMeta meta, ITimeSeriesSampleStore store, TimeSeriesRangeOptions options, bool reverse, long alignment, long? count)
        {
            _Limit = count ?? Int64.MaxValue;
            _Meta = meta;
            _Store = store;
            _Options = options;
            _Reverse = reverse;
            _Alignment = alignment;
            _Delta = options.BucketDurationMs;
            _Start = options.From;
            _End = options.To;
            _Empty = options.Empty;
            _Aggs = new TimeSeriesAggregator[options.Aggregations.Count];
            _ValidPerAgg = new bool[_Aggs.Length];
            for (int i = 0; i < _Aggs.Length; i++)
            {
                _Aggs[i] = new TimeSeriesAggregator(options.Aggregations[i], reverse);
                if (options.Aggregations[i] == TimeSeriesAggregationEnum.Twa) _HasTwa = true;
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Aggregate.
        /// </summary>
        /// <param name="input">Filtered samples in query order.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        internal async Task<List<TimeSeriesRow>> RunAsync(List<TimeSeriesSample> input, CancellationToken token)
        {
            _Token = token;
            if (input.Count == 0)
            {
                if (_Empty)
                {
                    _HandledPrefix = true;
                    _HandledSuffix = true;
                    long first = Bucket(_Start);
                    long last = Bucket(_End);
                    if (_Reverse)
                    {
                        long t = first;
                        first = last;
                        last = t;
                    }
                    await FillEmptyBucketsAsync(first, last, true).ConfigureAwait(false);
                }
                return _Rows;
            }

            await ApplyEmptyPrefixAsync(input[0].Timestamp).ConfigureAwait(false);
            await InitAsync(input[0].Timestamp).ConfigureAwait(false);
            _ContextScope = unchecked(_AggLast + _Delta);
            _AggLast = TimeSeriesQuery.NormalizeBucketStart(_AggLast);

            foreach (TimeSeriesSample sample in input)
            {
                token.ThrowIfCancellationRequested();
                if (_Rows.Count >= _Limit) return _Rows;
                if ((!_Reverse && UGe(sample.Timestamp, _ContextScope)) || (_Reverse && ULt(sample.Timestamp, _AggLast)))
                {
                    await OnBoundaryAsync(sample).ConfigureAwait(false);
                }
                for (int a = 0; a < _Aggs.Length; a++)
                {
                    if (_Aggs[a].IsValueValid(sample.Value))
                    {
                        _Aggs[a].Append(sample.Value, sample.Timestamp);
                        _ValidSamplesInBucket = true;
                        _ValidPerAgg[a] = true;
                    }
                }
            }

            await FinalizeAsync().ConfigureAwait(false);
            return _Rows;
        }

        #endregion

        #region Private-Methods

        private long Bucket(long timestamp)
        {
            return TimeSeriesQuery.BucketStart(timestamp, _Delta, _Alignment);
        }

        private long BucketTimestamp(long bucketStart)
        {
            switch (_Options.BucketTimestamp)
            {
                case TimeSeriesBucketTimestampEnum.Mid: return unchecked(bucketStart + _Delta / 2);
                case TimeSeriesBucketTimestampEnum.End: return unchecked(bucketStart + _Delta);
                default: return bucketStart;
            }
        }

        private static bool ULt(long a, long b)
        {
            return (ulong)a < (ulong)b;
        }

        private static bool UGe(long a, long b)
        {
            return (ulong)a >= (ulong)b;
        }

        private static long UMax(long a, long b)
        {
            return (ulong)a > (ulong)b ? a : b;
        }

        private static long UMin(long a, long b)
        {
            return (ulong)a < (ulong)b ? a : b;
        }

        private static long SignedMax0(long a)
        {
            return a < 0 ? 0 : a;
        }

        private long CalcTa(bool reverse, long bucketStart, long bucketEnd)
        {
            return !reverse ? UMax(bucketStart, _Start) : UMin(bucketEnd, _End);
        }

        private long CalcTb(bool reverse, long bucketStart, long bucketEnd)
        {
            return !reverse ? UMin(bucketEnd, _End) : UMax(bucketStart, _Start);
        }

        private async Task ApplyEmptyPrefixAsync(long firstSampleTimestamp)
        {
            if (!_Empty || _HandledPrefix) return;
            _HandledPrefix = true;
            long first = Bucket(_Reverse ? _End : _Start);
            long last = Bucket(firstSampleTimestamp);
            bool has = true;
            if (!_Reverse)
            {
                if (UGe(first, last)) has = false;
                last = SignedMax0(unchecked(last - _Delta));
            }
            else
            {
                last = unchecked(last + _Delta);
                if (ULt(first, last)) has = false;
            }
            if (!has) return;
            await FillEmptyBucketsAsync(first, last, true).ConfigureAwait(false);
        }

        private async Task InitAsync(long initTimestamp)
        {
            _AggLast = Bucket(initTimestamp);
            if (_HasTwa)
            {
                long normalized = TimeSeriesQuery.NormalizeBucketStart(_AggLast);
                long ta = CalcTa(_Reverse, normalized, unchecked(_AggLast + _Delta));
                long tb = CalcTb(_Reverse, normalized, unchecked(_AggLast + _Delta));
                foreach (TimeSeriesAggregator agg in _Aggs)
                {
                    if (agg.Type == TimeSeriesAggregationEnum.Twa) agg.AddBucketParams(!_Reverse ? ta : tb, !_Reverse ? tb : ta);
                }
            }
            if (_HasTwa && !(!_Reverse && initTimestamp == 0))
            {
                List<TimeSeriesSample> found = _Reverse
                    ? await FindAsync(unchecked(initTimestamp + 1), Int64.MaxValue, false, 1).ConfigureAwait(false)
                    : await FindAsync(0, unchecked(initTimestamp - 1), true, 1).ConfigureAwait(false);
                if (found.Count > 0)
                {
                    foreach (TimeSeriesAggregator agg in _Aggs)
                    {
                        if (agg.Type == TimeSeriesAggregationEnum.Twa) agg.AddPrevBucketLastSample(found[0].Value, found[0].Timestamp);
                    }
                }
            }
        }

        private async Task OnBoundaryAsync(TimeSeriesSample sample)
        {
            TimeSeriesSample[] lastSamples = new TimeSeriesSample[_Aggs.Length];
            bool[] hadValid = new bool[_Aggs.Length];
            for (int a = 0; a < _Aggs.Length; a++)
            {
                if (_Aggs[a].Type == TimeSeriesAggregationEnum.Twa && _Aggs[a].IsValueValid(sample.Value))
                {
                    _Aggs[a].AddNextBucketFirstSample(sample.Value, sample.Timestamp);
                }
            }
            if (_HasTwa)
            {
                for (int a = 0; a < _Aggs.Length; a++)
                {
                    if (_Aggs[a].Type != TimeSeriesAggregationEnum.Twa) continue;
                    hadValid[a] = _ValidPerAgg[a];
                    lastSamples[a] = _Aggs[a].GetLastSample();
                }
            }

            TimeSeriesRow? row = await FinalizeBucketAsync().ConfigureAwait(false);
            if (row != null) Add(row);

            _AggLast = Bucket(sample.Timestamp);
            if (_Empty)
            {
                long first;
                long last;
                bool has = true;
                if (_Reverse)
                {
                    first = SignedMax0(unchecked(_ContextScope - 2 * _Delta));
                    last = unchecked(_AggLast + _Delta);
                    if (ULt(_ContextScope, unchecked(last + 2 * _Delta))) has = false;
                }
                else
                {
                    first = _ContextScope;
                    if (UGe(first, _AggLast)) has = false;
                    last = SignedMax0(unchecked(_AggLast - _Delta));
                }
                if (has) await FillEmptyBucketsAsync(first, last, false).ConfigureAwait(false);
            }

            _ContextScope = unchecked(_AggLast + _Delta);
            _AggLast = TimeSeriesQuery.NormalizeBucketStart(_AggLast);

            if (_HasTwa)
            {
                long tb = CalcTb(_Reverse, _AggLast, _ContextScope);
                for (int a = 0; a < _Aggs.Length; a++)
                {
                    if (_Aggs[a].Type != TimeSeriesAggregationEnum.Twa) continue;
                    if (hadValid[a] && _Aggs[a].IsValueValid(lastSamples[a].Value))
                    {
                        _Aggs[a].AddPrevBucketLastSample(lastSamples[a].Value, lastSamples[a].Timestamp);
                    }
                    _Aggs[a].AddBucketParams(!_Reverse ? _AggLast : tb, !_Reverse ? tb : _ContextScope);
                }
            }
        }

        private async Task<TimeSeriesRow?> FinalizeBucketAsync()
        {
            double[] values = new double[_Aggs.Length];
            if (!_ValidSamplesInBucket)
            {
                if (!_Empty)
                {
                    ResetAll();
                    return null;
                }
                double twa = 0;
                if (_HasTwa) twa = await TwaEmptyValueAsync(_AggLast).ConfigureAwait(false);
                for (int a = 0; a < _Aggs.Length; a++)
                {
                    values[a] = _Aggs[a].Type == TimeSeriesAggregationEnum.Twa ? twa : _Aggs[a].FinalizeEmpty();
                }
            }
            else
            {
                await FillValuesAsync(values).ConfigureAwait(false);
            }
            TimeSeriesRow row = new TimeSeriesRow(BucketTimestamp(_AggLast), values);
            ResetAll();
            return row;
        }

        private async Task FillValuesAsync(double[] values)
        {
            bool twaComputed = false;
            double twa = 0;
            for (int a = 0; a < _Aggs.Length; a++)
            {
                if (_ValidPerAgg[a])
                {
                    values[a] = _Aggs[a].Finalize();
                }
                else if (_Aggs[a].Type == TimeSeriesAggregationEnum.Twa)
                {
                    if (!twaComputed)
                    {
                        twa = await TwaEmptyValueAsync(_AggLast).ConfigureAwait(false);
                        twaComputed = true;
                    }
                    values[a] = twa;
                }
                else
                {
                    values[a] = _Aggs[a].FinalizeEmpty();
                }
            }
        }

        private void ResetAll()
        {
            for (int a = 0; a < _Aggs.Length; a++)
            {
                _Aggs[a].Reset();
                _ValidPerAgg[a] = false;
            }
            _ValidSamplesInBucket = false;
        }

        private async Task FinalizeAsync()
        {
            for (int a = 0; a < _Aggs.Length; a++)
            {
                if (_Aggs[a].Type != TimeSeriesAggregationEnum.Twa) continue;
                TimeSeriesSample last = _Aggs[a].GetLastSample();
                if (_Reverse && last.Timestamp == 0) continue;
                List<TimeSeriesSample> found = _Reverse
                    ? await FindAsync(0, unchecked(last.Timestamp - 1), true, 1).ConfigureAwait(false)
                    : await FindAsync(unchecked(last.Timestamp + 1), Int64.MaxValue, false, 1).ConfigureAwait(false);
                if (found.Count > 0) _Aggs[a].AddNextBucketFirstSample(found[0].Value, found[0].Timestamp);
            }

            double[] values = new double[_Aggs.Length];
            if (!_ValidSamplesInBucket)
            {
                if (!_Empty)
                {
                    ResetAll();
                    return;
                }
                double twa = 0;
                if (_HasTwa) twa = await TwaEmptyValueAsync(_AggLast).ConfigureAwait(false);
                for (int a = 0; a < _Aggs.Length; a++)
                {
                    values[a] = _Aggs[a].Type == TimeSeriesAggregationEnum.Twa ? twa : _Aggs[a].FinalizeEmpty();
                }
            }
            else
            {
                await FillValuesAsync(values).ConfigureAwait(false);
            }
            for (int a = 0; a < _Aggs.Length; a++) _ValidPerAgg[a] = false;
            _ValidSamplesInBucket = false;
            Add(new TimeSeriesRow(BucketTimestamp(_AggLast), values));

            if (_Empty && !_HandledSuffix)
            {
                _HandledSuffix = true;
                long last = Bucket(_Reverse ? _Start : _End);
                long first = Bucket(_AggLast);
                bool has = true;
                if (_Reverse)
                {
                    if (!ULt(last, first)) has = false;
                    first = SignedMax0(unchecked(first - _Delta));
                }
                else
                {
                    if (UGe(first, last)) has = false;
                    first = unchecked(first + _Delta);
                }
                if (has) await FillEmptyBucketsAsync(first, last, true).ConfigureAwait(false);
            }
        }

        private async Task FillEmptyBucketsAsync(long firstBucket, long endBucket, bool checkEdgeGaps)
        {
            if (_Reverse)
            {
                long t = endBucket;
                endBucket = firstBucket;
                firstBucket = t;
            }
            if (ULt(endBucket, firstBucket)) return;
            ulong span = unchecked((ulong)(endBucket - firstBucket));
            if (span % (ulong)_Delta != 0) return;
            ulong count = span / (ulong)_Delta + 1;
            long cur = _Reverse ? endBucket : firstBucket;
            if (_Rows.Count >= _Limit) return;
            count = Math.Min(count, (ulong)(_Limit - _Rows.Count));

            if (checkEdgeGaps)
            {
                long ta = CalcTa(false, cur, unchecked(cur + _Delta));
                List<TimeSeriesSample> before = await LeftAsync(ta).ConfigureAwait(false);
                List<TimeSeriesSample> after = await RightAsync(ta).ConfigureAwait(false);
                if (before.Count == 0 || after.Count == 0) return;
            }

            await SeedLastCarryAsync(firstBucket).ConfigureAwait(false);
            if (count > (ulong)(_MaxEmptyRows - Math.Min(_Rows.Count, _MaxEmptyRows))) throw new CommandException(RedisErrors.OutOfMemory);

            if (_HasTwa)
            {
                long ta0 = CalcTa(false, cur, unchecked(cur + _Delta));
                List<TimeSeriesSample> before = await LeftAsync(ta0).ConfigureAwait(false);
                List<TimeSeriesSample> after = await RightAsync(ta0).ConfigureAwait(false);
                for (ulong i = 0; i < count; i++)
                {
                    if (i % _Batch == 0) Reserve(count - i, _RowSize + _ValuesSize + _Aggs.Length * sizeof(double));
                    long ta = CalcTa(false, cur, unchecked(cur + _Delta));
                    long tb = CalcTb(false, cur, unchecked(cur + _Delta));
                    double twa = TwaEmptyValue(ta, tb, before, after);
                    double[] values = new double[_Aggs.Length];
                    for (int a = 0; a < _Aggs.Length; a++)
                    {
                        values[a] = _Aggs[a].Type == TimeSeriesAggregationEnum.Twa ? twa : _Aggs[a].FinalizeEmpty();
                    }
                    _Rows.Add(new TimeSeriesRow(BucketTimestamp(cur), values));
                    cur = _Reverse ? unchecked(cur - _Delta) : unchecked(cur + _Delta);
                }
                return;
            }

            // Nothing but the timestamp differs from one empty bucket to the next.
            double[] empty = new double[_Aggs.Length];
            for (int a = 0; a < _Aggs.Length; a++) empty[a] = _Aggs[a].FinalizeEmpty();
            for (ulong i = 0; i < count; i++)
            {
                if (i % _Batch == 0) Reserve(count - i, _RowSize);
                _Rows.Add(new TimeSeriesRow(BucketTimestamp(cur), empty));
                cur = _Reverse ? unchecked(cur - _Delta) : unchecked(cur + _Delta);
            }
        }

        private void Add(TimeSeriesRow row)
        {
            CommandBudget.Hold(_RowSize + _ValuesSize + _Aggs.Length * sizeof(double));
            _Rows.Add(row);
        }

        // Before the next rows of a gap are made.
        private void Reserve(ulong left, int size)
        {
            _Token.ThrowIfCancellationRequested();
            int rows = (int)Math.Min(left, _Batch);
            CommandBudget.Hold((long)rows * size);
            // Doubling would leave a long list half empty.
            if (_Rows.Count + rows > _Rows.Capacity) _Rows.EnsureCapacity((int)Math.Min((ulong)_Rows.Count + left, (ulong)_Rows.Count * 3 / 2 + _Batch));
        }

        private async Task SeedLastCarryAsync(long lowestEmptyBucketStart)
        {
            for (int a = 0; a < _Aggs.Length; a++)
            {
                if (_Aggs[a].Type != TimeSeriesAggregationEnum.Last) continue;
                if (!_Reverse && !_Aggs[a].IsLastUnseeded()) continue;
                List<TimeSeriesSample> older = await LeftAsync(lowestEmptyBucketStart).ConfigureAwait(false);
                if (older.Count > 0) _Aggs[a].SeedLastValue(older[0].Value, older[0].Timestamp);
                else _Aggs[a].SeedLastValue(Double.NaN, 0);
            }
        }

        private async Task<double> TwaEmptyValueAsync(long bucketStart)
        {
            long ta = CalcTa(false, bucketStart, unchecked(bucketStart + _Delta));
            long tb = CalcTb(false, bucketStart, unchecked(bucketStart + _Delta));
            List<TimeSeriesSample> before = await LeftAsync(ta).ConfigureAwait(false);
            List<TimeSeriesSample> after = await RightAsync(tb).ConfigureAwait(false);
            return TwaEmptyValue(ta, tb, before, after);
        }

        private static double TwaEmptyValue(long ta, long tb, List<TimeSeriesSample> before, List<TimeSeriesSample> after)
        {
            bool isEmpty = true;
            bool hasBoth = false;
            if (before.Count > 1)
            {
                long delta = unchecked(before[0].Timestamp - before[1].Timestamp);
                if ((ulong)unchecked(before[0].Timestamp + delta) > (ulong)ta) isEmpty = false;
            }
            if (after.Count > 1)
            {
                long delta = unchecked(after[1].Timestamp - after[0].Timestamp);
                if ((ulong)unchecked(tb + delta) > (ulong)after[0].Timestamp) isEmpty = false;
            }
            if (after.Count != 0 && before.Count != 0)
            {
                isEmpty = false;
                hasBoth = true;
            }
            if (isEmpty) return Double.NaN;
            if (hasBoth)
            {
                double deltaValue = after[0].Value - before[0].Value;
                double deltaTs = (double)unchecked((ulong)(after[0].Timestamp - before[0].Timestamp));
                double va = before[0].Value + ((double)unchecked((ulong)(ta - before[0].Timestamp)) * deltaValue) / deltaTs;
                double vb = before[0].Value + ((double)unchecked((ulong)(tb - before[0].Timestamp)) * deltaValue) / deltaTs;
                return (va + vb) / 2.0;
            }
            if (after.Count > 1)
            {
                ulong delta = unchecked((ulong)(after[1].Timestamp - after[0].Timestamp));
                if (unchecked((ulong)tb + delta / 2) <= (ulong)after[0].Timestamp) return Double.NaN;
                return after[0].Value;
            }
            ulong deltaBefore = unchecked((ulong)(before[0].Timestamp - before[1].Timestamp));
            if (unchecked((ulong)before[0].Timestamp + deltaBefore / 2) <= (ulong)ta) return Double.NaN;
            return before[0].Value;
        }

        private Task<List<TimeSeriesSample>> LeftAsync(long timestamp)
        {
            if (timestamp == 0) return Task.FromResult(new List<TimeSeriesSample>());
            long to = timestamp < 0 ? Int64.MaxValue : timestamp - 1;
            return FindAsync(0, to, true, 2);
        }

        private Task<List<TimeSeriesSample>> RightAsync(long timestamp)
        {
            if (timestamp < 0) return Task.FromResult(new List<TimeSeriesSample>());
            return FindAsync(timestamp, Int64.MaxValue, false, 2);
        }

        private async Task<List<TimeSeriesSample>> FindAsync(long from, long to, bool reverse, int want)
        {
            List<TimeSeriesSample> found = new List<TimeSeriesSample>();
            if (to < 0) to = Int64.MaxValue;
            from = TimeSeriesQuery.ClampedStart(_Meta, from);
            while (from <= to && found.Count < want)
            {
                IReadOnlyList<TimeSeriesSample> page = await _Store.RangeAsync(from, to, reverse, _NeighborPage, _Token).ConfigureAwait(false);
                if (page.Count == 0) break;
                foreach (TimeSeriesSample s in page)
                {
                    if (Double.IsNaN(s.Value) || !TimeSeriesQuery.PassesFilters(_Options, s)) continue;
                    found.Add(s);
                    if (found.Count >= want) break;
                }
                if (page.Count < _NeighborPage) break;
                TimeSeriesSample edge = page[page.Count - 1];
                if (reverse)
                {
                    if (edge.Timestamp == 0) break;
                    to = edge.Timestamp - 1;
                }
                else
                {
                    if (edge.Timestamp == Int64.MaxValue) break;
                    from = edge.Timestamp + 1;
                }
            }
            return found;
        }

        #endregion
    }
}
