namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Text;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Verifies the signature chain of a signed streaming upload (S19): each chunk's <c>chunk-signature</c> in an
    /// <c>aws-chunked</c> body sent with <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c> or
    /// <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER</c>, chained from the seed signature in the <c>Authorization</c>
    /// header, and for the trailer variant the <c>x-amz-trailer-signature</c> chained from the terminal chunk's signature.
    /// A chunk signs <c>AWS4-HMAC-SHA256-PAYLOAD\n{x-amz-date}\n{scope}\n{previous signature}\n{SHA-256 of ""}\n{SHA-256
    /// of the chunk data}</c>; the trailer signs <c>AWS4-HMAC-SHA256-TRAILER\n{x-amz-date}\n{scope}\n{previous
    /// signature}\n{SHA-256 of the trailer}</c>, where the trailer is each field line as sent, without its CRLF, followed
    /// by <c>\n</c>. Used by <see cref="AwsChunkedStream"/>, which feeds it as the body streams; shared by the node and
    /// (once Switchboard can filter a forwarded body, Q5) Warden. Forward-only and not thread-safe.
    /// </summary>
    public sealed class SigV4ChunkVerifier
    {
        #region Public-Members

        /// <summary>
        /// The algorithm line of a chunk's string to sign.
        /// </summary>
        public const string ChunkAlgorithm = "AWS4-HMAC-SHA256-PAYLOAD";

        /// <summary>
        /// The algorithm line of the trailer's string to sign.
        /// </summary>
        public const string TrailerAlgorithm = "AWS4-HMAC-SHA256-TRAILER";

        /// <summary>
        /// The lowercase hex SHA-256 of no bytes.
        /// </summary>
        public const string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

        /// <summary>
        /// Whether the trailer is signed (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER</c>). When false, a body that
        /// carries a trailer is refused: nothing signs it.
        /// </summary>
        public bool SignsTrailer { get; }

        /// <summary>
        /// The signature the next chunk (or the trailer) chains from: the seed signature until the first chunk verifies.
        /// </summary>
        public string PreviousSignature { get; private set; }

        /// <summary>
        /// Chunks verified so far, the terminal zero-length chunk included.
        /// </summary>
        public long ChunksVerified { get; private set; } = 0;

        #endregion

        #region Private-Members

        private const int _HexSignatureLength = 64;

        private readonly byte[] _SigningKey;
        private readonly string _AmzDate;
        private readonly string _Scope;

        // S31.3: "AWS4-HMAC-SHA256-PAYLOAD\n{date}\n{scope}\n", encoded once; each chunk's string to sign is this prefix,
        // the previous signature, the empty hash, and the chunk's hash, assembled in a stack buffer.
        private readonly byte[] _ChunkPrefix;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the verifier.
        /// </summary>
        /// <param name="signingKey">The 32-byte SigV4 signing key (<see cref="SigV4.SigningKey"/>). Copied.</param>
        /// <param name="amzDate">The request's signing time, <c>yyyyMMddTHHmmssZ</c> (<c>x-amz-date</c>).</param>
        /// <param name="scope">The credential scope, <c>date/region/service/aws4_request</c>.</param>
        /// <param name="seedSignature">The seed signature (the <c>Authorization</c> header's <c>Signature</c>).</param>
        /// <param name="signsTrailer">Whether the trailer is signed.</param>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        public SigV4ChunkVerifier(byte[] signingKey, string amzDate, string scope, string seedSignature, bool signsTrailer)
        {
            ArgumentNullException.ThrowIfNull(signingKey);
            if (String.IsNullOrEmpty(amzDate)) throw new ArgumentNullException(nameof(amzDate));
            if (String.IsNullOrEmpty(scope)) throw new ArgumentNullException(nameof(scope));
            if (String.IsNullOrEmpty(seedSignature)) throw new ArgumentNullException(nameof(seedSignature));
            _SigningKey = (byte[])signingKey.Clone();
            _AmzDate = amzDate;
            _Scope = scope;
            PreviousSignature = seedSignature.Trim().ToLowerInvariant();
            SignsTrailer = signsTrailer;
            _ChunkPrefix = Encoding.UTF8.GetBytes(ChunkAlgorithm + "\n" + amzDate + "\n" + scope + "\n");
        }

        /// <summary>
        /// A verifier for a request whose header signature was already verified, or null when its payload mode has no
        /// chunk signatures (anything other than <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c> and
        /// <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER</c>, or a presigned request).
        /// </summary>
        /// <param name="signature">The parsed and verified header signature.</param>
        /// <param name="secretKey">The secret key it was verified with.</param>
        /// <returns>The verifier, or null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static SigV4ChunkVerifier? ForRequest(SigV4Signature signature, string secretKey)
        {
            ArgumentNullException.ThrowIfNull(signature);
            ArgumentNullException.ThrowIfNull(secretKey);
            if (signature.IsPresigned || String.IsNullOrEmpty(signature.Signature)) return null;
            bool trailer;
            if (String.Equals(signature.PayloadHash, SigV4.StreamingPayload, StringComparison.Ordinal)) trailer = false;
            else if (String.Equals(signature.PayloadHash, SigV4.StreamingPayloadTrailer, StringComparison.Ordinal)) trailer = true;
            else return null;
            byte[] key = SigV4.SigningKey(secretKey, signature.ScopeDate, signature.Region, signature.Service);
            return new SigV4ChunkVerifier(key, signature.AmzDate, signature.Scope, signature.Signature, trailer);
        }

        /// <summary>
        /// The signature a chunk should carry.
        /// </summary>
        /// <param name="signingKey">Signing key.</param>
        /// <param name="amzDate">Signing time.</param>
        /// <param name="scope">Credential scope.</param>
        /// <param name="previousSignature">The previous chunk's signature, or the seed signature for the first chunk.</param>
        /// <param name="dataSha256">The SHA-256 of the chunk's data (32 bytes).</param>
        /// <returns>Lowercase hex signature.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static string ComputeChunkSignature(byte[] signingKey, string amzDate, string scope, string previousSignature, byte[] dataSha256)
        {
            ArgumentNullException.ThrowIfNull(signingKey);
            ArgumentNullException.ThrowIfNull(dataSha256);
            string toSign = ChunkAlgorithm + "\n" + amzDate + "\n" + scope + "\n" + previousSignature + "\n" + EmptySha256 + "\n" + SigV4.Hex(dataSha256);
            return SigV4.Hex(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(toSign)));
        }

        /// <summary>
        /// The signature a trailer should carry.
        /// </summary>
        /// <param name="signingKey">Signing key.</param>
        /// <param name="amzDate">Signing time.</param>
        /// <param name="scope">Credential scope.</param>
        /// <param name="previousSignature">The terminal chunk's signature.</param>
        /// <param name="trailerSha256">The SHA-256 of the canonical trailer (<see cref="CanonicalTrailer"/>).</param>
        /// <returns>Lowercase hex signature.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static string ComputeTrailerSignature(byte[] signingKey, string amzDate, string scope, string previousSignature, byte[] trailerSha256)
        {
            ArgumentNullException.ThrowIfNull(signingKey);
            ArgumentNullException.ThrowIfNull(trailerSha256);
            string toSign = TrailerAlgorithm + "\n" + amzDate + "\n" + scope + "\n" + previousSignature + "\n" + SigV4.Hex(trailerSha256);
            return SigV4.Hex(HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(toSign)));
        }

        /// <summary>
        /// The bytes a trailer signature covers: each trailer field line as sent (without its CRLF and without the
        /// <c>x-amz-trailer-signature</c> line), followed by <c>\n</c>, in the order sent.
        /// </summary>
        /// <param name="lines">The trailer field lines.</param>
        /// <returns>The canonical trailer.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="lines"/> is null.</exception>
        public static byte[] CanonicalTrailer(IEnumerable<string> lines)
        {
            ArgumentNullException.ThrowIfNull(lines);
            StringBuilder sb = new StringBuilder();
            foreach (string line in lines) sb.Append(line).Append('\n');
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        /// <summary>
        /// Verify the next chunk's signature and advance the chain.
        /// </summary>
        /// <param name="presented">The <c>chunk-signature</c> the chunk header carried, or null when it had none.</param>
        /// <param name="dataSha256">The SHA-256 of the chunk's data (32 bytes; of no bytes for the terminal chunk).</param>
        /// <exception cref="ArgumentNullException"><paramref name="dataSha256"/> is null.</exception>
        /// <exception cref="AwsChunkedSignatureException">The signature is missing or does not match.</exception>
        public void VerifyChunk(string? presented, byte[] dataSha256)
        {
            ArgumentNullException.ThrowIfNull(dataSha256);
            if (dataSha256.Length != 32) throw new ArgumentException("A SHA-256 is 32 bytes.", nameof(dataSha256));
            long index = ChunksVerified + 1;
            if (String.IsNullOrWhiteSpace(presented)) throw new AwsChunkedSignatureException("Chunk " + index + " of the aws-chunked body has no chunk-signature.");
            string expected = ChunkSignature(dataSha256);
            if (!SigV4.Matches(expected, presented))
            {
                throw new AwsChunkedSignatureException("The request signature we calculated does not match the signature you provided for chunk " + index + ". Check your key and signing method.");
            }

            PreviousSignature = expected;
            ChunksVerified = index;
        }

        /// <summary>
        /// Verify the trailer's signature, after the terminal chunk's. With <see cref="SignsTrailer"/> false, a trailer
        /// or a trailer signature is refused, since nothing signs it.
        /// </summary>
        /// <param name="presented">The <c>x-amz-trailer-signature</c>, or null when absent.</param>
        /// <param name="lines">The trailer field lines as sent, without the signature line.</param>
        /// <exception cref="ArgumentNullException"><paramref name="lines"/> is null.</exception>
        /// <exception cref="AwsChunkedSignatureException">The trailer is unsigned, or its signature does not match.</exception>
        public void VerifyTrailer(string? presented, IReadOnlyList<string> lines)
        {
            ArgumentNullException.ThrowIfNull(lines);
            if (!SignsTrailer)
            {
                if (lines.Count > 0 || presented != null) throw new AwsChunkedSignatureException("The aws-chunked body has a trailer, which " + SigV4.StreamingPayload + " does not sign.");
                return;
            }

            if (String.IsNullOrWhiteSpace(presented)) throw new AwsChunkedSignatureException("The aws-chunked body has no " + AwsChunkedStream.TrailerSignatureName + ", which " + SigV4.StreamingPayloadTrailer + " requires.");
            string expected = ComputeTrailerSignature(_SigningKey, _AmzDate, _Scope, PreviousSignature, SHA256.HashData(CanonicalTrailer(lines)));
            if (!SigV4.Matches(expected, presented))
            {
                throw new AwsChunkedSignatureException("The request signature we calculated does not match the trailer signature you provided. Check your key and signing method.");
            }

            PreviousSignature = expected;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// <see cref="ComputeChunkSignature"/> for this request, without building the string to sign as a string.
        /// </summary>
        private string ChunkSignature(ReadOnlySpan<byte> dataSha256)
        {
            string previous = PreviousSignature;
            int length = _ChunkPrefix.Length + previous.Length + 1 + EmptySha256.Length + 1 + _HexSignatureLength;
            byte[]? rented = null;
            Span<byte> toSign = length <= 512 ? stackalloc byte[length] : (rented = System.Buffers.ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
            try
            {
                int at = 0;
                _ChunkPrefix.CopyTo(toSign);
                at += _ChunkPrefix.Length;
                at += Encoding.UTF8.GetBytes(previous, toSign.Slice(at));
                toSign[at++] = (byte)'\n';
                at += Encoding.ASCII.GetBytes(EmptySha256, toSign.Slice(at));
                toSign[at++] = (byte)'\n';
                Convert.TryToHexStringLower(dataSha256, toSign.Slice(at), out int written);
                at += written;

                Span<byte> mac = stackalloc byte[32];
                HMACSHA256.HashData(_SigningKey, toSign.Slice(0, at), mac);
                return Convert.ToHexStringLower(mac);
            }
            finally
            {
                if (rented != null) System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            }
        }

        #endregion
    }
}
