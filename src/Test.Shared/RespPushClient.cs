namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;

    /// <summary>
    /// A RESP client for pub/sub, blocking, and transaction tests: a background reader parses every frame the server
    /// sends (replies and pushes alike) into a queue, so a test can send without reading, read the next frame with a
    /// timeout, or check that nothing arrives. Frames are returned as raw wire text (Latin-1), as
    /// <see cref="RawResp"/> returns them.
    /// </summary>
    public sealed class RespPushClient : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The text <see cref="ReadAsync"/> returns when no frame arrives in time.
        /// </summary>
        public const string Nothing = "(nothing)";

        /// <summary>
        /// The text <see cref="ReadAsync"/> returns once the server closed the connection.
        /// </summary>
        public const string Closed = "(closed)";

        /// <summary>
        /// Longest wait for a command's reply. Default 30 seconds.
        /// </summary>
        public TimeSpan ReplyTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Whether the server closed the connection.
        /// </summary>
        public bool IsClosed => _Frames.Reader.Completion.IsCompleted;

        #endregion

        #region Private-Members

        private readonly TcpClient _Client;
        private readonly NetworkStream _Stream;
        private readonly BufferedStream _Reader;
        private readonly Channel<string> _Frames = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        private readonly SemaphoreSlim _WriteGate = new SemaphoreSlim(1, 1);
        private readonly Task _ReadLoop;
        private int _Disposed;

        #endregion

        #region Constructors-and-Factories

        private RespPushClient(TcpClient client)
        {
            _Client = client;
            _Stream = client.GetStream();
            _Reader = new BufferedStream(_Stream, 65536);
            _ReadLoop = Task.Factory.StartNew(ReadLoop, TaskCreationOptions.LongRunning);
        }

        /// <summary>
        /// Connect.
        /// </summary>
        /// <param name="endpoint">host:port.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Client.</returns>
        public static async Task<RespPushClient> ConnectAsync(string endpoint, CancellationToken token)
        {
            if (String.IsNullOrEmpty(endpoint)) throw new ArgumentNullException(nameof(endpoint));
            string[] parts = endpoint.Split(':');
            TcpClient client = new TcpClient();
            client.NoDelay = true;
            await client.ConnectAsync(parts[0], Int32.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), token).ConfigureAwait(false);
            return new RespPushClient(client);
        }

        /// <summary>
        /// Connect to a local port.
        /// </summary>
        /// <param name="port">Port on 127.0.0.1.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Client.</returns>
        public static Task<RespPushClient> ConnectAsync(int port, CancellationToken token)
        {
            return ConnectAsync("127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture), token);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Send a command and read the next frame.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Wire text.</returns>
        /// <exception cref="TimeoutException">No reply in <see cref="ReplyTimeout"/>.</exception>
        public async Task<string> CommandAsync(params string[] args)
        {
            await SendAsync(args).ConfigureAwait(false);
            string frame = await ReadAsync(ReplyTimeout, CancellationToken.None).ConfigureAwait(false);
            if (frame == Nothing) throw new TimeoutException("No reply to " + String.Join(" ", args));
            return frame;
        }

        /// <summary>
        /// Send a command and read the next frame.
        /// </summary>
        /// <param name="args">Command and arguments as bytes.</param>
        /// <returns>Wire text.</returns>
        /// <exception cref="TimeoutException">No reply in <see cref="ReplyTimeout"/>.</exception>
        public async Task<string> CommandAsync(byte[][] args)
        {
            await SendAsync(args).ConfigureAwait(false);
            string frame = await ReadAsync(ReplyTimeout, CancellationToken.None).ConfigureAwait(false);
            if (frame == Nothing) throw new TimeoutException("No reply");
            return frame;
        }

        /// <summary>
        /// Send a command without reading.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Task.</returns>
        public Task SendAsync(params string[] args)
        {
            byte[][] bytes = new byte[args.Length][];
            for (int i = 0; i < args.Length; i++) bytes[i] = Encoding.UTF8.GetBytes(args[i]);
            return SendAsync(bytes);
        }

        /// <summary>
        /// Send a command without reading.
        /// </summary>
        /// <param name="args">Command and arguments as bytes.</param>
        /// <returns>Task.</returns>
        public async Task SendAsync(byte[][] args)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            MemoryStream ms = new MemoryStream();
            WriteAscii(ms, "*" + args.Length + "\r\n");
            foreach (byte[] a in args)
            {
                WriteAscii(ms, "$" + a.Length + "\r\n");
                ms.Write(a, 0, a.Length);
                WriteAscii(ms, "\r\n");
            }
            await SendRawAsync(ms.ToArray()).ConfigureAwait(false);
        }

        /// <summary>
        /// Send bytes as they are, for example an inline command.
        /// </summary>
        /// <param name="frame">Bytes.</param>
        /// <returns>Task.</returns>
        public async Task SendRawAsync(byte[] frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            await _WriteGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await _Stream.WriteAsync(frame, 0, frame.Length).ConfigureAwait(false);
            }
            finally
            {
                _WriteGate.Release();
            }
        }

        /// <summary>
        /// The next frame, <see cref="Nothing"/> when none arrives in time, or <see cref="Closed"/> once the server
        /// closed the connection.
        /// </summary>
        /// <param name="timeout">Longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Wire text.</returns>
        public async Task<string> ReadAsync(TimeSpan timeout, CancellationToken token)
        {
            using (CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                wait.CancelAfter(timeout);
                try
                {
                    if (!await _Frames.Reader.WaitToReadAsync(wait.Token).ConfigureAwait(false)) return Closed;
                    string? frame;
                    if (_Frames.Reader.TryRead(out frame)) return frame;
                    return Nothing;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return Nothing;
                }
            }
        }

        /// <summary>
        /// The next frame within 10 seconds.
        /// </summary>
        /// <returns>Wire text.</returns>
        public Task<string> ReadAsync()
        {
            return ReadAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        }

        /// <summary>
        /// Frames that arrive within a window (none when the window passes quietly).
        /// </summary>
        /// <param name="window">How long to listen.</param>
        /// <returns>Frames.</returns>
        public async Task<List<string>> DrainAsync(TimeSpan window)
        {
            List<string> frames = new List<string>();
            DateTime until = DateTime.UtcNow + window;
            while (true)
            {
                TimeSpan left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero) break;
                string frame = await ReadAsync(left, CancellationToken.None).ConfigureAwait(false);
                if (frame == Nothing || frame == Closed) break;
                frames.Add(frame);
            }
            return frames;
        }

        /// <summary>
        /// Close the connection.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            try { _Client.Client.Shutdown(SocketShutdown.Both); } catch (Exception) { }
            _Reader.Dispose();
            _Client.Dispose();
            try { _ReadLoop.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
            _WriteGate.Dispose();
        }

        #endregion

        #region Private-Methods

        private void ReadLoop()
        {
            try
            {
                while (true)
                {
                    StringBuilder sb = new StringBuilder();
                    ReadReply(sb);
                    _Frames.Writer.TryWrite(sb.ToString());
                }
            }
            catch (Exception)
            {
                // Closed by either side.
            }
            finally
            {
                _Frames.Writer.TryComplete();
            }
        }

        private void ReadReply(StringBuilder sb)
        {
            string line = ReadLine();
            sb.Append(line).Append("\r\n");
            char type = line[0];
            switch (type)
            {
                case '$':
                case '=':
                case '!':
                {
                    int len = Int32.Parse(line.Substring(1), System.Globalization.CultureInfo.InvariantCulture);
                    if (len < 0) return;
                    byte[] payload = new byte[len + 2];
                    int read = 0;
                    while (read < payload.Length)
                    {
                        int n = _Reader.Read(payload, read, payload.Length - read);
                        if (n <= 0) throw new IOException("connection closed");
                        read += n;
                    }
                    sb.Append(Encoding.Latin1.GetString(payload));
                    return;
                }
                case '*':
                case '~':
                case '>':
                {
                    int count = Int32.Parse(line.Substring(1), System.Globalization.CultureInfo.InvariantCulture);
                    for (int i = 0; i < count; i++) ReadReply(sb);
                    return;
                }
                case '%':
                case '|':
                {
                    int count = Int32.Parse(line.Substring(1), System.Globalization.CultureInfo.InvariantCulture);
                    for (int i = 0; i < count * 2; i++) ReadReply(sb);
                    if (type == '|') ReadReply(sb);
                    return;
                }
                default:
                    return;
            }
        }

        private string ReadLine()
        {
            List<byte> buf = new List<byte>(64);
            while (true)
            {
                int b = _Reader.ReadByte();
                if (b < 0) throw new IOException("connection closed");
                if (b == '\r')
                {
                    int n = _Reader.ReadByte();
                    if (n == '\n') break;
                    buf.Add((byte)b);
                    if (n >= 0) buf.Add((byte)n);
                    continue;
                }
                buf.Add((byte)b);
            }
            return Encoding.Latin1.GetString(buf.ToArray());
        }

        private static void WriteAscii(Stream s, string text)
        {
            byte[] b = Encoding.ASCII.GetBytes(text);
            s.Write(b, 0, b.Length);
        }

        #endregion
    }
}
