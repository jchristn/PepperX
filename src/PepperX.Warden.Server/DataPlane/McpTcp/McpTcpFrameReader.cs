namespace PepperX.Warden.Server.DataPlane.McpTcp
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Reads JSON-RPC messages from an MCP over TCP stream (W13.1). The framing is fixed at construction, or detected
    /// from the first byte that is not white space, as PepperX's MCP TCP server does: <c>{</c> or <c>[</c> starts
    /// newline-delimited JSON, anything else must be a <c>Content-Length</c> header. The header grammar is LSP's: only
    /// <c>Content-Length</c> (once, digits only) and <c>Content-Type</c>, at most 1024 bytes, so a cross-protocol HTTP
    /// request fails at once. Not thread-safe; one reader per stream.
    /// </summary>
    public sealed class McpTcpFrameReader
    {
        /// <summary>
        /// The framing in use; <see cref="McpTcpFramingEnum.Unknown"/> until the first message is detected.
        /// </summary>
        public McpTcpFramingEnum Framing { get; private set; } = McpTcpFramingEnum.Unknown;

        /// <summary>
        /// The largest message body accepted, in bytes.
        /// </summary>
        public long MaxMessageBytes { get; }

        private const int _MaxHeaderBytes = 1024;
        private const string _ContentLength = "Content-Length:";
        private const string _ContentType = "Content-Type:";
        private readonly Stream _Stream;
        private byte[] _Buffer = new byte[16384];
        private int _Start = 0;
        private int _End = 0;
        private int _Scanned = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="stream">The stream to read.</param>
        /// <param name="framing">The framing, or <see cref="McpTcpFramingEnum.Unknown"/> to detect it.</param>
        /// <param name="maxMessageBytes">The largest message body accepted, in bytes. Minimum 1024.</param>
        /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxMessageBytes"/> is below 1024.</exception>
        public McpTcpFrameReader(Stream stream, McpTcpFramingEnum framing, long maxMessageBytes)
        {
            _Stream = stream ?? throw new ArgumentNullException(nameof(stream));
            if (maxMessageBytes < 1024) throw new ArgumentOutOfRangeException(nameof(maxMessageBytes), "maxMessageBytes must be at least 1024.");
            Framing = framing;
            MaxMessageBytes = Math.Min(maxMessageBytes, Array.MaxLength - _MaxHeaderBytes);
        }

        /// <summary>
        /// Read the next message.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The message body (UTF-8 JSON, not yet parsed), or null when the stream ended.</returns>
        /// <exception cref="McpTcpFramingException">The data is not framed JSON-RPC, or a message is over the limit.</exception>
        public async Task<byte[]?> ReadAsync(CancellationToken token)
        {
            while (true)
            {
                if (Framing == McpTcpFramingEnum.Unknown) Detect();
                byte[]? message = null;
                if (Framing == McpTcpFramingEnum.Newline) message = TryLine();
                else if (Framing == McpTcpFramingEnum.ContentLength) message = TryContentLength();
                if (message != null) return message;
                if (!await FillAsync(token).ConfigureAwait(false)) return null;
            }
        }

        private void Detect()
        {
            int i = _Start;
            while (i < _End && IsSpace(_Buffer[i])) i++;
            _Start = i;
            _Scanned = i;
            if (i >= _End) return;
            Framing = _Buffer[i] == (byte)'{' || _Buffer[i] == (byte)'[' ? McpTcpFramingEnum.Newline : McpTcpFramingEnum.ContentLength;
        }

        private byte[]? TryLine()
        {
            while (true)
            {
                int from = Math.Max(_Scanned, _Start);
                int newline = from < _End ? Array.IndexOf(_Buffer, (byte)'\n', from, _End - from) : -1;
                if (newline < 0)
                {
                    _Scanned = _End;
                    if (_End - _Start > MaxMessageBytes) throw new McpTcpFramingException("A message is larger than " + MaxMessageBytes.ToString(CultureInfo.InvariantCulture) + " bytes.", true);
                    return null;
                }

                int end = newline;
                if (end > _Start && _Buffer[end - 1] == (byte)'\r') end--;
                int start = _Start;
                while (start < end && IsSpace(_Buffer[start])) start++;
                _Start = newline + 1;
                _Scanned = _Start;
                if (end - start > MaxMessageBytes) throw new McpTcpFramingException("A message is larger than " + MaxMessageBytes.ToString(CultureInfo.InvariantCulture) + " bytes.", true);
                if (start == end) continue;
                byte first = _Buffer[start];
                if (first != (byte)'{' && first != (byte)'[') throw new McpTcpFramingException("A line is not a JSON-RPC message.", false);
                byte[] line = new byte[end - start];
                Buffer.BlockCopy(_Buffer, start, line, 0, line.Length);
                return line;
            }
        }

        private byte[]? TryContentLength()
        {
            // Blank lines between messages are tolerated.
            while (_Start < _End && (_Buffer[_Start] == (byte)'\r' || _Buffer[_Start] == (byte)'\n')) _Start++;
            if (_Start >= _End) return null;
            if (_Buffer[_Start] != (byte)'C' && _Buffer[_Start] != (byte)'c') throw new McpTcpFramingException("Expected a Content-Length header.", false);

            int headerEnd = -1;
            int limit = Math.Min(_End, _Start + _MaxHeaderBytes);
            for (int i = _Start; i + 3 < limit; i++)
            {
                if (_Buffer[i] == (byte)'\r' && _Buffer[i + 1] == (byte)'\n' && _Buffer[i + 2] == (byte)'\r' && _Buffer[i + 3] == (byte)'\n')
                {
                    headerEnd = i;
                    break;
                }
            }

            if (headerEnd < 0)
            {
                if (_End - _Start >= _MaxHeaderBytes) throw new McpTcpFramingException("The message header is larger than " + _MaxHeaderBytes.ToString(CultureInfo.InvariantCulture) + " bytes.", false);
                return null;
            }

            long length = ParseHeader(Encoding.ASCII.GetString(_Buffer, _Start, headerEnd - _Start));
            if (length > MaxMessageBytes) throw new McpTcpFramingException("A message is larger than " + MaxMessageBytes.ToString(CultureInfo.InvariantCulture) + " bytes.", true);
            int bodyStart = headerEnd + 4;
            if (_End - bodyStart < length)
            {
                EnsureCapacity((bodyStart - _Start) + length);
                return null;
            }

            byte[] body = new byte[length];
            Buffer.BlockCopy(_Buffer, bodyStart, body, 0, (int)length);
            _Start = bodyStart + (int)length;
            _Scanned = _Start;
            return body;
        }

        private static long ParseHeader(string header)
        {
            long? length = null;
            foreach (string line in header.Split("\r\n", StringSplitOptions.None))
            {
                if (line.StartsWith(_ContentLength, StringComparison.OrdinalIgnoreCase))
                {
                    if (length != null) throw new McpTcpFramingException("Duplicate Content-Length header.", false);
                    string value = line.Substring(_ContentLength.Length).Trim();
                    long parsed;
                    if (value.Length == 0 || value.Length > 10 || !IsDigits(value) || !Int64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed))
                    {
                        throw new McpTcpFramingException("The Content-Length header is invalid.", false);
                    }

                    length = parsed;
                }
                else if (!line.StartsWith(_ContentType, StringComparison.OrdinalIgnoreCase))
                {
                    throw new McpTcpFramingException("Only Content-Length and Content-Type headers are allowed.", false);
                }
            }

            if (length == null) throw new McpTcpFramingException("The Content-Length header is missing.", false);
            return length.Value;
        }

        private async Task<bool> FillAsync(CancellationToken token)
        {
            if (_Start > 0 && (_End == _Buffer.Length || _Start == _End))
            {
                int remaining = _End - _Start;
                if (remaining > 0) Buffer.BlockCopy(_Buffer, _Start, _Buffer, 0, remaining);
                _Scanned = Math.Max(0, _Scanned - _Start);
                _Start = 0;
                _End = remaining;
            }

            if (_End == _Buffer.Length) EnsureCapacity((long)_Buffer.Length * 2);
            int read = await _Stream.ReadAsync(_Buffer.AsMemory(_End, _Buffer.Length - _End), token).ConfigureAwait(false);
            if (read == 0) return false;
            _End += read;
            return true;
        }

        private void EnsureCapacity(long needed)
        {
            long cap = MaxMessageBytes + _MaxHeaderBytes + 2;
            if (needed > cap) needed = cap;
            if (_Start == 0 && _Buffer.Length >= needed) return;
            int remaining = _End - _Start;
            int size = _Buffer.Length;
            while (size < needed && size < cap) size = (int)Math.Min(cap, (long)size * 2);
            if (size < needed) size = (int)needed;
            byte[] grown = size == _Buffer.Length ? _Buffer : new byte[size];
            Buffer.BlockCopy(_Buffer, _Start, grown, 0, remaining);
            _Scanned = Math.Max(0, _Scanned - _Start);
            _Buffer = grown;
            _Start = 0;
            _End = remaining;
        }

        private static bool IsSpace(byte b)
        {
            return b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n';
        }

        private static bool IsDigits(string value)
        {
            foreach (char c in value)
            {
                if (c < '0' || c > '9') return false;
            }

            return true;
        }
    }
}
