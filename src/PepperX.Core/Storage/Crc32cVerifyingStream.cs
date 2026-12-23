namespace PepperX.Core.Storage
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// A read-only, forward-only stream that computes the CRC32C of what it passes through and throws
    /// <see cref="ExtentCorruptException"/> at the end when it differs from the expected value: a whole piece read with
    /// its recorded checksum. Not thread safe.
    /// </summary>
    public sealed class Crc32cVerifyingStream : Stream
    {
        #region Public-Members

        /// <inheritdoc />
        public override bool CanRead => true;

        /// <inheritdoc />
        public override bool CanSeek => false;

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override long Length => _Inner.Length;

        /// <inheritdoc />
        public override long Position
        {
            get
            {
                return _Position;
            }
            set
            {
                throw new NotSupportedException("Crc32cVerifyingStream is forward-only.");
            }
        }

        #endregion

        #region Private-Members

        private readonly Stream _Inner;
        private readonly uint _Expected;
        private readonly string _What;
        private readonly PepperX.Core.S3.Crc32c _Crc = new PepperX.Core.S3.Crc32c();
        private long _Position = 0;
        private bool _Checked = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a verifying stream.
        /// </summary>
        /// <param name="inner">Stream of exactly the checksummed bytes; disposed with this stream.</param>
        /// <param name="expected">Expected CRC32C.</param>
        /// <param name="what">What is read, for the error.</param>
        /// <exception cref="ArgumentNullException"><paramref name="inner"/> is null.</exception>
        public Crc32cVerifyingStream(Stream inner, uint expected, string what)
        {
            _Inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _Expected = expected;
            _What = what ?? String.Empty;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await _Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Account(buffer.Span.Slice(0, read), read);
            return read;
        }

        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            int read = _Inner.Read(buffer, offset, count);
            Account(buffer.AsSpan(offset, read), read);
            return read;
        }

        /// <inheritdoc />
        public override void Flush()
        {
        }

        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException("Crc32cVerifyingStream is forward-only.");
        }

        /// <inheritdoc />
        public override void SetLength(long value)
        {
            throw new NotSupportedException("Crc32cVerifyingStream is read-only.");
        }

        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException("Crc32cVerifyingStream is read-only.");
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing) _Inner.Dispose();
            base.Dispose(disposing);
        }

        /// <inheritdoc />
        public override async ValueTask DisposeAsync()
        {
            await _Inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private void Account(ReadOnlySpan<byte> data, int read)
        {
            if (read > 0)
            {
                _Crc.Append(data);
                _Position += read;
                return;
            }
            if (_Checked) return;
            _Checked = true;
            uint actual = _Crc.GetCurrentHashAsUInt32();
            if (actual != _Expected) throw new ExtentCorruptException("The checksum of " + _What + " does not match its bytes.");
        }

        #endregion
    }
}
