namespace PepperX.Server.Api.S3
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// A plain request body sent with <c>Content-Length</c>, read forward only, that fails with
    /// <see cref="RequestBodyTruncatedException"/> (<c>400 IncompleteBody</c>) when it ends, or its connection fails, before
    /// the declared length. The write services read every payload to its end before they commit, so a body cut short
    /// (a client that disconnects, or Warden aborting the upstream request after the body failed its payload hash check)
    /// stores nothing, as on Amazon S3. Not thread-safe.
    /// </summary>
    internal sealed class S3DeclaredLengthStream : Stream
    {
        #region Private-Members

        private readonly Stream _Inner;
        private readonly long _Declared;
        private long _Read;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="inner">The body.</param>
        /// <param name="declared">The declared <c>Content-Length</c>.</param>
        internal S3DeclaredLengthStream(Stream inner, long declared)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _Declared = declared;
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
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            int read;
            try
            {
                read = await _Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                throw Truncated(ex);
            }

            _Read += read;
            if (read == 0 && _Read < _Declared) throw Truncated(null);
            return read;
        }

        /// <inheritdoc />
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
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

        private RequestBodyTruncatedException Truncated(Exception? inner)
        {
            return new RequestBodyTruncatedException("You did not provide the number of bytes specified by the Content-Length HTTP header.", inner);
        }

        #endregion
    }
}
