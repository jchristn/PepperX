namespace PepperX.Core.DataTypes.Probabilistic
{
    using System;
    using System.Buffers.Binary;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// One region of a sketch's byte image (a Bloom link's bits, a Cuckoo sub-filter's buckets, a count-min table,
    /// Top-K buckets, t-digest nodes), held in 64 KiB segments so no region lands on the large object heap, with
    /// little-endian accessors matching the C structures RedisBloom dumps. Every write reports its image offset to
    /// the owning sketch's <see cref="SketchPageTracker"/>, so Durable mode knows which pages changed.
    /// <para>A region of a sketch loaded in part (<see cref="SketchPageTracker.Partial"/>) supports <see cref="GetByte"/> and
    /// <see cref="SetByte"/> only, which is what a Bloom filter uses.</para>
    /// <para>Aligned multi-byte accessors (offset a multiple of the value size) never straddle a segment.</para>
    /// </summary>
    public sealed class SketchBytes
    {
        #region Public-Members

        /// <summary>
        /// Segment size in bytes (65,536).
        /// </summary>
        public static int SegmentSizeBytes => 1 << SegmentShift;

        /// <summary>
        /// Length in bytes.
        /// </summary>
        public long Length { get; }

        /// <summary>
        /// Offset of this region in the sketch image (set by the owning sketch when its layout changes).
        /// </summary>
        public long BaseOffset { get; internal set; } = 0;

        #endregion

        #region Private-Members

        private const int SegmentShift = 16;
        private const int SegmentMask = (1 << SegmentShift) - 1;
        private readonly byte[][] _Segments;
        private readonly SketchPageTracker _Tracker;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a zeroed region.
        /// </summary>
        /// <param name="length">Length in bytes.</param>
        /// <param name="tracker">The owning sketch's page tracker.</param>
        public SketchBytes(long length, SketchPageTracker tracker)
        {
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            _Tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
            Length = length;
            long count = (length + SegmentMask) >> SegmentShift;
            if (count > Int32.MaxValue) throw new ArgumentOutOfRangeException(nameof(length));
            if (tracker.Partial != null)
            {
                // The sketch was loaded in part: its bytes are the tracker's pages.
                _Segments = Array.Empty<byte[]>();
                return;
            }
            CommandBudget.HoldValue(length);
            _Segments = new byte[count][];
            for (long i = 0; i < count; i++)
            {
                long remaining = length - (i << SegmentShift);
                _Segments[i] = new byte[remaining >= (1 << SegmentShift) ? (1 << SegmentShift) : (int)remaining];
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a byte.
        /// </summary>
        /// <param name="offset">Offset in the region.</param>
        /// <returns>Value.</returns>
        public byte GetByte(long offset)
        {
            if (_Tracker.Partial != null) return _Tracker.PartialPage(BaseOffset + offset)[(BaseOffset + offset) % _Tracker.PageSizeBytes];
            return _Segments[offset >> SegmentShift][offset & SegmentMask];
        }

        /// <summary>
        /// Write a byte.
        /// </summary>
        /// <param name="offset">Offset in the region.</param>
        /// <param name="value">Value.</param>
        public void SetByte(long offset, byte value)
        {
            if (_Tracker.Partial != null) _Tracker.PartialPage(BaseOffset + offset)[(BaseOffset + offset) % _Tracker.PageSizeBytes] = value;
            else _Segments[offset >> SegmentShift][offset & SegmentMask] = value;
            _Tracker.Mark(BaseOffset + offset);
        }

        /// <summary>
        /// Read a little-endian 16-bit value at an even offset.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <returns>Value.</returns>
        public ushort GetUInt16(long offset)
        {
            return BinaryPrimitives.ReadUInt16LittleEndian(_Segments[offset >> SegmentShift].AsSpan((int)(offset & SegmentMask), 2));
        }

        /// <summary>
        /// Write a little-endian 16-bit value at an even offset.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <param name="value">Value.</param>
        public void SetUInt16(long offset, ushort value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(_Segments[offset >> SegmentShift].AsSpan((int)(offset & SegmentMask), 2), value);
            _Tracker.Mark(BaseOffset + offset);
        }

        /// <summary>
        /// Read a little-endian 32-bit value at an offset that is a multiple of 4.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <returns>Value.</returns>
        public uint GetUInt32(long offset)
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(_Segments[offset >> SegmentShift].AsSpan((int)(offset & SegmentMask), 4));
        }

        /// <summary>
        /// Write a little-endian 32-bit value at an offset that is a multiple of 4.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <param name="value">Value.</param>
        public void SetUInt32(long offset, uint value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(_Segments[offset >> SegmentShift].AsSpan((int)(offset & SegmentMask), 4), value);
            _Tracker.Mark(BaseOffset + offset);
        }

        /// <summary>
        /// Read a little-endian 64-bit value at an offset that is a multiple of 8.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <returns>Value.</returns>
        public ulong GetUInt64(long offset)
        {
            return BinaryPrimitives.ReadUInt64LittleEndian(_Segments[offset >> SegmentShift].AsSpan((int)(offset & SegmentMask), 8));
        }

        /// <summary>
        /// Write a little-endian 64-bit value at an offset that is a multiple of 8.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <param name="value">Value.</param>
        public void SetUInt64(long offset, ulong value)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(_Segments[offset >> SegmentShift].AsSpan((int)(offset & SegmentMask), 8), value);
            _Tracker.Mark(BaseOffset + offset);
        }

        /// <summary>
        /// Read a little-endian IEEE double at an offset that is a multiple of 8.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <returns>Value.</returns>
        public double GetDouble(long offset)
        {
            return BitConverter.Int64BitsToDouble((long)GetUInt64(offset));
        }

        /// <summary>
        /// Write a little-endian IEEE double at an offset that is a multiple of 8.
        /// </summary>
        /// <param name="offset">Offset.</param>
        /// <param name="value">Value.</param>
        public void SetDouble(long offset, double value)
        {
            SetUInt64(offset, (ulong)BitConverter.DoubleToInt64Bits(value));
        }

        /// <summary>
        /// Copy bytes out of the region.
        /// </summary>
        /// <param name="offset">Start offset in the region.</param>
        /// <param name="destination">Destination; its length is the byte count.</param>
        public void CopyTo(long offset, Span<byte> destination)
        {
            if (offset < 0 || offset + destination.Length > Length) throw new ArgumentOutOfRangeException(nameof(offset));
            int done = 0;
            while (done < destination.Length)
            {
                long at = offset + done;
                byte[] seg = _Segments[at >> SegmentShift];
                int within = (int)(at & SegmentMask);
                int n = Math.Min(seg.Length - within, destination.Length - done);
                seg.AsSpan(within, n).CopyTo(destination.Slice(done, n));
                done += n;
            }
        }

        /// <summary>
        /// Copy bytes into the region, recording the written pages.
        /// </summary>
        /// <param name="offset">Start offset in the region.</param>
        /// <param name="source">Source bytes.</param>
        public void CopyFrom(long offset, ReadOnlySpan<byte> source)
        {
            if (offset < 0 || offset + source.Length > Length) throw new ArgumentOutOfRangeException(nameof(offset));
            int done = 0;
            while (done < source.Length)
            {
                long at = offset + done;
                byte[] seg = _Segments[at >> SegmentShift];
                int within = (int)(at & SegmentMask);
                int n = Math.Min(seg.Length - within, source.Length - done);
                source.Slice(done, n).CopyTo(seg.AsSpan(within, n));
                done += n;
            }
            _Tracker.MarkRange(BaseOffset + offset, source.Length);
        }

        /// <summary>
        /// Fill the region from an image source without recording pages (used when loading).
        /// </summary>
        /// <param name="source">Image source.</param>
        public void Load(SketchImageSource source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (_Tracker.Partial != null) return;
            for (int i = 0; i < _Segments.Length; i++)
            {
                source.CopyTo(BaseOffset + ((long)i << SegmentShift), _Segments[i]);
            }
        }

        /// <summary>
        /// Zero the whole region, recording every page it covers.
        /// </summary>
        public void Clear()
        {
            foreach (byte[] seg in _Segments) Array.Clear(seg);
            _Tracker.MarkRange(BaseOffset, Length);
        }

        /// <summary>
        /// Whether every byte is zero.
        /// </summary>
        /// <returns>True when all zero.</returns>
        public bool IsZero()
        {
            foreach (byte[] seg in _Segments)
            {
                if (seg.AsSpan().IndexOfAnyExcept((byte)0) >= 0) return false;
            }
            return true;
        }

        #endregion
    }
}
