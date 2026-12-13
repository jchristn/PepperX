namespace PepperX.Warden.Server.DataPlane.S3
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;
    using PepperX.Core.S3;
    using Switchboard.Core;

    /// <summary>
    /// S19.3: Warden's Switchboard request body filter (<c>Inspect</c> mode, SB-12, Switchboard 7.3.0 and later) for a signed
    /// streaming S3 upload (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c> and <c>-TRAILER</c>). It reads the client's
    /// <c>aws-chunked</c> body through the shared decoder (<see cref="AwsChunkedStream"/> with the request's
    /// <see cref="SigV4ChunkVerifier"/>, the code a node with authentication runs), and hands the node exactly the bytes
    /// the client sent, framing and all, but only up to the end of the last chunk whose signature verified: each chunk
    /// (its header line, data, and CRLF) is held back until its signature checks, and the terminal chunk and the trailer
    /// until the terminal chunk's and the trailer's signatures check. A bad, missing, or forged signature, a trailer the
    /// mode does not sign, or a changed trailer throws <see cref="GatewayRequestBodyRejectedException"/>
    /// (<c>403 SignatureDoesNotMatch</c>): Switchboard aborts the upstream request, so the node never receives the end of
    /// the body (its own decoder then sees a truncated body and commits nothing, S00.2), and the client gets the S3 error.
    /// A body that ends before its terminal chunk is <c>400 IncompleteBody</c>, broken framing <c>400
    /// InvalidArgument</c>, as on a node. Bytes after the trailer are not part of the signed payload and are handed on as
    /// sent (a node ignores them too). The held bytes are reserved in the hook buffer budget
    /// (<see cref="GatewayRequestBodyContext.TryReserveBuffer"/>), the first read's buffers when the filter is created;
    /// when the budget is full the upload is refused with <c>503 SlowDown</c> before anything is forwarded (Switchboard
    /// 7.3.1 answers a rejection thrown from the delegate with its status), and a single chunk over <see cref="MaxChunkBytes"/> with <c>400 InvalidArgument</c>. The
    /// decoded length (<c>x-amz-decoded-content-length</c>) and trailing checksums are left to the node. Not
    /// thread-safe; Switchboard creates one per request.
    /// </summary>
    public sealed class S3ChunkSignatureFilter : GatewayRequestBodyFilterStream
    {
        #region Public-Members

        /// <summary>
        /// Most bytes read from the client in one read, and the decoder's scratch size.
        /// </summary>
        public const int ReadSize = 65536;

        /// <summary>
        /// Largest single chunk Warden holds while its signature is checked. The AWS SDKs send chunks of 64 KiB to
        /// 1 MiB; Amazon S3 documents no upper bound, so this only keeps one upload from taking the whole hook buffer
        /// budget.
        /// </summary>
        public const long MaxChunkBytes = 64L * 1024 * 1024;

        #endregion

        #region Private-Members

        private readonly GatewayRequestBodyContext _Context;
        private readonly S3ChunkSignatureCheck _Check;
        private readonly AwsChunkedStream _Decoder;
        private readonly byte[] _Scratch = new byte[ReadSize];
        private byte[] _Buffer = new byte[ReadSize];

        // _Buffer holds [_Start, _End): bytes read from the client and not yet handed on. [_Start, _Verified) may go
        // (every chunk in it verified); [_Verified, _Consumed) is the decoder's current, unverified chunk;
        // [_Consumed, _End) was read ahead and not yet given to the decoder.
        private int _Start;
        private int _Verified;
        private int _Consumed;
        private int _End;
        private bool _InnerEnded;
        private bool _DecoderDone;
        private long _ChunksVerified;

        #endregion

        #region Constructors-and-Factories

        private S3ChunkSignatureFilter(GatewayRequestBodyContext context, Stream inner, S3ChunkSignatureCheck check)
            : base(inner)
        {
            _Context = context;
            _Check = check;
            _Decoder = new AwsChunkedStream(new ConsumingSource(this));
            _Decoder.SignatureVerifier = check.Verifier;
        }

        /// <summary>
        /// Wrap one request's body (called by <see cref="S3RequestBodyFilter.Create"/>, the delegate registered under the
        /// S3 handler key). Thread-safe; keeps no state between requests.
        /// </summary>
        /// <param name="context">The request, whose <see cref="GatewayRequestBodyContext.State"/> is the decision's
        /// <see cref="S3RequestState"/> with <see cref="S3RequestState.ChunkSignatures"/> set.</param>
        /// <param name="inner">The client's body.</param>
        /// <returns>The filtered body.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="InvalidOperationException">The decision asked for a filter without a check (a defect;
        /// Switchboard answers 500 and forwards nothing).</exception>
        /// <exception cref="GatewayRequestBodyRejectedException">The hook buffer budget cannot hold the first read
        /// (<c>503 SlowDown</c>); Switchboard answers it and forwards nothing.</exception>
        public static Stream Create(GatewayRequestBodyContext context, Stream inner)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(inner);
            S3ChunkSignatureCheck? check = (context.State as S3RequestState)?.ChunkSignatures;
            if (check == null) throw new InvalidOperationException("The S3 decision asked for a request body filter without a chunk signature check.");

            // The read buffer and the decoder's scratch are reserved before the upload is forwarded.
            if (context.TryReserveBuffer(2L * ReadSize) == null) throw Busy(check);
            return new S3ChunkSignatureFilter(context, inner, check);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;

            while (true)
            {
                if (_Verified > _Start)
                {
                    int n = Math.Min(buffer.Length, _Verified - _Start);
                    _Buffer.AsSpan(_Start, n).CopyTo(buffer.Span);
                    _Start += n;
                    if (_Start == _End)
                    {
                        _Start = 0;
                        _Verified = 0;
                        _Consumed = 0;
                        _End = 0;
                    }

                    return n;
                }

                if (_DecoderDone)
                {
                    // Everything after the trailer passes as sent; the signed payload is complete and verified.
                    if (_InnerEnded) return 0;
                    int n = await Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (n == 0) _InnerEnded = true;
                    return n;
                }

                int decoded;
                try
                {
                    decoded = await _Decoder.ReadAsync(_Scratch.AsMemory(), cancellationToken).ConfigureAwait(false);
                }
                catch (AwsChunkedSignatureException ex)
                {
                    _Check.Failed?.Invoke();
                    throw _Check.Reject(403, S3ErrorCodes.SignatureDoesNotMatch, ex.Message);
                }
                catch (AwsChunkedTruncatedException ex)
                {
                    throw _Check.Reject(400, S3ErrorCodes.IncompleteBody, ex.Message);
                }
                catch (AwsChunkedFormatException ex)
                {
                    throw _Check.Reject(400, S3ErrorCodes.InvalidArgument, ex.Message);
                }

                if (decoded == 0)
                {
                    // The terminal chunk and the trailer verified: the rest of what was read may go.
                    _DecoderDone = true;
                    _Verified = _End;
                    _Check.Verified?.Invoke();
                    continue;
                }

                // The decoder verifies a chunk right after reading its CRLF and returns at once, so when the count moved
                // everything it consumed belongs to verified chunks.
                if (_Check.Verifier.ChunksVerified != _ChunksVerified)
                {
                    _ChunksVerified = _Check.Verifier.ChunksVerified;
                    _Verified = _Consumed;
                }
            }
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Release the decoder and the client's body. Reservations are released by Switchboard.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Stream.Dispose()"/>.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing) _Decoder.Dispose();
            base.Dispose(disposing);
        }

        #endregion

        #region Private-Methods

        private static GatewayRequestBodyRejectedException Busy(S3ChunkSignatureCheck check)
        {
            return check.Reject(503, S3ErrorCodes.SlowDown, "Please reduce your request rate.");
        }

        /// <summary>
        /// Give the decoder up to <paramref name="destination"/>'s length of the bytes read ahead, reading more from the
        /// client when none are left. Returns 0 at the end of the client's body.
        /// </summary>
        private async ValueTask<int> ConsumeAsync(Memory<byte> destination, CancellationToken token)
        {
            if (destination.Length == 0) return 0;
            if (_Consumed == _End)
            {
                if (_InnerEnded) return 0;
                MakeRoom();
                int read = await Inner.ReadAsync(_Buffer.AsMemory(_End, Math.Min(ReadSize, _Buffer.Length - _End)), token).ConfigureAwait(false);
                if (read == 0)
                {
                    _InnerEnded = true;
                    return 0;
                }

                _End += read;
            }

            int n = Math.Min(destination.Length, _End - _Consumed);
            _Buffer.AsSpan(_Consumed, n).CopyTo(destination.Span);
            _Consumed += n;
            return n;
        }

        /// <summary>
        /// Make room for one more read from the client: move the held bytes to the front, then grow the buffer, reserving
        /// the growth in the hook buffer budget.
        /// </summary>
        private void MakeRoom()
        {
            if (_Buffer.Length - _End >= ReadSize) return;
            if (_Start > 0)
            {
                int held = _End - _Start;
                Buffer.BlockCopy(_Buffer, _Start, _Buffer, 0, held);
                _Verified -= _Start;
                _Consumed -= _Start;
                _End = held;
                _Start = 0;
                if (_Buffer.Length - _End >= ReadSize) return;
            }

            if (_Consumed - _Verified > MaxChunkBytes)
            {
                throw _Check.Reject(400, S3ErrorCodes.InvalidArgument, "An aws-chunked chunk is larger than the " + MaxChunkBytes.ToString(CultureInfo.InvariantCulture) + " bytes Warden holds while its signature is checked. Send smaller chunks.");
            }

            long wanted = Math.Max(2L * _Buffer.Length, (long)_End + ReadSize);
            if (wanted > Array.MaxLength) wanted = Array.MaxLength;
            if (_Context.TryReserveBuffer(wanted - _Buffer.Length) == null) throw Busy(_Check);
            byte[] grown = new byte[wanted];
            Buffer.BlockCopy(_Buffer, 0, grown, 0, _End);
            _Buffer = grown;
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// The decoder's source: the filter's read-ahead buffer, so the decoder's one-byte header reads do not each reach
        /// the client's stream, and the filter knows exactly which bytes the decoder consumed.
        /// </summary>
        private sealed class ConsumingSource : Stream
        {
            private readonly S3ChunkSignatureFilter _Filter;

            internal ConsumingSource(S3ChunkSignatureFilter filter)
            {
                _Filter = filter;
            }

            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                return _Filter.ConsumeAsync(buffer, cancellationToken);
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                return ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
            }

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        #endregion
    }
}
