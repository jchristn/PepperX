namespace Test.Shared.Scripting
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Concurrent;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Passes connections on to the test PostgreSQL server without the notifications, so that a node behind it never hears
    /// from the others and everything else works.
    /// </summary>
    internal sealed class DeafDatabaseProxy : IDisposable
    {
        #region Internal-Members

        /// <summary>
        /// The port to connect to on 127.0.0.1.
        /// </summary>
        internal int Port { get; }

        /// <summary>
        /// Notifications withheld so far.
        /// </summary>
        internal long Dropped => Interlocked.Read(ref _Dropped);

        #endregion

        #region Private-Members

        private const byte _NotificationResponse = (byte)'A';
        private const int _SslRequest = 80877103;
        private const int _GssRequest = 80877104;

        private readonly TcpListener _Listener;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly ConcurrentBag<TcpClient> _Clients = new ConcurrentBag<TcpClient>();
        private long _Dropped = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start to listen.
        /// </summary>
        internal DeafDatabaseProxy()
        {
            _Listener = new TcpListener(IPAddress.Loopback, 0);
            _Listener.Start();
            Port = ((IPEndPoint)_Listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public void Dispose()
        {
            _Cts.Cancel();
            _Listener.Stop();
            foreach (TcpClient client in _Clients) client.Dispose();
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task AcceptAsync()
        {
            CancellationToken token = _Cts.Token;
            try
            {
                while (true)
                {
                    TcpClient client = await _Listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                    _Clients.Add(client);
                    _ = Task.Run(() => ServeAsync(client, token), token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException || e is SocketException || e is ObjectDisposedException)
            {
                // Stopped.
            }
        }

        private async Task ServeAsync(TcpClient client, CancellationToken token)
        {
            using TcpClient server = new TcpClient { NoDelay = true };
            try
            {
                client.NoDelay = true;
                await server.ConnectAsync(TestEnvironment.Host, TestEnvironment.Port, token).ConfigureAwait(false);
                NetworkStream near = client.GetStream();
                NetworkStream far = server.GetStream();

                // The first message has no type. A question for encryption is answered by one byte that is no message.
                while (true)
                {
                    byte[] head = new byte[8];
                    await near.ReadExactlyAsync(head, token).ConfigureAwait(false);
                    byte[] rest = new byte[BinaryPrimitives.ReadInt32BigEndian(head) - head.Length];
                    await near.ReadExactlyAsync(rest, token).ConfigureAwait(false);
                    int code = BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(4));
                    if (code == _SslRequest || code == _GssRequest)
                    {
                        await near.WriteAsync(new byte[] { (byte)'N' }, token).ConfigureAwait(false);
                        continue;
                    }
                    await far.WriteAsync(head, token).ConfigureAwait(false);
                    await far.WriteAsync(rest, token).ConfigureAwait(false);
                    break;
                }

                await Task.WhenAny(near.CopyToAsync(far, token), FilterAsync(far, near, token)).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException || e is IOException || e is SocketException || e is ObjectDisposedException)
            {
                // One side closed the connection.
            }
            finally
            {
                client.Dispose();
            }
        }

        private async Task FilterAsync(NetworkStream from, NetworkStream to, CancellationToken token)
        {
            using BufferedStream reader = new BufferedStream(from, 65536);
            byte[] head = new byte[5];
            while (true)
            {
                await reader.ReadExactlyAsync(head, token).ConfigureAwait(false);
                byte[] message = new byte[1 + BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(1))];
                head.CopyTo(message, 0);
                await reader.ReadExactlyAsync(message.AsMemory(head.Length), token).ConfigureAwait(false);
                if (head[0] == _NotificationResponse) Interlocked.Increment(ref _Dropped);
                else await to.WriteAsync(message, token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
