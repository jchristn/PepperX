namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A minimal RESP client that returns replies as their raw wire text, for tests that compare exact
    /// reply bytes (RESP3 doubles, error strings, framing) where a client library would normalize them.
    /// </summary>
    public sealed class RawResp : IDisposable
    {
        private readonly TcpClient _Client;
        private readonly NetworkStream _Stream;
        private readonly BufferedStream _Reader;

        private RawResp(TcpClient client)
        {
            _Client = client;
            _Stream = client.GetStream();
            _Reader = new BufferedStream(_Stream, 65536);
        }

        /// <summary>
        /// Connect to host:port.
        /// </summary>
        /// <param name="endpoint">Endpoint.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Client.</returns>
        public static async Task<RawResp> ConnectAsync(string endpoint, CancellationToken ct)
        {
            string[] parts = endpoint.Split(':');
            TcpClient client = new TcpClient();
            client.NoDelay = true;
            await client.ConnectAsync(parts[0], Int32.Parse(parts[1]), ct).ConfigureAwait(false);
            return new RawResp(client);
        }

        /// <summary>
        /// Send one command and read one complete reply as raw text (including nested frames).
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Raw reply text.</returns>
        public async Task<string> CommandAsync(params string[] args)
        {
            byte[][] bytes = new byte[args.Length][];
            for (int i = 0; i < args.Length; i++) bytes[i] = Encoding.UTF8.GetBytes(args[i]);
            return await CommandAsync(bytes).ConfigureAwait(false);
        }

        /// <summary>
        /// Send one command with binary arguments and read one reply as raw text.
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Raw reply text (bulk payloads decoded as Latin-1 so every byte survives).</returns>
        public async Task<string> CommandAsync(byte[][] args)
        {
            await SendAsync(args).ConfigureAwait(false);
            StringBuilder sb = new StringBuilder();
            ReadReply(sb);
            return sb.ToString();
        }

        /// <summary>
        /// Send one command without reading its reply (read it later with <see cref="ReadAsync"/>).
        /// </summary>
        /// <param name="args">Command and arguments.</param>
        /// <returns>Task.</returns>
        public async Task SendAsync(byte[][] args)
        {
            MemoryStream ms = new MemoryStream();
            WriteAscii(ms, "*" + args.Length + "\r\n");
            foreach (byte[] a in args)
            {
                WriteAscii(ms, "$" + a.Length + "\r\n");
                ms.Write(a, 0, a.Length);
                WriteAscii(ms, "\r\n");
            }
            byte[] frame = ms.ToArray();
            await _Stream.WriteAsync(frame, 0, frame.Length).ConfigureAwait(false);
        }

        /// <summary>
        /// Send several commands in one write (a pipeline); read the replies with <see cref="ReadAsync"/>.
        /// </summary>
        /// <param name="commands">Commands, each as its arguments.</param>
        /// <returns>Task.</returns>
        public async Task SendPipelineAsync(IReadOnlyList<byte[][]> commands)
        {
            MemoryStream ms = new MemoryStream();
            foreach (byte[][] args in commands)
            {
                WriteAscii(ms, "*" + args.Length + "\r\n");
                foreach (byte[] a in args)
                {
                    WriteAscii(ms, "$" + a.Length + "\r\n");
                    ms.Write(a, 0, a.Length);
                    WriteAscii(ms, "\r\n");
                }
            }
            byte[] frame = ms.ToArray();
            await _Stream.WriteAsync(frame, 0, frame.Length).ConfigureAwait(false);
        }

        /// <summary>
        /// Read the next frame without sending (a pushed pub/sub message, or a blocked command's reply).
        /// </summary>
        /// <returns>Wire text.</returns>
        public Task<string> ReadAsync()
        {
            StringBuilder sb = new StringBuilder();
            ReadReply(sb);
            return Task.FromResult(sb.ToString());
        }

        /// <summary>
        /// Make <see cref="Dispose"/> reset the connection, so that its local port is free at once. For tests that open thousands.
        /// </summary>
        public void ResetOnClose()
        {
            _Client.LingerState = new LingerOption(true, 0);
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _Reader.Dispose();
            _Client.Dispose();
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
                    int len = Int32.Parse(line.Substring(1));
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
                    int count = Int32.Parse(line.Substring(1));
                    for (int i = 0; i < count; i++) ReadReply(sb);
                    return;
                }
                case '%':
                case '|':
                {
                    int count = Int32.Parse(line.Substring(1));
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
    }
}
