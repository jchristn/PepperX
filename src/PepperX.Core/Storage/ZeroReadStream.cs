namespace PepperX.Core.Storage
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A read-only, forward-only stream of a given number of zero bytes: a hole in a piece list. Not thread safe.
    /// </summary>
    public sealed class ZeroReadStream : Stream
    {
        #region Public-Members

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => _Length;

        /// <inheritdoc />
        public override long Position
        {
            get
            {
                return _Position;
            }
            set
            {
                throw new NotSupportedException("ZeroReadStream is forward-only.");
            }
        }

        #endregion

        #region Private-Members

        private readonly long _Length;
        private long _Position = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a stream of zeros.
        /// </summary>
        /// <param name="length">Number of zero bytes, zero or greater.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is negative.</exception>
        public ZeroReadStream(long length)
        {
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            _Length = length;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            int n = (int)Math.Min(buffer.Length, _Length - _Position);
            if (n <= 0) return 0;
            buffer.Slice(0, n).Clear();
            _Position += n;
            return n;
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            return Read(buffer.AsSpan(offset, count));
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return new ValueTask<int>(Read(buffer.Span));
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException("ZeroReadStream is forward-only.");
        }

        /// <inheritdoc />
        public override void SetLength(long value)
        {
            throw new NotSupportedException("ZeroReadStream is read-only.");
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException("ZeroReadStream is read-only.");
        }

        #endregion
    }
}
