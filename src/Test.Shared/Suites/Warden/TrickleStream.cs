namespace Test.Shared.Suites.Warden
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A read-only stream over fixed bytes that returns at most <see cref="Chunk"/> bytes per read, so a reader sees
    /// every split a network can make.
    /// </summary>
    public sealed class TrickleStream : Stream
    {
        /// <summary>
        /// The most bytes one read returns.
        /// </summary>
        public int Chunk { get; }

        /// <inheritdoc />
        public override bool CanRead
        {
            get
            {
                return true;
            }
        }

        /// <inheritdoc />
        public override bool CanSeek
        {
            get
            {
                return false;
            }
        }

        /// <inheritdoc />
        public override bool CanWrite
        {
            get
            {
                return false;
            }
        }

        /// <inheritdoc />
        public override long Length
        {
            get
            {
                return _Data.Length;
            }
        }

        /// <inheritdoc />
        public override long Position
        {
            get
            {
                return _Position;
            }
            set
            {
                throw new NotSupportedException();
            }
        }

        private readonly byte[] _Data;
        private int _Position = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="data">The bytes to return.</param>
        /// <param name="chunk">The most bytes one read returns. Minimum 1.</param>
        public TrickleStream(byte[] data, int chunk)
        {
            _Data = data ?? throw new ArgumentNullException(nameof(data));
            Chunk = Math.Max(1, chunk);
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(Math.Min(count, Chunk), _Data.Length - _Position);
            if (n <= 0) return 0;
            Buffer.BlockCopy(_Data, _Position, buffer, offset, n);
            _Position += n;
            return n;
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = Math.Min(Math.Min(buffer.Length, Chunk), _Data.Length - _Position);
            if (n <= 0) return new ValueTask<int>(0);
            _Data.AsSpan(_Position, n).CopyTo(buffer.Span);
            _Position += n;
            return new ValueTask<int>(n);
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }
}
