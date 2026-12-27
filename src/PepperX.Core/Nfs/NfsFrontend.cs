namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Rpc.Transport.Tls;
    using OpenNFS.Server;
    using OpenNFS.Server.Delegations;
    using OpenNFS.Server.State;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// NFS on a node (FP7): OpenNFS serving <see cref="PepperXNfsFileSystem"/>, with locks, opens, and grace in the shared
    /// file state (FP5), an rpcbind for NFSv3 clients, and an optional PROXY protocol relay. Started when
    /// <c>Nfs.Enabled</c> is true; every setting needs a restart.
    /// </summary>
    public sealed class NfsFrontend : IAsyncDisposable, IFileHoldReleaser
    {
        #region Public-Members

        /// <summary>
        /// The file system OpenNFS serves.
        /// </summary>
        public PepperXNfsFileSystem FileSystem { get; }

        /// <summary>
        /// The port NFS clients connect to.
        /// </summary>
        public int Port { get; private set; }

        /// <summary>
        /// The port MOUNT listens on, or 0 when NFSv3 is off.
        /// </summary>
        public int MountPort { get; private set; }

        /// <summary>
        /// The port NLM listens on, or 0 when NFSv3 is off.
        /// </summary>
        public int LockManagerPort { get; private set; }

        /// <summary>
        /// The rpcbind port, or 0 when rpcbind is off or could not bind.
        /// </summary>
        public int RpcBindPort { get; private set; }

        /// <summary>
        /// Open NFS connections (NFS, MOUNT, and lock manager) of this process.
        /// </summary>
        public long ActiveConnectionCount
        {
            get
            {
                return _Connections.Count;
            }
        }

        /// <summary>
        /// Times the listeners started again because this node's NFS instance lease lapsed while it ran.
        /// </summary>
        public int LapsedRestarts
        {
            get
            {
                return Volatile.Read(ref _LapsedRestarts);
            }
        }

        #endregion

        #region Private-Members

        private static readonly TimeSpan _FirstRestartDelay = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan _LongestRestartDelay = TimeSpan.FromSeconds(15);
        // Held while the listeners are replaced or stopped.
        private readonly SemaphoreSlim _ListenGate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _Ending = new CancellationTokenSource();
        private int _LapsedRestarts = 0;
        private int _Restarting = 0;
        private const string _Header = "[NfsFrontend] ";
        private const string _AnyAddress = "0.0.0.0";
        private const int _MinLeaseSeconds = 10;
        private const int _MaxLeaseSeconds = 3600;
        // Recalls are sent at once (NfsCachingGrantHolder); this finds one whose notification was lost.
        private static readonly TimeSpan _RecallPollInterval = TimeSpan.FromSeconds(5);
        private const string _ServerScope = "pepperx";
        private const ulong _ServerMinorId = 1;
        private readonly PepperXSettings _Settings;
        private readonly FileStateService _FileState;
        private readonly FileDataService _Data;
        private readonly string _NodeId;
        private readonly LoggingModule? _Logging;
        private readonly NfsConnectionCounter _Connections = new NfsConnectionCounter();
        private OpenNfsServerApplication? _App;

        #endregion

        #region Constructors-and-Factories

        private NfsFrontend(PepperXNfsFileSystem fileSystem, PepperXSettings settings, FileStateService fileState, FileDataService data, string nodeId, LoggingModule? logging)
        {
            FileSystem = fileSystem;
            _Settings = settings;
            _FileState = fileState;
            _Data = data;
            _NodeId = nodeId;
            _Logging = logging;
        }

        /// <summary>
        /// Build and start NFS: settle the file handle secret, hand state a restarted node left behind to a grace period,
        /// register this node's NFS instance, and open the listeners.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="db">Metadata driver, which holds the file handle secret when none is configured; null keeps a secret for this process only.</param>
        /// <param name="files">Filesystem API service.</param>
        /// <param name="data">File data path.</param>
        /// <param name="exports">NFS exports.</param>
        /// <param name="fileState">Shared file state.</param>
        /// <param name="nodeId">This node's ID, the NFS state instance ID.</param>
        /// <param name="recorder">Analytics recorder, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="handles">Open handles, which keep a file removed while open, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The running frontend.</returns>
        public static async Task<NfsFrontend> StartAsync(
            PepperXSettings settings,
            IMetadataDatabaseDriver? db,
            FileSystemApiService files,
            FileDataService data,
            NfsExportService exports,
            FileStateService fileState,
            string nodeId,
            NfsRequestRecorder? recorder,
            LoggingModule? logging,
            FsHandleService? handles = null,
            CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(fileState);
            byte[] secret = await FileHandleSecretAsync(settings, db, token).ConfigureAwait(false);
            PepperXNfsFileSystem fileSystem = new PepperXNfsFileSystem(files, data, exports, settings, secret, logging, handles) { Recorder = recorder };
            NfsFrontend frontend = new NfsFrontend(fileSystem, settings, fileState, data, nodeId, logging);
            try
            {
                await frontend.StartListenersAsync(token).ConfigureAwait(false);
                fileState.NfsInstanceLapsed = frontend.OnInstanceLapsed;
            }
            catch
            {
                await frontend.DisposeAsync().ConfigureAwait(false);
                throw;
            }
            return frontend;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Resolve an NFS state file key to the object it names, for the shared state store's per-object lookups. Keys are
        /// <see cref="NfsStateFileKeys.Create(NfsFileHandleIdentity)"/> of <see cref="PepperXNfsFileSystem.IdentityOf"/>, the
        /// same keys the filesystem API's locks use.
        /// </summary>
        /// <param name="fileKey">State file key.</param>
        /// <returns>The object, or null for a key that is not PepperX's.</returns>
        public static FileStateObjectReference? ResolveStateFileKey(string fileKey)
        {
            if (String.IsNullOrEmpty(fileKey) || !fileKey.StartsWith(_StateKeyPrefix, StringComparison.Ordinal)) return null;
            string value = fileKey.Substring(_StateKeyPrefix.Length);
            int slash = value.LastIndexOf('/');
            if (slash <= 0) return null;
            if (!Int64.TryParse(value.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long objectId)) return null;
            return new FileStateObjectReference(value.Substring(0, slash), objectId);
        }

        /// <inheritdoc />
        public async Task<string?> ReleaseAsync(FileHoldRecord hold, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(hold);
            if (NfsV4Holds.IsInMemory(hold))
            {
                OpenNfsServer? server = _App?.Server;
                if (server == null) return "This node cannot release what an NFSv4 client holds now: its NFS server is starting.";
                NfsStateRevocationResult revoked = hold.Kind == FileHoldKindEnum.Open
                    ? await server.RevokeOpenAsync(hold.OpenKey!, token).ConfigureAwait(false)
                    : await server.RevokeLocksAsync(hold.ClientKey, hold.Lock!.Owner, hold.Lock.FileKey, token).ConfigureAwait(false);
                // The store has let go of it too, and of the locks taken through an open. Its owner may hold a new lock by now.
                if (revoked.Any) return null;
            }
            return await _FileState.ReleaseInStoreAsync(hold, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Stop the listeners. Uncommitted writes stay in the file data path, which commits them when it is disposed.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            _FileState.NfsInstanceLapsed = null;
            _Ending.Cancel();
            await _ListenGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await StopListenersAsync().ConfigureAwait(false);
            }
            finally
            {
                _ListenGate.Release();
            }
            _Connections.Dispose();
        }

        #endregion

        #region Private-Methods

        private void OnInstanceLapsed()
        {
            if (Interlocked.Exchange(ref _Restarting, 1) != 0) return;
            _ = Task.Run(RestartLapsedAsync);
        }

        // What the clients of this node hold is, or is about to be, in reclaim records. A new server makes them find out and reclaim
        // it, exactly as after a restart of the node; the old one would go on granting under a lease that nobody honors.
        private async Task RestartLapsedAsync()
        {
            bool held = false;
            try
            {
                await _ListenGate.WaitAsync(_Ending.Token).ConfigureAwait(false);
                held = true;
                _Logging?.Warn(_Header + "the lease of this node's NFS instance lapsed; every NFS connection is closed and the listeners start again, so clients reclaim their locks in the grace period");
                TimeSpan delay = _FirstRestartDelay;
                while (true)
                {
                    await StopListenersAsync().ConfigureAwait(false);
                    _Ending.Token.ThrowIfCancellationRequested();
                    try
                    {
                        await StartListenersAsync(_Ending.Token).ConfigureAwait(false);
                        break;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
                    {
                        _Logging?.Warn(_Header + "NFS could not start again: " + ex.GetBaseException().Message + "; next try in " + delay.TotalSeconds + " seconds");
                    }
                    await Task.Delay(delay, _Ending.Token).ConfigureAwait(false);
                    delay = delay * 2 < _LongestRestartDelay ? delay * 2 : _LongestRestartDelay;
                }
                Interlocked.Increment(ref _LapsedRestarts);
            }
            catch (OperationCanceledException)
            {
                // The frontend stops.
            }
            finally
            {
                Interlocked.Exchange(ref _Restarting, 0);
                if (held) _ListenGate.Release();
            }
        }

        private async Task StopListenersAsync()
        {
            _FileState.RemoveReleaser(_NodeId);
            _FileState.NfsCaching.SendHere = null;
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

        private static readonly string _StateKeyPrefix = StateKeyPrefix();

        private static string StateKeyPrefix()
        {
            const string probe = "x";
            string key = NfsStateFileKeys.Create(new NfsFileHandleIdentity(PepperXNfsFileSystem.IdentityScheme, probe));
            return key.Substring(0, key.Length - probe.Length);
        }

        private static async Task<byte[]> FileHandleSecretAsync(PepperXSettings settings, IMetadataDatabaseDriver? db, CancellationToken token)
        {
            byte[]? configured = settings.Nfs.DecodeFileHandleSecret();
            if (configured != null) return configured;
            byte[] candidate = RandomNumberGenerator.GetBytes(NfsSettings.FileHandleSecretBytes);
            INfsExportMethods? methods = db?.NfsExports;
            if (methods == null) return candidate;
            return await methods.ReadOrCreateFileHandleSecretAsync(candidate, token).ConfigureAwait(false);
        }

        private async Task StartListenersAsync(CancellationToken token)
        {
            NfsSettings nfs = _Settings.Nfs;
            IClusterNfsStateStore store = _FileState.Nfs;
            store.FileKeyResolver ??= ResolveStateFileKey;
            TimeSpan grace = TimeSpan.FromSeconds(nfs.GracePeriodSeconds);

            // A node that comes back under its ID left opens and locks in the shared store; clients reclaim them in grace.
            if (await store.HasInstanceStateAsync(_NodeId, token).ConfigureAwait(false))
            {
                NfsClusterGraceCoordinator coordinator = new NfsClusterGraceCoordinator(store, grace);
                NfsGracePeriod period = await coordinator.ReportInstanceRestartedAsync(_NodeId, grace, token).ConfigureAwait(false);
                FileStateTelemetry.RecordGracePeriod();
                _Logging?.Warn(_Header + "NFS state from this node's previous run is held for reclaim until " + period.EndsUtc.UtcDateTime.ToString("o", CultureInfo.InvariantCulture));
            }
            await _FileState.RegisterNfsInstanceAsync(_NodeId, token).ConfigureAwait(false);

            IPAddress bind = ListenAddress(nfs.Hostname);
            int lease = Math.Clamp(_Settings.Files.LockLeaseSeconds, _MinLeaseSeconds, _MaxLeaseSeconds);
            OpenNfsServerApplication Build(bool rpcBind)
            {
                NfsStateSettings state = new NfsStateSettings
                {
                    Store = new NfsStateRecorder(store, FileSystem),
                    InstanceId = _NodeId,
                    GracePeriod = grace,
                    LockConflictScope = NfsStateConflictScope.AllInstances,
                    // Told of it in SEQUENCE, a Linux client gives up every lock it holds, not only the released one.
                    ReportRevokedState = false
                };

                OpenNfsServerBuilder builder = new OpenNfsServerBuilder()
                    .WithServerName(Constants.ProductName)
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
                    .UseStateStoreLocking()
                    .UseStateSettings(state)
                    // Read delegations only. OpenNFS cannot revoke one delegation at a time of ours, which is what bounds how long a
                    // write waits, and answers for a file somebody else writes only within one server.
                    .UseDelegationSettings(new NfsDelegationSettings
                    {
                        Enabled = true,
                        AllowReadDelegations = true,
                        AllowWriteDelegations = false,
                        RemoteRecallPollInterval = _RecallPollInterval
                    })
                    .WithServerIdentity(new OpenNfsServerIdentity(Constants.ProductName + "-" + _NodeId, _ServerMinorId, _ServerScope));
                if (nfs.ProxyProtocol.Enabled) builder.UseProxyProtocol(NfsListeners.ProxyProtocolOf(nfs.ProxyProtocol));
                if (nfs.Tls.Configured)
                {
                    RpcTlsServerOptions options = RpcTlsServerOptions.FromPemFiles(nfs.Tls.PemCertificateFile!, nfs.Tls.PemPrivateKeyFile);
                    builder.UseTls(options, nfs.Tls.Required ? OpenNfsListeners.All : OpenNfsListeners.None);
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
                    // The NFSv4.0 lease stays at the library's 300 seconds: OpenNFS 0.4.0 does not count a READ or WRITE as a renewal, so a
                    // client that is busy with one file loses its locks when the lease ends, and a shorter lease ends sooner.
                    Nfs41LeaseTimeSeconds = lease,
                    Nfs41MaximumIoSize = nfs.MaxIoBytes
                });
            }

            string tls = !nfs.Tls.Configured ? "off" : nfs.Tls.Required ? "required" : "available";
            _App = await NfsListeners.StartAsync(Build, nfs.EnableV3 && nfs.RpcBindPort != 0, ex => _Logging?.Warn(_Header + "rpcbind could not listen on port " + nfs.RpcBindPort
                + " (" + ex.SocketErrorCode + "); NFSv3 clients must mount with port=" + nfs.Port + ",mountport=" + nfs.MountPort + " and use nolock, or set Nfs.RpcBindPort to 0 to silence this when the host runs rpcbind"), token).ConfigureAwait(false);
            _FileState.AddReleaser(_NodeId, this);
            OpenNfsServer server = _App.Server;
            _FileState.NfsCaching.InstanceHere = _NodeId;
            _FileState.NfsCaching.SendHere = server.ProcessDelegationRecallRequestsAsync;

            Port = nfs.Port;
            MountPort = nfs.EnableV3 ? nfs.MountPort : 0;
            LockManagerPort = nfs.EnableV3 ? nfs.LockManagerPort : 0;
            RpcBindPort = _App.RpcBindPort;

            _Logging?.Info(_Header + "NFS listening on " + bind + ":" + Port + " (versions " + String.Join(", ", Versions(nfs)) + ", TLS " + tls + ")"
                + (nfs.EnableV3 ? "; MOUNT on " + MountPort + ", NLM on " + LockManagerPort + (RpcBindPort != 0 ? ", rpcbind on " + RpcBindPort : ", no rpcbind") : String.Empty)
                + (nfs.ProxyProtocol.Enabled ? "; PROXY protocol accepted from " + String.Join(", ", nfs.ProxyProtocol.TrustedProxies) : String.Empty));
            // Clients of this node's previous run can take their locks back from now on.
            await _FileState.Notifier.RunAsync(token).ConfigureAwait(false);
            _Logging?.Info(_Header + "write verifier " + Convert.ToHexString(_Data.WriteVerifierBytes).ToLowerInvariant() + " (changes when this node restarts; clients resend uncommitted writes)");
        }

        private static IPAddress ListenAddress(string hostname)
        {
            if (String.IsNullOrEmpty(hostname) || hostname == "*" || hostname == "+") return IPAddress.Parse(_AnyAddress);
            if (IPAddress.TryParse(hostname, out IPAddress? parsed)) return parsed;
            IPAddress? resolved = Dns.GetHostAddresses(hostname).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return resolved ?? throw new InvalidOperationException("Nfs.Hostname '" + hostname + "' does not resolve to an IPv4 address.");
        }

        private static List<string> Versions(NfsSettings nfs)
        {
            List<string> versions = new List<string>();
            if (nfs.EnableV3) versions.Add("3");
            if (nfs.EnableV40) versions.Add("4.0");
            if (nfs.EnableV41) versions.Add("4.1");
            if (nfs.EnableV42) versions.Add("4.2");
            return versions;
        }

        #endregion
    }
}
