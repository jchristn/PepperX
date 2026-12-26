namespace PepperX.Core.Nfs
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
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// PROXY protocol for NFS (FP7.5). OpenNFS does not read PROXY headers, so with <c>Nfs.ProxyProtocol.Enabled</c> each
    /// NFS, MOUNT, and NLM port is this relay: it accepts the client's connection, reads a PROXY v1 or v2 header when the
    /// peer is a trusted proxy, and forwards the bytes both ways to OpenNFS listening on loopback. It remembers which client
    /// address each loopback connection stands for, so export client networks, logs, and analytics see the client, not
    /// the load balancer. Bytes are relayed unchanged, so RPC-with-TLS passes through to OpenNFS. Nothing in it is about NFS:
    /// Warden's SMB listener uses it too (<c>DataPlane.Smb.ProxyProtocol</c>, FP10.6).
    /// </summary>
    public sealed class NfsProxyRelay : IAsyncDisposable
    {
        #region Private-Members

        private const string _Header = "[NfsProxyRelay] ";
        private const int _BufferBytes = 65536;
        private const int _V2SignatureBytes = 12;
        private const int _V2FixedBytes = 16;
        private const int _V1MaxBytes = 107;
        private const int _V2MaxAddressBytes = 65535;
        private const byte _V2Version = 0x20;
        private const byte _V2CommandProxy = 0x01;
        private const byte _FamilyInet = 0x10;
        private const byte _FamilyInet6 = 0x20;
        private const int _Inet4AddressBytes = 12;
        private const int _Inet6AddressBytes = 36;
        private const int _IPv4Bytes = 4;
        private const int _IPv6Bytes = 16;
        private static readonly byte[] _V2Signature = new byte[] { 0x0D, 0x0A, 0x0D, 0x0A, 0x00, 0x0D, 0x0A, 0x51, 0x55, 0x49, 0x54, 0x0A };
        private static readonly byte[] _V1Signature = Encoding.ASCII.GetBytes("PROXY ");
        private readonly ProxyProtocolSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly List<IPNetwork> _Trusted = new List<IPNetwork>();
        private readonly List<TcpListener> _Listeners = new List<TcpListener>();
        private readonly ConcurrentDictionary<int, IPAddress> _ClientsByLoopbackPort = new ConcurrentDictionary<int, IPAddress>();
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly List<Task> _AcceptLoops = new List<Task>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">PROXY protocol settings.</param>
        /// <param name="logging">Logging, or null.</param>
        public NfsProxyRelay(ProxyProtocolSettings settings, LoggingModule? logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            foreach (string entry in settings.TrustedProxies)
            {
                if (NfsExportService.TryParseNetwork(entry, out IPNetwork network)) _Trusted.Add(network);
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Relay a public port to a loopback port.
        /// </summary>
        /// <param name="address">Address to listen on.</param>
        /// <param name="publicPort">The port clients connect to.</param>
        /// <param name="loopbackPort">The port OpenNFS listens on at 127.0.0.1.</param>
        public void Relay(IPAddress address, int publicPort, int loopbackPort)
        {
            TcpListener listener = new TcpListener(address, publicPort);
            listener.Start();
            _Listeners.Add(listener);
            _AcceptLoops.Add(Task.Run(() => AcceptLoopAsync(listener, loopbackPort, _Cts.Token)));
        }

        /// <summary>
        /// The client a connection OpenNFS sees stands for: the address from the PROXY header, or the peer's own address.
        /// Null when the endpoint is not one of this relay's loopback connections.
        /// </summary>
        /// <param name="remote">The remote endpoint OpenNFS sees.</param>
        /// <returns>Client address, or null.</returns>
        public IPAddress? ClientOf(IPEndPoint? remote)
        {
            if (remote == null) return null;
            if (!IPAddress.IsLoopback(remote.Address)) return remote.Address;
            return _ClientsByLoopbackPort.TryGetValue(remote.Port, out IPAddress? client) ? client : remote.Address;
        }

        /// <summary>
        /// Stop relaying and close every connection.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            _Cts.Cancel();
            foreach (TcpListener listener in _Listeners)
            {
                try
                {
                    listener.Stop();
                }
                catch (SocketException)
                {
                }
            }
            try
            {
                await Task.WhenAll(_AcceptLoops).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException || ex is SocketException)
            {
            }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task AcceptLoopAsync(TcpListener listener, int loopbackPort, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException || ex is SocketException)
                {
                    return;
                }
                _ = Task.Run(() => ServeAsync(client, loopbackPort, token), token);
            }
        }

        private async Task ServeAsync(TcpClient client, int loopbackPort, CancellationToken token)
        {
            using (client)
            using (TcpClient upstream = new TcpClient(AddressFamily.InterNetwork))
            {
                int localPort = 0;
                try
                {
                    client.NoDelay = true;
                    NetworkStream downstream = client.GetStream();
                    IPEndPoint peer = (IPEndPoint)client.Client.RemoteEndPoint!;
                    IPAddress address = peer.Address.IsIPv4MappedToIPv6 ? peer.Address.MapToIPv4() : peer.Address;
                    byte[] pending = Array.Empty<byte>();
                    if (_Settings.Enabled && IsTrusted(address))
                    {
                        ProxyHeaderResult header = await ReadHeaderAsync(downstream, token).ConfigureAwait(false);
                        if (header.Address != null) address = header.Address;
                        pending = header.Remainder;
                    }

                    upstream.NoDelay = true;
                    await upstream.ConnectAsync(IPAddress.Loopback, loopbackPort, token).ConfigureAwait(false);
                    localPort = ((IPEndPoint)upstream.Client.LocalEndPoint!).Port;
                    _ClientsByLoopbackPort[localPort] = address;
                    NetworkStream toServer = upstream.GetStream();
                    if (pending.Length > 0) await toServer.WriteAsync(pending, token).ConfigureAwait(false);
                    using (CancellationTokenSource pair = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        Task up = PumpAsync(downstream, toServer, pair.Token);
                        Task down = PumpAsync(toServer, downstream, pair.Token);
                        await Task.WhenAny(up, down).ConfigureAwait(false);
                        pair.Cancel();
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException || ex is SocketException || ex is System.IO.IOException || ex is InvalidOperationException)
                {
                    _Logging?.Debug(_Header + "connection closed: " + ex.Message);
                }
                finally
                {
                    if (localPort != 0) _ClientsByLoopbackPort.TryRemove(localPort, out _);
                }
            }
        }

        private static async Task PumpAsync(NetworkStream from, NetworkStream to, CancellationToken token)
        {
            byte[] buffer = new byte[_BufferBytes];
            try
            {
                while (true)
                {
                    int read = await from.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (read <= 0) return;
                    await to.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException || ex is SocketException || ex is System.IO.IOException)
            {
            }
        }

        private bool IsTrusted(IPAddress address)
        {
            foreach (IPNetwork network in _Trusted)
            {
                if (network.Contains(address)) return true;
            }
            return false;
        }

        // Read a PROXY header if the connection starts with one; bytes read that are not a header are returned to forward.
        private async Task<ProxyHeaderResult> ReadHeaderAsync(NetworkStream stream, CancellationToken token)
        {
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(_Settings.HeaderTimeoutMs);
                byte[] first = new byte[_V2FixedBytes];
                int have = await ReadSomeAsync(stream, first, 0, _V1Signature.Length, timeout.Token).ConfigureAwait(false);
                if (have < _V1Signature.Length) return new ProxyHeaderResult(null, first.AsSpan(0, have).ToArray());
                if (first.AsSpan(0, _V1Signature.Length).SequenceEqual(_V1Signature)) return await ReadV1Async(stream, first, have, timeout.Token).ConfigureAwait(false);
                if (!first.AsSpan(0, _V1Signature.Length).SequenceEqual(_V2Signature.AsSpan(0, _V1Signature.Length))) return new ProxyHeaderResult(null, first.AsSpan(0, have).ToArray());
                have += await ReadSomeAsync(stream, first, have, _V2FixedBytes - have, timeout.Token).ConfigureAwait(false);
                if (have < _V2FixedBytes || !first.AsSpan(0, _V2SignatureBytes).SequenceEqual(_V2Signature)) throw new InvalidOperationException("Malformed PROXY v2 header.");
                if ((first[12] & 0xF0) != _V2Version) throw new InvalidOperationException("Unsupported PROXY header version.");
                int length = BinaryPrimitives.ReadUInt16BigEndian(first.AsSpan(14));
                if (length > _V2MaxAddressBytes) throw new InvalidOperationException("PROXY v2 address block too long.");
                byte[] body = new byte[length];
                if (await ReadSomeAsync(stream, body, 0, length, timeout.Token).ConfigureAwait(false) < length) throw new InvalidOperationException("Truncated PROXY v2 header.");
                if ((first[12] & 0x0F) != _V2CommandProxy) return new ProxyHeaderResult(null, Array.Empty<byte>());
                byte family = (byte)(first[13] & 0xF0);
                if (family == _FamilyInet && length >= _Inet4AddressBytes) return new ProxyHeaderResult(new IPAddress(body.AsSpan(0, _IPv4Bytes)), Array.Empty<byte>());
                if (family == _FamilyInet6 && length >= _Inet6AddressBytes)
                {
                    IPAddress v6 = new IPAddress(body.AsSpan(0, _IPv6Bytes));
                    return new ProxyHeaderResult(v6.IsIPv4MappedToIPv6 ? v6.MapToIPv4() : v6, Array.Empty<byte>());
                }
                return new ProxyHeaderResult(null, Array.Empty<byte>());
            }
        }

        private static async Task<ProxyHeaderResult> ReadV1Async(NetworkStream stream, byte[] first, int have, CancellationToken token)
        {
            byte[] line = new byte[_V1MaxBytes];
            Array.Copy(first, line, have);
            int length = have;
            while (length < 2 || line[length - 2] != (byte)'\r' || line[length - 1] != (byte)'\n')
            {
                if (length >= _V1MaxBytes) throw new InvalidOperationException("PROXY v1 header too long.");
                if (await ReadSomeAsync(stream, line, length, 1, token).ConfigureAwait(false) < 1) throw new InvalidOperationException("Truncated PROXY v1 header.");
                length++;
            }
            string[] parts = Encoding.ASCII.GetString(line, 0, length - 2).Split(' ');
            if (parts.Length >= 3 && (parts[1] == "TCP4" || parts[1] == "TCP6") && IPAddress.TryParse(parts[2], out IPAddress? source))
                return new ProxyHeaderResult(source.IsIPv4MappedToIPv6 ? source.MapToIPv4() : source, Array.Empty<byte>());
            return new ProxyHeaderResult(null, Array.Empty<byte>());
        }

        private static async Task<int> ReadSomeAsync(NetworkStream stream, byte[] buffer, int offset, int count, CancellationToken token)
        {
            int total = 0;
            while (total < count)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(offset + total, count - total), token).ConfigureAwait(false);
                if (read <= 0) break;
                total += read;
            }
            return total;
        }

        #endregion
    }
}
