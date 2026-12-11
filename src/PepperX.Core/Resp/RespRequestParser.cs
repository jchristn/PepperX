namespace PepperX.Core.Resp
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Parses client requests straight from the receive buffer: a RESP array of bulk strings (what every client
    /// library sends) or an inline command (a plain-text line, as <c>telnet</c> and <c>redis-benchmark</c>'s
    /// <c>PING_INLINE</c> send). Each argument is copied once, into its own array allocated uninitialized; nothing
    /// else is allocated. Warden's RESP proxy frames requests with it and forwards each request's wire bytes. PepperX's
    /// own RESP listener is RedisRespServer's, which parses incrementally.
    /// </summary>
    public static class RespRequestParser
    {
        #region Public-Members

        /// <summary>Largest argument count of one request (Redis: 1024 * 1024).</summary>
        public const int MaxArguments = 1024 * 1024;

        /// <summary>Largest bulk string of one request (Redis proto-max-bulk-len: 512 MiB).</summary>
        public const long MaxBulkBytes = 512L * 1024 * 1024;

        /// <summary>Longest inline request line (Redis: 64 KiB).</summary>
        public const int MaxInlineBytes = 64 * 1024;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Parse one request from the start of <paramref name="buffer"/>.
        /// </summary>
        /// <param name="buffer">Received bytes not yet consumed.</param>
        /// <param name="args">The request's arguments when the result is <see cref="RespParseStatusEnum.Complete"/>; empty for a blank inline line.</param>
        /// <param name="consumed">Bytes the request occupied when complete.</param>
        /// <param name="needed">When incomplete, a lower bound on the buffer length the request needs (the end of the bulk string being read), or 0 when unknown.</param>
        /// <param name="error">Protocol error text (Redis's wording) when the result is <see cref="RespParseStatusEnum.Error"/>.</param>
        /// <returns>Status.</returns>
        public static RespParseStatusEnum TryParse(ReadOnlySpan<byte> buffer, out List<byte[]> args, out int consumed, out long needed, out string? error)
        {
            args = null!;
            consumed = 0;
            needed = 0;
            error = null;
            if (buffer.Length == 0) return RespParseStatusEnum.Incomplete;
            if (buffer[0] == (byte)'*') return ParseMultiBulk(buffer, out args, out consumed, out needed, out error);
            return ParseInline(buffer, out args, out consumed, out error);
        }

        #endregion

        #region Private-Methods

        private static RespParseStatusEnum ParseMultiBulk(ReadOnlySpan<byte> buffer, out List<byte[]> args, out int consumed, out long needed, out string? error)
        {
            args = null!;
            consumed = 0;
            needed = 0;
            error = null;

            int pos = 1;
            RespParseStatusEnum status = ReadLineNumber(buffer, ref pos, out long count, "invalid multibulk length", MaxInlineBytes, out error);
            if (status != RespParseStatusEnum.Complete) return status;
            if (count > MaxArguments)
            {
                error = "Protocol error: invalid multibulk length";
                return RespParseStatusEnum.Error;
            }
            if (count <= 0)
            {
                // *0 and *-1 are empty requests: consumed and ignored, as Redis does.
                args = new List<byte[]>(0);
                consumed = pos;
                return RespParseStatusEnum.Complete;
            }

            List<byte[]> list = new List<byte[]>((int)Math.Min(count, 64));
            for (long i = 0; i < count; i++)
            {
                if (pos >= buffer.Length) return RespParseStatusEnum.Incomplete;
                byte prefix = buffer[pos];
                if (prefix != (byte)'$')
                {
                    error = "Protocol error: expected '$', got '" + (char)prefix + "'";
                    return RespParseStatusEnum.Error;
                }
                pos++;
                status = ReadLineNumber(buffer, ref pos, out long length, "invalid bulk length", 64, out error);
                if (status != RespParseStatusEnum.Complete) return status;
                if (length < 0 || length > MaxBulkBytes)
                {
                    error = "Protocol error: invalid bulk length";
                    return RespParseStatusEnum.Error;
                }
                long end = pos + length + 2;
                if (end > buffer.Length)
                {
                    needed = end;
                    return RespParseStatusEnum.Incomplete;
                }
                if (buffer[(int)(pos + length)] != (byte)'\r' || buffer[(int)(pos + length + 1)] != (byte)'\n')
                {
                    error = "Protocol error: invalid bulk length";
                    return RespParseStatusEnum.Error;
                }
                byte[] arg = length == 0 ? Array.Empty<byte>() : GC.AllocateUninitializedArray<byte>((int)length);
                buffer.Slice(pos, (int)length).CopyTo(arg);
                list.Add(arg);
                pos = (int)end;
            }

            args = list;
            consumed = pos;
            return RespParseStatusEnum.Complete;
        }

        /// <summary>
        /// Read a CRLF-terminated decimal number starting at <paramref name="pos"/> (after its type byte).
        /// </summary>
        /// <param name="buffer">Bytes.</param>
        /// <param name="pos">Start of the digits; on success, the byte after the line.</param>
        /// <param name="value">The number.</param>
        /// <param name="what">Error text after "Protocol error: ".</param>
        /// <param name="maxLine">Longest line accepted before the line end arrives.</param>
        /// <param name="error">Protocol error text.</param>
        /// <returns>Status.</returns>
        internal static RespParseStatusEnum ReadLineNumber(ReadOnlySpan<byte> buffer, ref int pos, out long value, string what, int maxLine, out string? error)
        {
            value = 0;
            error = null;
            int start = pos;
            int lf = buffer.Slice(start).IndexOf((byte)'\n');
            if (lf < 0)
            {
                if (buffer.Length - start > maxLine)
                {
                    error = "Protocol error: too big " + (what.Contains("multibulk", StringComparison.Ordinal) ? "mbulk" : "bulk") + " count string";
                    return RespParseStatusEnum.Error;
                }
                return RespParseStatusEnum.Incomplete;
            }
            int lineEnd = start + lf;
            if (lf == 0 || buffer[lineEnd - 1] != (byte)'\r')
            {
                error = "Protocol error: " + what;
                return RespParseStatusEnum.Error;
            }
            ReadOnlySpan<byte> digits = buffer.Slice(start, lf - 1);
            if (!TryParseLong(digits, out value))
            {
                error = "Protocol error: " + what;
                return RespParseStatusEnum.Error;
            }
            pos = lineEnd + 1;
            return RespParseStatusEnum.Complete;
        }

        private static bool TryParseLong(ReadOnlySpan<byte> digits, out long value)
        {
            value = 0;
            if (digits.Length == 0 || digits.Length > 19) return false;
            bool negative = false;
            int i = 0;
            if (digits[0] == (byte)'-')
            {
                negative = true;
                i = 1;
                if (digits.Length == 1) return false;
            }
            for (; i < digits.Length; i++)
            {
                int d = digits[i] - '0';
                if (d < 0 || d > 9) return false;
                value = value * 10 + d;
            }
            if (negative) value = -value;
            return true;
        }

        private static RespParseStatusEnum ParseInline(ReadOnlySpan<byte> buffer, out List<byte[]> args, out int consumed, out string? error)
        {
            args = null!;
            consumed = 0;
            error = null;

            int lf = buffer.IndexOf((byte)'\n');
            if (lf < 0)
            {
                if (buffer.Length > MaxInlineBytes)
                {
                    error = "Protocol error: too big inline request";
                    return RespParseStatusEnum.Error;
                }
                return RespParseStatusEnum.Incomplete;
            }

            ReadOnlySpan<byte> line = buffer.Slice(0, lf);
            if (line.Length > 0 && line[line.Length - 1] == (byte)'\r') line = line.Slice(0, line.Length - 1);
            if (!SplitArgs(line, out List<byte[]> list))
            {
                error = "Protocol error: unbalanced quotes in request";
                return RespParseStatusEnum.Error;
            }
            args = list;
            consumed = lf + 1;
            return RespParseStatusEnum.Complete;
        }

        /// <summary>
        /// Split an inline line into arguments the way Redis's sdssplitargs does: whitespace separates, double
        /// quotes allow escapes (<c>\n</c>, <c>\r</c>, <c>\t</c>, <c>\b</c>, <c>\a</c>, <c>\"</c>, <c>\\</c>, <c>\xHH</c>),
        /// single quotes allow only <c>\'</c>, and a closing quote must be followed by whitespace or the end.
        /// </summary>
        /// <param name="line">The line without its line ending.</param>
        /// <param name="args">Arguments.</param>
        /// <returns>False when quotes are unbalanced.</returns>
        internal static bool SplitArgs(ReadOnlySpan<byte> line, out List<byte[]> args)
        {
            args = new List<byte[]>();
            int p = 0;
            List<byte> current = new List<byte>();
            while (true)
            {
                while (p < line.Length && IsSpace(line[p])) p++;
                if (p >= line.Length) return true;

                bool inDouble = false;
                bool inSingle = false;
                bool done = false;
                current.Clear();
                while (!done)
                {
                    if (inDouble)
                    {
                        if (p >= line.Length) return false;
                        byte c = line[p];
                        if (c == (byte)'\\' && p + 3 < line.Length && line[p + 1] == (byte)'x' && IsHex(line[p + 2]) && IsHex(line[p + 3]))
                        {
                            current.Add((byte)(HexValue(line[p + 2]) * 16 + HexValue(line[p + 3])));
                            p += 3;
                        }
                        else if (c == (byte)'\\' && p + 1 < line.Length)
                        {
                            p++;
                            byte e = line[p];
                            switch (e)
                            {
                                case (byte)'n': current.Add((byte)'\n'); break;
                                case (byte)'r': current.Add((byte)'\r'); break;
                                case (byte)'t': current.Add((byte)'\t'); break;
                                case (byte)'b': current.Add((byte)'\b'); break;
                                case (byte)'a': current.Add((byte)'\a'); break;
                                default: current.Add(e); break;
                            }
                        }
                        else if (c == (byte)'"')
                        {
                            if (p + 1 < line.Length && !IsSpace(line[p + 1])) return false;
                            done = true;
                        }
                        else
                        {
                            current.Add(c);
                        }
                    }
                    else if (inSingle)
                    {
                        if (p >= line.Length) return false;
                        byte c = line[p];
                        if (c == (byte)'\\' && p + 1 < line.Length && line[p + 1] == (byte)'\'')
                        {
                            p++;
                            current.Add((byte)'\'');
                        }
                        else if (c == (byte)'\'')
                        {
                            if (p + 1 < line.Length && !IsSpace(line[p + 1])) return false;
                            done = true;
                        }
                        else
                        {
                            current.Add(c);
                        }
                    }
                    else
                    {
                        if (p >= line.Length)
                        {
                            done = true;
                            continue;
                        }
                        byte c = line[p];
                        if (IsSpace(c))
                        {
                            done = true;
                        }
                        else if (c == (byte)'"')
                        {
                            inDouble = true;
                        }
                        else if (c == (byte)'\'')
                        {
                            inSingle = true;
                        }
                        else
                        {
                            current.Add(c);
                        }
                    }
                    if (p < line.Length) p++;
                }
                args.Add(current.ToArray());
            }
        }

        private static bool IsSpace(byte b)
        {
            return b == (byte)' ' || b == (byte)'\t' || b == (byte)'\n' || b == (byte)'\r' || b == (byte)'\v' || b == (byte)'\f';
        }

        private static bool IsHex(byte b)
        {
            return (b >= (byte)'0' && b <= (byte)'9') || (b >= (byte)'a' && b <= (byte)'f') || (b >= (byte)'A' && b <= (byte)'F');
        }

        private static int HexValue(byte b)
        {
            if (b >= (byte)'0' && b <= (byte)'9') return b - '0';
            if (b >= (byte)'a' && b <= (byte)'f') return b - 'a' + 10;
            return b - 'A' + 10;
        }

        #endregion
    }
}
