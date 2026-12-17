namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Resp;

    /// <summary>
    /// A RESP node that gives chosen answers to chosen commands, to test what Warden does when the node's answer leaves the
    /// state of the connection in doubt. Every other command gets <c>+OK</c>.
    /// </summary>
    public sealed class RespTamperNode : IDisposable
    {
        /// <summary>
        /// Port on 127.0.0.1.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Answers by command line, upper case, such as <c>SELECT 1</c>, or by command name.
        /// </summary>
        public ConcurrentDictionary<string, string> Answers { get; } = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// Commands received, upper case, without Warden's <c>CLIENT ID</c>.
        /// </summary>
        public ConcurrentQueue<string> Commands { get; } = new ConcurrentQueue<string>();

        private readonly TcpListener _Listener;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();

        /// <summary>
        /// Start on a free port.
        /// </summary>
        public RespTamperNode()
        {
            _Listener = new TcpListener(IPAddress.Loopback, 0);
            _Listener.Start();
            Port = ((IPEndPoint)_Listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Stop.Cancel();
            _Listener.Stop();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!_Stop.IsCancellationRequested)
                {
                    TcpClient client = await _Listener.AcceptTcpClientAsync(_Stop.Token).ConfigureAwait(false);
                    _ = Task.Run(() => ServeAsync(client));
                }
            }
            catch (Exception e) when (e is OperationCanceledException || e is SocketException || e is ObjectDisposedException)
            {
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using (client)
                {
                    NetworkStream stream = client.GetStream();
                    byte[] buffer = new byte[256 * 1024];
                    int filled = 0;
                    bool header = true;
                    bool silent = false;
                    while (true)
                    {
                        int read = await stream.ReadAsync(buffer.AsMemory(filled), _Stop.Token).ConfigureAwait(false);
                        if (read == 0) return;
                        filled += read;
                        int offset = 0;
                        if (header)
                        {
                            // Warden may begin with a PROXY protocol header.
                            if (filled < 16) continue;
                            if (buffer[0] == 0x0D && buffer[1] == 0x0A)
                            {
                                int length = 16 + BinaryPrimitives.ReadUInt16BigEndian(new ReadOnlySpan<byte>(buffer, 14, 2));
                                if (filled < length) continue;
                                offset = length;
                            }

                            header = false;
                        }

                        while (offset < filled)
                        {
                            List<byte[]> args;
                            int consumed;
                            if (RespRequestParser.TryParse(new ReadOnlySpan<byte>(buffer, offset, filled - offset), out args, out consumed, out _, out _) != RespParseStatusEnum.Complete) break;
                            offset += consumed;
                            if (args.Count == 0) continue;
                            string answer = Answer(args);
                            silent |= answer.Length == 0;
                            if (!silent) await stream.WriteAsync(Encoding.Latin1.GetBytes(answer), _Stop.Token).ConfigureAwait(false);
                        }

                        Buffer.BlockCopy(buffer, offset, buffer, 0, filled - offset);
                        filled -= offset;
                    }
                }
            }
            catch (Exception e) when (e is OperationCanceledException || e is System.IO.IOException || e is ObjectDisposedException)
            {
            }
        }

        private string Answer(List<byte[]> args)
        {
            List<string> words = new List<string>();
            foreach (byte[] arg in args) words.Add(Encoding.Latin1.GetString(arg).ToUpperInvariant());
            string line = String.Join(' ', words);
            if (line == "CLIENT ID") return ":7\r\n";
            Commands.Enqueue(line);
            string? answer;
            if (Answers.TryGetValue(line, out answer) || Answers.TryGetValue(words[0], out answer)) return answer;
            return "+OK\r\n";
        }
    }
}
