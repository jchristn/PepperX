namespace PepperX.Core.Memory
{
    using System;

    /// <summary>
    /// An immutable string payload held in process memory. A payload of up to 64 KiB is one exactly sized
    /// array; a larger payload is a chain of 64 KiB segments with an exactly sized last segment, so no part of
    /// it lands on the large object heap. Readers keep a reference for as long as they read, so a payload stays
    /// readable after its key is deleted or replaced. This type is thread-safe.
    /// </summary>
    public sealed class MemoryPayload
    {
        #region Public-Members

        /// <summary>
        /// Size of a full segment in bytes (64 KiB), below the 85,000-byte large object threshold.
        /// </summary>
        public static int SegmentBytes
        {
            get
            {
                return _SegmentBytes;
            }
        }

        /// <summary>
        /// The empty payload.
        /// </summary>
        public static MemoryPayload Empty
        {
            get
            {
                return _Empty;
            }
        }

        /// <summary>
        /// Payload length in bytes.
        /// </summary>
        public long Length
        {
            get
            {
                return _Length;
            }
        }

        /// <summary>
        /// Number of segments. Zero for the empty payload.
        /// </summary>
        public int SegmentCount
        {
            get
            {
                return _Segments.Length;
            }
        }

        #endregion

        #region Private-Members

        private static readonly int _SegmentBytes = 65536;
        private static readonly MemoryPayload _Empty = new MemoryPayload(Array.Empty<byte[]>(), 0);

        private readonly byte[][] _Segments;
        private readonly long _Length;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a payload over segments the caller hands over and never mutates again. Every segment but
        /// the last must be exactly <see cref="SegmentBytes"/> long.
        /// </summary>
        /// <param name="segments">Segments, in order.</param>
        /// <param name="length">Total length in bytes.</param>
        /// <exception cref="ArgumentNullException"><paramref name="segments"/> is null.</exception>
        /// <exception cref="ArgumentException">The segment layout does not match <paramref name="length"/>.</exception>
        public MemoryPayload(byte[][] segments, long length)
        {
            if (segments == null) throw new ArgumentNullException(nameof(segments));
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));

            long total = 0;
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i] == null) throw new ArgumentException("A segment is null.", nameof(segments));
                if (i < segments.Length - 1 && segments[i].Length != _SegmentBytes)
                    throw new ArgumentException("Every segment but the last must be " + _SegmentBytes + " bytes.", nameof(segments));
                if (segments[i].Length == 0 || segments[i].Length > _SegmentBytes)
                    throw new ArgumentException("A segment must hold between 1 and " + _SegmentBytes + " bytes.", nameof(segments));
                total += segments[i].Length;
            }

            if (total != length) throw new ArgumentException("Segment lengths do not add up to the payload length.", nameof(segments));
            _Segments = segments;
            _Length = length;
        }

        /// <summary>
        /// Create a payload holding a copy of the given bytes.
        /// </summary>
        /// <param name="data">Bytes to copy.</param>
        /// <returns>A payload.</returns>
        public static MemoryPayload FromBytes(ReadOnlySpan<byte> data)
        {
            if (data.Length == 0) return _Empty;

            int count = (data.Length + _SegmentBytes - 1) / _SegmentBytes;
            byte[][] segments = new byte[count][];
            int offset = 0;
            for (int i = 0; i < count; i++)
            {
                int size = Math.Min(_SegmentBytes, data.Length - offset);
                byte[] segment = GC.AllocateUninitializedArray<byte>(size);
                data.Slice(offset, size).CopyTo(segment);
                segments[i] = segment;
                offset += size;
            }

            return new MemoryPayload(segments, data.Length);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A read-only view of one segment.
        /// </summary>
        /// <param name="index">Segment index.</param>
        /// <returns>The segment bytes.</returns>
        public ReadOnlyMemory<byte> GetSegment(int index)
        {
            if (index < 0 || index >= _Segments.Length) throw new ArgumentOutOfRangeException(nameof(index));
            return _Segments[index];
        }

        /// <summary>
        /// Copy bytes starting at a position into a destination span.
        /// </summary>
        /// <param name="position">Zero-based payload position.</param>
        /// <param name="destination">Destination.</param>
        /// <returns>Bytes copied; zero at or past the end.</returns>
        public int Read(long position, Span<byte> destination)
        {
            if (position < 0) throw new ArgumentOutOfRangeException(nameof(position));
            if (position >= _Length || destination.Length == 0) return 0;

            int copied = 0;
            long cursor = position;
            while (copied < destination.Length && cursor < _Length)
            {
                int segmentIndex = (int)(cursor / _SegmentBytes);
                int segmentOffset = (int)(cursor % _SegmentBytes);
                byte[] segment = _Segments[segmentIndex];
                int available = segment.Length - segmentOffset;
                int take = Math.Min(available, destination.Length - copied);
                segment.AsSpan(segmentOffset, take).CopyTo(destination.Slice(copied, take));
                copied += take;
                cursor += take;
            }

            return copied;
        }

        /// <summary>
        /// Copy the whole payload into a new array. Intended for small payloads and tests.
        /// </summary>
        /// <returns>The payload bytes.</returns>
        public byte[] ToArray()
        {
            if (_Length > Int32.MaxValue) throw new InvalidOperationException("The payload is too large for one array.");
            byte[] result = GC.AllocateUninitializedArray<byte>((int)_Length);
            Read(0, result);
            return result;
        }

        #endregion
    }
}
