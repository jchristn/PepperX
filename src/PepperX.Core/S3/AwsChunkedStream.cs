namespace PepperX.Core.S3
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Runtime.ExceptionServices;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Decodes an AWS streaming-signature body (<c>Content-Encoding: aws-chunked</c>,
    /// <c>x-amz-content-sha256: STREAMING-...</c>) into the underlying object payload, for the node and Warden alike.
    /// Each chunk is framed as <c>hexSize[;chunk-signature=...]CRLF &lt;data&gt; CRLF</c>, terminated by a
    /// zero-length chunk and an optional trailer (<c>name:value CRLF</c> lines, then an empty line), as sent with
    /// <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER</c> and <c>STREAMING-UNSIGNED-PAYLOAD-TRAILER</c>
    /// (<see cref="S3PayloadMode"/>). This stream yields only the <c>&lt;data&gt;</c> bytes. Before the read that returns
    /// 0 it has read the trailer into <see cref="Trailers"/> and <see cref="TrailerSignature"/>, checked the decoded
    /// length against <c>x-amz-decoded-content-length</c> when one was given, and run <see cref="Completing"/>; any of
    /// them failing throws from that read, so the upload is refused before it is committed. With a
    /// <see cref="SignatureVerifier"/> (S19), each chunk's <c>chunk-signature</c> is verified as the chunk's last byte is
    /// read, the terminal chunk's before the trailer is read, and the trailer's signature before the length check and
    /// <see cref="Completing"/>; a failure throws <see cref="AwsChunkedSignatureException"/> from that read, so a tampered
    /// chunk is refused before the end of the payload is ever returned. Without one, signatures are not checked. A body
    /// that ends before the terminal chunk throws <see cref="AwsChunkedTruncatedException"/>, a decoded length other than
    /// the declared one throws <see cref="AwsChunkedLengthMismatchException"/>, and broken framing throws
    /// <see cref="AwsChunkedFormatException"/>, so a truncated upload is never mistaken for a complete one. A body that
    /// ends right after the terminal chunk, or after its last trailer field, without the final empty line, is accepted.
    /// Does not dispose the source. Forward-only and not thread-safe.
    /// <para>
    /// S31.3: chunk headers, their CRLFs, and the trailer are parsed from a small read-ahead buffer
    /// (<see cref="ReadAheadBytes"/>), filled by one source read, where the decoder read them one byte at a time before
    /// (about 95 source reads per signed chunk); chunk data is read straight into the caller's buffer, and one read
    /// returns the data of as many chunks as are already buffered, each chunk's signature verified before it returns.
    /// </para>
    /// </summary>
    public sealed class AwsChunkedStream : Stream
    {
        #region Public-Members

        /// <summary>
        /// Longest chunk header or trailer line accepted, in bytes, excluding the CRLF. A signed chunk header is under
        /// 100 bytes.
        /// </summary>
        public const int MaxChunkHeaderLength = 4096;

        /// <summary>
        /// Most trailer fields accepted after the terminal chunk. SDKs send one checksum and, when signed, its signature.
        /// </summary>
        public const int MaxTrailerFields = 16;

        /// <summary>
        /// The trailer field that carries the trailer's signature (signed trailer mode); kept out of
        /// <see cref="Trailers"/> and exposed as <see cref="TrailerSignature"/>.
        /// </summary>
        public const string TrailerSignatureName = "x-amz-trailer-signature";

        /// <summary>
        /// Most bytes one read of the source fetches ahead to parse a chunk header, its CRLFs, or the trailer (S31.3). The
        /// decoder may read up to this many bytes of the source beyond the point where it stops or refuses the body; chunk
        /// data is otherwise read straight into the caller's buffer.
        /// </summary>
        public const int ReadAheadBytes = 512;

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
        /// The decoded length the body must have (<c>x-amz-decoded-content-length</c>), or null to accept any.
        /// </summary>
        public long? ExpectedDecodedLength { get; }

        /// <summary>
        /// Payload bytes yielded so far.
        /// </summary>
        public long DecodedLength { get; private set; } = 0;

        /// <summary>
        /// True once the terminal chunk and the trailer were read and every check passed.
        /// </summary>
        public bool IsComplete { get; private set; } = false;

        /// <summary>
        /// The trailer fields after the terminal chunk, by lowercase name (for example <c>x-amz-checksum-crc32</c>),
        /// without <see cref="TrailerSignatureName"/>. Empty until the end of the payload is read, and when the body
        /// has no trailer.
        /// </summary>
        public IReadOnlyDictionary<string, string> Trailers => _Trailers;

        /// <summary>
        /// The trailer's signature (<c>x-amz-trailer-signature</c>), or null when the trailer is unsigned or absent.
        /// Verified only with a <see cref="SignatureVerifier"/>.
        /// </summary>
        public string? TrailerSignature { get; private set; } = null;

        /// <summary>
        /// Called once, after the trailer is read and the decoded length checked, before the read that returns 0. An
        /// exception it throws is thrown from that read (and every later one), so a check of the trailer (a checksum,
        /// S10) refuses the upload before it is committed. Null for none.
        /// </summary>
        public Func<AwsChunkedStream, CancellationToken, Task>? Completing { get; set; } = null;

        /// <summary>
        /// Verifies the chunk and trailer signatures of a signed streaming upload as the body is read (S19), or null to
        /// check none. Set before the first read.
        /// </summary>
        public SigV4ChunkVerifier? SignatureVerifier { get; set; } = null;

        /// <summary>
        /// Most bytes of the source to read and discard after a signature failure, before the
        /// <see cref="AwsChunkedSignatureException"/> is thrown, so a client still sending the rest of its body finishes
        /// and reads the error response rather than a reset connection. Default 0 (none). Negative values are treated as
        /// 0.
        /// </summary>
        public long DrainOnSignatureFailure { get; set; } = 0;

        #endregion

        #region Private-Members

        private const int _MaxHexDigits = 16;

        private static readonly byte[] _EmptyHash = SHA256.HashData(ReadOnlySpan<byte>.Empty);

        private readonly Stream _Source;
        private readonly StringBuilder _Line = new StringBuilder();
        private readonly byte[] _Digest = new byte[32];
        private byte[]? _ReadAhead = ArrayPool<byte>.Shared.Rent(ReadAheadBytes);
        private int _ReadAheadStart;
        private int _ReadAheadEnd;
        private bool _TerminalPending;
        private readonly Dictionary<string, string> _Trailers = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<string> _TrailerLines = new List<string>();
        private IncrementalHash? _ChunkHash;
        private string? _ChunkSignature;
        private long _ChunkRemaining;
        private bool _Finished;
        private ExceptionDispatchInfo? _Fault;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the decoder over a framed source stream.
        /// </summary>
        /// <param name="source">The framed request body stream. Not disposed by this stream.</param>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
        public AwsChunkedStream(Stream source)
            : this(source, null)
        {
        }

        /// <summary>
        /// Instantiate the decoder over a framed source stream, checking the decoded length.
        /// </summary>
        /// <param name="source">The framed request body stream. Not disposed by this stream.</param>
        /// <param name="expectedDecodedLength">The decoded length the body must have
        /// (<c>x-amz-decoded-content-length</c>), or null to accept any.</param>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="expectedDecodedLength"/> is negative.</exception>
        public AwsChunkedStream(Stream source, long? expectedDecodedLength)
        {
            _Source = source ?? throw new ArgumentNullException(nameof(source));
            if (expectedDecodedLength != null && expectedDecodedLength.Value < 0) throw new ArgumentOutOfRangeException(nameof(expectedDecodedLength));
            ExpectedDecodedLength = expectedDecodedLength;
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
        /// A <c>Content-Encoding</c> without <c>aws-chunked</c>, as Amazon S3 stores it: the framing is removed before
        /// the object is stored, so the coding must not be stored or returned with it. <c>aws-chunked, gzip</c> becomes
        /// <c>gzip</c>.
        /// </summary>
        /// <param name="contentEncoding">The request's <c>Content-Encoding</c>, or null.</param>
        /// <returns>The remaining codings, comma-separated, or null when none remain. A value without
        /// <c>aws-chunked</c> is returned as sent (trimmed).</returns>
        public static string? WithoutAwsChunked(string? contentEncoding)
        {
            if (String.IsNullOrEmpty(contentEncoding)) return null;
            List<string> kept = new List<string>();
            bool removed = false;
            foreach (string part in contentEncoding.Split(','))
            {
                string coding = part.Trim();
                if (coding.Length == 0) continue;
                if (String.Equals(coding, "aws-chunked", StringComparison.OrdinalIgnoreCase))
                {
                    removed = true;
                    continue;
                }

                kept.Add(coding);
            }

            if (kept.Count == 0) return null;
            return removed ? String.Join(",", kept) : contentEncoding.Trim();
        }

        /// <summary>
        /// Read decoded payload bytes.
        /// </summary>
        /// <param name="buffer">Destination buffer.</param>
        /// <param name="offset">Offset into the buffer.</param>
        /// <param name="count">Maximum bytes to read.</param>
        /// <returns>Bytes read, or zero after the terminal chunk and the trailer.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is null.</exception>
        /// <exception cref="AwsChunkedTruncatedException">The body ended before the terminal chunk.</exception>
        /// <exception cref="AwsChunkedLengthMismatchException">The decoded length is not the declared one.</exception>
        /// <exception cref="AwsChunkedFormatException">The framing or the trailer is broken.</exception>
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
        /// <returns>Bytes read, or zero after the terminal chunk and the trailer.</returns>
        /// <exception cref="AwsChunkedTruncatedException">The body ended before the terminal chunk.</exception>
        /// <exception cref="AwsChunkedLengthMismatchException">The decoded length is not the declared one.</exception>
        /// <exception cref="AwsChunkedFormatException">The framing or the trailer is broken.</exception>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _Fault?.Throw();
            ObjectDisposedException.ThrowIf(_ReadAhead == null, this);
            if (_Finished || buffer.Length == 0) return 0;

            try
            {
                int total = 0;
                while (total < buffer.Length)
                {
                    if (_ChunkRemaining == 0)
                    {
                        // Data already produced is returned rather than held while the next header arrives.
                        if (total > 0 && !BufferedLineAvailable()) break;
                        long size = _TerminalPending ? 0 : await ReadChunkSizeAsync(cancellationToken).ConfigureAwait(false);
                        if (size == 0)
                        {
                            // The terminal chunk is verified and the trailer read by a read that returns no data, so a
                            // failure there is never mixed with returned bytes.
                            if (total > 0)
                            {
                                _TerminalPending = true;
                                break;
                            }

                            _TerminalPending = false;
                            SignatureVerifier?.VerifyChunk(_ChunkSignature, _EmptyHash);
                            await CompleteAsync(cancellationToken).ConfigureAwait(false);
                            return 0;
                        }

                        _ChunkRemaining = size;
                        if (SignatureVerifier != null) _ChunkHash ??= IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    }

                    Memory<byte> target = buffer.Slice(total, (int)Math.Min(buffer.Length - total, _ChunkRemaining));
                    int read;
                    if (_ReadAheadEnd > _ReadAheadStart)
                    {
                        read = Math.Min(target.Length, _ReadAheadEnd - _ReadAheadStart);
                        _ReadAhead.AsSpan(_ReadAheadStart, read).CopyTo(target.Span);
                        _ReadAheadStart += read;
                    }
                    else
                    {
                        // Only the bytes that came with a header are in hand: read on into the chunk rather than return
                        // them alone.
                        if (total > ReadAheadBytes) break;
                        read = await _Source.ReadAsync(target, cancellationToken).ConfigureAwait(false);
                        if (read == 0) throw new AwsChunkedTruncatedException("The aws-chunked body ended inside a chunk, " + _ChunkRemaining + " bytes short.");
                    }

                    _ChunkRemaining -= read;
                    DecodedLength += read;
                    _ChunkHash?.AppendData(target.Span.Slice(0, read));
                    total += read;
                    if (ExpectedDecodedLength != null && DecodedLength > ExpectedDecodedLength.Value)
                    {
                        throw new AwsChunkedLengthMismatchException("The aws-chunked body decodes to more than the " + ExpectedDecodedLength.Value + " bytes x-amz-decoded-content-length declares.");
                    }

                    if (_ChunkRemaining == 0)
                    {
                        await ConsumeCrlfAsync(cancellationToken).ConfigureAwait(false);
                        if (SignatureVerifier != null && _ChunkHash != null)
                        {
                            _ChunkHash.GetHashAndReset(_Digest);
                            SignatureVerifier.VerifyChunk(_ChunkSignature, _Digest);
                        }
                    }
                }

                return total;
            }
            catch (AwsChunkedFormatException ex)
            {
                _Fault = ExceptionDispatchInfo.Capture(ex);
                if (ex is AwsChunkedSignatureException && DrainOnSignatureFailure > 0) await DrainAsync(DrainOnSignatureFailure, cancellationToken).ConfigureAwait(false);
                throw;
            }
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

        #region Protected-Methods

        /// <summary>
        /// Release the chunk hash. The source is not disposed.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Stream.Dispose()"/>.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _ChunkHash?.Dispose();
                _ChunkHash = null;
                byte[]? readAhead = _ReadAhead;
                _ReadAhead = null;
                if (readAhead != null) ArrayPool<byte>.Shared.Return(readAhead);
            }

            base.Dispose(disposing);
        }

        #endregion

        #region Private-Methods

        private async Task DrainAsync(long limit, CancellationToken token)
        {
            byte[] buffer = new byte[65536];
            long drained = _ReadAheadEnd - _ReadAheadStart;
            _ReadAheadStart = _ReadAheadEnd;
            try
            {
                while (drained < limit)
                {
                    int read = await _Source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, limit - drained)), token).ConfigureAwait(false);
                    if (read == 0) return;
                    drained += read;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is AwsChunkedFormatException)
            {
                // The body is refused either way; a source that fails while draining only means the client gets no answer.
            }
        }

        private async Task CompleteAsync(CancellationToken token)
        {
            await ReadTrailerAsync(token).ConfigureAwait(false);
            SignatureVerifier?.VerifyTrailer(TrailerSignature, _TrailerLines);
            if (ExpectedDecodedLength != null && DecodedLength != ExpectedDecodedLength.Value)
            {
                throw new AwsChunkedLengthMismatchException("The aws-chunked body decodes to " + DecodedLength + " bytes; x-amz-decoded-content-length declares " + ExpectedDecodedLength.Value + ".");
            }

            Func<AwsChunkedStream, CancellationToken, Task>? completing = Completing;
            if (completing != null)
            {
                try
                {
                    await completing(this, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not AwsChunkedFormatException)
                {
                    _Fault = ExceptionDispatchInfo.Capture(ex);
                    throw;
                }
            }

            _Finished = true;
            IsComplete = true;
        }

        private async Task ReadTrailerAsync(CancellationToken token)
        {
            int fields = 0;
            while (true)
            {
                // The body may end right after the terminal chunk, or after the last trailer field, without the final
                // empty line; a body cut inside a line is truncated.
                string? line = await ReadLineOrEndAsync(token).ConfigureAwait(false);
                if (line == null || line.Length == 0) return;

                fields++;
                if (fields > MaxTrailerFields) throw new AwsChunkedFormatException("The aws-chunked trailer has more than " + MaxTrailerFields + " fields.");
                int colon = line.IndexOf(':');
                string name = colon > 0 ? line.Substring(0, colon).Trim().ToLowerInvariant() : String.Empty;
                if (name.Length == 0 || name.IndexOf(' ') >= 0 || name.IndexOf('\t') >= 0)
                {
                    throw new AwsChunkedFormatException("An aws-chunked trailer line is not a name:value field.");
                }

                string value = line.Substring(colon + 1).Trim();
                if (String.Equals(name, TrailerSignatureName, StringComparison.Ordinal))
                {
                    if (TrailerSignature != null) throw new AwsChunkedFormatException("The aws-chunked trailer has more than one " + TrailerSignatureName + ".");
                    TrailerSignature = value;
                    continue;
                }

                if (_Trailers.ContainsKey(name)) throw new AwsChunkedFormatException("The aws-chunked trailer repeats " + name + ".");
                _Trailers[name] = value;
                _TrailerLines.Add(line);
            }
        }

        private async Task<string?> ReadLineOrEndAsync(CancellationToken token)
        {
            if (_ReadAheadEnd == _ReadAheadStart && !await FillReadAheadAsync(token).ConfigureAwait(false)) return null;
            byte first = _ReadAhead![_ReadAheadStart++];
            // Trailer lines may end in a bare LF as well as CRLF: MinIO's mc (minio-go) ends them with LF, and Amazon S3
            // accepts that (probe LF-1). Chunk headers and the CRLF after each chunk's data stay strict.
            if (first == (byte)'\n') return String.Empty;
            _Line.Clear();
            _Line.Append((char)first);
            return await ReadLineAsync(_Line, token, true).ConfigureAwait(false);
        }

        private async Task<long> ReadChunkSizeAsync(CancellationToken token)
        {
            _Line.Clear();
            string line = await ReadLineAsync(_Line, token).ConfigureAwait(false);
            int semicolon = line.IndexOf(';');
            string hex = (semicolon >= 0 ? line.Substring(0, semicolon) : line).Trim();
            _ChunkSignature = semicolon >= 0 ? ChunkSignatureOf(line.Substring(semicolon + 1)) : null;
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

        private static string? ChunkSignatureOf(string extensions)
        {
            foreach (string extension in extensions.Split(';'))
            {
                int equals = extension.IndexOf('=');
                if (equals <= 0) continue;
                if (String.Equals(extension.Substring(0, equals).Trim(), "chunk-signature", StringComparison.OrdinalIgnoreCase)) return extension.Substring(equals + 1).Trim();
            }

            return null;
        }

        private async Task ConsumeCrlfAsync(CancellationToken token)
        {
            byte cr = await ReadByteStrictAsync(token).ConfigureAwait(false);
            byte lf = await ReadByteStrictAsync(token).ConfigureAwait(false);
            if (cr != (byte)'\r' || lf != (byte)'\n') throw new AwsChunkedFormatException("An aws-chunked chunk is not followed by CRLF.");
        }

        private async Task<string> ReadLineAsync(StringBuilder sb, CancellationToken token, bool allowBareLf = false)
        {
            while (true)
            {
                byte b = await ReadByteStrictAsync(token).ConfigureAwait(false);
                if (b == (byte)'\n')
                {
                    bool crlf = sb.Length > 0 && sb[sb.Length - 1] == '\r';
                    if (!crlf && !allowBareLf) throw new AwsChunkedFormatException("An aws-chunked chunk header does not end with CRLF.");
                    if (crlf) sb.Length -= 1;
                    return sb.ToString();
                }

                if (sb.Length > MaxChunkHeaderLength) throw new AwsChunkedFormatException("An aws-chunked chunk header is longer than " + MaxChunkHeaderLength + " bytes.");
                sb.Append((char)b);
            }
        }

        private ValueTask<byte> ReadByteStrictAsync(CancellationToken token)
        {
            if (_ReadAheadEnd > _ReadAheadStart) return new ValueTask<byte>(_ReadAhead![_ReadAheadStart++]);
            return ReadByteSlowAsync(token);
        }

        private async ValueTask<byte> ReadByteSlowAsync(CancellationToken token)
        {
            if (!await FillReadAheadAsync(token).ConfigureAwait(false)) throw new AwsChunkedTruncatedException("The aws-chunked body ended before its terminal chunk.");
            return _ReadAhead![_ReadAheadStart++];
        }

        /// <summary>
        /// Read more of the source into the empty read-ahead buffer; false at the end of the source.
        /// </summary>
        private async ValueTask<bool> FillReadAheadAsync(CancellationToken token)
        {
            byte[] readAhead = _ReadAhead ?? throw new ObjectDisposedException(nameof(AwsChunkedStream));
            int read = await _Source.ReadAsync(readAhead.AsMemory(0, ReadAheadBytes), token).ConfigureAwait(false);
            _ReadAheadStart = 0;
            _ReadAheadEnd = read;
            return read > 0;
        }

        /// <summary>
        /// Whether the read-ahead buffer holds a whole line (through its LF), so it can be parsed without a source read.
        /// </summary>
        private bool BufferedLineAvailable()
        {
            return _ReadAheadEnd > _ReadAheadStart && _ReadAhead.AsSpan(_ReadAheadStart, _ReadAheadEnd - _ReadAheadStart).IndexOf((byte)'\n') >= 0;
        }

        #endregion
    }
}
