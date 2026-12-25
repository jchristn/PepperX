namespace PepperX.Sdk
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// A seekable, read-only stream over a node filesystem file that reads by range, one chunk at a time. The length is
    /// the file's size when the stream was opened; a read stops early when the server reports the end of the file.
    /// </summary>
    internal sealed class FileRangeStream : Stream
    {
        #region Public-Members

        /// <summary>
        /// True: the stream can be read.
        /// </summary>
        public override bool CanRead
        {
            get
            {
                return !_Disposed;
            }
        }

        /// <summary>
        /// True: the stream can seek.
        /// </summary>
        public override bool CanSeek
        {
            get
            {
                return !_Disposed;
            }
        }

        /// <summary>
        /// False: the stream is read-only.
        /// </summary>
        public override bool CanWrite
        {
            get
            {
                return false;
            }
        }

        /// <summary>
        /// The file's size in bytes when the stream was opened.
        /// </summary>
        public override long Length
        {
            get
            {
                ThrowIfDisposed();
                return _Length;
            }
        }

        /// <summary>
        /// The position of the next read.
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
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(value), "The position must be zero or greater.");
                _Position = value;
            }
        }

        #endregion

        #region Private-Members

        internal const int DefaultChunkBytes = 1048576;

        private readonly Func<long, int, CancellationToken, Task<FileReadResult?>> _Read;
        private readonly long _ObjectId;
        private readonly long _Length;
        private readonly int _ChunkBytes;
        private byte[] _Buffer = Array.Empty<byte>();
        private long _BufferOffset = 0;
        private long _Position = 0;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the stream.
        /// </summary>
        /// <param name="read">Reads up to a count of bytes at an offset; null when the object is gone.</param>
        /// <param name="objectId">The object read, for error messages.</param>
        /// <param name="length">The file's size in bytes.</param>
        /// <param name="chunkBytes">Bytes asked for per request.</param>
        internal FileRangeStream(Func<long, int, CancellationToken, Task<FileReadResult?>> read, long objectId, long length, int chunkBytes = DefaultChunkBytes)
        {
            _Read = read ?? throw new ArgumentNullException(nameof(read));
            _ObjectId = objectId;
            _Length = Math.Max(0, length);
            _ChunkBytes = chunkBytes > 0 ? chunkBytes : DefaultChunkBytes;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read bytes at the current position.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <param name="offset">Offset in the destination.</param>
        /// <param name="count">Most bytes to read.</param>
        /// <returns>The number of bytes read; 0 at the end.</returns>
        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Read bytes at the current position.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <param name="offset">Offset in the destination.</param>
        /// <param name="count">Most bytes to read.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The number of bytes read; 0 at the end.</returns>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(new Memory<byte>(buffer, offset, count), cancellationToken).AsTask();
        }

        /// <summary>
        /// Read bytes at the current position.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>The number of bytes read; 0 at the end.</returns>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (buffer.Length == 0 || _Position >= _Length) return 0;

            if (_Position < _BufferOffset || _Position >= _BufferOffset + _Buffer.Length)
            {
                int wanted = (int)Math.Min(Math.Max(buffer.Length, _ChunkBytes), _Length - _Position);
                FileReadResult? result = await _Read(_Position, wanted, cancellationToken).ConfigureAwait(false);
                if (result == null) throw new StaleObjectException(404, "Object " + _ObjectId + " no longer exists. Resolve the path again.");
                _Buffer = result.Data;
                _BufferOffset = _Position;
                if (_Buffer.Length == 0) return 0;
            }

            int start = (int)(_Position - _BufferOffset);
            int available = (int)Math.Min(_Buffer.Length - start, _Length - _Position);
            int copied = Math.Min(available, buffer.Length);
            new ReadOnlySpan<byte>(_Buffer, start, copied).CopyTo(buffer.Span);
            _Position += copied;
            return copied;
        }

        /// <summary>
        /// Move the position.
        /// </summary>
        /// <param name="offset">Offset from <paramref name="origin"/>.</param>
        /// <param name="origin">Where the offset counts from.</param>
        /// <returns>The new position.</returns>
        public override long Seek(long offset, SeekOrigin origin)
        {
            ThrowIfDisposed();
            long target;
            switch (origin)
            {
                case SeekOrigin.Begin: target = offset; break;
                case SeekOrigin.Current: target = _Position + offset; break;
                case SeekOrigin.End: target = _Length + offset; break;
                default: throw new ArgumentOutOfRangeException(nameof(origin));
            }
            if (target < 0) throw new IOException("Cannot seek before the start of the file.");
            _Position = target;
            return _Position;
        }

        /// <summary>
        /// Nothing to flush: the stream is read-only.
        /// </summary>
        public override void Flush()
        {
        }

        /// <summary>
        /// Not supported: the stream is read-only.
        /// </summary>
        /// <param name="value">Length.</param>
        public override void SetLength(long value)
        {
            throw new NotSupportedException("The stream is read-only.");
        }

        /// <summary>
        /// Not supported: the stream is read-only.
        /// </summary>
        /// <param name="buffer">Source.</param>
        /// <param name="offset">Offset in the source.</param>
        /// <param name="count">Bytes.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException("The stream is read-only; write with WriteFileAsync.");
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Release the buffer.
        /// </summary>
        /// <param name="disposing">True from <see cref="Stream.Dispose()"/>.</param>
        protected override void Dispose(bool disposing)
        {
            _Disposed = true;
            _Buffer = Array.Empty<byte>();
            base.Dispose(disposing);
        }

        #endregion

        #region Private-Methods

        private void ThrowIfDisposed()
        {
            if (_Disposed) throw new ObjectDisposedException(nameof(FileRangeStream));
        }

        #endregion
    }
}
