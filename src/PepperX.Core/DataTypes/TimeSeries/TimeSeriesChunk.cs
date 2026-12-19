namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using System.Numerics;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// One chunk of a Memory-mode time series. Samples are kept decoded, in timestamp order; the chunk tracks the
    /// size RedisTimeSeries would give it so chunk boundaries, <c>CHUNK_SIZE</c>, splits, and <c>TS.INFO</c>
    /// (<c>chunkCount</c>, <c>DEBUG</c>) match Redis: a compressed chunk counts the Gorilla bits each sample would take
    /// (delta-of-delta timestamps, XOR values) against its byte size and grows by 32 bytes when an upsert overflows it;
    /// an uncompressed chunk holds <c>size / 16</c> samples. Not thread safe; the engine serializes access per key.
    /// </summary>
    public sealed class TimeSeriesChunk
    {
        #region Public-Members

        /// <summary>
        /// Whether the chunk is uncompressed (<c>ENCODING UNCOMPRESSED</c>).
        /// </summary>
        public bool Uncompressed { get; }

        /// <summary>
        /// Size in bytes as Redis reports it (<c>TS.INFO DEBUG</c> <c>size</c>).
        /// </summary>
        public long SizeBytes { get; private set; }

        /// <summary>
        /// Number of samples.
        /// </summary>
        public int Count => _Samples.Count;

        /// <summary>
        /// Samples in timestamp order.
        /// </summary>
        public IReadOnlyList<TimeSeriesSample> Samples => _Samples;

        /// <summary>
        /// First timestamp, or 0 when empty (Redis uses 0 as the key of an empty chunk).
        /// </summary>
        public long FirstTimestamp => _Samples.Count == 0 ? 0 : _Samples[0].Timestamp;

        /// <summary>
        /// Last timestamp, or 0 when empty.
        /// </summary>
        public long LastTimestamp => _Samples.Count == 0 ? 0 : _Samples[_Samples.Count - 1].Timestamp;

        /// <summary>
        /// Last value, or 0 when empty.
        /// </summary>
        public double LastValue => _Samples.Count == 0 ? 0 : _Samples[_Samples.Count - 1].Value;

        #endregion

        #region Private-Members

        private const ulong _CanonicalNaN = 0x7ff8000000000000UL;
        private const long _ResizeStep = 32;

        // Only appended to, or replaced by another list, so that a mark (Mark) of it costs nothing.
        private List<TimeSeriesSample> _Samples = new List<TimeSeriesSample>();
        private ulong _BitIndex = 0;
        private ulong _PrevTimestamp = 0;
        private long _PrevDelta = 0;
        private ulong _PrevValueBits = 0;
        private int _PrevLeading = 32;
        private int _PrevTrailing = 32;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty chunk.
        /// </summary>
        /// <param name="uncompressed">Whether uncompressed.</param>
        /// <param name="sizeBytes">Size in bytes (the series <c>CHUNK_SIZE</c>).</param>
        public TimeSeriesChunk(bool uncompressed, long sizeBytes)
        {
            if (sizeBytes < 0) throw new ArgumentOutOfRangeException(nameof(sizeBytes));
            Uncompressed = uncompressed;
            SizeBytes = sizeBytes;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Append a sample newer than every sample in the chunk (Redis <c>AddSample</c>).
        /// </summary>
        /// <param name="sample">Sample.</param>
        /// <returns>False when the chunk is full (the caller opens a new chunk).</returns>
        public bool TryAppend(TimeSeriesSample sample)
        {
            if (Uncompressed)
            {
                if (_Samples.Count == SizeBytes / 16) return false;
                _Samples.Add(sample);
                return true;
            }
            if (!EncodeAppend(sample)) return false;
            _Samples.Add(sample);
            return true;
        }

        /// <summary>
        /// Index of the first sample at or after a timestamp.
        /// </summary>
        /// <param name="timestamp">Timestamp.</param>
        /// <returns>Index, or <see cref="Count"/> when none.</returns>
        public int LowerBound(long timestamp)
        {
            int lo = 0;
            int hi = _Samples.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (_Samples[mid].Timestamp < timestamp) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        /// <summary>
        /// Write a sample at any timestamp under a duplicate policy (Redis <c>UpsertSample</c>): a compressed chunk is
        /// re-encoded and grows by 32 bytes as needed, an uncompressed one grows by one sample when full.
        /// </summary>
        /// <param name="sample">Sample.</param>
        /// <param name="policy">Duplicate policy.</param>
        /// <param name="added">True when a sample was added, false when an existing one was resolved.</param>
        /// <param name="stored">The value stored.</param>
        /// <returns>False when the policy rejects the duplicate (nothing changes).</returns>
        public bool TryUpsert(TimeSeriesSample sample, TimeSeriesDuplicatePolicyEnum policy, out bool added, out double stored)
        {
            // Writes the chunk again: the limits of a script are looked at before, and nothing has changed yet.
            CommandBudget.Work(_Samples.Count);
            added = false;
            stored = sample.Value;
            int index = LowerBound(sample.Timestamp);
            bool duplicate = index < _Samples.Count && _Samples[index].Timestamp == sample.Timestamp;
            if (duplicate)
            {
                double resolved;
                if (!TimeSeriesDuplicateResolver.TryResolve(policy, _Samples[index].Value, sample.Value, out resolved)) return false;
                stored = resolved;
                List<TimeSeriesSample> copy = new List<TimeSeriesSample>(_Samples);
                copy[index] = new TimeSeriesSample(sample.Timestamp, stored);
                Rebuild(copy, false);
                return true;
            }
            added = true;
            List<TimeSeriesSample> next = new List<TimeSeriesSample>(_Samples.Count + 1);
            for (int i = 0; i < index; i++) next.Add(_Samples[i]);
            next.Add(sample);
            for (int i = index; i < _Samples.Count; i++) next.Add(_Samples[i]);
            Rebuild(next, true);
            return true;
        }

        /// <summary>
        /// Split off the newer half into a new chunk (Redis <c>SplitChunk</c>, used before an upsert into a chunk
        /// larger than 1.2 times <c>CHUNK_SIZE</c>).
        /// </summary>
        /// <returns>The new chunk with the newer samples.</returns>
        public TimeSeriesChunk Split()
        {
            CommandBudget.Work(_Samples.Count);
            int split = _Samples.Count / 2;
            int keep = _Samples.Count - split;
            List<TimeSeriesSample> first = _Samples.GetRange(0, keep);
            List<TimeSeriesSample> second = _Samples.GetRange(keep, split);
            if (Uncompressed)
            {
                TimeSeriesChunk other = new TimeSeriesChunk(true, (long)split * 16);
                other._Samples = second;
                _Samples = first;
                SizeBytes = (long)keep * 16;
                return other;
            }
            TimeSeriesChunk a = new TimeSeriesChunk(false, SizeBytes);
            foreach (TimeSeriesSample s in first) a.EnsureAppend(s);
            TimeSeriesChunk b = new TimeSeriesChunk(false, SizeBytes);
            foreach (TimeSeriesSample s in second) b.EnsureAppend(s);
            a.Trim();
            b.Trim();
            CopyFrom(a);
            return b;
        }

        /// <summary>
        /// Delete the samples in a timestamp range, inclusive (Redis <c>DelRange</c>).
        /// </summary>
        /// <param name="from">First timestamp.</param>
        /// <param name="to">Last timestamp.</param>
        /// <returns>Samples deleted.</returns>
        public long DeleteRange(long from, long to)
        {
            CommandBudget.Work(_Samples.Count);
            List<TimeSeriesSample> kept = new List<TimeSeriesSample>(_Samples.Count);
            foreach (TimeSeriesSample s in _Samples)
            {
                if (s.Timestamp >= from && s.Timestamp <= to) continue;
                kept.Add(s);
            }
            long deleted = _Samples.Count - kept.Count;
            if (deleted == 0) return 0;
            if (Uncompressed)
            {
                _Samples = kept;
                return deleted;
            }
            Rebuild(kept, false);
            return deleted;
        }

        /// <summary>
        /// What <see cref="Restore"/> needs to go back to the chunk as it is now. Costs nothing.
        /// </summary>
        /// <returns>Mark.</returns>
        internal TimeSeriesChunkMark Mark()
        {
            return new TimeSeriesChunkMark
            {
                Samples = _Samples,
                Count = _Samples.Count,
                SizeBytes = SizeBytes,
                BitIndex = _BitIndex,
                PrevTimestamp = _PrevTimestamp,
                PrevDelta = _PrevDelta,
                PrevValueBits = _PrevValueBits,
                PrevLeading = _PrevLeading,
                PrevTrailing = _PrevTrailing
            };
        }

        /// <summary>
        /// Go back to the chunk as it was at a mark. Costs the samples appended since.
        /// </summary>
        /// <param name="mark">Mark of this chunk.</param>
        internal void Restore(TimeSeriesChunkMark mark)
        {
            if (mark == null) throw new ArgumentNullException(nameof(mark));
            // Appended since the mark: removed. A list put in its place since then is dropped.
            if (mark.Samples.Count > mark.Count) mark.Samples.RemoveRange(mark.Count, mark.Samples.Count - mark.Count);
            _Samples = mark.Samples;
            SizeBytes = mark.SizeBytes;
            _BitIndex = mark.BitIndex;
            _PrevTimestamp = mark.PrevTimestamp;
            _PrevDelta = mark.PrevDelta;
            _PrevValueBits = mark.PrevValueBits;
            _PrevLeading = mark.PrevLeading;
            _PrevTrailing = mark.PrevTrailing;
        }

        /// <summary>
        /// Debug description of the chunk as <c>TS.INFO DEBUG</c> lists it.
        /// </summary>
        /// <returns>Info.</returns>
        public TimeSeriesChunkInfo Describe()
        {
            return new TimeSeriesChunkInfo
            {
                StartTimestamp = _Samples.Count == 0 ? -1 : FirstTimestamp,
                EndTimestamp = _Samples.Count == 0 ? -1 : LastTimestamp,
                Samples = _Samples.Count,
                SizeBytes = SizeBytes
            };
        }

        #endregion

        #region Private-Methods

        private void Rebuild(List<TimeSeriesSample> samples, bool growUncompressed)
        {
            if (Uncompressed)
            {
                if (growUncompressed && _Samples.Count == SizeBytes / 16) SizeBytes += 16;
                _Samples = samples;
                return;
            }
            TimeSeriesChunk fresh = new TimeSeriesChunk(false, SizeBytes);
            foreach (TimeSeriesSample s in samples) fresh.EnsureAppend(s);
            CopyFrom(fresh);
        }

        private void EnsureAppend(TimeSeriesSample sample)
        {
            if (TryAppend(sample)) return;
            SizeBytes += _ResizeStep;
            if (!TryAppend(sample)) throw new InvalidOperationException("A sample did not fit a grown chunk.");
        }

        private void Trim()
        {
            long total = SizeBytes * 8;
            if ((ulong)total < _BitIndex) return;
            long excess = (total - (long)_BitIndex) / 8;
            if (excess > 1)
            {
                long newSize = SizeBytes - excess + 1;
                newSize += 8 - (newSize % 8);
                SizeBytes = newSize;
            }
        }

        // Takes the samples of a chunk that is not used after.
        private void CopyFrom(TimeSeriesChunk other)
        {
            _Samples = other._Samples;
            SizeBytes = other.SizeBytes;
            _BitIndex = other._BitIndex;
            _PrevTimestamp = other._PrevTimestamp;
            _PrevDelta = other._PrevDelta;
            _PrevValueBits = other._PrevValueBits;
            _PrevLeading = other._PrevLeading;
            _PrevTrailing = other._PrevTrailing;
        }

        private bool Available(ulong bits)
        {
            ulong capacity = (ulong)SizeBytes * 8;
            if (capacity < _BitIndex) return false;
            return bits <= capacity - _BitIndex;
        }

        private bool EncodeAppend(TimeSeriesSample sample)
        {
            ulong valueBits = Double.IsNaN(sample.Value) ? _CanonicalNaN : (ulong)BitConverter.DoubleToInt64Bits(sample.Value);
            ulong timestamp = (ulong)sample.Timestamp;
            if (_Samples.Count == 0)
            {
                _PrevValueBits = valueBits;
                _PrevTimestamp = timestamp;
                _PrevDelta = 0;
                return true;
            }

            ulong savedIndex = _BitIndex;
            ulong savedTimestamp = _PrevTimestamp;
            long savedDelta = _PrevDelta;

            long curDelta = unchecked((long)(timestamp - _PrevTimestamp));
            long doubleDelta = unchecked(curDelta - _PrevDelta);
            ulong needed;
            ulong written;
            if (doubleDelta == 0)
            {
                needed = 2;
                written = 1;
            }
            else if (InRange(doubleDelta, 5))
            {
                needed = 2 + 5 + 1;
                written = 2 + 5;
            }
            else if (InRange(doubleDelta, 8))
            {
                needed = 3 + 8 + 1;
                written = 3 + 8;
            }
            else if (InRange(doubleDelta, 11))
            {
                needed = 4 + 11 + 1;
                written = 4 + 11;
            }
            else if (InRange(doubleDelta, 15))
            {
                needed = 5 + 15 + 1;
                written = 5 + 15;
            }
            else if (InRange(doubleDelta, 32))
            {
                needed = 6 + 32 + 1;
                written = 6 + 32;
            }
            else
            {
                needed = 6 + 64 + 1;
                written = 6 + 64;
            }
            if (!Available(needed)) return false;
            _BitIndex += written;
            _PrevDelta = curDelta;
            _PrevTimestamp = timestamp;

            ulong xor = valueBits ^ _PrevValueBits;
            if (xor == 0)
            {
                _BitIndex += 1;
                return true;
            }
            _BitIndex += 1;
            int leading = BitOperations.LeadingZeroCount(xor);
            int trailing = BitOperations.TrailingZeroCount(xor);
            if (leading > 31) leading = 31;
            int blockSize = 64 - leading - trailing;
            int expectedSize = 5 + 6 + blockSize;
            int prevBlockInfoSize = 64 - _PrevLeading - _PrevTrailing;
            if (leading >= _PrevLeading && trailing >= _PrevTrailing && expectedSize > prevBlockInfoSize)
            {
                if (!Available((ulong)prevBlockInfoSize + 1))
                {
                    Rollback(savedIndex, savedTimestamp, savedDelta);
                    return false;
                }
                _BitIndex += 1 + (ulong)prevBlockInfoSize;
            }
            else
            {
                if (!Available((ulong)expectedSize + 1))
                {
                    Rollback(savedIndex, savedTimestamp, savedDelta);
                    return false;
                }
                _BitIndex += 1 + (ulong)expectedSize;
                _PrevLeading = leading;
                _PrevTrailing = trailing;
            }
            _PrevValueBits = valueBits;
            return true;
        }

        private void Rollback(ulong index, ulong timestamp, long delta)
        {
            _BitIndex = index;
            _PrevTimestamp = timestamp;
            _PrevDelta = delta;
        }

        private static bool InRange(long x, int bits)
        {
            long max = (1L << (bits - 1)) - 1;
            long min = -(1L << (bits - 1));
            return x >= min && x <= max;
        }

        #endregion
    }
}
