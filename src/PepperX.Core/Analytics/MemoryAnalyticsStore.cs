namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;

    /// <summary>
    /// Memory-mode analytics storage (M25.4): the rows of every tier in process memory, in sorted bucket lists,
    /// bounded by <c>Analytics.MemoryMaxBytes</c>. The store estimates its own size (a fixed overhead per row plus
    /// the encoded size of each histogram) and, when over the bound, drops the oldest 1-minute buckets first,
    /// then the oldest 15-minute, hour, and six-hour buckets, so long ranges survive longest. Its bytes are
    /// reported separately and never count against <c>MaxMemoryBytes</c>: analytics cannot cause an eviction or
    /// an OOM refusal. Nothing survives a restart (D14). Thread-safe.
    /// </summary>
    public sealed class MemoryAnalyticsStore : IAnalyticsStore
    {
        #region Public-Members

        /// <inheritdoc />
        public long? MaxBytes
        {
            get
            {
                return Interlocked.Read(ref _MaxBytes);
            }
        }

        /// <summary>
        /// Most slow requests kept. Default 1,000.
        /// </summary>
        public int MaxSlowRequests { get; set; } = 1000;

        /// <summary>
        /// Estimated bytes held now.
        /// </summary>
        public long UsedBytes
        {
            get
            {
                lock (_Lock)
                {
                    return _UsedBytes;
                }
            }
        }

        /// <summary>
        /// Buckets dropped to stay under <see cref="MaxBytes"/>, per tier index (1, 15, 60, 360 minutes).
        /// </summary>
        public long[] DroppedBuckets
        {
            get
            {
                lock (_Lock)
                {
                    return (long[])_Dropped.Clone();
                }
            }
        }

        #endregion

        #region Private-Members

        private const long RowOverheadBytes = 160;
        private const long SampleRowBytes = 120;
        private const long SlowRequestBytes = 320;

        private readonly object _Lock = new object();
        private readonly SortedDictionary<DateTime, Entry>[] _Buckets = new SortedDictionary<DateTime, Entry>[4];
        private readonly SortedDictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>[] _Samples = new SortedDictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>[4];
        private readonly LinkedList<AnalyticsSlowRequest> _Slow = new LinkedList<AnalyticsSlowRequest>();
        private readonly long[] _Dropped = new long[4];
        private long _MaxBytes;
        private long _UsedBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="maxBytes">Bound in bytes (<c>Analytics.MemoryMaxBytes</c>).</param>
        public MemoryAnalyticsStore(long maxBytes)
        {
            _MaxBytes = Math.Max(1024L, maxBytes);
            for (int i = 0; i < 4; i++)
            {
                _Buckets[i] = new SortedDictionary<DateTime, Entry>();
                _Samples[i] = new SortedDictionary<DateTime, Dictionary<string, AnalyticsSampleRow>>();
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Change the bound; the store shrinks at once when over it.
        /// </summary>
        /// <param name="maxBytes">Bound in bytes.</param>
        public void SetMaxBytes(long maxBytes)
        {
            lock (_Lock)
            {
                Interlocked.Exchange(ref _MaxBytes, Math.Max(1024L, maxBytes));
                Enforce();
            }
        }

        /// <inheritdoc />
        public Task WriteBucketsAsync(IReadOnlyList<AnalyticsStoredBucket> buckets, int topKeysPerContainer, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(buckets);
            lock (_Lock)
            {
                foreach (AnalyticsStoredBucket bucket in buckets)
                {
                    SortedDictionary<DateTime, Entry> tier = _Buckets[AnalyticsTiers.IndexOf(bucket.Tier)];
                    Entry? existing;
                    if (tier.TryGetValue(bucket.BucketUtc, out existing)) _UsedBytes -= existing.Bytes;
                    Entry entry = new Entry(bucket, EstimateBytes(bucket.Rows, topKeysPerContainer));
                    tier[bucket.BucketUtc] = entry;
                    _UsedBytes += entry.Bytes;
                }
                Enforce();
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task WriteSamplesAsync(IReadOnlyList<AnalyticsSampleRow> samples, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(samples);
            lock (_Lock)
            {
                foreach (AnalyticsSampleRow row in samples)
                {
                    SortedDictionary<DateTime, Dictionary<string, AnalyticsSampleRow>> tier = _Samples[AnalyticsTiers.IndexOf(row.Tier)];
                    Dictionary<string, AnalyticsSampleRow>? rows;
                    if (!tier.TryGetValue(row.BucketUtc, out rows))
                    {
                        rows = new Dictionary<string, AnalyticsSampleRow>(StringComparer.Ordinal);
                        tier[row.BucketUtc] = rows;
                    }
                    string key = SampleKey(row);
                    if (!rows.ContainsKey(key)) _UsedBytes += SampleRowBytes + 2L * row.Dimension.Length;
                    rows[key] = row.Clone();
                }
                Enforce();
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task WriteSlowRequestsAsync(IReadOnlyList<AnalyticsSlowRequest> requests, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(requests);
            lock (_Lock)
            {
                foreach (AnalyticsSlowRequest request in requests)
                {
                    _Slow.AddFirst(request);
                    _UsedBytes += SlowRequestBytes + (request.ObjectKey != null ? request.ObjectKey.Length : 0);
                }
                while (_Slow.Count > Math.Max(1, MaxSlowRequests))
                {
                    AnalyticsSlowRequest dropped = _Slow.Last!.Value;
                    _Slow.RemoveLast();
                    _UsedBytes -= SlowRequestBytes + (dropped.ObjectKey != null ? dropped.ObjectKey.Length : 0);
                }
            }
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<List<AnalyticsStoredBucket>> ReadBucketsAsync(AnalyticsBucketQuery query, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(query);
            List<AnalyticsStoredBucket> result = new List<AnalyticsStoredBucket>();
            lock (_Lock)
            {
                foreach (KeyValuePair<DateTime, Entry> pair in _Buckets[AnalyticsTiers.IndexOf(query.Tier)])
                {
                    if (pair.Key < query.FromUtc) continue;
                    if (pair.Key >= query.ToUtc) break;
                    if (query.NodeId != null && !String.Equals(pair.Value.Bucket.NodeId, query.NodeId, StringComparison.Ordinal)) continue;
                    result.Add(pair.Value.Bucket);
                }
            }
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<List<AnalyticsSampleRow>> ReadSamplesAsync(int tier, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<AnalyticsGaugeEnum>? metrics, CancellationToken token)
        {
            return ReadSamplesAsync(tier, fromUtc, toUtc, metrics, null, token);
        }

        /// <inheritdoc />
        public Task<List<AnalyticsSampleRow>> ReadSamplesAsync(int tier, DateTime fromUtc, DateTime toUtc, IReadOnlyCollection<AnalyticsGaugeEnum>? metrics, IReadOnlyCollection<string>? containerIds, CancellationToken token)
        {
            HashSet<AnalyticsGaugeEnum>? wanted = metrics != null ? new HashSet<AnalyticsGaugeEnum>(metrics) : null;
            HashSet<string>? containers = containerIds != null ? new HashSet<string>(containerIds, StringComparer.Ordinal) : null;
            List<AnalyticsSampleRow> result = new List<AnalyticsSampleRow>();
            lock (_Lock)
            {
                foreach (KeyValuePair<DateTime, Dictionary<string, AnalyticsSampleRow>> pair in _Samples[AnalyticsTiers.IndexOf(tier)])
                {
                    if (pair.Key < fromUtc) continue;
                    if (pair.Key >= toUtc) break;
                    foreach (AnalyticsSampleRow row in pair.Value.Values)
                    {
                        if (wanted != null && !wanted.Contains(row.Metric)) continue;
                        if (containers != null && AnalyticsContainerGauges.Contains(row.Metric) && !containers.Contains(row.Dimension)) continue;
                        result.Add(row.Clone());
                    }
                }
            }
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<List<AnalyticsSlowRequest>> ReadSlowRequestsAsync(DateTime fromUtc, DateTime toUtc, int limit, CancellationToken token)
        {
            return ReadSlowRequestsAsync(fromUtc, toUtc, limit, null, token);
        }

        /// <inheritdoc />
        public Task<List<AnalyticsSlowRequest>> ReadSlowRequestsAsync(DateTime fromUtc, DateTime toUtc, int limit, IReadOnlyCollection<string>? containerIds, CancellationToken token)
        {
            List<AnalyticsSlowRequest> result = new List<AnalyticsSlowRequest>();
            HashSet<string>? containers = containerIds != null ? new HashSet<string>(containerIds, StringComparer.Ordinal) : null;
            lock (_Lock)
            {
                foreach (AnalyticsSlowRequest request in _Slow)
                {
                    if (request.CreatedUtc < fromUtc || request.CreatedUtc >= toUtc) continue;
                    if (containers != null && (request.ContainerId == null || !containers.Contains(request.ContainerId))) continue;
                    result.Add(request);
                    if (result.Count >= limit) break;
                }
            }
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<Dictionary<string, DateTime>> ReadLastFlushAsync(CancellationToken token)
        {
            Dictionary<string, DateTime> result = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            lock (_Lock)
            {
                foreach (Entry entry in _Buckets[0].Values)
                {
                    DateTime existing;
                    if (!result.TryGetValue(entry.Bucket.NodeId, out existing) || entry.Bucket.BucketUtc > existing) result[entry.Bucket.NodeId] = entry.Bucket.BucketUtc;
                }
            }
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<Dictionary<int, DateTime>> ReadOldestBucketsAsync(CancellationToken token)
        {
            Dictionary<int, DateTime> result = new Dictionary<int, DateTime>();
            lock (_Lock)
            {
                for (int i = 0; i < 4; i++)
                {
                    DateTime? oldest = null;
                    foreach (DateTime key in _Buckets[i].Keys)
                    {
                        oldest = key;
                        break;
                    }
                    foreach (DateTime key in _Samples[i].Keys)
                    {
                        if (oldest == null || key < oldest.Value) oldest = key;
                        break;
                    }
                    if (oldest.HasValue) result[AnalyticsTiers.Minutes[i]] = oldest.Value;
                }
            }
            return Task.FromResult(result);
        }

        /// <inheritdoc />
        public Task<long> PruneAsync(IReadOnlyDictionary<int, DateTime> tierCutoffs, DateTime slowRequestCutoff, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(tierCutoffs);
            long deleted = 0;
            lock (_Lock)
            {
                foreach (KeyValuePair<int, DateTime> cutoff in tierCutoffs)
                {
                    int index = AnalyticsTiers.IndexOf(cutoff.Key);
                    List<DateTime> old = new List<DateTime>();
                    foreach (KeyValuePair<DateTime, Entry> pair in _Buckets[index])
                    {
                        if (pair.Key >= cutoff.Value) break;
                        old.Add(pair.Key);
                    }
                    foreach (DateTime key in old)
                    {
                        deleted += _Buckets[index][key].RowCount;
                        _UsedBytes -= _Buckets[index][key].Bytes;
                        _Buckets[index].Remove(key);
                    }

                    old.Clear();
                    foreach (KeyValuePair<DateTime, Dictionary<string, AnalyticsSampleRow>> pair in _Samples[index])
                    {
                        if (pair.Key >= cutoff.Value) break;
                        old.Add(pair.Key);
                    }
                    foreach (DateTime key in old) deleted += RemoveSamples(index, key);
                }

                LinkedListNode<AnalyticsSlowRequest>? node = _Slow.Last;
                while (node != null && node.Value.CreatedUtc < slowRequestCutoff)
                {
                    LinkedListNode<AnalyticsSlowRequest>? previous = node.Previous;
                    _UsedBytes -= SlowRequestBytes + (node.Value.ObjectKey != null ? node.Value.ObjectKey.Length : 0);
                    _Slow.Remove(node);
                    deleted++;
                    node = previous;
                }
            }
            return Task.FromResult(deleted);
        }

        /// <inheritdoc />
        public Task<long> ResetAsync(CancellationToken token)
        {
            long deleted = 0;
            lock (_Lock)
            {
                for (int i = 0; i < 4; i++)
                {
                    foreach (Entry entry in _Buckets[i].Values) deleted += entry.RowCount;
                    foreach (Dictionary<string, AnalyticsSampleRow> rows in _Samples[i].Values) deleted += rows.Count;
                    _Buckets[i].Clear();
                    _Samples[i].Clear();
                }
                deleted += _Slow.Count;
                _Slow.Clear();
                _UsedBytes = 0;
            }
            return Task.FromResult(deleted);
        }

        /// <inheritdoc />
        public Task<long> SizeBytesAsync(CancellationToken token)
        {
            return Task.FromResult(UsedBytes);
        }

        /// <summary>
        /// Estimated bytes of a bucket's rows: a fixed overhead per row plus the bytes its histograms would encode
        /// to (sparse: about three bytes per non-empty bucket), including the cube rows a store builds.
        /// </summary>
        /// <param name="rows">Rows.</param>
        /// <param name="topKeysPerContainer">Keys kept per container.</param>
        /// <returns>Bytes.</returns>
        public static long EstimateBytes(AnalyticsMinuteRollup rows, int topKeysPerContainer)
        {
            ArgumentNullException.ThrowIfNull(rows);
            long bytes = 64;
            foreach (AnalyticsSeriesRollup s in rows.Series)
            {
                bytes += RowOverheadBytes + 2L * s.Operation.Length + HistogramBytes(s.Ttfb) + HistogramBytes(s.Total) + HistogramBytes(s.RequestSize) + HistogramBytes(s.ResponseSize);
            }
            // Cube rows: at most one per protocol and status class plus the all-protocol rows.
            bytes += Math.Min(rows.Series.Count, 21) * (RowOverheadBytes + 400);
            foreach (AnalyticsContainerRollup c in rows.Containers) bytes += RowOverheadBytes + 2L * c.ContainerId.Length + HistogramBytes(c.Total);
            foreach (AnalyticsDimensionRollup d in rows.Dimensions) bytes += 64 + 2L * d.Value.Length;
            foreach (KeyValuePair<string, SpaceSavingSketch> k in rows.TopKeys)
            {
                bytes += 64 + 2L * k.Key.Length + (long)Math.Min(topKeysPerContainer, k.Value.Count) * 96;
            }
            return bytes;
        }

        #endregion

        #region Private-Methods

        private static long HistogramBytes(AnalyticsBucketHistogram histogram)
        {
            if (histogram.Count == 0) return 4;
            long nonEmpty = 0;
            for (int i = 0; i < histogram.BucketCount; i++)
            {
                if (histogram.GetBucketCount(i) != 0) nonEmpty++;
            }
            return 12 + 3 * nonEmpty;
        }

        private static string SampleKey(AnalyticsSampleRow row)
        {
            return row.ScopeNodeId + "\u001f" + (int)row.Metric + "\u001f" + row.Dimension;
        }

        private long RemoveSamples(int index, DateTime key)
        {
            Dictionary<string, AnalyticsSampleRow> rows = _Samples[index][key];
            foreach (AnalyticsSampleRow row in rows.Values) _UsedBytes -= SampleRowBytes + 2L * row.Dimension.Length;
            _Samples[index].Remove(key);
            return rows.Count;
        }

        private void Enforce()
        {
            // Oldest finest first: minute buckets go before any 15-minute bucket, and so on, so long ranges survive
            // longest. The newest bucket of each tier (the open one) is dropped last.
            long max = Interlocked.Read(ref _MaxBytes);
            for (int i = 0; i < 4 && _UsedBytes > max; i++)
            {
                while (_UsedBytes > max && (_Buckets[i].Count > 1 || _Samples[i].Count > 1))
                {
                    DateTime? oldestBucket = _Buckets[i].Count > 1 ? First(_Buckets[i].Keys) : null;
                    DateTime? oldestSample = _Samples[i].Count > 1 ? First(_Samples[i].Keys) : null;
                    if (oldestBucket.HasValue && (!oldestSample.HasValue || oldestBucket.Value <= oldestSample.Value))
                    {
                        _UsedBytes -= _Buckets[i][oldestBucket.Value].Bytes;
                        _Buckets[i].Remove(oldestBucket.Value);
                        _Dropped[i]++;
                    }
                    else if (oldestSample.HasValue)
                    {
                        RemoveSamples(i, oldestSample.Value);
                        _Dropped[i]++;
                    }
                }
            }
        }

        private static DateTime First(IEnumerable<DateTime> keys)
        {
            foreach (DateTime key in keys) return key;
            return DateTime.MinValue;
        }

        #endregion

        #region Private-Types

        private sealed class Entry
        {
            internal readonly AnalyticsStoredBucket Bucket;
            internal readonly long Bytes;
            internal readonly long RowCount;

            internal Entry(AnalyticsStoredBucket bucket, long bytes)
            {
                Bucket = bucket;
                Bytes = bytes;
                RowCount = bucket.Rows.Series.Count + bucket.Rows.Containers.Count + bucket.Rows.Dimensions.Count + bucket.Rows.TopKeys.Count;
            }
        }

        #endregion
    }
}
