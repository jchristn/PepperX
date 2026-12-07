namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Memory-mode samples of one time series: an ordered list of <see cref="TimeSeriesChunk"/>s managed as
    /// RedisTimeSeries manages its chunk dictionary. A new series has one empty chunk; appends fill the last chunk
    /// and open a new one when it is full (first dropping whole chunks older than retention); an upsert into a chunk
    /// larger than 1.2 times <c>CHUNK_SIZE</c> splits it first; a range delete drops chunks it covers entirely
    /// (never the only one). The Memory engine keeps one store with each series value. Not thread safe.
    /// </summary>
    public sealed class TimeSeriesMemoryStore : ITimeSeriesSampleStore
    {
        #region Public-Members

        /// <summary>
        /// Chunks in timestamp order (at least one).
        /// </summary>
        public IReadOnlyList<TimeSeriesChunk> Chunks => _Chunks;

        /// <summary>
        /// Samples stored.
        /// </summary>
        public long SampleCount
        {
            get
            {
                long n = 0;
                foreach (TimeSeriesChunk c in _Chunks) n += c.Count;
                return n;
            }
        }

        #endregion

        #region Private-Members

        private const double _SplitFactor = 1.2;

        private readonly List<TimeSeriesChunk> _Chunks = new List<TimeSeriesChunk>();
        private int _Last = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty store with one empty chunk.
        /// </summary>
        /// <param name="uncompressed">Whether chunks are uncompressed.</param>
        /// <param name="chunkSizeBytes">Chunk size.</param>
        public TimeSeriesMemoryStore(bool uncompressed, long chunkSizeBytes)
        {
            _Chunks.Add(new TimeSeriesChunk(uncompressed, chunkSizeBytes));
        }

        /// <summary>
        /// Build a store from samples in timestamp order, appending them as Redis would (used to restore a series
        /// from an envelope, a snapshot, or a <c>COPY</c>).
        /// </summary>
        /// <param name="meta">Series metadata (encoding and chunk size).</param>
        /// <param name="samples">Samples, oldest first, unique timestamps.</param>
        /// <returns>Store.</returns>
        public static TimeSeriesMemoryStore FromSamples(TimeSeriesMeta meta, IEnumerable<TimeSeriesSample> samples)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            TimeSeriesMemoryStore store = new TimeSeriesMemoryStore(meta.Uncompressed, meta.ChunkSizeBytes);
            if (samples == null) return store;
            foreach (TimeSeriesSample s in samples) store.AppendNoTrim(meta, s);
            return store;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public Task<long> AppendAsync(TimeSeriesMeta meta, TimeSeriesSample sample, CancellationToken token = default)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            token.ThrowIfCancellationRequested();
            long trimmed = 0;
            if (!_Chunks[_Last].TryAppend(sample))
            {
                trimmed = Trim(meta);
                TimeSeriesChunk chunk = new TimeSeriesChunk(meta.Uncompressed, meta.ChunkSizeBytes);
                chunk.TryAppend(sample);
                _Chunks.Add(chunk);
                _Last = _Chunks.Count - 1;
            }
            return Task.FromResult(trimmed);
        }

        /// <inheritdoc/>
        public Task<TimeSeriesUpsertResult> UpsertAsync(TimeSeriesMeta meta, TimeSeriesSample sample, TimeSeriesDuplicatePolicyEnum policy, CancellationToken token = default)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            token.ThrowIfCancellationRequested();
            int index = _Last;
            bool latest = true;
            if (sample.Timestamp < _Chunks[_Last].FirstTimestamp && _Chunks.Count > 1)
            {
                latest = false;
                index = 0;
                for (int i = _Chunks.Count - 1; i >= 0; i--)
                {
                    if (_Chunks[i].FirstTimestamp <= sample.Timestamp)
                    {
                        index = i;
                        break;
                    }
                }
            }
            TimeSeriesChunk chunk = _Chunks[index];
            if (chunk.SizeBytes > meta.ChunkSizeBytes * _SplitFactor)
            {
                TimeSeriesChunk newer = chunk.Split();
                _Chunks.Insert(index + 1, newer);
                if (_Last > index) _Last++;
                if (latest) _Last = index + 1;
                if (sample.Timestamp >= newer.FirstTimestamp)
                {
                    chunk = newer;
                }
            }
            bool added;
            double stored;
            TimeSeriesUpsertResult result = new TimeSeriesUpsertResult();
            if (!chunk.TryUpsert(sample, policy, out added, out stored))
            {
                result.Rejected = true;
                return Task.FromResult(result);
            }
            Reorder();
            result.Added = added;
            result.Value = stored;
            return Task.FromResult(result);
        }

        /// <inheritdoc/>
        public Task<long> DeleteRangeAsync(TimeSeriesMeta meta, long from, long to, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            long deleted = 0;
            long total = SampleCount;
            int i = 0;
            while (i < _Chunks.Count)
            {
                TimeSeriesChunk c = _Chunks[i];
                if (c.Count == 0 || c.FirstTimestamp > to) break;
                if (c.LastTimestamp < from)
                {
                    i++;
                    continue;
                }
                bool onlyChunk = c.Count + deleted == total;
                bool whole = c.FirstTimestamp >= from && c.LastTimestamp <= to && !onlyChunk;
                if (!whole)
                {
                    deleted += c.DeleteRange(from, to);
                    i++;
                    continue;
                }
                bool wasLast = i == _Last;
                deleted += c.Count;
                _Chunks.RemoveAt(i);
                if (_Last > i) _Last--;
                if (wasLast) _Last = _Chunks.Count - 1;
            }
            Reorder();
            return Task.FromResult(deleted);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<TimeSeriesSample>> RangeAsync(long from, long to, bool reverse, int limit, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            List<TimeSeriesSample> list = new List<TimeSeriesSample>();
            if (from > to) return Task.FromResult<IReadOnlyList<TimeSeriesSample>>(list);
            if (!reverse)
            {
                foreach (TimeSeriesChunk c in _Chunks)
                {
                    if (c.Count == 0 || c.LastTimestamp < from) continue;
                    if (c.FirstTimestamp > to) break;
                    for (int j = c.LowerBound(from); j < c.Count; j++)
                    {
                        TimeSeriesSample s = c.Samples[j];
                        if (s.Timestamp > to) break;
                        list.Add(s);
                        if (limit > 0 && list.Count >= limit) return Task.FromResult<IReadOnlyList<TimeSeriesSample>>(list);
                    }
                }
            }
            else
            {
                for (int i = _Chunks.Count - 1; i >= 0; i--)
                {
                    TimeSeriesChunk c = _Chunks[i];
                    if (c.Count == 0 || c.FirstTimestamp > to) continue;
                    if (c.LastTimestamp < from) break;
                    int j = c.LowerBound(to);
                    if (j >= c.Count || c.Samples[j].Timestamp > to) j--;
                    for (; j >= 0; j--)
                    {
                        TimeSeriesSample s = c.Samples[j];
                        if (s.Timestamp < from) break;
                        list.Add(s);
                        if (limit > 0 && list.Count >= limit) return Task.FromResult<IReadOnlyList<TimeSeriesSample>>(list);
                    }
                }
            }
            return Task.FromResult<IReadOnlyList<TimeSeriesSample>>(list);
        }

        /// <inheritdoc/>
        public Task<long> CountAsync(long from, long to, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            long n = 0;
            if (from > to) return Task.FromResult(n);
            foreach (TimeSeriesChunk c in _Chunks)
            {
                if (c.Count == 0 || c.LastTimestamp < from) continue;
                if (c.FirstTimestamp > to) break;
                int a = c.LowerBound(from);
                int b = to == Int64.MaxValue ? c.Count : c.LowerBound(to + 1);
                n += b - a;
            }
            return Task.FromResult(n);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<TimeSeriesChunkInfo>> GetChunksAsync(TimeSeriesMeta meta, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            List<TimeSeriesChunkInfo> list = new List<TimeSeriesChunkInfo>(_Chunks.Count);
            foreach (TimeSeriesChunk c in _Chunks) list.Add(c.Describe());
            return Task.FromResult<IReadOnlyList<TimeSeriesChunkInfo>>(list);
        }

        /// <summary>
        /// A deep copy (<c>COPY</c>).
        /// </summary>
        /// <param name="meta">Metadata of the copy.</param>
        /// <returns>Copy.</returns>
        public TimeSeriesMemoryStore Clone(TimeSeriesMeta meta)
        {
            List<TimeSeriesSample> all = new List<TimeSeriesSample>();
            foreach (TimeSeriesChunk c in _Chunks) all.AddRange(c.Samples);
            return FromSamples(meta, all);
        }

        #endregion

        #region Private-Methods

        private void AppendNoTrim(TimeSeriesMeta meta, TimeSeriesSample sample)
        {
            if (_Chunks[_Last].TryAppend(sample)) return;
            TimeSeriesChunk chunk = new TimeSeriesChunk(meta.Uncompressed, meta.ChunkSizeBytes);
            chunk.TryAppend(sample);
            _Chunks.Add(chunk);
            _Last = _Chunks.Count - 1;
        }

        private long Trim(TimeSeriesMeta meta)
        {
            if (meta.RetentionMs == 0) return 0;
            long min = meta.LastTimestamp > meta.RetentionMs ? meta.LastTimestamp - meta.RetentionMs : 0;
            long trimmed = 0;
            while (_Chunks.Count > 0)
            {
                TimeSeriesChunk c = _Chunks[0];
                if (c.LastTimestamp >= min) break;
                trimmed += c.Count;
                _Chunks.RemoveAt(0);
                _Last--;
            }
            if (_Chunks.Count == 0)
            {
                _Chunks.Add(new TimeSeriesChunk(meta.Uncompressed, meta.ChunkSizeBytes));
                _Last = 0;
            }
            if (_Last < 0) _Last = 0;
            return trimmed;
        }

        private void Reorder()
        {
            TimeSeriesChunk last = _Chunks[_Last];
            _Chunks.Sort((a, b) => a.FirstTimestamp.CompareTo(b.FirstTimestamp));
            _Last = _Chunks.IndexOf(last);
        }

        #endregion
    }
}
