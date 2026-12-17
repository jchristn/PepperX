namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Resp;

    /// <summary>
    /// A stand-in for a node's RESP listener that takes PROXY v2 and answers every command, so a test sees exactly what
    /// Warden forwards and chooses what the node says to <c>PEPPERX.SCRIPTCONTEXT</c> and <c>PEPPERX.SCRIPTDENIALS</c>.
    /// It runs no script and stores nothing. Commands inside <c>MULTI</c> answer <c>+QUEUED</c>, as on the node, except
    /// the two script commands. Thread-safe.
    /// </summary>
    public sealed class FakeScriptNode : IDisposable
    {
        /// <summary>
        /// Port listened on.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Every command received except Warden's connection setup, arguments joined with one space, in order.
        /// </summary>
        public ConcurrentQueue<string> Commands { get; } = new ConcurrentQueue<string>();

        /// <summary>
        /// Every script context received, in order.
        /// </summary>
        public ConcurrentQueue<string> Contexts { get; } = new ConcurrentQueue<string>();

        /// <summary>
        /// The answer to <c>PEPPERX.SCRIPTCONTEXT</c>.
        /// </summary>
        public volatile string ContextReply = "+OK\r\n";

        /// <summary>
        /// The answer to the next <c>PEPPERX.SCRIPTDENIALS</c>; it is an empty array after that.
        /// </summary>
        public volatile string DenialsReply = "*0\r\n";

        /// <summary>
        /// The answer to <c>SCRIPT</c> and <c>FUNCTION</c> commands outside <c>MULTI</c>.
        /// </summary>
        public volatile string ManagementReply = "+OK\r\n";

        /// <summary>
        /// Wait before answering a command that runs a script, in milliseconds.
        /// </summary>
        public volatile int ScriptDelayMs = 0;

        private readonly TcpListener _Listener;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();

        /// <summary>
        /// Start on a free port of 127.0.0.1.
        /// </summary>
        public FakeScriptNode()
        {
            _Listener = new TcpListener(IPAddress.Loopback, 0);
            _Listener.Start();
            Port = ((IPEndPoint)_Listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        /// <summary>
        /// How many received commands start with some text.
        /// </summary>
        /// <param name="start">Text, ignoring case.</param>
        /// <returns>The count.</returns>
        public int Count(string start)
        {
            int count = 0;
            foreach (string command in Commands)
            {
                if (command.StartsWith(start, StringComparison.OrdinalIgnoreCase)) count++;
            }

            return count;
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
                    byte[] buffer = new byte[1024 * 1024];
                    int filled = 0;
                    bool header = true;
                    bool multi = false;
                    int queued = 0;
                    while (true)
                    {
                        int read = await stream.ReadAsync(buffer.AsMemory(filled), _Stop.Token).ConfigureAwait(false);
                        if (read == 0) return;
                        filled += read;
                        int offset = 0;
                        if (header)
                        {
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
                            string name = Encoding.UTF8.GetString(args[0]).ToUpperInvariant();
                            string reply = await ReplyAsync(name, args, multi).ConfigureAwait(false);
                            if (name == "MULTI") multi = true;
                            else if (name == "DISCARD" || name == "EXEC")
                            {
                                if (name == "EXEC")
                                {
                                    reply = "*" + queued.ToString(CultureInfo.InvariantCulture) + "\r\n";
                                    for (int i = 0; i < queued; i++) reply += "+OK\r\n";
                                }
                                else if (multi)
                                {
                                    reply = "+OK\r\n";
                                }

                                multi = false;
                                queued = 0;
                            }
                            else if (multi && reply == "+QUEUED\r\n") queued++;

                            await stream.WriteAsync(Encoding.UTF8.GetBytes(reply), _Stop.Token).ConfigureAwait(false);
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

        private async Task<string> ReplyAsync(string name, List<byte[]> args, bool multi)
        {
            if (name == "CLIENT" && args.Count == 2 && Encoding.UTF8.GetString(args[1]) == "ID") return ":7\r\n";
            if (name == "PEPPERX.SCRIPTCONTEXT")
            {
                Contexts.Enqueue(Encoding.UTF8.GetString(args[1]));
                return ContextReply;
            }

            List<string> words = new List<string>();
            foreach (byte[] arg in args) words.Add(Encoding.UTF8.GetString(arg));
            Commands.Enqueue(String.Join(' ', words));
            if (name == "PEPPERX.SCRIPTDENIALS")
            {
                string denials = DenialsReply;
                DenialsReply = "*0\r\n";
                return denials;
            }

            if (multi) return "+QUEUED\r\n";
            if ((name.StartsWith("EVAL", StringComparison.Ordinal) || name.StartsWith("FCALL", StringComparison.Ordinal)) && ScriptDelayMs > 0) await Task.Delay(ScriptDelayMs, _Stop.Token).ConfigureAwait(false);
            if (name == "SCRIPT" || name == "FUNCTION") return ManagementReply;
            return "+OK\r\n";
        }
    }
}
