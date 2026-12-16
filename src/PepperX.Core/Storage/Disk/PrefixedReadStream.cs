namespace PepperX.Core.Storage.Disk
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Bytes already read from a stream, followed by the rest of it. Read-only and forward-only; disposing it leaves the
    /// source open. Not thread-safe: one consumer reads it.
    /// </summary>
    internal sealed class PrefixedReadStream : Stream
    {
        #region Public-Members

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => throw new NotSupportedException();

        /// <inheritdoc />
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        #endregion

        #region Private-Members

        private readonly byte[] _Prefix;
        private readonly int _Count;
        private readonly Stream _Rest;
        private int _Offset = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="prefix">Buffer holding the bytes already read.</param>
        /// <param name="count">Bytes of the buffer to use.</param>
        /// <param name="rest">The stream they came from.</param>
        internal PrefixedReadStream(byte[] prefix, int count, Stream rest)
        {
            _Prefix = prefix ?? throw new ArgumentNullException(nameof(prefix));
            _Count = count;
            _Rest = rest ?? throw new ArgumentNullException(nameof(rest));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        /// <inheritdoc />
        public override int Read(Span<byte> buffer)
        {
            int taken = Take(buffer);
            return taken > 0 || buffer.Length == 0 ? taken : _Rest.Read(buffer);
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int taken = Take(buffer.Span);
            return taken > 0 || buffer.Length == 0 ? new ValueTask<int>(taken) : _Rest.ReadAsync(buffer, cancellationToken);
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

        #endregion

        #region Private-Methods

        private int Take(Span<byte> buffer)
        {
            int count = Math.Min(buffer.Length, _Count - _Offset);
            if (count <= 0) return 0;
            _Prefix.AsSpan(_Offset, count).CopyTo(buffer);
            _Offset += count;
            return count;
        }

        #endregion
    }
}
