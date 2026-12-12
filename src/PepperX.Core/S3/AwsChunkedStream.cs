namespace PepperX.Core.S3
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Decodes an AWS streaming-signature body (<c>Content-Encoding: aws-chunked</c>,
    /// <c>x-amz-content-sha256: STREAMING-...</c>) into the underlying object payload, for the node and Warden alike.
    /// Each chunk is framed as <c>hexSize[;chunk-signature=...]CRLF &lt;data&gt; CRLF</c>, terminated by a
    /// zero-length chunk and an optional trailer. This stream yields only the <c>&lt;data&gt;</c> bytes; the trailer is
    /// left unread. Chunk signatures are not verified. A body that ends before the terminal chunk throws
    /// <see cref="AwsChunkedTruncatedException"/>, and broken framing throws <see cref="AwsChunkedFormatException"/>, so
    /// a truncated upload is never mistaken for a complete one. Does not dispose the source. Forward-only and not
    /// thread-safe.
    /// </summary>
    public sealed class AwsChunkedStream : Stream
    {
        #region Public-Members

        /// <summary>
        /// Longest chunk header line accepted, in bytes, excluding the CRLF. A signed chunk header is under 100 bytes.
        /// </summary>
        public const int MaxChunkHeaderLength = 4096;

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

        #endregion

        #region Private-Members

        private const int _MaxHexDigits = 16;

        private readonly Stream _Source;
        private readonly byte[] _One = new byte[1];
        private long _ChunkRemaining;
        private bool _Finished;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the decoder over a framed source stream.
        /// </summary>
        /// <param name="source">The framed request body stream. Not disposed by this stream.</param>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
        public AwsChunkedStream(Stream source)
        {
            _Source = source ?? throw new ArgumentNullException(nameof(source));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a request's headers say its body is <c>aws-chunked</c> encoded: <c>Content-Encoding</c> lists
        /// <c>aws-chunked</c>, or <c>x-amz-content-sha256</c> is a <c>STREAMING-</c> value.
        /// </summary>
        /// <param name="contentEncoding">The <c>Content-Encoding</c> header, or null.</param>
        /// <param name="contentSha256">The <c>x-amz-content-sha256</c> header, or null.</param>
        /// <returns>True when either names the chunked encoding.</returns>
        public static bool IsAwsChunked(string? contentEncoding, string? contentSha256)
        {
            if (!String.IsNullOrEmpty(contentEncoding))
            {
                foreach (string part in contentEncoding.Split(','))
                {
                    if (String.Equals(part.Trim(), "aws-chunked", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }

            return !String.IsNullOrEmpty(contentSha256) && contentSha256.StartsWith("STREAMING-", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Read decoded payload bytes.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Offset into the buffer.</param>
        /// <param name="count">Maximum bytes to read.</param>
        /// <returns>Bytes read, or zero after the terminal chunk.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is null.</exception>
        /// <exception cref="AwsChunkedTruncatedException">The body ended before the terminal chunk.</exception>
        /// <exception cref="AwsChunkedFormatException">The framing is broken.</exception>
        public override int Read(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }

        /// <summary>
        /// Asynchronously read decoded payload bytes.
        /// </summary>
        /// <param name="buffer">Destination memory.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read, or zero after the terminal chunk.</returns>
        /// <exception cref="AwsChunkedTruncatedException">The body ended before the terminal chunk.</exception>
        /// <exception cref="AwsChunkedFormatException">The framing is broken.</exception>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_Finished || buffer.Length == 0) return 0;

            if (_ChunkRemaining == 0)
            {
                long size = await ReadChunkSizeAsync(cancellationToken).ConfigureAwait(false);
                if (size == 0)
                {
                    _Finished = true;
                    return 0;
                }

                _ChunkRemaining = size;
            }

            int toRead = (int)Math.Min(buffer.Length, _ChunkRemaining);
            int read = await _Source.ReadAsync(buffer.Slice(0, toRead), cancellationToken).ConfigureAwait(false);
            if (read == 0) throw new AwsChunkedTruncatedException("The aws-chunked body ended inside a chunk, " + _ChunkRemaining + " bytes short.");

            _ChunkRemaining -= read;
            if (_ChunkRemaining == 0) await ConsumeCrlfAsync(cancellationToken).ConfigureAwait(false);
            return read;
        }

        /// <summary>Not supported.</summary>
        public override void Flush()
        {
        }

        /// <summary>Not supported.</summary>
        /// <param name="offset">Ignored.</param>
        /// <param name="origin">Ignored.</param>
        /// <returns>Never returns.</returns>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        /// <summary>Not supported.</summary>
        /// <param name="value">Ignored.</param>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>Not supported.</summary>
        /// <param name="buffer">Ignored.</param>
        /// <param name="offset">Ignored.</param>
        /// <param name="count">Ignored.</param>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        #endregion

        #region Private-Methods

        private async Task<long> ReadChunkSizeAsync(CancellationToken token)
        {
            string line = await ReadLineAsync(token).ConfigureAwait(false);
            int semicolon = line.IndexOf(';');
            string hex = (semicolon >= 0 ? line.Substring(0, semicolon) : line).Trim();
            long size;
            if (hex.Length == 0
                || hex.Length > _MaxHexDigits
                || !Int64.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out size)
                || size < 0)
            {
                throw new AwsChunkedFormatException("The aws-chunked body has an invalid chunk size.");
            }

            return size;
        }

        private async Task ConsumeCrlfAsync(CancellationToken token)
        {
            byte cr = await ReadByteStrictAsync(token).ConfigureAwait(false);
            byte lf = await ReadByteStrictAsync(token).ConfigureAwait(false);
            if (cr != (byte)'\r' || lf != (byte)'\n') throw new AwsChunkedFormatException("An aws-chunked chunk is not followed by CRLF.");
        }

        private async Task<string> ReadLineAsync(CancellationToken token)
        {
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                byte b = await ReadByteStrictAsync(token).ConfigureAwait(false);
                if (b == (byte)'\n')
                {
                    if (sb.Length == 0 || sb[sb.Length - 1] != '\r') throw new AwsChunkedFormatException("An aws-chunked chunk header does not end with CRLF.");
                    sb.Length -= 1;
                    return sb.ToString();
                }

                if (sb.Length > MaxChunkHeaderLength) throw new AwsChunkedFormatException("An aws-chunked chunk header is longer than " + MaxChunkHeaderLength + " bytes.");
                sb.Append((char)b);
            }
        }

        private async Task<byte> ReadByteStrictAsync(CancellationToken token)
        {
            int read = await _Source.ReadAsync(_One.AsMemory(0, 1), token).ConfigureAwait(false);
            if (read == 0) throw new AwsChunkedTruncatedException("The aws-chunked body ended before its terminal chunk.");
            return _One[0];
        }

        #endregion
    }
}
