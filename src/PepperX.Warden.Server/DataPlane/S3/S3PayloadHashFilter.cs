namespace PepperX.Warden.Server.DataPlane.S3
{
    using System;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.S3;
    using Switchboard.Core;

    /// <summary>
    /// Warden's request body filter (<c>Inspect</c> mode) for a forwarded upload whose payload hash is signed
    /// (<c>x-amz-content-sha256</c> a hex SHA-256) and whose body streams past the decision hook, so it was not hashed
    /// when the signature was checked. The node behind Warden does not verify signatures, so Warden hashes the body as it
    /// forwards it and holds back the last block it read until it knows whether the body has ended: when the hash matches
    /// that block is handed on, and when it does not the upload is refused with Amazon S3's
    /// <c>400 XAmzContentSHA256Mismatch</c> (<see cref="GatewayRequestBodyRejectedException"/>). Switchboard then aborts
    /// the upstream request, so the node never receives the whole body (it reads fewer bytes than the
    /// <c>Content-Length</c> it was sent and commits nothing), or, for a body Switchboard holds in memory (up to 1 MiB),
    /// never contacts the node at all. The read buffer (two blocks of up to <see cref="ReadSize"/> bytes, smaller for a
    /// body whose <c>Content-Length</c> is smaller) is reserved in the hook buffer budget when the filter is created;
    /// when the budget is full the upload is refused with <c>503 SlowDown</c> before anything is forwarded. Not
    /// thread-safe; Switchboard creates one per request.
    /// </summary>
    public sealed class S3PayloadHashFilter : GatewayRequestBodyFilterStream
    {
        #region Public-Members

        /// <summary>
        /// Most bytes read from the client in one read (the block size).
        /// </summary>
        public const int ReadSize = 65536;

        /// <summary>
        /// Amazon S3's message for <c>XAmzContentSHA256Mismatch</c>.
        /// </summary>
        public const string MismatchMessage = "The provided 'x-amz-content-sha256' header does not match what was computed.";

        #endregion

        #region Private-Members

        private readonly S3PayloadHashCheck _Check;
        private readonly IncrementalHash _Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        // _Buffer holds [_Start, _End): bytes read from the client (and hashed) and not yet handed on. [_Start, _Safe) may
        // go; [_Safe, _End) is the last block read, held until a later read shows more of the body followed it, or the body
        // ended and its hash matched. Before each read from the client [_Start, _Safe) is empty, so at most one block is
        // held and two blocks always fit.
        private readonly int _Block;
        private readonly byte[] _Buffer;
        private int _Start;
        private int _Safe;
        private int _End;
        private bool _Ended;

        #endregion

        #region Constructors-and-Factories

        private S3PayloadHashFilter(Stream inner, S3PayloadHashCheck check, int block)
            : base(inner)
        {
            _Check = check;
            _Block = block;
            _Buffer = new byte[2 * block];
        }

        /// <summary>
        /// Wrap one request's body (called by <see cref="S3RequestBodyFilter.Create"/>).
        /// </summary>
        /// <param name="context">The request.</param>
        /// <param name="inner">The client's body.</param>
        /// <param name="check">The expected hash and how a refusal is answered.</param>
        /// <returns>The filtered body.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="GatewayRequestBodyRejectedException">The hook buffer budget cannot hold the read buffer
        /// (<c>503 SlowDown</c>).</exception>
        public static Stream Create(GatewayRequestBodyContext context, Stream inner, S3PayloadHashCheck check)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(check);
            int block = BlockSize(context.ContentLength);
            if (context.TryReserveBuffer(2L * block) == null) throw check.Reject(503, S3ErrorCodes.SlowDown, "Please reduce your request rate.");
            return new S3PayloadHashFilter(inner, check, block);
        }

        /// <summary>
        /// The block size for a body: <see cref="ReadSize"/>, or the declared length when it is smaller (at least 1).
        /// </summary>
        /// <param name="contentLength">The declared length, or a negative value when none was declared.</param>
        /// <returns>The block size.</returns>
        internal static int BlockSize(long contentLength)
        {
            if (contentLength < 0 || contentLength >= ReadSize) return ReadSize;
            return (int)Math.Max(1, contentLength);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            while (true)
            {
                if (_Safe > _Start)
                {
                    int n = Math.Min(buffer.Length, _Safe - _Start);
                    _Buffer.AsSpan(_Start, n).CopyTo(buffer.Span);
                    _Start += n;
                    return n;
                }

                if (_Ended) return 0;

                // Move the held block to the front, then read the next block behind it.
                if (_Start > 0)
                {
                    int held = _End - _Start;
                    Buffer.BlockCopy(_Buffer, _Start, _Buffer, 0, held);
                    _Start = 0;
                    _Safe = 0;
                    _End = held;
                }

                int read = await Inner.ReadAsync(_Buffer.AsMemory(_End, _Block), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    // The body ended: the held block goes only if the whole body matches its hash.
                    _Ended = true;
                    Verify();
                    _Safe = _End;
                    continue;
                }

                _Hash.AppendData(_Buffer, _End, read);
                _Safe = _End;
                _End += read;
            }
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Release the hash and the client's body. Reservations are released by Switchboard.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Stream.Dispose()"/>.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing) _Hash.Dispose();
            base.Dispose(disposing);
        }

        #endregion

        #region Private-Methods

        private void Verify()
        {
            string computed = Convert.ToHexString(_Hash.GetHashAndReset()).ToLowerInvariant();
            if (String.Equals(computed, _Check.ExpectedHash, StringComparison.Ordinal))
            {
                _Check.Verified?.Invoke();
                return;
            }

            _Check.Failed?.Invoke();
            throw _Check.Reject(400, S3ErrorCodes.XAmzContentSHA256Mismatch, MismatchMessage);
        }

        #endregion
    }
}
