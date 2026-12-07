namespace Test.Performance
{
    using System;
    using System.Buffers.Text;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A raw RESP connection for load generation: commands are encoded into a reusable buffer, sent in one write
    /// (a pipeline when several are encoded), and replies are skipped without allocating unless their content is
    /// asked for. One connection per worker; not thread-safe.
    /// </summary>
    public sealed class RespBenchConnection : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>The command buffer for the next send.</summary>
        public RespCommandBuilder Builder { get; } = new RespCommandBuilder();

        /// <summary>Error replies seen by <see cref="SkipRepliesAsync"/> since the connection opened.</summary>
        public long Errors { get; private set; } = 0;

        /// <summary>Text of the most recent error reply, for diagnostics.</summary>
        public string? LastError { get; private set; } = null;

        /// <summary>True when the last reply read by <see cref="SkipRepliesAsync"/> was a null.</summary>
        public bool LastWasNull { get; private set; } = false;

        #endregion

        #region Private-Members

        private readonly Socket _Socket;
        private byte[] _Read = new byte[65536];
        private int _Start = 0;
        private int _End = 0;

        #endregion

        #region Constructors-and-Factories

        private RespBenchConnection(Socket socket)
        {
            _Socket = socket;
        }

        /// <summary>
        /// Connect to a RESP endpoint.
        /// </summary>
        /// <param name="host">Host name or address.</param>
        /// <param name="port">Port.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The connection.</returns>
        public static async Task<RespBenchConnection> ConnectAsync(string host, int port, CancellationToken token = default)
        {
            Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.NoDelay = true;
            IPAddress address = host == "localhost" ? IPAddress.Loopback : (IPAddress.TryParse(host, out IPAddress? parsed) ? parsed : (await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false))[0]);
            await socket.ConnectAsync(new IPEndPoint(address, port), token).ConfigureAwait(false);
            return new RespBenchConnection(socket);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Send everything encoded in <see cref="Builder"/> and clear it.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async ValueTask FlushAsync(CancellationToken token = default)
        {
            ReadOnlyMemory<byte> data = Builder.Written;
            while (data.Length > 0)
            {
                int sent = await _Socket.SendAsync(data, SocketFlags.None, token).ConfigureAwait(false);
                if (sent <= 0) throw new SocketException((int)SocketError.ConnectionReset);
                data = data.Slice(sent);
            }
            Builder.Reset();
        }

        /// <summary>
        /// Send pre-encoded bytes.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async ValueTask SendRawAsync(ReadOnlyMemory<byte> bytes, CancellationToken token = default)
        {
            while (bytes.Length > 0)
            {
                int sent = await _Socket.SendAsync(bytes, SocketFlags.None, token).ConfigureAwait(false);
                if (sent <= 0) throw new SocketException((int)SocketError.ConnectionReset);
                bytes = bytes.Slice(sent);
            }
        }

        /// <summary>
        /// Read and discard a number of replies, counting errors.
        /// </summary>
        /// <param name="count">Replies to read.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of error replies among them.</returns>
        public async ValueTask<int> SkipRepliesAsync(int count, CancellationToken token = default)
        {
            int errors = 0;
            for (int i = 0; i < count; i++)
            {
                while (true)
                {
                    int pos = _Start;
                    bool isError;
                    if (TrySkip(ref pos, out isError))
                    {
                        byte head = _Read[_Start];
                        LastWasNull = head == (byte)'_' || ((head == (byte)'$' || head == (byte)'*') && _Read[_Start + 1] == (byte)'-');
                        if (isError)
                        {
                            errors++;
                            Errors++;
                            int eol = Array.IndexOf(_Read, (byte)'\r', _Start, _End - _Start);
                            if (eol > _Start) LastError = System.Text.Encoding.UTF8.GetString(_Read, _Start + 1, eol - _Start - 1);
                        }
                        _Start = pos;
                        break;
                    }
                    await FillAsync(token).ConfigureAwait(false);
                }
            }
            return errors;
        }

        /// <summary>
        /// Read one reply and return its content.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        public async ValueTask<RespBenchReply> ReadReplyAsync(CancellationToken token = default)
        {
            while (true)
            {
                int pos = _Start;
                bool isError;
                if (TrySkip(ref pos, out isError))
                {
                    int parse = _Start;
                    RespBenchReply reply = Parse(ref parse);
                    _Start = pos;
                    if (reply.IsError)
                    {
                        Errors++;
                        LastError = reply.Text;
                    }
                    return reply;
                }
                await FillAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Send one command made of string arguments and read its reply (setup paths).
        /// </summary>
        /// <param name="args">Arguments, the command name first.</param>
        /// <returns>The reply.</returns>
        public async Task<RespBenchReply> CommandAsync(params string[] args)
        {
            Builder.Begin(args.Length);
            foreach (string a in args) Builder.Arg(a);
            await FlushAsync().ConfigureAwait(false);
            return await ReadReplyAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Close the connection.
        /// </summary>
        /// <returns>Task.</returns>
        public ValueTask DisposeAsync()
        {
            try { _Socket.Shutdown(SocketShutdown.Both); } catch (Exception) { }
            _Socket.Dispose();
            return ValueTask.CompletedTask;
        }

        #endregion

        #region Private-Methods

        private async ValueTask FillAsync(CancellationToken token)
        {
            if (_Start > 0 && _Start == _End)
            {
                _Start = 0;
                _End = 0;
            }
            else if (_End == _Read.Length)
            {
                int pending = _End - _Start;
                if (_Start > 0 && pending < _Read.Length / 2)
                {
                    Buffer.BlockCopy(_Read, _Start, _Read, 0, pending);
                }
                else
                {
                    byte[] bigger = new byte[_Read.Length * 2];
                    Buffer.BlockCopy(_Read, _Start, bigger, 0, pending);
                    _Read = bigger;
                }
                _Start = 0;
                _End = pending;
            }

            int read = await _Socket.ReceiveAsync(new Memory<byte>(_Read, _End, _Read.Length - _End), SocketFlags.None, token).ConfigureAwait(false);
            if (read <= 0) throw new SocketException((int)SocketError.ConnectionReset);
            _End += read;
        }

        private bool TryReadLine(ref int pos, out int lineStart, out int lineEnd)
        {
            lineStart = pos;
            lineEnd = -1;
            for (int i = pos; i + 1 < _End; i++)
            {
                if (_Read[i] == (byte)'\r' && _Read[i + 1] == (byte)'\n')
                {
                    lineEnd = i;
                    pos = i + 2;
                    return true;
                }
            }
            return false;
        }

        private long ParseLong(int start, int end)
        {
            Utf8Parser.TryParse(new ReadOnlySpan<byte>(_Read, start, end - start), out long value, out int _);
            return value;
        }

        private bool TrySkip(ref int pos, out bool isError)
        {
            isError = false;
            if (pos >= _End) return false;
            byte type = _Read[pos];
            int lineStart;
            int lineEnd;
            int p = pos + 1;
            if (!TryReadLine(ref p, out lineStart, out lineEnd)) return false;

            switch ((char)type)
            {
                case '-':
                    isError = true;
                    pos = p;
                    return true;
                case '+':
                case ':':
                case ',':
                case '#':
                case '(':
                case '_':
                    pos = p;
                    return true;
                case '$':
                case '=':
                case '!':
                    {
                        if (type == (byte)'!') isError = true;
                        long length = ParseLong(lineStart, lineEnd);
                        if (length < 0)
                        {
                            pos = p;
                            return true;
                        }
                        if (p + length + 2 > _End) return false;
                        pos = (int)(p + length + 2);
                        return true;
                    }
                case '*':
                case '~':
                case '>':
                case '%':
                case '|':
                    {
                        long count = ParseLong(lineStart, lineEnd);
                        if (count < 0)
                        {
                            pos = p;
                            return true;
                        }
                        if (type == (byte)'%' || type == (byte)'|') count *= 2;
                        for (long i = 0; i < count; i++)
                        {
                            bool childError;
                            if (!TrySkip(ref p, out childError)) return false;
                        }
                        pos = p;
                        return true;
                    }
                default:
                    throw new InvalidOperationException("Unexpected RESP type byte " + type);
            }
        }

        private RespBenchReply Parse(ref int pos)
        {
            byte type = _Read[pos];
            int p = pos + 1;
            int lineStart;
            int lineEnd;
            TryReadLine(ref p, out lineStart, out lineEnd);
            RespBenchReply reply = new RespBenchReply { Type = (char)type };

            switch ((char)type)
            {
                case '$':
                case '=':
                case '!':
                    {
                        long length = ParseLong(lineStart, lineEnd);
                        if (length < 0)
                        {
                            reply.IsNull = true;
                            pos = p;
                            return reply;
                        }
                        reply.Bytes = new byte[length];
                        Buffer.BlockCopy(_Read, p, reply.Bytes, 0, (int)length);
                        pos = (int)(p + length + 2);
                        return reply;
                    }
                case '*':
                case '~':
                case '>':
                case '%':
                case '|':
                    {
                        long count = ParseLong(lineStart, lineEnd);
                        if (count < 0)
                        {
                            reply.IsNull = true;
                            pos = p;
                            return reply;
                        }
                        if (type == (byte)'%' || type == (byte)'|') count *= 2;
                        reply.Elements = new List<RespBenchReply>((int)count);
                        for (long i = 0; i < count; i++) reply.Elements.Add(Parse(ref p));
                        pos = p;
                        return reply;
                    }
                case '_':
                    reply.IsNull = true;
                    pos = p;
                    return reply;
                default:
                    reply.Bytes = new byte[lineEnd - lineStart];
                    Buffer.BlockCopy(_Read, lineStart, reply.Bytes, 0, lineEnd - lineStart);
                    pos = p;
                    return reply;
            }
        }

        #endregion
    }
}
