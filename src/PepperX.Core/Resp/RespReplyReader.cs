namespace PepperX.Core.Resp
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Reads RESP2 and RESP3 replies (what a server sends) from wire bytes: simple strings, errors, integers, bulk
    /// strings, nulls, arrays, maps, sets, pushes, doubles, booleans, big numbers, verbatim strings, and bulk errors.
    /// RESP3 attributes are read and dropped, so the reply they annotate is returned. Streamed strings and streamed
    /// aggregates (<c>$?</c>, <c>*?</c>) are not supported; Redis does not send them.
    /// <para>
    /// The reader is incremental: <see cref="TryMeasure"/> and <see cref="TryRead"/> take whatever bytes have
    /// arrived and report <see cref="RespParseStatusEnum.Incomplete"/> until a whole reply is present, so a proxy
    /// can find reply boundaries in a pipelined stream without allocating (<see cref="TryMeasure"/>) and build a
    /// <see cref="CommandReply"/> tree only for the replies it inspects (<see cref="TryRead"/>).
    /// </para>
    /// Thread safety: stateless; every method is safe to call concurrently.
    /// </summary>
    public static class RespReplyReader
    {
        #region Public-Members

        /// <summary>
        /// Deepest nesting of aggregates (arrays, maps, sets, pushes, attributes) a reply may have. A deeper reply is
        /// a protocol error rather than a stack overflow. Fixed at 512.
        /// </summary>
        public const int MaxDepth = 512;

        /// <summary>
        /// Longest line of a reply header or a simple reply (simple string, error, integer, double, boolean, big
        /// number), not counting its CRLF. A longer line without a line ending is a protocol error. Fixed at 64 KiB,
        /// the same bound <see cref="RespRequestParser.MaxInlineBytes"/> puts on inline requests.
        /// </summary>
        public const int MaxLineBytes = 64 * 1024;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse one complete reply that fills the whole buffer.
        /// </summary>
        /// <param name="wire">Wire bytes. Must not be null.</param>
        /// <returns>Reply.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="wire"/> is null.</exception>
        /// <exception cref="FormatException">The bytes are not exactly one well-formed reply.</exception>
        public static CommandReply Parse(byte[] wire)
        {
            if (wire == null) throw new ArgumentNullException(nameof(wire));
            RespParseStatusEnum status = TryRead(wire, out CommandReply? reply, out int consumed, out long _, out string? error);
            if (status == RespParseStatusEnum.Incomplete) throw new FormatException("Truncated reply.");
            if (status == RespParseStatusEnum.Error) throw new FormatException(error);
            if (consumed != wire.Length) throw new FormatException("Trailing bytes after the reply at offset " + consumed + ".");
            return reply!;
        }

        /// <summary>
        /// Find the length of the reply at the start of <paramref name="buffer"/> without allocating. Use it to
        /// split a pipelined reply stream into replies, or to wait until a whole reply has arrived.
        /// </summary>
        /// <param name="buffer">Received bytes not yet consumed.</param>
        /// <param name="length">The reply's length in bytes, attributes before it included, when the result is
        /// <see cref="RespParseStatusEnum.Complete"/>; otherwise 0.</param>
        /// <param name="needed">When incomplete, a lower bound on the buffer length the reply needs (the end of the
        /// bulk string being read), or 0 when unknown.</param>
        /// <param name="error">Why the bytes are not a reply when the result is <see cref="RespParseStatusEnum.Error"/>;
        /// otherwise null.</param>
        /// <returns>Status.</returns>
        public static RespParseStatusEnum TryMeasure(ReadOnlySpan<byte> buffer, out int length, out long needed, out string? error)
        {
            int pos = 0;
            RespParseStatusEnum status = Scan(buffer, ref pos, 0, false, out CommandReply? _, out needed, out error);
            length = status == RespParseStatusEnum.Complete ? pos : 0;
            return status;
        }

        /// <summary>
        /// Read the reply at the start of <paramref name="buffer"/>. Nothing is allocated until a whole reply is
        /// present, so calling it again as bytes arrive costs a scan of the bytes so far and no garbage.
        /// </summary>
        /// <param name="buffer">Received bytes not yet consumed.</param>
        /// <param name="reply">The reply when the result is <see cref="RespParseStatusEnum.Complete"/>; otherwise null.
        /// A RESP2 null bulk string is <see cref="CommandReply.Nil"/>, a RESP2 null array
        /// <see cref="CommandReply.NilArray"/>, and a RESP3 bulk error an <see cref="CommandReply.Error(string)"/>.</param>
        /// <param name="consumed">Bytes the reply occupied when complete; otherwise 0.</param>
        /// <param name="needed">When incomplete, a lower bound on the buffer length the reply needs, or 0 when unknown.</param>
        /// <param name="error">Why the bytes are not a reply when the result is <see cref="RespParseStatusEnum.Error"/>;
        /// otherwise null.</param>
        /// <returns>Status.</returns>
        public static RespParseStatusEnum TryRead(ReadOnlySpan<byte> buffer, out CommandReply? reply, out int consumed, out long needed, out string? error)
        {
            reply = null;
            consumed = 0;
            int pos = 0;
            RespParseStatusEnum status = Scan(buffer, ref pos, 0, false, out CommandReply? _, out needed, out error);
            if (status != RespParseStatusEnum.Complete) return status;
            int length = pos;
            pos = 0;
            status = Scan(buffer.Slice(0, length), ref pos, 0, true, out reply, out long _, out error);
            if (status != RespParseStatusEnum.Complete)
            {
                reply = null;
                return status;
            }
            consumed = pos;
            return RespParseStatusEnum.Complete;
        }

        #endregion

        #region Private-Methods

        private static RespParseStatusEnum Scan(ReadOnlySpan<byte> buffer, ref int pos, int depth, bool build, out CommandReply? reply, out long needed, out string? error)
        {
            reply = null;
            needed = 0;
            error = null;
            if (depth > MaxDepth)
            {
                error = "Protocol error: replies nested deeper than " + MaxDepth + " levels";
                return RespParseStatusEnum.Error;
            }
            if (pos >= buffer.Length) return RespParseStatusEnum.Incomplete;

            int start = pos;
            byte type = buffer[pos];
            RespParseStatusEnum status = ReadLine(buffer, pos + 1, out ReadOnlySpan<byte> line, out int next, out error);
            if (status != RespParseStatusEnum.Complete) return status;

            switch (type)
            {
                case (byte)'+':
                case (byte)'-':
                {
                    if (line.IndexOf((byte)'\r') >= 0) return Fail("Protocol error: CR inside a simple reply at offset " + start, out error);
                    pos = next;
                    if (build)
                    {
                        string text = Encoding.UTF8.GetString(line);
                        reply = type == (byte)'+' ? CommandReply.Simple(text) : CommandReply.Error(text);
                    }
                    return RespParseStatusEnum.Complete;
                }
                case (byte)':':
                {
                    if (!Int64.TryParse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value)) return Fail("Protocol error: invalid integer at offset " + start, out error);
                    pos = next;
                    if (build) reply = CommandReply.Int(value);
                    return RespParseStatusEnum.Complete;
                }
                case (byte)',':
                {
                    if (!TryParseDouble(line, out double value)) return Fail("Protocol error: invalid double at offset " + start, out error);
                    pos = next;
                    if (build) reply = CommandReply.Dbl(value);
                    return RespParseStatusEnum.Complete;
                }
                case (byte)'#':
                {
                    if (line.Length != 1 || (line[0] != (byte)'t' && line[0] != (byte)'f')) return Fail("Protocol error: invalid boolean at offset " + start, out error);
                    pos = next;
                    if (build) reply = CommandReply.Bool(line[0] == (byte)'t');
                    return RespParseStatusEnum.Complete;
                }
                case (byte)'_':
                {
                    if (line.Length != 0) return Fail("Protocol error: invalid null at offset " + start, out error);
                    pos = next;
                    if (build) reply = CommandReply.Nil;
                    return RespParseStatusEnum.Complete;
                }
                case (byte)'(':
                {
                    if (!IsBigNumber(line)) return Fail("Protocol error: invalid big number at offset " + start, out error);
                    pos = next;
                    if (build) reply = CommandReply.BigNumber(Encoding.ASCII.GetString(line));
                    return RespParseStatusEnum.Complete;
                }
                case (byte)'$':
                case (byte)'=':
                case (byte)'!':
                {
                    if (!Int64.TryParse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long length)) return Fail("Protocol error: invalid bulk length at offset " + start, out error);
                    if (length < 0)
                    {
                        if (length != -1 || type != (byte)'$') return Fail("Protocol error: invalid bulk length at offset " + start, out error);
                        pos = next;
                        if (build) reply = CommandReply.Nil;
                        return RespParseStatusEnum.Complete;
                    }
                    if (length > Int32.MaxValue - 2) return Fail("Protocol error: bulk length " + length + " is over the limit at offset " + start, out error);
                    long end = next + length + 2;
                    if (end > buffer.Length)
                    {
                        needed = end;
                        return RespParseStatusEnum.Incomplete;
                    }
                    int payloadStart = next;
                    int payloadLength = (int)length;
                    if (buffer[payloadStart + payloadLength] != (byte)'\r' || buffer[payloadStart + payloadLength + 1] != (byte)'\n') return Fail("Protocol error: bulk payload not followed by CRLF at offset " + start, out error);
                    ReadOnlySpan<byte> payload = buffer.Slice(payloadStart, payloadLength);
                    if (type == (byte)'=' && (payloadLength < 4 || payload[3] != (byte)':')) return Fail("Protocol error: invalid verbatim string at offset " + start, out error);
                    pos = (int)end;
                    if (build)
                    {
                        if (type == (byte)'$') reply = CommandReply.Bulk(payload.ToArray());
                        else if (type == (byte)'=') reply = CommandReply.Verbatim(Encoding.ASCII.GetString(payload.Slice(0, 3)), Encoding.UTF8.GetString(payload.Slice(4)));
                        else reply = CommandReply.Error(Encoding.UTF8.GetString(payload));
                    }
                    return RespParseStatusEnum.Complete;
                }
                case (byte)'*':
                case (byte)'~':
                case (byte)'>':
                {
                    if (!Int64.TryParse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long count)) return Fail("Protocol error: invalid aggregate length at offset " + start, out error);
                    if (count < 0)
                    {
                        if (count != -1 || type != (byte)'*') return Fail("Protocol error: invalid aggregate length at offset " + start, out error);
                        pos = next;
                        if (build) reply = CommandReply.NilArray;
                        return RespParseStatusEnum.Complete;
                    }
                    pos = next;
                    // Each element takes at least three bytes, so the declared count cannot size a list past what
                    // the buffer could hold (a hostile or corrupt length must not allocate gigabytes up front).
                    List<CommandReply>? items = build ? new List<CommandReply>((int)Math.Min(count, (buffer.Length - pos) / 3 + 1)) : null;
                    for (long i = 0; i < count; i++)
                    {
                        status = Scan(buffer, ref pos, depth + 1, build, out CommandReply? item, out needed, out error);
                        if (status != RespParseStatusEnum.Complete) return status;
                        if (items != null) items.Add(item!);
                    }
                    if (items != null)
                    {
                        if (type == (byte)'~') reply = CommandReply.SetOf(items);
                        else if (type == (byte)'>') reply = CommandReply.PushOf(items);
                        else reply = CommandReply.Arr(items);
                    }
                    return RespParseStatusEnum.Complete;
                }
                case (byte)'%':
                case (byte)'|':
                {
                    if (!Int64.TryParse(line, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long count) || count < 0) return Fail("Protocol error: invalid map length at offset " + start, out error);
                    pos = next;
                    bool keep = build && type == (byte)'%';
                    List<KeyValuePair<CommandReply, CommandReply>>? entries = keep ? new List<KeyValuePair<CommandReply, CommandReply>>((int)Math.Min(count, (buffer.Length - pos) / 6 + 1)) : null;
                    for (long i = 0; i < count; i++)
                    {
                        status = Scan(buffer, ref pos, depth + 1, keep, out CommandReply? key, out needed, out error);
                        if (status != RespParseStatusEnum.Complete) return status;
                        status = Scan(buffer, ref pos, depth + 1, keep, out CommandReply? value, out needed, out error);
                        if (status != RespParseStatusEnum.Complete) return status;
                        if (entries != null) entries.Add(new KeyValuePair<CommandReply, CommandReply>(key!, value!));
                    }
                    if (type == (byte)'|')
                    {
                        // An attribute annotates the reply that follows it; the reply is what the caller gets.
                        return Scan(buffer, ref pos, depth + 1, build, out reply, out needed, out error);
                    }
                    if (entries != null) reply = CommandReply.MapOf(entries);
                    return RespParseStatusEnum.Complete;
                }
                default:
                    return Fail("Protocol error: unknown reply type '" + (char)type + "' at offset " + start, out error);
            }
        }

        private static RespParseStatusEnum ReadLine(ReadOnlySpan<byte> buffer, int start, out ReadOnlySpan<byte> line, out int next, out string? error)
        {
            line = ReadOnlySpan<byte>.Empty;
            next = start;
            error = null;
            if (start > buffer.Length) return RespParseStatusEnum.Incomplete;
            int lf = buffer.Slice(start).IndexOf((byte)'\n');
            if (lf < 0)
            {
                if (buffer.Length - start > MaxLineBytes + 1) return Fail("Protocol error: reply line longer than " + MaxLineBytes + " bytes at offset " + (start - 1), out error);
                return RespParseStatusEnum.Incomplete;
            }
            if (lf == 0 || buffer[start + lf - 1] != (byte)'\r') return Fail("Protocol error: line without CRLF at offset " + (start - 1), out error);
            line = buffer.Slice(start, lf - 1);
            next = start + lf + 1;
            return RespParseStatusEnum.Complete;
        }

        private static bool TryParseDouble(ReadOnlySpan<byte> text, out double value)
        {
            if (text.SequenceEqual("inf"u8) || text.SequenceEqual("+inf"u8))
            {
                value = Double.PositiveInfinity;
                return true;
            }
            if (text.SequenceEqual("-inf"u8))
            {
                value = Double.NegativeInfinity;
                return true;
            }
            if (text.SequenceEqual("nan"u8) || text.SequenceEqual("-nan"u8))
            {
                value = Double.NaN;
                return true;
            }
            return Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static bool IsBigNumber(ReadOnlySpan<byte> text)
        {
            int i = 0;
            if (text.Length > 0 && (text[0] == (byte)'-' || text[0] == (byte)'+')) i = 1;
            if (i >= text.Length) return false;
            for (; i < text.Length; i++)
            {
                if (text[i] < (byte)'0' || text[i] > (byte)'9') return false;
            }
            return true;
        }

        private static RespParseStatusEnum Fail(string message, out string? error)
        {
            error = message;
            return RespParseStatusEnum.Error;
        }

        #endregion
    }
}
