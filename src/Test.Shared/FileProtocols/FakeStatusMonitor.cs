namespace Test.Shared.FileProtocols
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The status monitor (rpc.statd) of an NFSv3 client, over UDP: records the SM_NOTIFY calls it is sent, and sends them as a client
    /// that restarted does.
    /// </summary>
    public sealed class FakeStatusMonitor : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// UDP port.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Whether calls are answered. A call not answered is recorded too.
        /// </summary>
        public bool Answers { get; set; } = true;

        /// <summary>
        /// What was received: server name and state number.
        /// </summary>
        public IReadOnlyList<KeyValuePair<string, int>> Received
        {
            get
            {
                lock (_Received) return new List<KeyValuePair<string, int>>(_Received);
            }
        }

        #endregion

        #region Private-Members

        private const uint _Program = 100024;
        private const uint _Notify = 6;
        private readonly UdpClient _Socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly List<KeyValuePair<string, int>> _Received = new List<KeyValuePair<string, int>>();
        private readonly Task _Loop;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start on a free port of the loopback address.
        /// </summary>
        public FakeStatusMonitor()
        {
            Port = ((IPEndPoint)_Socket.Client.LocalEndPoint!).Port;
            _Loop = Task.Run(RunAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Tell a server over UDP that a client restarted.
        /// </summary>
        /// <param name="port">The server's status monitor port.</param>
        /// <param name="client">Client name.</param>
        /// <param name="state">The client's new state number.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the server confirmed it.</returns>
        public static async Task<bool> NotifyAsync(int port, string client, int state, CancellationToken token)
        {
            byte[] name = Encoding.ASCII.GetBytes(client);
            using (MemoryStream arguments = new MemoryStream())
            {
                Write(arguments, (uint)name.Length);
                arguments.Write(name);
                while (arguments.Length % 4 != 0) arguments.WriteByte(0);
                Write(arguments, (uint)state);
                return await CallAsync(port, _Program, 1, _Notify, arguments.ToArray(), token).ConfigureAwait(false) != null;
            }
        }

        /// <summary>
        /// Ask an rpcbind over UDP for the TCP port of a program (PMAPPROC_GETPORT).
        /// </summary>
        /// <param name="port">The rpcbind port.</param>
        /// <param name="program">RPC program.</param>
        /// <param name="version">Its version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The port; 0 when the program is not registered, -1 without an answer.</returns>
        public static async Task<int> LookupAsync(int port, uint program, uint version, CancellationToken token)
        {
            using (MemoryStream arguments = new MemoryStream())
            {
                foreach (uint word in new uint[] { program, version, 6, 0 }) Write(arguments, word);
                byte[]? answer = await CallAsync(port, 100000, 2, 3, arguments.ToArray(), token).ConfigureAwait(false);
                return answer == null ? -1 : (int)Word(answer, 0);
            }
        }

        /// <summary>
        /// Stop.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            await _Stop.CancelAsync().ConfigureAwait(false);
            await _Loop.ConfigureAwait(false);
            _Socket.Dispose();
            _Stop.Dispose();
        }

        #endregion

        #region Private-Methods

        // The results of a call, or null when it is not answered with success.
        private static async Task<byte[]?> CallAsync(int port, uint program, uint version, uint procedure, byte[] arguments, CancellationToken token)
        {
            using (MemoryStream call = new MemoryStream())
            using (UdpClient socket = new UdpClient())
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                foreach (uint word in new uint[] { 77, 0, 2, program, version, procedure, 0, 0, 0, 0 }) Write(call, word);
                call.Write(arguments);
                limit.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    socket.Connect(IPAddress.Loopback, port);
                    await socket.SendAsync(call.ToArray(), limit.Token).ConfigureAwait(false);
                    byte[] reply = (await socket.ReceiveAsync(limit.Token).ConfigureAwait(false)).Buffer;
                    // xid, REPLY, MSG_ACCEPTED, empty verifier (two words), SUCCESS.
                    return reply.Length >= 24 && Word(reply, 4) == 1 && Word(reply, 8) == 0 && Word(reply, 20) == 0 ? reply.AsSpan(24).ToArray() : null;
                }
                catch (SocketException)
                {
                    return null;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return null;
                }
            }
        }

        private async Task RunAsync()
        {
            while (!_Stop.IsCancellationRequested)
            {
                try
                {
                    UdpReceiveResult call = await _Socket.ReceiveAsync(_Stop.Token).ConfigureAwait(false);
                    byte[] data = call.Buffer;
                    if (Word(data, 12) != _Program || Word(data, 20) != _Notify) continue;
                    // Credentials and verifier: flavor, length, body.
                    int at = 24 + 8 + (int)Word(data, 28);
                    at += 8 + (int)Word(data, at + 4);
                    int length = (int)Word(data, at);
                    string name = Encoding.ASCII.GetString(data, at + 4, length);
                    int state = (int)Word(data, at + 4 + ((length + 3) / 4 * 4));
                    lock (_Received) _Received.Add(new KeyValuePair<string, int>(name, state));
                    if (!Answers) continue;
                    using (MemoryStream reply = new MemoryStream())
                    {
                        foreach (uint word in new uint[] { Word(data, 0), 1, 0, 0, 0, 0 }) Write(reply, word);
                        await _Socket.SendAsync(reply.ToArray(), call.RemoteEndPoint, _Stop.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (SocketException)
                {
                    // A sender that went away.
                }
            }
        }

        private static uint Word(byte[] data, int offset)
        {
            return BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
        }

        private static void Write(Stream stream, uint value)
        {
            Span<byte> word = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(word, value);
            stream.Write(word);
        }

        #endregion
    }
}
