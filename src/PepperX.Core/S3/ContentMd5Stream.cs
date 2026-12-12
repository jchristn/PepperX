namespace PepperX.Core.S3
{
    using System;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// A read-only pass-through over a request body that hashes the bytes as they are read and, when the source ends,
    /// compares the MD5 with the expected <c>Content-MD5</c> digest. A mismatch throws
    /// <see cref="ContentDigestMismatchException"/> from the read that reaches the end, so the reader (a storage driver
    /// staging an object or a part) fails before it commits anything: the check runs as the body streams, with no
    /// second pass and no buffering. Every storage path reads its payload until a read returns zero. Does not dispose
    /// the source. Forward-only and not thread-safe.
    /// </summary>
    public sealed class ContentMd5Stream : Stream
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
        /// True once the source ended and its MD5 matched the expected digest.
        /// </summary>
        public bool Verified { get; private set; } = false;

        #endregion

        #region Private-Members

        private readonly Stream _Source;
        private readonly byte[] _Expected;
        private readonly IncrementalHash _Md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        private bool _Ended = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the verifying stream.
        /// </summary>
        /// <param name="source">The body stream, already decoded from any <c>aws-chunked</c> framing. Not disposed by this stream.</param>
        /// <param name="expectedMd5">The 16-byte digest from <c>Content-MD5</c> (<see cref="ContentMd5.Parse"/>).</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="expectedMd5"/> is not 16 bytes.</exception>
        public ContentMd5Stream(Stream source, byte[] expectedMd5)
        {
            _Source = source ?? throw new ArgumentNullException(nameof(source));
            if (expectedMd5 == null) throw new ArgumentNullException(nameof(expectedMd5));
            if (expectedMd5.Length != ContentMd5.DigestLength) throw new ArgumentException("An MD5 digest is " + ContentMd5.DigestLength + " bytes.", nameof(expectedMd5));
            _Expected = expectedMd5;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read from the source, hashing what is read.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Offset in <paramref name="buffer"/>.</param>
        /// <param name="count">Most bytes to read.</param>
        /// <returns>Bytes read; zero at the end of a body whose MD5 matched.</returns>
        /// <exception cref="ContentDigestMismatchException">The body ended and its MD5 differs from the expected digest.</exception>
        public override int Read(byte[] buffer, int offset, int count)
        {
            return Read(new Span<byte>(buffer, offset, count));
        }

        /// <summary>
        /// Read from the source, hashing what is read.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <returns>Bytes read; zero at the end of a body whose MD5 matched.</returns>
        /// <exception cref="ContentDigestMismatchException">The body ended and its MD5 differs from the expected digest.</exception>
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
        /// <returns>Bytes read; zero at the end of a body whose MD5 matched.</returns>
        /// <exception cref="ContentDigestMismatchException">The body ended and its MD5 differs from the expected digest.</exception>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(new Memory<byte>(buffer, offset, count), cancellationToken).AsTask();
        }

        /// <summary>
        /// Read from the source asynchronously, hashing what is read.
        /// </summary>
        /// <param name="buffer">Destination.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read; zero at the end of a body whose MD5 matched.</returns>
        /// <exception cref="ContentDigestMismatchException">The body ended and its MD5 differs from the expected digest.</exception>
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
        /// Release the hash. The source is not disposed.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Stream.Dispose()"/>.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing) _Md5.Dispose();
            base.Dispose(disposing);
        }

        #endregion

        #region Private-Methods

        private int Observe(ReadOnlySpan<byte> read)
        {
            if (read.Length > 0)
            {
                _Md5.AppendData(read);
                return read.Length;
            }

            if (!_Ended)
            {
                _Ended = true;
                byte[] actual = _Md5.GetHashAndReset();
                ContentMd5.Verify(_Expected, actual);
                Verified = true;
                return 0;
            }

            // A read after a refused end refuses again, so a reader that swallowed the first exception cannot commit.
            if (!Verified) throw new ContentDigestMismatchException("The Content-MD5 you specified did not match what we received.");
            return 0;
        }

        #endregion
    }
}
