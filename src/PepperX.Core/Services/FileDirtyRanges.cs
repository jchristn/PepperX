namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;

    /// <summary>
    /// The dirty byte ranges of one object in a write-back buffer (archive/FILE_PROTOCOLS_PLAN.md FP2.2): non-overlapping, sorted by
    /// offset. A later write replaces what it overlaps. The bytes are never changed in place (a write trims or splits the
    /// ranges it covers by slicing), so a slice handed to a reader or a flush stays valid. Not thread safe: the owner
    /// serializes access. Only <see cref="End"/> may be read at any time, because the size of a file is asked for while it is flushed.
    /// </summary>
    internal sealed class FileDirtyRanges
    {
        #region Internal-Members

        /// <summary>
        /// Dirty bytes held.
        /// </summary>
        internal long Bytes { get; private set; } = 0;

        /// <summary>
        /// Offset just past the last dirty byte, or 0. It changes once for each change of the ranges, when that is complete, and may be
        /// read without serializing.
        /// </summary>
        internal long End
        {
            get
            {
                return Volatile.Read(ref _End);
            }
        }

        /// <summary>
        /// Number of ranges.
        /// </summary>
        internal int Count
        {
            get
            {
                return _Offsets.Count;
            }
        }

        #endregion

        #region Private-Members

        private readonly List<long> _Offsets = new List<long>();
        private readonly List<ReadOnlyMemory<byte>> _Data = new List<ReadOnlyMemory<byte>>();
        private long _End = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// An empty set.
        /// </summary>
        internal FileDirtyRanges()
        {
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Put bytes at an offset, replacing whatever dirty bytes they overlap.
        /// </summary>
        /// <param name="offset">Offset of the first byte.</param>
        /// <param name="data">The bytes; the caller does not change them afterwards.</param>
        /// <returns>The change in <see cref="Bytes"/>.</returns>
        internal long Put(long offset, ReadOnlyMemory<byte> data)
        {
            if (data.Length == 0) return 0;
            long before = Bytes;
            Remove(offset, offset + data.Length);
            int at = LowerBound(offset);
            _Offsets.Insert(at, offset);
            _Data.Insert(at, data);
            Bytes += data.Length;
            PublishEnd();
            return Bytes - before;
        }

        /// <summary>
        /// Drop dirty bytes at and past a size (a truncate).
        /// </summary>
        /// <param name="size">The new size.</param>
        /// <returns>The change in <see cref="Bytes"/>.</returns>
        internal long TruncateTo(long size)
        {
            long before = Bytes;
            Remove(size, Int64.MaxValue);
            PublishEnd();
            return Bytes - before;
        }

        /// <summary>
        /// Drop dirty bytes in a range (a hole punched over them).
        /// </summary>
        /// <param name="start">First byte.</param>
        /// <param name="end">Byte just past the range.</param>
        /// <returns>The change in <see cref="Bytes"/>.</returns>
        internal long Clear(long start, long end)
        {
            long before = Bytes;
            Remove(start, end);
            PublishEnd();
            return Bytes - before;
        }

        /// <summary>
        /// The ranges as spans: each run of adjacent ranges is one span.
        /// </summary>
        /// <returns>Spans in offset order.</returns>
        internal List<RangeSpan> ToSpans()
        {
            List<RangeSpan> spans = new List<RangeSpan>();
            RangeSpan? open = null;
            for (int i = 0; i < _Offsets.Count; i++)
            {
                if (open == null || open.End != _Offsets[i])
                {
                    open = new RangeSpan(_Offsets[i]);
                    spans.Add(open);
                }
                open.Add(_Data[i]);
            }
            return spans;
        }

        /// <summary>
        /// Copy the dirty bytes that fall in a window into a buffer that holds the window.
        /// </summary>
        /// <param name="windowStart">Object offset of the buffer's first byte.</param>
        /// <param name="target">Buffer.</param>
        internal void OverlayOnto(long windowStart, byte[] target)
        {
            long windowEnd = windowStart + target.Length;
            for (int i = 0; i < _Offsets.Count; i++)
            {
                long start = _Offsets[i];
                long end = start + _Data[i].Length;
                if (end <= windowStart) continue;
                if (start >= windowEnd) break;
                long from = Math.Max(start, windowStart);
                long to = Math.Min(end, windowEnd);
                _Data[i].Span.Slice((int)(from - start), (int)(to - from)).CopyTo(target.AsSpan((int)(from - windowStart)));
            }
        }

        /// <summary>
        /// The first offset at or after <paramref name="from"/> that is dirty, or -1.
        /// </summary>
        /// <param name="from">Offset.</param>
        /// <returns>Offset, or -1.</returns>
        internal long NextDirty(long from)
        {
            for (int i = 0; i < _Offsets.Count; i++)
            {
                long end = _Offsets[i] + _Data[i].Length;
                if (end <= from) continue;
                return Math.Max(from, _Offsets[i]);
            }
            return -1;
        }

        /// <summary>
        /// Whether an offset is dirty.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <returns>True when dirty.</returns>
        internal bool IsDirty(long offset)
        {
            for (int i = 0; i < _Offsets.Count; i++)
            {
                if (_Offsets[i] > offset) return false;
                if (offset < _Offsets[i] + _Data[i].Length) return true;
            }
            return false;
        }

        /// <summary>
        /// Drop every range.
        /// </summary>
        internal void Reset()
        {
            _Offsets.Clear();
            _Data.Clear();
            Bytes = 0;
            PublishEnd();
        }

        #endregion

        #region Private-Methods

        private void PublishEnd()
        {
            int n = _Offsets.Count;
            Volatile.Write(ref _End, n == 0 ? 0 : _Offsets[n - 1] + _Data[n - 1].Length);
        }

        // Remove [start, end), trimming or splitting the ranges across its edges.
        private void Remove(long start, long end)
        {
            if (end <= start) return;
            int i = LowerBound(start);
            if (i > 0 && _Offsets[i - 1] + _Data[i - 1].Length > start) i--;
            while (i < _Offsets.Count && _Offsets[i] < end)
            {
                long rangeStart = _Offsets[i];
                ReadOnlyMemory<byte> data = _Data[i];
                long rangeEnd = rangeStart + data.Length;
                _Offsets.RemoveAt(i);
                _Data.RemoveAt(i);
                Bytes -= data.Length;
                if (rangeStart < start)
                {
                    ReadOnlyMemory<byte> head = data.Slice(0, (int)(start - rangeStart));
                    _Offsets.Insert(i, rangeStart);
                    _Data.Insert(i, head);
                    Bytes += head.Length;
                    i++;
                }
                if (rangeEnd > end)
                {
                    ReadOnlyMemory<byte> tail = data.Slice((int)(end - rangeStart));
                    _Offsets.Insert(i, end);
                    _Data.Insert(i, tail);
                    Bytes += tail.Length;
                    i++;
                }
            }
        }

        // The index of the first range whose offset is at or after the given one.
        private int LowerBound(long offset)
        {
            int lo = 0;
            int hi = _Offsets.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (_Offsets[mid] < offset) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }

        #endregion
    }
}
