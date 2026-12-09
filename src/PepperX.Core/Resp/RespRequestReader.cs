namespace PepperX.Core.Resp
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Reads client requests incrementally, one connection's stream at a time. Unlike
    /// <see cref="RespRequestParser"/>, which parses a whole request from one buffer, the reader keeps a request it
    /// has started: each bulk string is allocated once, at its final size and uninitialized, as soon as its length
    /// line arrives, and the bytes of its payload are copied into it as they are received. The payload still to come
    /// is exposed as <see cref="PendingBulk"/>, so the caller can receive it from the socket straight into the
    /// argument (no receive buffer that grows to the value's size, and no copy out of one).
    /// </summary>
    /// <remarks>
    /// The wire format, limits, and error texts are those of <see cref="RespRequestParser"/>. An inline command is
    /// parsed whole, as there. An argument array is never handed out before every byte of it was received, so the
    /// uninitialized part of a pending argument is never visible. This type is not thread-safe: use one per
    /// connection.
    /// </remarks>
    public sealed class RespRequestReader
    {
        #region Public-Members

        /// <summary>
        /// True while a bulk string's payload is partly received: <see cref="PendingBulk"/> is where the rest goes.
        /// </summary>
        public bool HasPendingBulk
        {
            get
            {
                return _Bulk != null && _BulkFilled < _Bulk.Length;
            }
        }

        /// <summary>
        /// The part of the current bulk string's payload not yet received, or empty. Write received bytes into its
        /// start and report them with <see cref="AdvanceBulk"/>.
        /// </summary>
        public Memory<byte> PendingBulk
        {
            get
            {
                if (_Bulk == null || _BulkFilled >= _Bulk.Length) return Memory<byte>.Empty;
                return new Memory<byte>(_Bulk, _BulkFilled, _Bulk.Length - _BulkFilled);
            }
        }

        /// <summary>
        /// True while a request is partly read.
        /// </summary>
        public bool InRequest
        {
            get
            {
                return _Args != null;
            }
        }

        /// <summary>
        /// Wire size in bytes of the request the last <see cref="TryRead"/> completed, counting the bytes it took
        /// over earlier calls and through <see cref="AdvanceBulk"/>.
        /// </summary>
        public long RequestBytes
        {
            get
            {
                return _RequestBytes;
            }
        }

        #endregion

        #region Private-Members

        private long _Taken = 0;
        private long _RequestBytes = 0;
        private List<byte[]>? _Args = null;
        private long _Count = 0;
        private byte[]? _Bulk = null;
        private int _BulkFilled = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read from the start of <paramref name="buffer"/> until one request is complete or the buffer is used up.
        /// </summary>
        /// <param name="buffer">Received bytes not yet consumed.</param>
        /// <param name="args">The request's arguments when the result is <see cref="RespParseStatusEnum.Complete"/> (empty for a blank inline line or an empty multibulk); otherwise null.</param>
        /// <param name="consumed">Bytes of <paramref name="buffer"/> the reader took, whatever the result: when incomplete, the bytes it keeps (copied into a pending argument or past a length line) are consumed too.</param>
        /// <param name="error">Protocol error text (Redis's wording) when the result is <see cref="RespParseStatusEnum.Error"/>.</param>
        /// <returns>Status. After an error the reader must not be used again.</returns>
        public RespParseStatusEnum TryRead(ReadOnlySpan<byte> buffer, out List<byte[]>? args, out int consumed, out string? error)
        {
            RespParseStatusEnum status = Read(buffer, out args, out consumed, out error);
            _Taken += consumed;
            if (status == RespParseStatusEnum.Complete)
            {
                _RequestBytes = _Taken;
                _Taken = 0;
            }
            return status;
        }

        /// <summary>
        /// Report bytes written into the start of <see cref="PendingBulk"/>.
        /// </summary>
        /// <param name="count">Bytes written.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or more than <see cref="PendingBulk"/> holds.</exception>
        public void AdvanceBulk(int count)
        {
            int remaining = _Bulk == null ? 0 : _Bulk.Length - _BulkFilled;
            if (count < 0 || count > remaining) throw new ArgumentOutOfRangeException(nameof(count));
            _BulkFilled += count;
            _Taken += count;
        }

        /// <summary>
        /// Drop a partly read request.
        /// </summary>
        public void Reset()
        {
            _Args = null;
            _Count = 0;
            _Bulk = null;
            _BulkFilled = 0;
            _Taken = 0;
        }

        #endregion

        #region Private-Methods

        private RespParseStatusEnum Read(ReadOnlySpan<byte> buffer, out List<byte[]>? args, out int consumed, out string? error)
        {
            args = null;
            consumed = 0;
            error = null;

            if (_Args == null)
            {
                if (buffer.Length == 0) return RespParseStatusEnum.Incomplete;
                if (buffer[0] != (byte)'*')
                {
                    RespParseStatusEnum inline = RespRequestParser.TryParse(buffer, out List<byte[]> parsed, out int used, out long _, out error);
                    if (inline != RespParseStatusEnum.Complete) return inline;
                    args = parsed;
                    consumed = used;
                    return RespParseStatusEnum.Complete;
                }

                int pos = 1;
                RespParseStatusEnum status = RespRequestParser.ReadLineNumber(buffer, ref pos, out long count, "invalid multibulk length", RespRequestParser.MaxInlineBytes, out error);
                if (status != RespParseStatusEnum.Complete) return status;
                if (count > RespRequestParser.MaxArguments)
                {
                    error = "Protocol error: invalid multibulk length";
                    return RespParseStatusEnum.Error;
                }
                consumed = pos;
                if (count <= 0)
                {
                    // *0 and *-1 are empty requests: consumed and ignored, as Redis does.
                    args = new List<byte[]>(0);
                    return RespParseStatusEnum.Complete;
                }
                _Args = new List<byte[]>((int)Math.Min(count, 64));
                _Count = count;
            }

            while (true)
            {
                if (_Bulk != null)
                {
                    int want = _Bulk.Length - _BulkFilled;
                    if (want > 0)
                    {
                        int take = Math.Min(want, buffer.Length - consumed);
                        buffer.Slice(consumed, take).CopyTo(new Span<byte>(_Bulk, _BulkFilled, take));
                        _BulkFilled += take;
                        consumed += take;
                        if (_BulkFilled < _Bulk.Length) return RespParseStatusEnum.Incomplete;
                    }

                    // The payload is whole; its CRLF must follow.
                    if (buffer.Length - consumed < 2) return RespParseStatusEnum.Incomplete;
                    if (buffer[consumed] != (byte)'\r' || buffer[consumed + 1] != (byte)'\n')
                    {
                        error = "Protocol error: invalid bulk length";
                        return RespParseStatusEnum.Error;
                    }
                    consumed += 2;
                    _Args!.Add(_Bulk);
                    _Bulk = null;
                    _BulkFilled = 0;
                }

                if (_Args!.Count == _Count)
                {
                    args = _Args;
                    _Args = null;
                    _Count = 0;
                    return RespParseStatusEnum.Complete;
                }

                if (consumed >= buffer.Length) return RespParseStatusEnum.Incomplete;
                byte prefix = buffer[consumed];
                if (prefix != (byte)'$')
                {
                    error = "Protocol error: expected '$', got '" + (char)prefix + "'";
                    return RespParseStatusEnum.Error;
                }
                int at = consumed + 1;
                RespParseStatusEnum line = RespRequestParser.ReadLineNumber(buffer, ref at, out long length, "invalid bulk length", 64, out error);
                if (line != RespParseStatusEnum.Complete) return line;
                if (length < 0 || length > RespRequestParser.MaxBulkBytes)
                {
                    error = "Protocol error: invalid bulk length";
                    return RespParseStatusEnum.Error;
                }
                consumed = at;
                _Bulk = length == 0 ? Array.Empty<byte>() : GC.AllocateUninitializedArray<byte>((int)length);
                _BulkFilled = 0;
            }
        }

        #endregion
    }
}
