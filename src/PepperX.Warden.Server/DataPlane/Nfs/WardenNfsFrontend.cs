namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Security;
    using System.Net.Sockets;
    using System.Security.Cryptography.X509Certificates;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Rpc.Transport.Tls;
    using OpenNFS.Server;
    using OpenNFS.Server.State;
    using PepperX.Core.Nfs;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;

    /// <summary>
    /// Warden's NFS listener (FP9.1): OpenNFS serving <see cref="WardenNfsFileSystem"/> for NFSv3 (with MOUNT, NLM, and
    /// rpcbind), NFSv4.0, NFSv4.1, and NFSv4.2 on <c>DataPlane.Nfs.Port</c>. RPC-with-TLS (RFC 9289) is offered on every
    /// listener when a certificate is configured and required with <c>DataPlane.Nfs.RequireTls</c>; whether a tenant's
    /// clients must use it is the tenant's setting (F7). Client certificates are accepted at the handshake (chained to
    /// <c>DataPlane.Nfs.ClientCaPemFile</c> when it is set) and identify the caller only when registered on a credential.
    /// With <c>DataPlane.Nfs.ProxyProtocol</c> on, the listeners take PROXY protocol headers from trusted balancers. NFS state
    /// (opens, locks, sessions) is kept in this replica.
    /// </summary>
    public sealed class WardenNfsFrontend : IAsyncDisposable
    {
        /// <summary>
        /// The file system served.
        /// </summary>
        public WardenNfsFileSystem FileSystem { get; }

        /// <summary>
        /// NFS port.
        /// </summary>
        public int Port { get; private set; }

        /// <summary>
        /// MOUNT port, or 0 without NFSv3.
        /// </summary>
        public int MountPort { get; private set; }

        /// <summary>
        /// NLM port, or 0 without NFSv3.
        /// </summary>
        public int LockManagerPort { get; private set; }

        /// <summary>
        /// rpcbind port, or 0 when not listening.
        /// </summary>
        public int RpcBindPort { get; private set; }

        private const string _Header = "[WardenNfs] ";
        private const string _AnyAddress = "0.0.0.0";
        private const string _LoopbackAddress = "127.0.0.1";
        private const string _ServerName = "PepperX-Warden";
        private const string _ServerScope = "pepperx-warden";
        private const ulong _ServerMinorId = 1;
        private const uint _NfsProgram = 100003;
        private const uint _MountProgram = 100005;
        private const uint _NlmProgram = 100021;
        private const uint _NsmProgram = 100024;
        private const uint _NfsV3 = 3;
        private const uint _NfsV4 = 4;
        private const uint _MountV1 = 1;
        private const uint _MountV3 = 3;
        private const uint _NlmV1 = 1;
        private const uint _NlmV3 = 3;
        private const uint _NlmV4 = 4;
        private const uint _NsmV1 = 1;
        private const int _LeaseSeconds = 90;
        private readonly NfsListenerSettings _Settings;
        private readonly WardenNfsAuthenticator _Auth;
        private readonly LoggingModule? _Logging;
        private OpenNfsServerApplication? _App;
        private NfsProxyRelay? _Relay;
        private NfsRpcBindListener? _RpcBind;
        private X509Certificate2Collection? _ClientCas;

        private WardenNfsFrontend(WardenNfsFileSystem fileSystem, WardenNfsAuthenticator auth, NfsListenerSettings settings, LoggingModule? logging)
        {
            FileSystem = fileSystem;
            _Auth = auth;
            _Settings = settings;
            _Logging = logging;
        }

        /// <summary>
        /// Start the listeners.
        /// </summary>
        /// <param name="fileSystem">File system.</param>
        /// <param name="auth">Authenticator; told how to find clients behind a PROXY-protocol relay.</param>
        /// <param name="settings">Listener settings, read once.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The running frontend.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public static async Task<WardenNfsFrontend> StartAsync(WardenNfsFileSystem fileSystem, WardenNfsAuthenticator auth, NfsListenerSettings settings, LoggingModule? logging, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(fileSystem);
            ArgumentNullException.ThrowIfNull(auth);
            ArgumentNullException.ThrowIfNull(settings);
            WardenNfsFrontend frontend = new WardenNfsFrontend(fileSystem, auth, settings, logging);
            try
            {
                await frontend.StartListenersAsync(token).ConfigureAwait(false);
            }
            catch
            {
                await frontend.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            return frontend;
        }

        /// <summary>
        /// Stop the listeners.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            if (_Relay != null)
            {
                await _Relay.DisposeAsync().ConfigureAwait(false);
                _Relay = null;
            }

            if (_RpcBind != null)
            {
                await _RpcBind.DisposeAsync().ConfigureAwait(false);
                _RpcBind = null;
            }

            if (_App != null)
            {
                try
                {
                    await _App.StopAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    _Logging?.Warn(_Header + "stopping NFS: " + ex.Message);
                }

                await _App.DisposeAsync().ConfigureAwait(false);
                _App = null;
            }
        }

        private async Task StartListenersAsync(CancellationToken token)
        {
            NfsListenerSettings nfs = _Settings;
            bool relay = nfs.ProxyProtocol.Enabled;
            IPAddress bind = ListenAddress(nfs.Hostname);
            string listen = relay ? _LoopbackAddress : bind.ToString();
            OpenNfsServerBuilder builder = new OpenNfsServerBuilder()
                .WithServerName(_ServerName)
                .WithListenerAddress(listen)
                .WithMaximumConnections(nfs.MaxConnections)
                .WithMaximumIoSize(nfs.MaxIoBytes)
                .UseFileSystem(FileSystem)
                .UseExportProvider(FileSystem)
                .UseMountAuthorization(FileSystem)
                .UseFileHandleProvider(FileSystem)
                .UseAttributeMutation(FileSystem)
                .UseIdMapper(FileSystem)
                .UseWriteVerifierProvider(FileSystem)
                .UseLocking(FileSystem)
                .UseStateSettings(new NfsStateSettings { LockConflictScope = NfsStateConflictScope.AllInstances })
                .WithServerIdentity(new OpenNfsServerIdentity(_ServerName + "-" + Environment.MachineName, _ServerMinorId, _ServerScope));
            string tls = "off";
            if (nfs.TlsConfigured)
            {
                RpcTlsServerOptions options = RpcTlsServerOptions.FromPemFiles(nfs.PemCertificateFile!, nfs.PemPrivateKeyFile);
                options.ClientCertificateMode = RpcTlsClientCertificateMode.Optional;
                if (!String.IsNullOrEmpty(nfs.ClientCaPemFile))
                {
                    _ClientCas = new X509Certificate2Collection();
                    _ClientCas.ImportFromPemFile(nfs.ClientCaPemFile);
                }

                options.ClientCertificateValidator = ValidateClientCertificate;
                builder.UseTls(options, nfs.RequireTls ? OpenNfsListeners.All : OpenNfsListeners.None);
                tls = nfs.RequireTls ? "required" : "offered";
            }

            OpenNfsServerApplicationOptions app = new OpenNfsServerApplicationOptions
            {
                ListenerAddress = listen,
                UseSingleNfsPort = true,
                SingleNfsPort = relay ? 0 : nfs.Port,
                MountPort = relay ? 0 : nfs.MountPort,
                NlmPort = relay ? 0 : nfs.LockManagerPort,
                NsmPort = 0,
                EnableNfsV3 = nfs.EnableV3,
                EnableNfs40 = nfs.EnableV40,
                EnableNfs41 = nfs.EnableV41,
                EnableNfs42 = nfs.EnableV42,
                Nfs41LeaseTimeSeconds = _LeaseSeconds,
                Nfs41MaximumIoSize = nfs.MaxIoBytes
            };
            _App = builder.BuildApplication(app);
            await _App.StartAsync(token).ConfigureAwait(false);

            Port = nfs.Port;
            MountPort = nfs.EnableV3 ? nfs.MountPort : 0;
            LockManagerPort = nfs.EnableV3 ? nfs.LockManagerPort : 0;
            if (relay)
            {
                _Relay = new NfsProxyRelay(nfs.ProxyProtocol, _Logging);
                _Relay.Relay(bind, nfs.Port, _App.SingleNfsPort);
                if (nfs.EnableV3)
                {
                    _Relay.Relay(bind, nfs.MountPort, _App.MountPort);
                    _Relay.Relay(bind, nfs.LockManagerPort, _App.NlmPort);
                }

                _Auth.ClientAddressResolver = _Relay.ClientOf;
            }

            if (nfs.EnableV3 && nfs.RpcBindPort != 0) StartRpcBind(bind, nfs.RpcBindPort);
            _Logging?.Info(_Header + "NFS listening on " + bind + ":" + Port + " (versions " + String.Join(", ", Versions(nfs)) + ", TLS " + tls + ")"
                + (nfs.EnableV3 ? "; MOUNT on " + MountPort + ", NLM on " + LockManagerPort + (RpcBindPort != 0 ? ", rpcbind on " + RpcBindPort : ", no rpcbind") : String.Empty)
                + (relay ? "; PROXY protocol accepted from " + String.Join(", ", nfs.ProxyProtocol.TrustedProxies) : String.Empty));
        }

        // A client certificate is accepted at the handshake when it chains to the configured client CA, or always when none
        // is configured; it identifies the caller only if registered (checked on each call).
        private bool ValidateClientCertificate(RpcTlsClientCertificateValidationContext context)
        {
            X509Certificate2Collection? roots = _ClientCas;
            if (roots == null || roots.Count == 0) return true;
            using (X509Chain chain = new X509Chain())
            {
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.CustomTrustStore.AddRange(roots);
                bool valid = chain.Build(context.Certificate);
                if (!valid) _Logging?.Info(_Header + "refused a TLS client certificate from " + (context.RemoteEndpoint ?? "unknown") + ": it does not chain to DataPlane.Nfs.ClientCaPemFile");
                return valid;
            }
        }

        private void StartRpcBind(IPAddress bind, int port)
        {
            try
            {
                NfsRpcBindListener listener = new NfsRpcBindListener(bind, port, _Logging);
                listener.Register(_NfsProgram, _NfsV3, Port);
                if (_Settings.EnableV40 || _Settings.EnableV41 || _Settings.EnableV42) listener.Register(_NfsProgram, _NfsV4, Port);
                listener.Register(_MountProgram, _MountV1, MountPort);
                listener.Register(_MountProgram, _MountV3, MountPort);
                listener.Register(_NlmProgram, _NlmV1, LockManagerPort);
                listener.Register(_NlmProgram, _NlmV3, LockManagerPort);
                listener.Register(_NlmProgram, _NlmV4, LockManagerPort);
                if (_App != null && _App.NsmPort != 0) listener.Register(_NsmProgram, _NsmV1, _App.NsmPort);
                listener.Start();
                _RpcBind = listener;
                RpcBindPort = port;
            }
            catch (SocketException ex)
            {
                _Logging?.Warn(_Header + "rpcbind could not listen on port " + port + " (" + ex.SocketErrorCode + "); NFSv3 clients must mount with port=" + Port
                    + ",mountport=" + MountPort + " and use nolock, or set DataPlane.Nfs.RpcBindPort to 0 when the host runs rpcbind");
            }
        }

        private static IPAddress ListenAddress(string hostname)
        {
            if (String.IsNullOrEmpty(hostname) || hostname == "*" || hostname == "+") return IPAddress.Parse(_AnyAddress);
            if (IPAddress.TryParse(hostname, out IPAddress? parsed)) return parsed;
            IPAddress? resolved = Dns.GetHostAddresses(hostname).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return resolved ?? throw new InvalidOperationException("DataPlane.Nfs.Hostname '" + hostname + "' does not resolve to an IPv4 address.");
        }

        private static List<string> Versions(NfsListenerSettings nfs)
        {
            List<string> versions = new List<string>();
            if (nfs.EnableV3) versions.Add("3");
            if (nfs.EnableV40) versions.Add("4.0");
            if (nfs.EnableV41) versions.Add("4.1");
            if (nfs.EnableV42) versions.Add("4.2");
            return versions;
        }
    }
}
