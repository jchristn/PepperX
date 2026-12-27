namespace Test.Shared.FileProtocols
{
    using System;
    using System.Buffers.Binary;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A load balancer that sends a PROXY header, version 1 or 2, before what a client sends to a port of this host.
    /// </summary>
    public sealed class ProxyHeaderRelay : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// The port clients connect to.
        /// </summary>
        public int Port { get; }

        #endregion

        #region Private-Members

        private readonly TcpListener _Listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly int _Target;
        private readonly byte[] _Header;
        private readonly Task _Loop;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Start on a free port.
        /// </summary>
        /// <param name="target">Port of the server.</param>
        /// <param name="client">IPv4 address the header names as the client's.</param>
        /// <param name="version">Header version, 1 or 2.</param>
        public ProxyHeaderRelay(int target, string client, int version)
        {
            _Target = target;
            _Header = version == 1 ? Encoding.ASCII.GetBytes("PROXY TCP4 " + client + " 192.0.2.10 1023 2049\r\n") : Version2(client);
            _Listener.Start();
            Port = ((IPEndPoint)_Listener.LocalEndpoint).Port;
            _Loop = Task.Run(RunAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            await _Stop.CancelAsync().ConfigureAwait(false);
            _Listener.Stop();
            await _Loop.ConfigureAwait(false);
            _Stop.Dispose();
        }

        #endregion

        #region Private-Methods

        private static byte[] Version2(string client)
        {
            using (MemoryStream header = new MemoryStream())
            {
                header.Write(new byte[] { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0A, 0x21, 0x11, 0, 12 });
                header.Write(IPAddress.Parse(client).GetAddressBytes());
                header.Write(IPAddress.Parse("192.0.2.10").GetAddressBytes());
                byte[] ports = new byte[4];
                BinaryPrimitives.WriteUInt16BigEndian(ports, 1023);
                BinaryPrimitives.WriteUInt16BigEndian(ports.AsSpan(2), 2049);
                header.Write(ports);
                return header.ToArray();
            }
        }

        private async Task RunAsync()
        {
            try
            {
                while (true)
                {
                    TcpClient client = await _Listener.AcceptTcpClientAsync(_Stop.Token).ConfigureAwait(false);
                    _ = Task.Run(() => ServeAsync(client));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is SocketException || ex is ObjectDisposedException)
            {
                // Stopped.
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using (client)
                using (TcpClient server = new TcpClient())
                {
                    await server.ConnectAsync(IPAddress.Loopback, _Target, _Stop.Token).ConfigureAwait(false);
                    await server.GetStream().WriteAsync(_Header, _Stop.Token).ConfigureAwait(false);
                    await Task.WhenAny(client.GetStream().CopyToAsync(server.GetStream(), _Stop.Token), server.GetStream().CopyToAsync(client.GetStream(), _Stop.Token)).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is SocketException || ex is IOException || ex is ObjectDisposedException)
            {
                // Either side closed.
            }
        }

        #endregion
    }
}
