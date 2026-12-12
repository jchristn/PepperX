namespace PepperX.Server.Api.S3
{
    using System;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;
    using WatsonWebserver.Core;

    /// <summary>
    /// The body of a request sent with HTTP <c>Transfer-Encoding: chunked</c>, with the HTTP chunk framing removed (S05).
    /// Watson 8 hands such a request's <c>Data</c> over as the raw connection stream, framing included and with no end
    /// (the connection stays open for the response), and leaves decoding to <c>Request.ReadChunk</c>; reading <c>Data</c>
    /// directly stored the framing as the object and never reached the end of the body. This stream reads through
    /// <c>ReadChunk</c> and ends at the zero-length chunk. A body that ends or breaks its framing before then throws
    /// <see cref="RequestBodyTruncatedException"/>. The AWS SDK for JavaScript v3 sends a stream <c>Body</c> this way, with
    /// an <c>aws-chunked</c> body inside, which <see cref="PepperX.Core.S3.AwsChunkedStream"/> then decodes. Forward-only
    /// and not thread-safe.
    /// </summary>
    public sealed class HttpChunkedRequestStream : Stream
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

        #endregion

        #region Private-Members

        private readonly HttpRequestBase _Request;
        private byte[] _Chunk = Array.Empty<byte>();
        private int _Offset = 0;
        private bool _Finished = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the stream over a chunked request.
        /// </summary>
        /// <param name="request">The request, whose body is HTTP chunked and not yet read.</param>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        public HttpChunkedRequestStream(HttpRequestBase request)
        {
            _Request = request ?? throw new ArgumentNullException(nameof(request));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether a request's body is HTTP chunked and arrives still framed, so it needs this stream: it says
        /// <c>Transfer-Encoding: chunked</c> and is not served through <c>HttpListener</c> (which removes the framing
        /// itself).
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>True when the body must be read through <see cref="HttpChunkedRequestStream"/>.</returns>
        public static bool Applies(HttpRequestBase? request)
        {
            if (request == null || !request.ChunkedTransfer) return false;
            if (request is WatsonWebserver.HttpRequest watson && watson.ListenerContext != null) return false;
            string? transferEncoding = request.Headers?["Transfer-Encoding"];
            if (String.IsNullOrEmpty(transferEncoding)) return false;
            foreach (string part in transferEncoding.Split(','))
            {
                if (String.Equals(part.Trim(), "chunked", StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>
        /// Read body bytes.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Offset into the buffer.</param>
        /// <param name="count">Maximum bytes to read.</param>
        /// <returns>Bytes read, or zero after the last chunk.</returns>
        /// <exception cref="RequestBodyTruncatedException">The body ended or broke its framing before the last chunk.</exception>
        public override int Read(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }

        /// <summary>
        /// Asynchronously read body bytes.
        /// </summary>
        /// <param name="buffer">Destination memory.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns>Bytes read, or zero after the last chunk.</returns>
        /// <exception cref="RequestBodyTruncatedException">The body ended or broke its framing before the last chunk.</exception>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            while (_Offset >= _Chunk.Length)
            {
                if (_Finished) return 0;
                Chunk chunk;
                try
                {
                    chunk = await _Request.ReadChunk(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new RequestBodyTruncatedException("The chunked request body ended or broke its framing before its last chunk.", ex);
                }

                if (chunk == null) throw new RequestBodyTruncatedException("The chunked request body ended before its last chunk.");
                if (chunk.IsFinal) _Finished = true;
                _Chunk = chunk.Data ?? Array.Empty<byte>();
                _Offset = 0;
            }

            int count = Math.Min(buffer.Length, _Chunk.Length - _Offset);
            _Chunk.AsMemory(_Offset, count).CopyTo(buffer);
            _Offset += count;
            return count;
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
    }
}
