namespace PepperX.Core.Services
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The payload of an <see cref="ObjectReadHandle"/> as a stream that owns the handle (S02): disposing the stream
    /// disposes the handle, which closes the payload and releases its read protection (the database lease or the
    /// in-process read lock). A protocol hands this stream to a library that sends it and disposes it afterwards (S3Server
    /// does so however the send ends, including a client disconnect), so an object is sent from storage without being
    /// buffered, and the lease is held exactly as long as the body is being sent. Forward-only and not thread-safe.
    /// </summary>
    public sealed class ObjectReadStream : Stream
    {
        #region Public-Members

        /// <summary>
        /// The handle this stream owns.
        /// </summary>
        public ObjectReadHandle Handle
        {
            get
            {
                return _Handle;
            }
        }

        /// <summary>Always true.</summary>
        public override bool CanRead => true;

        /// <summary>Always false.</summary>
        public override bool CanSeek => false;

        /// <summary>Always false.</summary>
        public override bool CanWrite => false;

        /// <summary>
        /// The number of payload bytes the handle exposes (the whole object, or the requested range).
        /// </summary>
        public override long Length => _Handle.Payload.Length;

        /// <summary>Not supported.</summary>
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        #endregion

        #region Private-Members

        private readonly ObjectReadHandle _Handle;
        private int _Disposed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the stream. From here on the stream owns the handle: dispose the stream, not the handle.
        /// </summary>
        /// <param name="handle">An open read handle.</param>
        /// <exception cref="ArgumentNullException"><paramref name="handle"/> is null.</exception>
        public ObjectReadStream(ObjectReadHandle handle)
        {
            _Handle = handle ?? throw new ArgumentNullException(nameof(handle));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read from the payload.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Offset into the buffer.</param>
        /// <param name="count">Maximum bytes to read.</param>
        /// <returns>Bytes read, or zero at the end of the payload.</returns>
        public override int Read(byte[] buffer, int offset, int count)
        {
            ThrowIfDisposed();
            return _Handle.Payload.Read(buffer, offset, count);
        }

        /// <summary>
        /// Asynchronously read from the payload.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Offset into the buffer.</param>
        /// <param name="count">Maximum bytes to read.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read, or zero at the end of the payload.</returns>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            return _Handle.Payload.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <summary>
        /// Asynchronously read from the payload.
        /// </summary>
        /// <param name="buffer">Destination memory.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read, or zero at the end of the payload.</returns>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            return _Handle.Payload.ReadAsync(buffer, cancellationToken);
        }

        /// <summary>
        /// Does nothing.
        /// </summary>
        public override void Flush()
        {
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        /// <param name="offset">Ignored.</param>
        /// <param name="origin">Ignored.</param>
        /// <returns>Never returns.</returns>
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        /// <param name="value">Ignored.</param>
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Not supported.
        /// </summary>
        /// <param name="buffer">Ignored.</param>
        /// <param name="offset">Ignored.</param>
        /// <param name="count">Ignored.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Dispose the handle: close the payload and release the read protection. Safe to call more than once.
        /// </summary>
        /// <returns>Value task.</returns>
        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) == 1) return;
            await _Handle.DisposeAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Dispose the handle synchronously. S3Server disposes a response stream with <see cref="Stream.Dispose()"/>, and
        /// the release must have happened when that call returns (a pending delete waits for it), so this waits for the
        /// asynchronous release. Safe to call more than once.
        /// </summary>
        /// <param name="disposing">Whether managed resources should be disposed.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _Disposed, 1) == 0)
            {
                _Handle.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }

            base.Dispose(disposing);
        }

        #endregion

        #region Private-Methods

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _Disposed) == 1) throw new ObjectDisposedException(nameof(ObjectReadStream));
        }

        #endregion
    }
}
