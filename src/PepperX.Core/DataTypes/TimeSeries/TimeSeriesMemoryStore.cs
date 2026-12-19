namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Memory-mode samples of one time series: <see cref="TimeSeriesChunk"/>s in a dictionary keyed by timestamp, managed as
    /// RedisTimeSeries manages its chunk dictionary. A new series has one empty chunk at key 0; appends fill the latest chunk and
    /// open a new one at the timestamp of its first sample when it is full (first dropping whole chunks older than retention); an
    /// upsert goes into the chunk with the greatest key at most its timestamp (or the first), splitting it first when it is larger
    /// than 1.2 times <c>CHUNK_SIZE</c>, and moves the chunk to the key of its new first timestamp when that changes; a range
    /// delete drops chunks it covers entirely (never the only one) and moves a chunk whose first samples it deletes. As in Redis,
    /// a key that is taken is not replaced: the chunk that would have gone there is lost, its samples still counted (Redis
    /// never holds a timestamp twice), and a move whose old key is not found removes key 0. The Memory engine keeps one store with
    /// each series value. Not thread safe.
    /// <para>
    /// Every loop over chunks or samples counts its work (<see cref="CommandBudget.Work"/>), so that a script whose time is over
    /// stops within one chunk's work; between <see cref="BeginUndo"/> and <see cref="EndUndo"/> the store keeps what it needs to
    /// go back to where it was with <see cref="Undo"/>: a mark of each chunk that changes, which copies no samples.
    /// </para>
    /// </summary>
    public sealed class TimeSeriesMemoryStore : ITimeSeriesSampleStore
    {
        #region Public-Members

        /// <summary>
        /// Chunks in the order of their keys.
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

        private const long _WorkBatch = 4096;

        // The dictionary: chunks and their keys, in the order of the keys. The latest chunk takes appends; it may have been lost
        // from the dictionary (a taken key), as in Redis.
        private readonly List<TimeSeriesChunk> _Chunks = new List<TimeSeriesChunk>();
        private readonly List<long> _Keys = new List<long>();
        private TimeSeriesChunk _Latest;

        // Undo: whether changes are kept, how many chunks there were, the list of them before it first changed otherwise than by a
        // new chunk at the end, a mark of each chunk before it first changed, and the chunks made since. All taken when needed.
        private bool _Keeps = false;
        private int _KeptCount = 0;
        private List<TimeSeriesChunk>? _KeptChunks = null;
        private List<long>? _KeptKeys = null;
        private TimeSeriesChunk? _KeptLatest = null;
        private TimeSeriesChunk? _FirstKept = null;
        private TimeSeriesChunkMark? _FirstMark = null;
        private Dictionary<TimeSeriesChunk, TimeSeriesChunkMark>? _KeptMarks = null;
        private HashSet<TimeSeriesChunk>? _Made = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty store with one empty chunk.
        /// </summary>
        /// <param name="uncompressed">Whether chunks are uncompressed.</param>
        /// <param name="chunkSizeBytes">Chunk size.</param>
        public TimeSeriesMemoryStore(bool uncompressed, long chunkSizeBytes)
        {
            _Latest = new TimeSeriesChunk(uncompressed, chunkSizeBytes);
            _Chunks.Add(_Latest);
            _Keys.Add(0);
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
            Keep(_Latest);
            if (!_Latest.TryAppend(sample))
            {
                trimmed = Trim(meta);
                TimeSeriesChunk chunk = Make(meta);
                chunk.TryAppend(sample);
                Set(sample.Timestamp, chunk);
                _Latest = chunk;
            }
            return Task.FromResult(trimmed);
        }

        /// <inheritdoc/>
        public Task<TimeSeriesUpsertResult> UpsertAsync(TimeSeriesMeta meta, TimeSeriesSample sample, TimeSeriesDuplicatePolicyEnum policy, CancellationToken token = default)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            token.ThrowIfCancellationRequested();
            TimeSeriesChunk chunk = _Latest;
            long first = chunk.FirstTimestamp;
            bool latest = true;
            if (sample.Timestamp < first && _Chunks.Count > 1)
            {
                latest = false;
                chunk = _Chunks[Floor(sample.Timestamp)];
                first = chunk.FirstTimestamp;
            }
            Keep(chunk);
            if (chunk.SizeBytes > meta.ChunkSizeBytes * _SplitFactor)
            {
                TimeSeriesChunk newer = chunk.Split();
                if (_Keeps)
                {
                    _Made ??= new HashSet<TimeSeriesChunk>(ReferenceEqualityComparer.Instance);
                    _Made.Add(newer);
                }
                long newerFirst = newer.FirstTimestamp;
                Set(newerFirst, newer);
                if (sample.Timestamp >= newerFirst)
                {
                    chunk = newer;
                    first = newerFirst;
                }
                if (latest) _Latest = newer;
            }
            bool added;
            double stored;
            TimeSeriesUpsertResult result = new TimeSeriesUpsertResult();
            if (!chunk.TryUpsert(sample, policy, out added, out stored))
            {
                result.Rejected = true;
                return Task.FromResult(result);
            }
            long after = chunk.FirstTimestamp;
            if (after != first)
            {
                // As Redis: the key of the old first timestamp, or else key 0, and the chunk at its new first timestamp.
                if (!Delete(first)) Delete(0);
                Set(after, chunk);
            }
            result.Added = added;
            result.Value = stored;
            return Task.FromResult(result);
        }

        /// <inheritdoc/>
        public Task<long> DeleteRangeAsync(TimeSeriesMeta meta, long from, long to, CancellationToken token = default)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            token.ThrowIfCancellationRequested();
            long deleted = 0;
            long total = meta.TotalSamples;
            long work = 0;
            int i = 0;
            while (i < _Chunks.Count)
            {
                TimeSeriesChunk c = _Chunks[i];
                long key = _Keys[i];
                work = Pace(work, 1);
                if (c.Count == 0 || c.FirstTimestamp > to) break;
                bool onlyChunk = c.Count + deleted == total;
                bool whole = c.FirstTimestamp >= from && c.LastTimestamp <= to && !onlyChunk;
                if (!whole)
                {
                    if (c.LastTimestamp >= from)
                    {
                        long first = c.FirstTimestamp;
                        Keep(c);
                        deleted += c.DeleteRange(from, to);
                        long after = c.FirstTimestamp;
                        if (after != first)
                        {
                            Delete(key);
                            Set(after, c);
                        }
                    }
                    i = After(key);
                    continue;
                }
                deleted += c.Count;
                Delete(key);
                if (ReferenceEquals(c, _Latest)) _Latest = _Chunks.Count > 0 ? _Chunks[_Chunks.Count - 1] : Empty(meta);
                i = After(key);
            }
            CommandBudget.Work(work);
            return Task.FromResult(deleted);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<TimeSeriesSample>> RangeAsync(long from, long to, bool reverse, int limit, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            List<TimeSeriesSample> list = new List<TimeSeriesSample>();
            if (from > to) return Task.FromResult<IReadOnlyList<TimeSeriesSample>>(list);
            long work = 0;
            if (!reverse)
            {
                for (int i = Floor(from); i < _Chunks.Count; i++)
                {
                    TimeSeriesChunk c = _Chunks[i];
                    work = Pace(work, 1 + c.Count);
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
                for (int i = Floor(to); i >= 0; i--)
                {
                    TimeSeriesChunk c = _Chunks[i];
                    work = Pace(work, 1 + c.Count);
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
            CommandBudget.Work(work);
            return Task.FromResult<IReadOnlyList<TimeSeriesSample>>(list);
        }

        /// <inheritdoc/>
        public Task<long> CountAsync(long from, long to, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            long n = 0;
            if (from > to) return Task.FromResult(n);
            long work = 0;
            for (int i = Floor(from); i < _Chunks.Count; i++)
            {
                TimeSeriesChunk c = _Chunks[i];
                work = Pace(work, 1);
                if (c.Count == 0 || c.LastTimestamp < from) continue;
                if (c.FirstTimestamp > to) break;
                int a = c.LowerBound(from);
                int b = to == Int64.MaxValue ? c.Count : c.LowerBound(to + 1);
                n += b - a;
            }
            CommandBudget.Work(work);
            return Task.FromResult(n);
        }

        /// <inheritdoc/>
        public Task<IReadOnlyList<TimeSeriesChunkInfo>> GetChunksAsync(TimeSeriesMeta meta, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            List<TimeSeriesChunkInfo> list = new List<TimeSeriesChunkInfo>(_Chunks.Count);
            long work = 0;
            foreach (TimeSeriesChunk c in _Chunks)
            {
                work = Pace(work, 1);
                list.Add(c.Describe());
            }
            CommandBudget.Work(work);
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

        /// <summary>
        /// Keep from now on what <see cref="Undo"/> needs: how many chunks there are, the dictionary before it first changes
        /// otherwise than by a new chunk at the end, and a mark of each chunk before it first changes. None of it copies samples.
        /// </summary>
        internal void BeginUndo()
        {
            _Keeps = true;
            _KeptCount = _Chunks.Count;
            _KeptLatest = _Latest;
            _KeptChunks = null;
            _KeptKeys = null;
            _FirstKept = null;
            _FirstMark = null;
            _KeptMarks = null;
            _Made = null;
        }

        /// <summary>
        /// Stop keeping what <see cref="Undo"/> needs.
        /// </summary>
        internal void EndUndo()
        {
            _Keeps = false;
            _KeptChunks = null;
            _KeptKeys = null;
            _KeptLatest = null;
            _FirstKept = null;
            _FirstMark = null;
            _KeptMarks = null;
            _Made = null;
        }

        /// <summary>
        /// Go back to the samples as they were at <see cref="BeginUndo"/>, and stop keeping.
        /// </summary>
        internal void Undo()
        {
            if (_Keeps)
            {
                if (_KeptChunks != null)
                {
                    _Chunks.Clear();
                    _Chunks.AddRange(_KeptChunks);
                    _Keys.Clear();
                    _Keys.AddRange(_KeptKeys!);
                }
                else if (_Chunks.Count > _KeptCount)
                {
                    _Chunks.RemoveRange(_KeptCount, _Chunks.Count - _KeptCount);
                    _Keys.RemoveRange(_KeptCount, _Keys.Count - _KeptCount);
                }
                if (_FirstKept != null) _FirstKept.Restore(_FirstMark!);
                if (_KeptMarks != null)
                {
                    foreach (KeyValuePair<TimeSeriesChunk, TimeSeriesChunkMark> kept in _KeptMarks) kept.Key.Restore(kept.Value);
                }
                _Latest = _KeptLatest!;
            }
            EndUndo();
        }

        #endregion

        #region Private-Methods

        // Count work in a loop: the budget learns of it a batch at a time.
        private static long Pace(long work, long units)
        {
            work += units;
            if (work < _WorkBatch) return work;
            CommandBudget.Work(work);
            return 0;
        }

        // The chunk with the greatest key at most this timestamp, or the first chunk.
        private int Floor(long timestamp)
        {
            int index = _Keys.BinarySearch(timestamp);
            if (index >= 0) return index;
            index = ~index - 1;
            return index < 0 ? 0 : index;
        }

        // The first chunk whose key is greater.
        private int After(long key)
        {
            int index = _Keys.BinarySearch(key);
            return index >= 0 ? index + 1 : ~index;
        }

        // Put a chunk at a key, unless the key is taken: then the chunk is lost, as in Redis.
        private bool Set(long key, TimeSeriesChunk chunk)
        {
            int index = _Keys.BinarySearch(key);
            if (index >= 0) return false;
            index = ~index;
            // A new chunk after all others is removed by the count of chunks.
            if (index < _Chunks.Count) Save();
            _Chunks.Insert(index, chunk);
            _Keys.Insert(index, key);
            return true;
        }

        private bool Delete(long key)
        {
            int index = _Keys.BinarySearch(key);
            if (index < 0) return false;
            Save();
            CommandBudget.Work(_Chunks.Count - index);
            _Chunks.RemoveAt(index);
            _Keys.RemoveAt(index);
            return true;
        }

        // Before the dictionary changes otherwise than by a new chunk at the end. Chunks are added only at the end until then, so the
        // first of them are those that there were.
        private void Save()
        {
            if (!_Keeps || _KeptChunks != null) return;
            CommandBudget.Work(_KeptCount);
            _KeptChunks = _Chunks.GetRange(0, _KeptCount);
            _KeptKeys = _Keys.GetRange(0, _KeptCount);
        }

        // Before a chunk changes.
        private void Keep(TimeSeriesChunk chunk)
        {
            if (!_Keeps) return;
            if (ReferenceEquals(chunk, _FirstKept) || (_Made != null && _Made.Contains(chunk))) return;
            // Nearly always the only one.
            if (_FirstKept == null)
            {
                _FirstKept = chunk;
                _FirstMark = chunk.Mark();
                return;
            }
            _KeptMarks ??= new Dictionary<TimeSeriesChunk, TimeSeriesChunkMark>(ReferenceEqualityComparer.Instance);
            if (!_KeptMarks.ContainsKey(chunk)) _KeptMarks[chunk] = chunk.Mark();
        }

        private TimeSeriesChunk Make(TimeSeriesMeta meta)
        {
            TimeSeriesChunk chunk = new TimeSeriesChunk(meta.Uncompressed, meta.ChunkSizeBytes);
            if (_Keeps)
            {
                _Made ??= new HashSet<TimeSeriesChunk>(ReferenceEqualityComparer.Instance);
                _Made.Add(chunk);
            }
            return chunk;
        }

        // A dictionary left without chunks starts again as a new series does.
        private TimeSeriesChunk Empty(TimeSeriesMeta meta)
        {
            TimeSeriesChunk chunk = Make(meta);
            Set(0, chunk);
            return chunk;
        }

        private void AppendNoTrim(TimeSeriesMeta meta, TimeSeriesSample sample)
        {
            if (_Latest.TryAppend(sample)) return;
            TimeSeriesChunk chunk = new TimeSeriesChunk(meta.Uncompressed, meta.ChunkSizeBytes);
            chunk.TryAppend(sample);
            Set(sample.Timestamp, chunk);
            _Latest = chunk;
        }

        // Drop the chunks at the start of the dictionary whose samples are all older than the retention.
        private long Trim(TimeSeriesMeta meta)
        {
            if (meta.RetentionMs == 0) return 0;
            long min = meta.LastTimestamp > meta.RetentionMs ? meta.LastTimestamp - meta.RetentionMs : 0;
            long trimmed = 0;
            int drop = 0;
            while (drop < _Chunks.Count)
            {
                TimeSeriesChunk c = _Chunks[drop];
                if (c.LastTimestamp >= min) break;
                trimmed += c.Count;
                drop++;
            }
            if (drop > 0)
            {
                // At once: one at a time moves every chunk after them as often.
                Save();
                CommandBudget.Work(_Chunks.Count);
                _Chunks.RemoveRange(0, drop);
                _Keys.RemoveRange(0, drop);
            }
            return trimmed;
        }

        #endregion
    }
}
