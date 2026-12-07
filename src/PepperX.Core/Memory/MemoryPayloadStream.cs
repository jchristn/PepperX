namespace PepperX.Core.Memory
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A read-only, seekable stream over a window of a <see cref="MemoryPayload"/>. Positions are relative to
    /// the start of the window. The payload is immutable, so any number of streams may read it at once and a
    /// stream keeps working after the key that held the payload is deleted. Reads complete synchronously.
    /// This type is not thread-safe; use one instance per reader.
    /// </summary>
    public sealed class MemoryPayloadStream : Stream
    {
        #region Public-Members

        /// <summary>
        /// True until disposed.
        /// </summary>
        public override bool CanRead => !_Disposed;

        /// <summary>
        /// True until disposed.
        /// </summary>
        public override bool CanSeek => !_Disposed;

        /// <summary>
        /// Always false.
        /// </summary>
        public override bool CanWrite => false;

        /// <summary>
        /// Length of the window in bytes.
        /// </summary>
        public override long Length
        {
            get
            {
                ThrowIfDisposed();
                return _WindowLength;
            }
        }

        /// <summary>
        /// Position within the window. May be set past the end, where reads return zero.
        /// </summary>
        public override long Position
        {
            get
            {
                ThrowIfDisposed();
                return _Position;
            }
            set
            {
                ThrowIfDisposed();
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
                _Position = value;
            }
        }

        /// <summary>
        /// The payload this stream reads.
        /// </summary>
        public MemoryPayload Payload
        {
            get
            {
                return _Payload;
            }
        }

        #endregion

        #region Private-Members

        private readonly MemoryPayload _Payload;
        private readonly long _WindowStart;
        private readonly long _WindowLength;
        private long _Position = 0;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a stream over a whole payload.
        /// </summary>
        /// <param name="payload">Payload.</param>
        public MemoryPayloadStream(MemoryPayload payload)
            : this(payload, 0, payload == null ? 0 : payload.Length)
        {
        }

        /// <summary>
        /// Instantiate a stream over a window of a payload. The window is clamped to the payload.
        /// </summary>
        /// <param name="payload">Payload.</param>
        /// <param name="offset">Zero-based start of the window; may equal the payload length.</param>
        /// <param name="count">Window length; clamped to the bytes remaining after <paramref name="offset"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="payload"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is negative or past the end, or <paramref name="count"/> is negative.</exception>
        public MemoryPayloadStream(MemoryPayload payload, long offset, long count)
        {
            _Payload = payload ?? throw new ArgumentNullException(nameof(payload));
            if (offset < 0 || offset > payload.Length) throw new ArgumentOutOfRangeException(nameof(offset), "Offset is beyond the end of the payload.");
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            _WindowStart = offset;
            _WindowLength = Math.Min(count, payload.Length - offset);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read into a span.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <returns>Bytes read; zero at the end of the window.</returns>
        public override int Read(Span<byte> buffer)
        {
            ThrowIfDisposed();
            long remaining = _WindowLength - _Position;
            if (remaining <= 0 || buffer.Length == 0) return 0;
            int want = (int)Math.Min(buffer.Length, remaining);
            int read = _Payload.Read(_WindowStart + _Position, buffer.Slice(0, want));
            _Position += read;
            return read;
        }

        /// <summary>
        /// Read into an array.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <param name="offset">Offset into the destination.</param>
        /// <param name="count">Maximum bytes to read.</param>
        /// <returns>Bytes read; zero at the end of the window.</returns>
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || offset + count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
            return Read(buffer.AsSpan(offset, count));
        }

        /// <summary>
        /// Read one byte.
        /// </summary>
        /// <returns>The byte, or -1 at the end of the window.</returns>
        public override int ReadByte()
        {
            Span<byte> one = stackalloc byte[1];
            return Read(one) == 1 ? one[0] : -1;
        }

        /// <summary>
        /// Read into memory. Completes synchronously.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read; zero at the end of the window.</returns>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested) return ValueTask.FromCanceled<int>(cancellationToken);
            return new ValueTask<int>(Read(buffer.Span));
        }

        /// <summary>
        /// Read into an array. Completes synchronously.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <param name="offset">Offset into the destination.</param>
        /// <param name="count">Maximum bytes to read.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read.</returns>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<int>(cancellationToken);
            return Task.FromResult(Read(buffer, offset, count));
        }

        /// <summary>
        /// Copy the rest of the window to a destination, segment by segment, without an intermediate buffer.
        /// </summary>
        /// <param name="destination">Destination stream.</param>
        /// <param name="bufferSize">Ignored; segments are written directly.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Task.</returns>
        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            ThrowIfDisposed();

            while (_Position < _WindowLength)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long absolute = _WindowStart + _Position;
                int segmentIndex = (int)(absolute / MemoryPayload.SegmentBytes);
                int segmentOffset = (int)(absolute % MemoryPayload.SegmentBytes);
                ReadOnlyMemory<byte> segment = _Payload.GetSegment(segmentIndex);
                int take = (int)Math.Min(segment.Length - segmentOffset, _WindowLength - _Position);
                await destination.WriteAsync(segment.Slice(segmentOffset, take), cancellationToken).ConfigureAwait(false);
                _Position += take;
            }
        }

        /// <summary>
        /// Copy the rest of the window to a destination.
        /// </summary>
        /// <param name="destination">Destination stream.</param>
        /// <param name="bufferSize">Ignored; segments are written directly.</param>
        public override void CopyTo(Stream destination, int bufferSize)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            ThrowIfDisposed();

            while (_Position < _WindowLength)
            {
                long absolute = _WindowStart + _Position;
                int segmentIndex = (int)(absolute / MemoryPayload.SegmentBytes);
                int segmentOffset = (int)(absolute % MemoryPayload.SegmentBytes);
                ReadOnlyMemory<byte> segment = _Payload.GetSegment(segmentIndex);
                int take = (int)Math.Min(segment.Length - segmentOffset, _WindowLength - _Position);
                destination.Write(segment.Span.Slice(segmentOffset, take));
                _Position += take;
            }
        }

        /// <summary>
        /// Move the position.
        /// </summary>
        /// <param name="offset">Offset relative to <paramref name="origin"/>.</param>
        /// <param name="origin">Origin.</param>
        /// <returns>The new position.</returns>
        /// <exception cref="IOException">The resulting position would be negative.</exception>
        public override long Seek(long offset, SeekOrigin origin)
        {
            ThrowIfDisposed();
            long target;
            switch (origin)
            {
                case SeekOrigin.Begin:
                    target = offset;
                    break;
                case SeekOrigin.Current:
                    target = _Position + offset;
                    break;
                case SeekOrigin.End:
                    target = _WindowLength + offset;
                    break;
                default:
                    throw new ArgumentException("Unknown seek origin.", nameof(origin));
            }

            if (target < 0) throw new IOException("An attempt was made to move the position before the beginning of the stream.");
            _Position = target;
            return _Position;
        }

        /// <summary>
        /// Nothing to flush.
        /// </summary>
        public override void Flush()
        {
        }

        /// <summary>
        /// Not supported: the stream is read-only.
        /// </summary>
        /// <param name="value">Ignored.</param>
        public override void SetLength(long value)
        {
            throw new NotSupportedException("A memory payload stream is read-only.");
        }

        /// <summary>
        /// Not supported: the stream is read-only.
        /// </summary>
        /// <param name="buffer">Ignored.</param>
        /// <param name="offset">Ignored.</param>
        /// <param name="count">Ignored.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException("A memory payload stream is read-only.");
        }

        /// <summary>
        /// Not supported: the stream is read-only.
        /// </summary>
        /// <param name="buffer">Ignored.</param>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            throw new NotSupportedException("A memory payload stream is read-only.");
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Mark the stream disposed. Disposing more than once has no further effect.
        /// </summary>
        /// <param name="disposing">Whether managed resources are being disposed.</param>
        protected override void Dispose(bool disposing)
        {
            _Disposed = true;
            base.Dispose(disposing);
        }

        #endregion

        #region Private-Methods

        private void ThrowIfDisposed()
        {
            if (_Disposed) throw new ObjectDisposedException(nameof(MemoryPayloadStream));
        }

        #endregion
    }
}
