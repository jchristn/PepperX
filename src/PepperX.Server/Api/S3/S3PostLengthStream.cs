namespace PepperX.Server.Api.S3
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.S3;

    /// <summary>
    /// A read-only stream over a POST upload's file part (S20) that enforces the policy's <c>content-length-range</c> as
    /// the file is read: past the largest size it throws <c>400 EntityTooLarge</c> at once, and at the end of a file under
    /// the smallest size <c>400 EntityTooSmall</c> on the read that would return 0, so the write never commits. Not
    /// thread-safe.
    /// </summary>
    internal sealed class S3PostLengthStream : Stream
    {
        #region Private-Members

        private readonly Stream _Inner;
        private readonly long? _Minimum;
        private readonly long? _Maximum;
        private long _Read = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">File part.</param>
        /// <param name="minimum">Smallest size, or null.</param>
        /// <param name="maximum">Largest size, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="inner"/> is null.</exception>
        internal S3PostLengthStream(Stream inner, long? minimum, long? maximum)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _Minimum = minimum;
            _Maximum = maximum;
        }

        #endregion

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
            get => _Read;
            set => throw new NotSupportedException();
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return Count(_Inner.Read(buffer, offset, count));
        }

        /// <inheritdoc />
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return Count(await _Inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false));
        }

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return Count(await _Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        #endregion

        #region Private-Methods

        private int Count(int read)
        {
            _Read += read;
            S3PostPolicy.CheckLength(_Minimum, _Maximum, _Read, read == 0);
            return read;
        }

        #endregion
    }
}
