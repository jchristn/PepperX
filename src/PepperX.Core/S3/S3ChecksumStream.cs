namespace PepperX.Core.S3
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// A read-only pass-through over an upload's body that computes its flexible checksum as the bytes are read
    /// (<see cref="S3PayloadChecksum.Wrap"/>). The read that reaches the end of the source compares the checksum with the
    /// expected one and throws <see cref="ChecksumMismatchException"/> or <see cref="InvalidChecksumException"/> there, so a
    /// storage driver staging the object fails before it commits anything; every storage path reads its payload until a
    /// read returns zero. A trailer is read at that point too, since the <c>aws-chunked</c> decoder underneath parses it
    /// before its own read returns zero. Does not dispose the source. Forward-only and not thread-safe.
    /// </summary>
    public sealed class S3ChecksumStream : Stream
    {
        #region Public-Members

        /// <summary>Always true.</summary>
        public override bool CanRead => true;

        /// <summary>Always false.</summary>
        public override bool CanSeek => false;

        /// <summary>Always false.</summary>
        public override bool CanWrite => false;

        /// <summary>Not supported.</summary>
        public override long Length => throw new NotSupportedException();

        /// <summary>Not supported.</summary>
        public override long Position
        {
            get { throw new NotSupportedException(); }
            set { throw new NotSupportedException(); }
        }

        /// <summary>
        /// The checksum request this stream serves.
        /// </summary>
        public S3PayloadChecksum Checksum { get; }

        #endregion

        #region Private-Members

        private readonly Stream _Source;
        private readonly S3ChecksumHasher _Hasher;
        private readonly Action<string>? _Completed;
        private bool _Ended = false;
        private bool _Succeeded = false;
        private Exception? _Failure = null;

        #endregion

        #region Constructors-and-Factories

        internal S3ChecksumStream(Stream source, S3PayloadChecksum checksum, Action<string>? completed)
        {
            _Source = source ?? throw new ArgumentNullException(nameof(source));
            Checksum = checksum ?? throw new ArgumentNullException(nameof(checksum));
            _Hasher = S3ChecksumAlgorithm.CreateHasher(checksum.Algorithm);
            _Completed = completed;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read from the source, hashing what is read.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Offset in <paramref name="buffer"/>.</param>
        /// <param name="count">Most bytes to read.</param>
        /// <returns>Bytes read; zero at the end of a body whose checksum matched.</returns>
        /// <exception cref="ChecksumMismatchException">The body ended and its checksum differs from the expected one.</exception>
        /// <exception cref="InvalidChecksumException">The body ended and its trailer lacks the checksum or carries a malformed one.</exception>
        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(new Span<byte>(buffer, offset, count));
        }

        /// <summary>
        /// Read from the source, hashing what is read.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <returns>Bytes read; zero at the end of a body whose checksum matched.</returns>
        /// <exception cref="ChecksumMismatchException">The body ended and its checksum differs from the expected one.</exception>
        /// <exception cref="InvalidChecksumException">The body ended and its trailer lacks the checksum or carries a malformed one.</exception>
        public override int Read(Span<byte> buffer)
        {
            if (buffer.Length == 0) return 0;
            int read = _Source.Read(buffer);
            return Observe(buffer.Slice(0, read));
        }

        /// <summary>
        /// Read from the source asynchronously, hashing what is read.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Offset in <paramref name="buffer"/>.</param>
        /// <param name="count">Most bytes to read.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read; zero at the end of a body whose checksum matched.</returns>
        /// <exception cref="ChecksumMismatchException">The body ended and its checksum differs from the expected one.</exception>
        /// <exception cref="InvalidChecksumException">The body ended and its trailer lacks the checksum or carries a malformed one.</exception>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(new Memory<byte>(buffer, offset, count), cancellationToken).AsTask();
        }

        /// <summary>
        /// Read from the source asynchronously, hashing what is read.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read; zero at the end of a body whose checksum matched.</returns>
        /// <exception cref="ChecksumMismatchException">The body ended and its checksum differs from the expected one.</exception>
        /// <exception cref="InvalidChecksumException">The body ended and its trailer lacks the checksum or carries a malformed one.</exception>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            int read = await _Source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            return Observe(buffer.Span.Slice(0, read));
        }

        /// <summary>Does nothing.</summary>
        public override void Flush()
        {
        }

        /// <summary>Not supported.</summary>
        /// <param name="offset">Unused.</param>
        /// <param name="origin">Unused.</param>
        /// <returns>Never returns.</returns>
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        /// <summary>Not supported.</summary>
        /// <param name="value">Unused.</param>
        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        /// <summary>Not supported.</summary>
        /// <param name="buffer">Unused.</param>
        /// <param name="offset">Unused.</param>
        /// <param name="count">Unused.</param>
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Release the hasher. The source is not disposed.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Stream.Dispose()"/>.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing) _Hasher.Dispose();
            base.Dispose(disposing);
        }

        #endregion

        #region Private-Methods

        private int Observe(ReadOnlySpan<byte> read)
        {
            if (read.Length > 0)
            {
                if (_Ended) throw new InvalidOperationException("The source returned bytes after it ended.");
                _Hasher.Append(read);
                return read.Length;
            }

            if (!_Ended)
            {
                _Ended = true;
                try
                {
                    string computed = _Hasher.GetBase64AndReset();
                    Checksum.Complete(computed);
                    _Completed?.Invoke(computed);
                    _Succeeded = true;
                }
                catch (Exception ex)
                {
                    _Failure = ex;
                    throw;
                }

                return 0;
            }

            // A read after a refused end refuses again, so a reader that swallowed the first exception cannot commit.
            if (!_Succeeded)
            {
                if (_Failure is InvalidChecksumException invalid) throw new InvalidChecksumException(invalid.Message);
                throw new ChecksumMismatchException(S3PayloadChecksum.MismatchMessage(Checksum.Algorithm));
            }

            return 0;
        }

        #endregion
    }
}
