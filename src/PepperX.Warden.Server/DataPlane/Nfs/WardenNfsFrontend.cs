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
    using OpenNFS.Rpc.Security.Kerberos;
    using OpenNFS.Rpc.Transport.Tls;
    using OpenNFS.Server;
    using OpenNFS.Server.Delegations;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Nfs;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;

    /// <summary>
    /// Warden's NFS listener (FP9.1): OpenNFS serving <see cref="WardenNfsFileSystem"/> for NFSv3 (with MOUNT, NLM, and
    /// rpcbind), NFSv4.0, NFSv4.1, and NFSv4.2 on <c>DataPlane.Nfs.Port</c>. RPC-with-TLS (RFC 9289) is offered on every
    /// listener when a certificate is configured and required with <c>DataPlane.Nfs.RequireTls</c>; whether a tenant's
    /// clients must use it is the tenant's setting (F7). Client certificates are accepted at the handshake (chained to
    /// <c>DataPlane.Nfs.ClientCaPemFile</c> when it is set) and identify the caller only when registered on a credential.
    /// Kerberos tickets are accepted as <see cref="WardenNfsKerberosAcceptor"/> says (FP9.2a).
    /// With <c>DataPlane.Nfs.ProxyProtocol</c> on, the listeners take PROXY protocol headers from trusted balancers. The nodes
    /// hold opens and locks (<see cref="WardenNfsStateStore"/>) under a name this server keeps across restarts, so its clients can
    /// reclaim them; the listeners start when the nodes know it. Sessions are kept in this replica.
    /// </summary>
    public sealed class WardenNfsFrontend : IAsyncDisposable, IFileStateHost
    {
        /// <summary>
        /// The file system served.
        /// </summary>
        public WardenNfsFileSystem FileSystem { get; }

        /// <summary>
        /// Says who a caller is.
        /// </summary>
        public WardenNfsAuthenticator Authenticator { get; }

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

        /// <summary>
        /// Opens and lock owners with something held.
        /// </summary>
        public int StateCount
        {
            get
            {
                return State.Count;
            }
        }

        /// <summary>
        /// Opens and locks.
        /// </summary>
        internal WardenNfsStateStore State { get; }

        /// <summary>
        /// Clients that hold NLM locks.
        /// </summary>
        internal WardenNfsLockWatch Locks { get; }

        /// <summary>
        /// Tells NFSv3 clients of a Warden that failed or restarted that their locks are lost.
        /// </summary>
        internal NfsClientNotifier Notifier { get; }

        /// <summary>
        /// The name on the nodes, or null while not registered.
        /// </summary>
        internal string? InstanceId
        {
            get
            {
                return _Instance.InstanceId;
            }
        }

        private const string _Header = "[WardenNfs] ";
        private const string _AnyAddress = "0.0.0.0";
        private const string _ServerName = "PepperX-Warden";
        private const string _ServerScope = "pepperx-warden";
        private const ulong _ServerMinorId = 1;
        private const int _LeaseSeconds = 90;
        private static readonly TimeSpan _StartWait = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan _RestartRetry = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan _NotifyInterval = TimeSpan.FromSeconds(5);
        private readonly NfsListenerSettings _Settings;
        private readonly WardenNfsKerberosAcceptor _Kerberos;
        private readonly LoggingModule? _Logging;
        private readonly FileStateInstanceClient _Instance;
        private readonly WardenNfsIdentity _Identity;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly List<Task> _Tasks = new List<Task>();
        private int _Stopped = 0;
        private OpenNfsServerApplication? _App;
        private X509Certificate2Collection? _ClientCas;

        private WardenNfsFrontend(WardenNfsFileSystem fileSystem, WardenNfsAuthenticator auth, WardenNfsKerberosAcceptor kerberos, NfsListenerSettings settings, NfsNodeClient state, WardenNfsIdentity identity, LoggingModule? logging)
        {
            FileSystem = fileSystem;
            Authenticator = auth;
            _Kerberos = kerberos;
            _Settings = settings;
            _Identity = identity;
            _Logging = logging;
            _Instance = new FileStateInstanceClient(state, FileStateProtocolEnum.Nfs, this, logging);
            State = new WardenNfsStateStore(_Instance, fileSystem.NameOf, fileSystem.NameOfKey, fileSystem.PrincipalAsync, logging);
            Locks = new WardenNfsLockWatch(State, fileSystem, auth.ClientOf, () => _Settings.LockClientTimeoutSeconds, logging);
            fileSystem.Locks = Locks;
            Notifier = new NfsClientNotifier(State, State.ClaimNotificationsAsync, () => settings.ServerHostnames, logging);
        }

        /// <summary>
        /// Start. When no node answers yet, the listeners start as soon as one does.
        /// </summary>
        /// <param name="fileSystem">File system.</param>
        /// <param name="auth">Authenticator.</param>
        /// <param name="kerberos">Decides which Kerberos tickets are accepted.</param>
        /// <param name="settings">Listener settings, read once.</param>
        /// <param name="state">Node client for the calls about opens and locks.</param>
        /// <param name="identity">The server's name on the nodes.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The frontend.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        internal static async Task<WardenNfsFrontend> StartAsync(WardenNfsFileSystem fileSystem, WardenNfsAuthenticator auth, WardenNfsKerberosAcceptor kerberos, NfsListenerSettings settings, NfsNodeClient state, WardenNfsIdentity identity, LoggingModule? logging, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(fileSystem);
            ArgumentNullException.ThrowIfNull(auth);
            ArgumentNullException.ThrowIfNull(kerberos);
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(identity);
            WardenNfsFrontend frontend = new WardenNfsFrontend(fileSystem, auth, kerberos, settings, state, identity, logging);
            try
            {
                frontend.Port = settings.Port;
                frontend.MountPort = settings.EnableV3 ? settings.MountPort : 0;
                frontend.LockManagerPort = settings.EnableV3 ? settings.LockManagerPort : 0;
                frontend._Instance.Start();
                frontend._Tasks.Add(frontend.State.RunAsync(frontend._Stop.Token));
                frontend._Tasks.Add(frontend._Instance.RunReleasesAsync(order => frontend.State.ReleaseAsync(order, frontend._App?.Server), frontend._Stop.Token));
                frontend._Tasks.Add(frontend.Locks.RunAsync(frontend._Stop.Token));
                frontend._Tasks.Add(identity.RunAsync(frontend._Stop.Token));
                frontend._Tasks.Add(frontend.NotifyAsync(frontend._Stop.Token));
                if (!await frontend._Instance.WaitAsync(_StartWait, token).ConfigureAwait(false))
                    logging?.Warn(_Header + "no node answers; NFS starts listening when one does");
            }
            catch
            {
                await frontend.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            return frontend;
        }

        /// <summary>
        /// Stop the listeners. What clients hold stays on the nodes for the length of the lease, so that they can reclaim it when
        /// this server starts again.
        /// </summary>
        /// <returns>Task.</returns>
        public ValueTask DisposeAsync()
        {
            return new ValueTask(StopAsync(true));
        }

        /// <summary>
        /// Stop as if the process had died: the server's name is not given back either.
        /// </summary>
        /// <returns>Task.</returns>
        public Task AbortAsync()
        {
            return StopAsync(false);
        }

        /// <inheritdoc />
        Task<FileStateIdentity> IFileStateHost.IdentifyAsync(string? refused, CancellationToken token)
        {
            return _Identity.IdentifyAsync(refused, token);
        }

        /// <inheritdoc />
        async Task IFileStateHost.RegisteredAsync(FileStateInstance instance, bool again, CancellationToken token)
        {
            if (!again) return;
            // OpenNFS believes its clients still hold what the nodes let go. A new server makes them recover and reclaim.
            _Logging?.Info(_Header + "restarting the NFS listeners, so that clients reclaim their opens and locks");
            await StopListenersAsync().ConfigureAwait(false);
            State.Reset();
        }

        /// <inheritdoc />
        async Task IFileStateHost.ReadyAsync(bool again, CancellationToken token)
        {
            while (true)
            {
                try
                {
                    await StartListenersAsync(token).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
                {
                    await StopListenersAsync().ConfigureAwait(false);
                    if (!again) throw;
                    _Logging?.Warn(_Header + "NFS could not listen again: " + ex.GetBaseException().Message);
                    await Task.Delay(_RestartRetry, token).ConfigureAwait(false);
                }
            }
        }

        private async Task StopAsync(bool clean)
        {
            if (Interlocked.Exchange(ref _Stopped, 1) != 0) return;
            // First the registration, so that nothing the listeners let go of as they stop reaches the nodes.
            bool empty = State.Count == 0;
            await _Instance.StopAsync(clean && empty).ConfigureAwait(false);
            await _Stop.CancelAsync().ConfigureAwait(false);
            foreach (Task task in _Tasks)
            {
                try
                {
                    await task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            await Notifier.DisposeAsync().ConfigureAwait(false);
            await StopListenersAsync().ConfigureAwait(false);
            FileSystem.Locks = null;
            if (clean) await _Identity.ReleaseAsync().ConfigureAwait(false);
            _Stop.Dispose();
        }

        // Clients of this Warden's previous run, and of one that failed: any Warden may serve them now.
        private async Task NotifyAsync(CancellationToken token)
        {
            using (PeriodicTimer timer = new PeriodicTimer(_NotifyInterval))
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    // Not before this Warden serves: a client asks for its locks at once.
                    if (_Instance.InstanceId == null || Volatile.Read(ref _App) == null) continue;
                    try
                    {
                        await Notifier.RunAsync(token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
                    {
                        _Logging?.Warn(_Header + "reading which clients to tell of a failure: " + ex.GetType().Name + ": " + ex.Message);
                    }
                }
            }
        }

        private async Task StopListenersAsync()
        {
            RpcBindPort = 0;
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
            IPAddress bind = ListenAddress(nfs.Hostname);
            if (nfs.TlsConfigured && !String.IsNullOrEmpty(nfs.ClientCaPemFile))
            {
                _ClientCas = new X509Certificate2Collection();
                _ClientCas.ImportFromPemFile(nfs.ClientCaPemFile);
            }

            OpenNfsServerApplication Build(bool rpcBind)
            {
                OpenNfsServerBuilder builder = new OpenNfsServerBuilder()
                    .WithServerName(_ServerName)
                    .WithListenerAddress(bind.ToString())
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
                    .UseStateSettings(new NfsStateSettings
                    {
                        Store = State,
                        InstanceId = WardenNfsStateStore.LibraryInstanceId,
                        LockConflictScope = NfsStateConflictScope.AllInstances,
                        // Told of it in SEQUENCE, a Linux client gives up every lock it holds, not only the released one.
                        ReportRevokedState = false
                    })
                    // None, on purpose: a client reads and opens a delegated file without asking Warden, past permissions, audit, and the
                    // withdrawal of its container, and a node has no way to recall one from here (docs/WARDEN_NFS.md, FP13).
                    .UseDelegationSettings(new NfsDelegationSettings { Enabled = false })
                    // Each Warden has a replay cache of its own: a ticket copied to another Warden starts a context there, but every
                    // call in it is signed with a key that only the ticket's owner and the server know.
                    .UseManagedKerberos(new OpenNfsManagedKerberosMechanismOptions(_Kerberos) { DiagnosticLogger = _Kerberos.OnRefused })
                    .WithServerIdentity(new OpenNfsServerIdentity(_ServerName + "-" + Environment.MachineName, _ServerMinorId, _ServerScope));
                if (nfs.ProxyProtocol.Enabled) builder.UseProxyProtocol(NfsListeners.ProxyProtocolOf(nfs.ProxyProtocol));
                if (nfs.TlsConfigured)
                {
                    RpcTlsServerOptions options = RpcTlsServerOptions.FromPemFiles(nfs.PemCertificateFile!, nfs.PemPrivateKeyFile);
                    options.ClientCertificateMode = RpcTlsClientCertificateMode.Optional;
                    options.ClientCertificateValidator = ValidateClientCertificate;
                    builder.UseTls(options, nfs.RequireTls ? OpenNfsListeners.All : OpenNfsListeners.None);
                }

                return builder.BuildApplication(new OpenNfsServerApplicationOptions
                {
                    ListenerAddress = bind.ToString(),
                    UseSingleNfsPort = true,
                    SingleNfsPort = nfs.Port,
                    MountPort = nfs.MountPort,
                    NlmPort = nfs.LockManagerPort,
                    NsmPort = nfs.NsmPort,
                    EnableNsmUdp = nfs.EnableNsmUdp,
                    EnableRpcBind = rpcBind,
                    RpcBindPort = nfs.RpcBindPort,
                    EnableNfsV3 = nfs.EnableV3,
                    EnableNfs40 = nfs.EnableV40,
                    EnableNfs41 = nfs.EnableV41,
                    EnableNfs42 = nfs.EnableV42,
                    // The NFSv4.0 lease stays at the library's 300 seconds, as on a node (NfsFrontend).
                    Nfs41LeaseTimeSeconds = _LeaseSeconds,
                    Nfs41MaximumIoSize = nfs.MaxIoBytes
                });
            }

            string tls = !nfs.TlsConfigured ? "off" : nfs.RequireTls ? "required" : "offered";
            _App = await NfsListeners.StartAsync(Build, nfs.EnableV3 && nfs.RpcBindPort != 0, ex => _Logging?.Warn(_Header + "rpcbind could not listen on port " + nfs.RpcBindPort
                + " (" + ex.SocketErrorCode + "); NFSv3 clients must mount with port=" + nfs.Port + ",mountport=" + nfs.MountPort + " and use nolock, or set DataPlane.Nfs.RpcBindPort to 0 when the host runs rpcbind"), token).ConfigureAwait(false);

            Port = nfs.Port;
            MountPort = nfs.EnableV3 ? nfs.MountPort : 0;
            LockManagerPort = nfs.EnableV3 ? nfs.LockManagerPort : 0;
            RpcBindPort = _App.RpcBindPort;
            _Logging?.Info(_Header + "NFS listening on " + bind + ":" + Port + " (versions " + String.Join(", ", Versions(nfs)) + ", TLS " + tls + ")"
                + (nfs.EnableV3 ? "; MOUNT on " + MountPort + ", NLM on " + LockManagerPort + (RpcBindPort != 0 ? ", rpcbind on " + RpcBindPort : ", no rpcbind") : String.Empty)
                + (nfs.ProxyProtocol.Enabled ? "; PROXY protocol accepted from " + String.Join(", ", nfs.ProxyProtocol.TrustedProxies) : String.Empty));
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
