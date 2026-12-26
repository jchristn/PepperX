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
        private const string _LoopbackAddress = "127.0.0.1";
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
        private const int _MinLeaseSeconds = 10;
        private const int _MaxLeaseSeconds = 3600;
        private const string _ServerScope = "pepperx";
        private const ulong _ServerMinorId = 1;
        private readonly PepperXSettings _Settings;
        private readonly FileStateService _FileState;
        private readonly FileDataService _Data;
        private readonly string _NodeId;
        private readonly LoggingModule? _Logging;
        private readonly NfsConnectionCounter _Connections = new NfsConnectionCounter();
        private OpenNfsServerApplication? _App;
        private NfsStateRevoker? _Revoker = null;
        private NfsProxyRelay? _Relay;
        private NfsRpcBindListener? _RpcBind;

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
            if (NfsStateRevoker.IsInMemory(hold))
            {
                NfsStateRevoker? revoker = _Revoker;
                if (revoker == null) return "This node cannot release what an NFSv4 client holds: its NFS server is starting, or its OpenNFS version has no way to.";
                if (hold.Kind == FileHoldKindEnum.Open)
                {
                    List<KeyValuePair<string, string>> locksGone = await revoker.RevokeOpenAsync(hold.OpenKey!, token).ConfigureAwait(false);
                    if (locksGone.Count > 0) await _FileState.ReleaseLocksOfOpenAsync(hold, locksGone, token).ConfigureAwait(false);
                }
                else await revoker.RevokeLocksAsync(hold.ClientKey, hold.Lock!.Owner.OwnerHandle, hold.Lock.FileKey, token).ConfigureAwait(false);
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
                        _Logging?.Warn(_Header + "NFS could not start again: " + ex.Message + "; next try in " + delay.TotalSeconds + " seconds");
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
            _Revoker = null;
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

            bool relay = nfs.ProxyProtocol.Enabled;
            IPAddress bind = ListenAddress(nfs.Hostname);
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
                .WithListenerAddress(relay ? _LoopbackAddress : bind.ToString())
                .WithMaximumConnections(nfs.MaxConnections)
                .WithMaximumIoSize(nfs.MaxIoBytes)
                .UseFileSystem(FileSystem)
                .UseExportProvider(FileSystem)
                .UseMountAuthorization(FileSystem)
                .UseFileHandleProvider(FileSystem)
                .UseAttributeMutation(FileSystem)
                .UseIdMapper(FileSystem)
                .UseWriteVerifierProvider(FileSystem)
                .UseLocking(new NfsStoreArbitratedLocking())
                .UseStateSettings(state)
                .WithServerIdentity(new OpenNfsServerIdentity(Constants.ProductName + "-" + _NodeId, _ServerMinorId, _ServerScope));
            string tls = "off";
            if (nfs.Tls.Configured)
            {
                RpcTlsServerOptions options = RpcTlsServerOptions.FromPemFiles(nfs.Tls.PemCertificateFile!, nfs.Tls.PemPrivateKeyFile);
                builder.UseTls(options, nfs.Tls.Required ? OpenNfsListeners.All : OpenNfsListeners.None);
                tls = nfs.Tls.Required ? "required" : "available";
            }

            OpenNfsServerApplicationOptions app = new OpenNfsServerApplicationOptions
            {
                ListenerAddress = relay ? _LoopbackAddress : bind.ToString(),
                UseSingleNfsPort = true,
                SingleNfsPort = relay ? 0 : nfs.Port,
                MountPort = relay ? 0 : nfs.MountPort,
                NlmPort = relay ? 0 : nfs.LockManagerPort,
                NsmPort = relay ? 0 : nfs.NsmPort,
                EnableNsmUdp = nfs.EnableNsmUdp,
                EnableNfsV3 = nfs.EnableV3,
                EnableNfs40 = nfs.EnableV40,
                EnableNfs41 = nfs.EnableV41,
                EnableNfs42 = nfs.EnableV42,
                Nfs41LeaseTimeSeconds = Math.Clamp(_Settings.Files.LockLeaseSeconds, _MinLeaseSeconds, _MaxLeaseSeconds),
                Nfs41MaximumIoSize = nfs.MaxIoBytes
            };
            _App = builder.BuildApplication(app);
            await _App.StartAsync(token).ConfigureAwait(false);
            _Revoker = NfsStateRevoker.Find(_App, nfs.EnableV40, nfs.EnableV41 || nfs.EnableV42, out string? missing);
            if (missing != null) _Logging?.Warn(_Header + "this OpenNFS version does not let an administrator release what an NFSv4 client holds: " + missing);
            _FileState.AddReleaser(_NodeId, this);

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
                FileSystem.ClientAddressResolver = _Relay.ClientOf;
            }
            if (nfs.EnableV3 && nfs.RpcBindPort != 0) StartRpcBind(bind, nfs.RpcBindPort);

            _Logging?.Info(_Header + "NFS listening on " + bind + ":" + Port + " (versions " + String.Join(", ", Versions(nfs)) + ", TLS " + tls + ")"
                + (nfs.EnableV3 ? "; MOUNT on " + MountPort + ", NLM on " + LockManagerPort + (RpcBindPort != 0 ? ", rpcbind on " + RpcBindPort : ", no rpcbind") : String.Empty)
                + (relay ? "; PROXY protocol accepted from " + String.Join(", ", nfs.ProxyProtocol.TrustedProxies) : String.Empty));
            // Clients of this node's previous run can take their locks back from now on.
            await _FileState.Notifier.RunAsync(token).ConfigureAwait(false);
            _Logging?.Info(_Header + "write verifier " + Convert.ToHexString(_Data.WriteVerifierBytes).ToLowerInvariant() + " (changes when this node restarts; clients resend uncommitted writes)");
        }

        private void StartRpcBind(IPAddress bind, int port)
        {
            try
            {
                NfsRpcBindListener listener = new NfsRpcBindListener(bind, port, _Logging);
                listener.Register(_NfsProgram, _NfsV3, Port);
                if (_Settings.Nfs.EnableV40 || _Settings.Nfs.EnableV41 || _Settings.Nfs.EnableV42) listener.Register(_NfsProgram, _NfsV4, Port);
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
                    + ",mountport=" + MountPort + " and use nolock, or set Nfs.RpcBindPort to 0 to silence this when the host runs rpcbind");
            }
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
