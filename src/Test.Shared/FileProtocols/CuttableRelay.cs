namespace Test.Shared.FileProtocols
{
    using System;
    using System.Collections.Concurrent;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Passes TCP connections on to a port of 127.0.0.1 until it cuts them, as a failed network path does: neither side says
    /// goodbye first.
    /// </summary>
    public sealed class CuttableRelay : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// The port to connect to on 127.0.0.1.
        /// </summary>
        public int Port { get; }

        #endregion

        #region Private-Members

        private const int _BufferBytes = 65536;
        private readonly int _TargetPort;
        private readonly TcpListener _Listener;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly ConcurrentBag<TcpClient> _Clients = new ConcurrentBag<TcpClient>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start to listen.
        /// </summary>
        /// <param name="targetPort">Port to pass connections on to.</param>
        public CuttableRelay(int targetPort)
        {
            _TargetPort = targetPort;
            _Listener = new TcpListener(IPAddress.Loopback, 0);
            _Listener.Start();
            Port = ((IPEndPoint)_Listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Close every connection.
        /// </summary>
        public void Cut()
        {
            while (_Clients.TryTake(out TcpClient? client)) client.Dispose();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Stop.Cancel();
            _Listener.Stop();
            Cut();
            _Stop.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task AcceptAsync()
        {
            CancellationToken token = _Stop.Token;
            try
            {
                while (true)
                {
                    TcpClient near = await _Listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                    TcpClient far = new TcpClient();
                    _Clients.Add(near);
                    _Clients.Add(far);
                    near.NoDelay = true;
                    far.NoDelay = true;
                    await far.ConnectAsync(IPAddress.Loopback, _TargetPort, token).ConfigureAwait(false);
                    _ = CopyAsync(near, far, token);
                    _ = CopyAsync(far, near, token);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException || ex is SocketException)
            {
                // Disposed.
            }
        }

        private static async Task CopyAsync(TcpClient from, TcpClient to, CancellationToken token)
        {
            try
            {
                await from.GetStream().CopyToAsync(to.GetStream(), _BufferBytes, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException || ex is OperationCanceledException || ex is ObjectDisposedException || ex is InvalidOperationException)
            {
                // Cut.
            }
            from.Dispose();
            to.Dispose();
        }

        #endregion
    }
}
