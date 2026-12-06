namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Builds a <see cref="MemoryPayload"/> from a stream of writes without ever allocating more than one
    /// segment (64 KiB) at a time, so a large write never touches the large object heap. A reader can fill the
    /// builder in place with <see cref="GetWriteBuffer"/> and <see cref="Advance"/>, which avoids a copy.
    /// This type is not thread-safe.
    /// </summary>
    public sealed class MemoryPayloadBuilder
    {
        #region Public-Members

        /// <summary>
        /// Bytes written so far.
        /// </summary>
        public long Length
        {
            get
            {
                return _Length;
            }
        }

        /// <summary>
        /// Segments the payload will have once built, given the bytes written so far.
        /// </summary>
        public int SegmentCount
        {
            get
            {
                return _Length == 0 ? 0 : (int)((_Length + MemoryPayload.SegmentBytes - 1) / MemoryPayload.SegmentBytes);
            }
        }

        #endregion

        #region Private-Members

        private readonly List<byte[]> _Segments = new List<byte[]>();
        private byte[]? _Current = null;
        private int _CurrentUsed = 0;
        private long _Length = 0;
        private bool _Built = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty builder.
        /// </summary>
        public MemoryPayloadBuilder()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Free space at the end of the current segment, allocating a new segment when the current one is full.
        /// </summary>
        /// <returns>A writable buffer of 1 to 64 KiB.</returns>
        public Memory<byte> GetWriteBuffer()
        {
            if (_Built) throw new InvalidOperationException("The payload was already built.");
            if (_Current == null || _CurrentUsed == _Current.Length)
            {
                if (_Current != null) _Segments.Add(_Current);
                _Current = new byte[MemoryPayload.SegmentBytes];
                _CurrentUsed = 0;
            }

            return _Current.AsMemory(_CurrentUsed);
        }

        /// <summary>
        /// Record that bytes were written into the buffer returned by <see cref="GetWriteBuffer"/>.
        /// </summary>
        /// <param name="count">Bytes written.</param>
        public void Advance(int count)
        {
            if (_Current == null) throw new InvalidOperationException("No write buffer is outstanding.");
            if (count < 0 || count > _Current.Length - _CurrentUsed) throw new ArgumentOutOfRangeException(nameof(count));
            _CurrentUsed += count;
            _Length += count;
        }

        /// <summary>
        /// Append a copy of the given bytes.
        /// </summary>
        /// <param name="data">Bytes to append.</param>
        public void Append(ReadOnlySpan<byte> data)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                Memory<byte> buffer = GetWriteBuffer();
                int take = Math.Min(buffer.Length, data.Length - offset);
                data.Slice(offset, take).CopyTo(buffer.Span);
                Advance(take);
                offset += take;
            }
        }

        /// <summary>
        /// Build the immutable payload. The last segment is trimmed to its exact size. The builder cannot be
        /// used afterwards.
        /// </summary>
        /// <returns>The payload.</returns>
        public MemoryPayload Build()
        {
            if (_Built) throw new InvalidOperationException("The payload was already built.");
            _Built = true;
            if (_Length == 0) return MemoryPayload.Empty;

            List<byte[]> segments = new List<byte[]>(_Segments);
            if (_Current != null && _CurrentUsed > 0)
            {
                if (_CurrentUsed == _Current.Length)
                {
                    segments.Add(_Current);
                }
                else
                {
                    byte[] last = new byte[_CurrentUsed];
                    Buffer.BlockCopy(_Current, 0, last, 0, _CurrentUsed);
                    segments.Add(last);
                }
            }

            _Current = null;
            _Segments.Clear();
            return new MemoryPayload(segments.ToArray(), _Length);
        }

        #endregion
    }
}
