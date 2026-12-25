namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Rpc.Generated;
    using OpenNFS.Rpc.RpcBind;
    using OpenNFS.Rpc.RpcMessages;
    using OpenNFS.Rpc.Transport;
    using SyslogLogging;

    /// <summary>
    /// A minimal rpcbind (portmapper v2, rpcbind v3 and v4) on TCP and UDP, answering for the programs this node serves
    /// (NFS, MOUNT, NLM, NSM). OpenNFS ships the rpcbind protocol but no listener, and NFSv3 clients need one: the mount
    /// command looks up MOUNT through it, and Linux's lock manager looks up NLM through it. Registrations come only from
    /// this node; SET and UNSET from the network are answered by the protocol service but change nothing that matters,
    /// because the listener is rebuilt at each start.
    /// </summary>
    public sealed class NfsRpcBindListener : IAsyncDisposable
    {
        #region Private-Members

        private const string _Header = "[NfsRpcBindListener] ";
        private const int _MaxDatagramBytes = 65507;
        private const uint _TcpProtocol = 6;
        private const uint _UdpProtocol = 17;
        private const uint _RpcBindProgram = 100000;
        private const uint _MinRpcBindVersion = 2;
        private const uint _MaxRpcBindVersion = 4;
        private const int _MaxAddressServices = 64;
        private readonly int _Port;
        private readonly List<mapping> _Mappings = new List<mapping>();
        private readonly ConcurrentDictionary<string, RpcBindService> _Services = new ConcurrentDictionary<string, RpcBindService>(StringComparer.Ordinal);
        private readonly LoggingModule? _Logging;
        private readonly TcpListener _Tcp;
        private readonly UdpClient _Udp;
        private readonly CancellationTokenSource _Cts = new CancellationTokenSource();
        private readonly List<Task> _Loops = new List<Task>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Bind the port on TCP and UDP. Throws <see cref="SocketException"/> when either is taken or not permitted.
        /// </summary>
        /// <param name="address">Address to listen on.</param>
        /// <param name="port">Port, normally 111.</param>
        /// <param name="logging">Logging, or null.</param>
        public NfsRpcBindListener(IPAddress address, int port, LoggingModule? logging)
        {
            ArgumentNullException.ThrowIfNull(address);
            _Logging = logging;
            _Port = port;
            for (uint version = _MinRpcBindVersion; version <= _MaxRpcBindVersion; version++)
            {
                _Mappings.Add(new mapping { prog = _RpcBindProgram, vers = version, prot = _TcpProtocol, port = (uint)port });
                _Mappings.Add(new mapping { prog = _RpcBindProgram, vers = version, prot = _UdpProtocol, port = (uint)port });
            }
            _Tcp = new TcpListener(address, port);
            _Tcp.Start();
            try
            {
                _Udp = new UdpClient(new IPEndPoint(address, port));
            }
            catch
            {
                _Tcp.Stop();
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register a program version served over TCP on a port.
        /// </summary>
        /// <param name="program">RPC program number.</param>
        /// <param name="version">Program version.</param>
        /// <param name="port">TCP port.</param>
        public void Register(uint program, uint version, int port)
        {
            lock (_Mappings)
            {
                _Mappings.Add(new mapping { prog = program, vers = version, prot = _TcpProtocol, port = (uint)port });
                _Services.Clear();
            }
        }

        /// <summary>
        /// Start answering.
        /// </summary>
        public void Start()
        {
            _Loops.Add(Task.Run(() => AcceptLoopAsync(_Cts.Token)));
            _Loops.Add(Task.Run(() => DatagramLoopAsync(_Cts.Token)));
        }

        /// <summary>
        /// Stop answering and release the port.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            _Cts.Cancel();
            _Tcp.Stop();
            _Udp.Dispose();
            try
            {
                await Task.WhenAll(_Loops).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException || ex is SocketException)
            {
            }
            _Cts.Dispose();
        }

        #endregion

        #region Private-Methods

        // rpcbind v3 and v4 answer universal addresses, which must carry an address the client can reach: the address it
        // reached this listener on. One protocol service per local address, each with every registration.
        private RpcBindService ServiceFor(IPEndPoint? endpoint, bool remote = false)
        {
            IPAddress address = IPAddress.Loopback;
            if (endpoint != null)
            {
                address = remote ? LocalAddressFor(endpoint.Address) : endpoint.Address;
                if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            }
            string host = address.ToString();
            if (_Services.TryGetValue(host, out RpcBindService? existing)) return existing;
            RpcBindService service = new RpcBindService(host);
            lock (_Mappings)
            {
                foreach (mapping m in _Mappings) service.Register(new mapping { prog = m.prog, vers = m.vers, prot = m.prot, port = m.port });
            }
            if (_Services.Count >= _MaxAddressServices) _Services.Clear();
            return _Services.GetOrAdd(host, service);
        }

        // The local address a reply to this client leaves from (a UDP socket bound to any address does not say).
        private IPAddress LocalAddressFor(IPAddress client)
        {
            IPEndPoint bound = (IPEndPoint)_Udp.Client.LocalEndPoint!;
            if (!bound.Address.Equals(IPAddress.Any) && !bound.Address.Equals(IPAddress.IPv6Any)) return bound.Address;
            try
            {
                using (Socket probe = new Socket(client.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
                {
                    probe.Connect(new IPEndPoint(client, _Port));
                    return ((IPEndPoint)probe.LocalEndPoint!).Address;
                }
            }
            catch (SocketException)
            {
                return IPAddress.Loopback;
            }
        }

        private async Task AcceptLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _Tcp.AcceptTcpClientAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException || ex is SocketException)
                {
                    return;
                }
                _ = Task.Run(() => ServeAsync(client, token), token);
            }
        }

        private async Task ServeAsync(TcpClient client, CancellationToken token)
        {
            using (client)
            {
                RpcTcpTransport transport = new RpcTcpTransport(client.GetStream());
                RpcConnectionInfo connection = new RpcConnectionInfo(RpcTransportProtocol.Tcp, client.Client.RemoteEndPoint as IPEndPoint, client.Client.LocalEndPoint as IPEndPoint);
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        RpcMessageEnvelope call = await transport.ReceiveAsync(token).ConfigureAwait(false);
                        RpcMessageEnvelope received = new RpcMessageEnvelope(call.Header, call.ProcedurePayload, null, connection);
                        await transport.SendAsync(ServiceFor(connection.LocalEndPoint).Dispatch(received), token).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is OperationCanceledException || ex is ObjectDisposedException || ex is InvalidDataException || ex is SocketException)
                {
                }
            }
        }

        private async Task DatagramLoopAsync(CancellationToken token)
        {
            IPEndPoint local = (IPEndPoint)_Udp.Client.LocalEndPoint!;
            while (!token.IsCancellationRequested)
            {
                UdpReceiveResult datagram;
                try
                {
                    datagram = await _Udp.ReceiveAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                    continue;
                }
                if (datagram.Buffer.Length > _MaxDatagramBytes) continue;
                try
                {
                    RpcMessageEnvelope call = RpcMessageCodec.Decode(datagram.Buffer);
                    RpcConnectionInfo connection = new RpcConnectionInfo(RpcTransportProtocol.Udp, datagram.RemoteEndPoint, local);
                    RpcMessageEnvelope reply = ServiceFor(datagram.RemoteEndPoint, true).Dispatch(new RpcMessageEnvelope(call.Header, call.ProcedurePayload, null, connection));
                    if (RpcMessageFactory.IsNoReply(reply)) continue;
                    byte[] encoded = RpcMessageCodec.Encode(reply);
                    await _Udp.SendAsync(encoded, datagram.RemoteEndPoint, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OperationCanceledException) && !(ex is OutOfMemoryException))
                {
                    _Logging?.Debug(_Header + "ignored a datagram from " + datagram.RemoteEndPoint + ": " + ex.Message);
                }
            }
        }

        #endregion
    }
}
