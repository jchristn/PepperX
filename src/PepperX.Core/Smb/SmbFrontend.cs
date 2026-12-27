namespace PepperX.Core.Smb
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.FileState;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// SMB on a controller (archive/FILE_PROTOCOLS_PLAN.md FP8.1): an OpenCIFS direct-TCP server behind <c>Smb.Enabled</c>, one
    /// <see cref="SmbFileSystem"/> per share, accounts from <see cref="SmbAccountService"/>, and opens, share modes,
    /// byte-range locks, oplocks, leases, and delete-pending state in the cluster file state store (FP5), so two controllers
    /// over one database see each other's opens. Each connection gets its own OpenCIFS host with the shares and settings of
    /// the moment it connects: a share created later is visible to new connections (OpenCIFS 0.4.0 registers shares per host),
    /// while a change or delete applies to existing connections at their next request.
    /// </summary>
    public sealed class SmbFrontend : IAsyncDisposable, IFileHoldReleaser
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <summary>
        /// Longest volume label reported (the container name, cut).
        /// </summary>
        public const int MaxVolumeLabelLength = 32;

        /// <summary>
        /// Capacity reported when the storage driver reports none: 1 PiB, so clients that check free space before a copy
        /// proceed.
        /// </summary>
        public const long UnknownCapacityBytes = 1L << 50;

        /// <summary>
        /// Accounts, for routes and the credential resolver.
        /// </summary>
        public SmbAccountService Accounts { get; }

        /// <summary>
        /// Shares, for routes.
        /// </summary>
        public SmbShareService Shares { get; }

        /// <summary>
        /// Settings.
        /// </summary>
        public PepperXSettings Settings { get; }

        /// <summary>
        /// Metadata driver.
        /// </summary>
        public IMetadataDatabaseDriver Db { get; }

        /// <summary>
        /// Filesystem API service.
        /// </summary>
        public FileSystemApiService FileSystem { get; }

        /// <summary>
        /// Namespace service.
        /// </summary>
        public FsNamespaceService Namespace { get; }

        /// <summary>
        /// File data service.
        /// </summary>
        public FileDataService Data { get; }

        /// <summary>
        /// Records each request for analytics, or null.
        /// </summary>
        public SmbRequestRecorder? Recorder { get; set; } = null;

        /// <summary>
        /// Storage capacity for the volume size clients see, or null.
        /// </summary>
        public Func<CancellationToken, Task<StorageCapacity>>? CapacitySource { get; set; } = null;

        /// <summary>
        /// The controller's object events, or null. Set before <see cref="StartAsync"/>: with it, clients that watch folders hear of
        /// changes made through other protocols, shares, and controllers (FP12.1).
        /// </summary>
        public ObjectEventBus? Events { get; set; } = null;

        /// <summary>
        /// Whether the listener runs.
        /// </summary>
        public bool IsRunning
        {
            get
            {
                Task? run = _RunTask;
                return run != null && !run.IsCompleted;
            }
        }

        /// <summary>
        /// Open SMB connections.
        /// </summary>
        public int ActiveConnectionCount
        {
            get
            {
                return _Server?.ActiveConnectionCount ?? 0;
            }
        }

        /// <summary>
        /// The OpenCIFS instance ID of this controller's SMB server in the shared state store. It changes when the listener starts
        /// again because its instance lease lapsed.
        /// </summary>
        public string InstanceId { get; private set; }

        /// <summary>
        /// Times the listener started again because its instance lease lapsed while it ran.
        /// </summary>
        public int LapsedRestarts
        {
            get
            {
                return Volatile.Read(ref _LapsedRestarts);
            }
        }

        /// <summary>
        /// Shares the listener serves now.
        /// </summary>
        public int ShareCount
        {
            get
            {
                return _FileSystems.Count;
            }
        }

        #endregion

        #region Private-Members

        private LivenessHandle? _Live = null;
        private const string _Header = "[SmbFrontend] ";
        private const string _InstancePrefix = "smb-";

        /// <summary>
        /// The name of the guest account. With <c>Smb.AllowGuest</c> every name without an account signs in as a guest, whatever the password.
        /// </summary>
        internal const string GuestUserName = "guest";
        private const int _InstanceSuffixLength = 8;
        private const int _RefreshesPerLease = 3;
        private static readonly TimeSpan _LostConnectionWait = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan _FirstRestartDelay = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan _LongestRestartDelay = TimeSpan.FromSeconds(15);

        private readonly FileStateService _State;
        private readonly LoggingModule? _Logging;
        private readonly SmbCredentialResolver _Resolver;
        private readonly SeverableCifsStateStore _Store;
        private readonly ConcurrentDictionary<string, SmbFileSystem> _FileSystems = new ConcurrentDictionary<string, SmbFileSystem>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<long, SmbOpenFile> _OpenFiles = new ConcurrentDictionary<long, SmbOpenFile>();
        private readonly ConcurrentDictionary<string, DateTime> _LastTouch = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly SemaphoreSlim _RefreshGate = new SemaphoreSlim(1, 1);
        // Held while the listener is replaced or stopped.
        private readonly SemaphoreSlim _ListenGate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _Ending = new CancellationTokenSource();
        private readonly string _InstanceNode;
        private int _LapsedRestarts = 0;
        private OpenCifsDirectTcpServer? _Server = null;
        private SmbServerInternals? _Internals = null;
        private OpenCifsServerHost? _Publisher = null;
        private SmbChangeNotifier? _Notifier = null;
        private CancellationTokenSource? _Stop = null;
        private Task? _RunTask = null;
        private Timer? _RefreshTimer = null;
        private int _Disposed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Call <see cref="StartAsync"/> to listen.
        /// </summary>
        /// <param name="db">Metadata driver.</param>
        /// <param name="fileSystem">Filesystem API service.</param>
        /// <param name="names">Namespace service.</param>
        /// <param name="data">File data service.</param>
        /// <param name="state">Cluster file state (FP5).</param>
        /// <param name="shares">Share service.</param>
        /// <param name="accounts">Account service, initialized.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="nodeId">This controller's node ID.</param>
        /// <param name="logging">Logging, or null.</param>
        public SmbFrontend(IMetadataDatabaseDriver db, FileSystemApiService fileSystem, FsNamespaceService names, FileDataService data, FileStateService state, SmbShareService shares, SmbAccountService accounts, PepperXSettings settings, string nodeId, LoggingModule? logging = null)
        {
            Db = db ?? throw new ArgumentNullException(nameof(db));
            FileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            Namespace = names ?? throw new ArgumentNullException(nameof(names));
            Data = data ?? throw new ArgumentNullException(nameof(data));
            _State = state ?? throw new ArgumentNullException(nameof(state));
            Shares = shares ?? throw new ArgumentNullException(nameof(shares));
            Accounts = accounts ?? throw new ArgumentNullException(nameof(accounts));
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            _Logging = logging;
            // A restart registers a new instance, so the state of the previous one is released when its lease lapses.
            _InstanceNode = nodeId.Replace(':', '-');
            InstanceId = NewInstanceId();
            _Resolver = new SmbCredentialResolver(this);
            _Store = new SeverableCifsStateStore(state.Smb) { LockRecorded = RecordLock, WritesReturned = CommitReturnedAsync };
            state.SmbCaching.Here = _Store.CachingOf;
            state.SmbCaching.InstanceHere = () => InstanceId;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The OpenCIFS dialect for a dialect name of <see cref="SmbSettings.Dialects"/>.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Dialect.</returns>
        /// <exception cref="ArgumentException">Not a dialect name.</exception>
        public static SmbDialect DialectOf(string name)
        {
            switch (SmbSettings.DialectIndex(name))
            {
                case 0: return SmbDialect.Smb2002;
                case 1: return SmbDialect.Smb21;
                case 2: return SmbDialect.Smb30;
                case 3: return SmbDialect.Smb302;
                case 4: return SmbDialect.Smb311;
                default: throw new ArgumentException("'" + name + "' is not an SMB dialect. Use one of " + String.Join(", ", SmbSettings.Dialects) + ".");
            }
        }

        /// <summary>
        /// Start listening. A port in use fails here.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task StartAsync(CancellationToken token = default)
        {
            if (_Server != null) throw new InvalidOperationException("The SMB listener is already started.");
            SmbSettings smb = Settings.Smb;
            if (!smb.Validate(out string? invalid)) throw new InvalidOperationException(invalid);
            await RefreshAsync(token).ConfigureAwait(false);

            Listen();

            TimeSpan interval = TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerSecond, _State.InstanceLease.Ticks / _RefreshesPerLease));
            _Live = Liveness?.Register("smb.refresh", "Loads the SMB shares and accounts again.", interval);
            _RefreshTimer = new Timer(_ => RefreshTick(), null, interval, interval);
            _Logging?.Info(_Header + "SMB listening on " + smb.Hostname + ":" + smb.Port + " (dialects " + smb.MinDialect + " to " + smb.MaxDialect + ", guest "
                + (smb.AllowGuest ? "on" : "off") + ", " + (await CountAccountsAsync(token).ConfigureAwait(false)) + " accounts)");
        }

        /// <summary>
        /// Stop listening and close every connection; this instance leaves the shared state store, releasing its opens.
        /// </summary>
        /// <returns>Task.</returns>
        public async Task StopAsync()
        {
            await StopCoreAsync(false).ConfigureAwait(false);
        }

        /// <summary>
        /// Stop as a crash would, for tests of failover: this instance stops reaching the shared state store first, so its
        /// opens, locks, and leases stay until its instance lease lapses and another controller releases them.
        /// </summary>
        /// <returns>Task.</returns>
        public async Task AbortAsync()
        {
            await StopCoreAsync(true).ConfigureAwait(false);
        }

        /// <summary>
        /// Re-read the shares: new shares get a file system, changed shares take effect, and deleted shares (or shares whose
        /// container is gone) are revoked.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RefreshAsync(CancellationToken token = default)
        {
            await _RefreshGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                List<SmbShare> shares = await Shares.ListAsync(token).ConfigureAwait(false);
                HashSet<string> live = new HashSet<string>(StringComparer.Ordinal);
                foreach (SmbShare share in shares)
                {
                    live.Add(share.Id);
                    if (_FileSystems.TryGetValue(share.Id, out SmbFileSystem? current) && String.Equals(current.SharedStateVolumeId, share.ContainerId, StringComparison.Ordinal))
                    {
                        current.Share = share;
                        continue;
                    }
                    Container? container = await Db.Containers.ReadByIdAsync(share.ContainerId, token).ConfigureAwait(false);
                    if (container == null) continue;
                    if (current != null) current.Revoked = true;
                    _FileSystems[share.Id] = new SmbFileSystem(this, share, container);
                }
                foreach (KeyValuePair<string, SmbFileSystem> pair in _FileSystems)
                {
                    if (live.Contains(pair.Key)) continue;
                    pair.Value.Revoked = true;
                    _FileSystems.TryRemove(pair.Key, out _);
                }
            }
            finally
            {
                _RefreshGate.Release();
            }
        }

        /// <summary>
        /// The file system serving a share, or null.
        /// </summary>
        /// <param name="shareId">Share ID.</param>
        /// <returns>The file system, or null.</returns>
        public SmbFileSystem? FileSystemOf(string shareId)
        {
            return _FileSystems.TryGetValue(shareId, out SmbFileSystem? fileSystem) ? fileSystem : null;
        }

        /// <inheritdoc />
        public async Task<string?> ReleaseAsync(FileHoldRecord hold, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(hold);
            if (hold.Kind == FileHoldKindEnum.Lock) return await _State.ReleaseInStoreAsync(hold, token).ConfigureAwait(false);
            OpenCifsServerHost? publisher = _Publisher;
            if (publisher == null || SmbOpenCloser.Missing != null) return "This node cannot close an SMB client's file: its SMB server is starting, or its OpenCIFS version has no way to.";
            if (await SmbOpenCloser.CloseAsync(publisher, hold.OpenKey!, token).ConfigureAwait(false)) return null;
            foreach (FileHoldRecord left in await _State.Smb.ListHoldsAsync(new FileHoldFilter { ClientKey = hold.ClientKey }, DateTimeOffset.UtcNow, token).ConfigureAwait(false))
            {
                if (String.Equals(left.Id, hold.Id, StringComparison.Ordinal)) return "The SMB server of this node does not have the file open, but the shared state says so.";
            }
            return null;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            await StopCoreAsync(false).ConfigureAwait(false);
            _RefreshGate.Dispose();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether other controllers share this one's file state (Durable mode).
        /// </summary>
        internal bool IsClusterWide
        {
            get
            {
                return _State.IsClusterWide;
            }
        }

        /// <summary>
        /// Take back what clients cache of everything in a folder that is about to be renamed.
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="folderId">Object ID of the folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal Task RecallFolderAsync(string containerId, long folderId, CancellationToken token)
        {
            return _State.Caching?.RecallFolderAsync(containerId, folderId, token) ?? Task.CompletedTask;
        }

        /// <summary>
        /// The file systems of the shares the listener serves now.
        /// </summary>
        internal IEnumerable<SmbFileSystem> FileSystems
        {
            get
            {
                foreach (KeyValuePair<string, SmbFileSystem> pair in _FileSystems) yield return pair.Value;
            }
        }

        /// <summary>
        /// Count an open of a file.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        internal void OpenFile(long objectId)
        {
            lock (_OpenFiles) _OpenFiles.GetOrAdd(objectId, _ => new SmbOpenFile()).Open();
        }

        /// <summary>
        /// Count a close of a file; its state goes with the last one.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        internal void CloseFile(long objectId)
        {
            lock (_OpenFiles)
            {
                if (_OpenFiles.TryGetValue(objectId, out SmbOpenFile? file) && file.Close()) _OpenFiles.TryRemove(objectId, out _);
            }
        }

        /// <summary>
        /// The state of a file SMB clients of this controller have open, or null.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <returns>State, or null.</returns>
        internal SmbOpenFile? OpenFileOf(long objectId)
        {
            return _OpenFiles.TryGetValue(objectId, out SmbOpenFile? file) ? file : null;
        }

        internal async Task<StorageCapacity?> ReadCapacityAsync(CancellationToken token)
        {
            Func<CancellationToken, Task<StorageCapacity>>? source = CapacitySource;
            if (source == null) return null;
            try
            {
                return await source(token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging?.Debug(_Header + "storage capacity unavailable: " + ex.Message);
                return null;
            }
        }

        // The identity that owns what a session creates: the account, or the guest IDs; null leaves the defaults.
        internal async Task<SmbAccountIdentity?> IdentityOfAsync(OpenCifsServerCallerContext context, CancellationToken token)
        {
            if (context.IsGuest || context.IsAnonymous) return SmbAccountIdentity.Guest(Settings.Smb.GuestUid, Settings.Smb.GuestGid);
            string name = context.Identity?.Principal ?? context.UserName;
            return await Accounts.FindAsync(name, token).ConfigureAwait(false);
        }

        internal void Record(string operation, string? container, int statusCode, long startTicks, long bytesIn, long bytesOut, Activity? span, Exception? error, string? client = null)
        {
            long end = Stopwatch.GetTimestamp();
            FileOperationTelemetry.Record(FileOperationTelemetry.Smb, operation, statusCode, Stopwatch.GetElapsedTime(startTicks, end), span, error);
            Recorder?.Invoke(operation, statusCode, startTicks, end, bytesIn, bytesOut, container, client);
        }

        // A LOCK or an unlock that OpenCIFS wrote to the state store. The volume of a file is its container.
        internal void RecordLock(string volumeId, long startTicks, bool replaced)
        {
            // Not replaced: another change came first, and OpenCIFS decides the lock again.
            if (!replaced) return;
            string? container = null;
            foreach (SmbFileSystem fileSystem in _FileSystems.Values)
            {
                if (!String.Equals(fileSystem.SharedStateVolumeId, volumeId, StringComparison.Ordinal)) continue;
                container = fileSystem.Share.ContainerName;
                break;
            }
            Record("LOCK", container, 200, startTicks, 0, 0, null, null);
        }

        // Before a client opens files: a client whose connection broke may be back before the server has put its durable handles
        // aside, and would be told that they do not exist.
        internal async Task WaitForLostConnectionsAsync(CancellationToken token)
        {
            SmbServerInternals? internals = _Internals;
            if (internals == null) return;
            if (!await internals.WaitForLostConnectionsAsync(_LostConnectionWait, token).ConfigureAwait(false))
                _Logging?.Warn(_Header + "a lost connection's files are still being closed after " + _LostConnectionWait.TotalSeconds + " seconds");
        }

        internal void NoteClient(SmbShare share, string client)
        {
            // The last client of a share is written at most once per refresh interval per share, not on every tree connect.
            DateTime now = DateTime.UtcNow;
            TimeSpan interval = TimeSpan.FromTicks(_State.InstanceLease.Ticks / _RefreshesPerLease);
            if (_LastTouch.TryGetValue(share.Id, out DateTime last) && now - last < interval) return;
            _LastTouch[share.Id] = now;
            _ = Shares.TouchAsync(share.Id, client, CancellationToken.None);
        }

        internal void LogRefusal(string client, string reason)
        {
            _Logging?.Warn(_Header + "SMB session from " + (String.IsNullOrEmpty(client) ? "unknown" : client) + " refused: " + reason);
        }

        internal void LogTreeRefusal(string share, string client, string reason)
        {
            _Logging?.Warn(_Header + "SMB connect to share " + share + " from " + client + " refused: " + reason);
        }

        internal void LogError(string message, Exception ex)
        {
            _Logging?.Warn(_Header + message + ": " + ex.GetType().Name + ": " + ex.Message);
        }

        #endregion

        #region Private-Methods

        // What a client of this server cached and has now written back is committed at once: whoever broke its lease may be on another
        // node, which reads what is committed.
        private async Task CommitReturnedAsync(long objectId)
        {
            if (!Data.HasBufferedWrites(objectId)) return;
            try
            {
                await Data.CommitAsync(objectId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The buffer keeps it for the next flush. The break itself is done.
                _Logging?.Warn(_Header + "writes of object " + objectId + " that a client returned could not be committed yet: " + ex.Message);
            }
        }

        private static bool IsReconnect(byte[] contexts)
        {
            return contexts.AsSpan().IndexOf("DHnC"u8) >= 0 || contexts.AsSpan().IndexOf("DH2C"u8) >= 0;
        }

        // The callback cannot wait: the lookup of the new name, which comes next, does (SmbFileSystem.PrepareRenameAsync).
        private static NtStatus? BeginSetInfo(OpenCifsServerSetInfoContext context)
        {
            if (context.Request.InfoType == Smb2InfoType.File && context.Request.FileInfoClass == FileInformationClass.RenameInformation) CifsStateFlow.BeginRename(context.Path);
            return null;
        }

        private NtStatus? BeginCreate(OpenCifsServerCreateContext context)
        {
            CifsStateFlow.Begin();
            // Until every controller knows that this container has a share, their writes do not look for what is cached of it (FP13).
            // A client that takes an open back after a lost connection keeps what it had.
            if (IsReconnect(context.Request.CreateContexts)) return null;
            foreach (SmbFileSystem fileSystem in _FileSystems.Values)
            {
                if (fileSystem.MayCache || !String.Equals(fileSystem.Share.Name, context.ShareName, StringComparison.OrdinalIgnoreCase)) continue;
                context.Request.RequestedOplockLevel = Smb2OplockLevel.None;
                break;
            }
            return null;
        }

        private OpenCifsServerOptions CreateOptions()
        {
            SmbSettings smb = Settings.Smb;
            // Guest sessions cannot sign or encrypt, so allowing guests drops both requirements; otherwise every session
            // signs and every SMB 3 session encrypts (Encryption Preferred).
            return new OpenCifsServerOptions
            {
                ServerName = smb.EffectiveServerName(),
                BindAddress = smb.Hostname == "*" ? "0.0.0.0" : smb.Hostname,
                BindPort = smb.Port,
                MinimumDialect = DialectOf(smb.MinDialect),
                MaximumDialect = DialectOf(smb.MaxDialect),
                RequireSigning = !smb.AllowGuest,
                RequireEncryptionForSmb3 = !smb.AllowGuest,
                AllowGuest = smb.AllowGuest,
                AllowAnonymous = false,
                MapUnknownUsersToGuest = smb.AllowGuest,
                GuestUserName = GuestUserName,
                CredentialResolver = _Resolver,
                MaximumConnections = smb.MaxConnections,
                MaximumCredits = smb.MaxCredits,
                SharedStateStore = _Store,
                InstanceId = InstanceId,
                InstanceLeaseDuration = _State.InstanceLease,
                // Changes over every protocol and on every node break them (FP13, CachingGrantService).
                EnableDirectoryLeasing = true,
                BreakAcknowledgmentTimeout = TimeSpan.FromSeconds(Settings.Files.RecallTimeoutSeconds),
                // The store refuses opens that conflict with NFS opens in the flow of the CREATE.
                RequestCallbacks = new OpenCifsServerRequestCallbacks { CreateCallback = BeginCreate, SetInfoCallback = BeginSetInfo },
                DiagnosticLogger = message => _Logging?.Debug(_Header + message)
            };
        }

        // One host per connection, with the shares and live settings of now.
        private OpenCifsServerHost CreateHost(OpenCifsServerSharedState sharedState)
        {
            OpenCifsServerHost host = new OpenCifsServerHost(CreateOptions(), sharedState);
            foreach (SmbFileSystem fileSystem in _FileSystems.Values)
            {
                if (fileSystem.Revoked) continue;
                host.RegisterShare(new OpenCifsServerShare(fileSystem.Share.Name, fileSystem, new SmbShareAuthorizer(this, fileSystem)));
            }
            return host;
        }

        private string NewInstanceId()
        {
            return _InstancePrefix + _InstanceNode + "-" + Guid.NewGuid().ToString("N").Substring(0, _InstanceSuffixLength);
        }

        private void Listen()
        {
            OpenCifsServerOptions options = CreateOptions();
            OpenCifsServerSharedState sharedState = new OpenCifsServerSharedState(options);
            OpenCifsServerHost publisher = new OpenCifsServerHost(options, sharedState);
            SmbServerInternals internals = new SmbServerInternals(sharedState, publisher);
            string? missing = internals.Probe();
            if (missing != null) _Logging?.Warn(_Header + "this OpenCIFS version cannot report changes made outside SMB to clients that watch folders (CHANGE_NOTIFY): " + missing);
            if (SmbOpenCloser.Missing != null) _Logging?.Warn(_Header + "this OpenCIFS version does not let an administrator close a client's files: " + SmbOpenCloser.Missing);
            _Internals = internals;
            _Publisher = publisher;
            _Server = new OpenCifsDirectTcpServer(options, sharedState, CreateHost, ex => _Logging?.Warn(_Header + "connection failed: " + ex.Message));
            _Stop = new CancellationTokenSource();
            _RunTask = _Server.RunAsync(_Stop.Token);
            if (_RunTask.IsFaulted)
            {
                Exception failure = _RunTask.Exception?.GetBaseException() ?? new InvalidOperationException("The SMB listener did not start.");
                _Server = null;
                _RunTask = null;
                _Stop.Dispose();
                _Stop = null;
                throw new InvalidOperationException("SMB could not listen on " + Settings.Smb.Hostname + ":" + Settings.Smb.Port + ": " + failure.Message, failure);
            }

            _State.AddReleaser(InstanceId, this);
            if (Events != null && internals.Available) _Notifier = new SmbChangeNotifier(this, internals, Events, _Logging, Liveness);
            // OpenCIFS ends every connection when the instance lease lapses, and since 0.4.0 serves new ones under the same name (L13).
            // A new server takes a new name, so nothing it does can meet the release of what the lapsed one held.
            sharedState.FencedToken.Register(() => _ = Task.Run(() => RestartLapsedAsync(sharedState)));
        }

        private async Task UnlistenAsync(bool crash)
        {
            Interlocked.Exchange(ref _Notifier, null)?.Dispose();
            CancellationTokenSource? stop = Interlocked.Exchange(ref _Stop, null);
            Task? run = _RunTask;
            if (stop == null) return;
            _State.RemoveReleaser(InstanceId);
            stop.Cancel();
            if (run != null)
            {
                try
                {
                    await run.ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is OperationCanceledException || crash)
                {
                }
            }
            stop.Dispose();
            _RunTask = null;
            _Server = null;
        }

        private async Task RestartLapsedAsync(OpenCifsServerSharedState lapsed)
        {
            bool held = false;
            try
            {
                await _ListenGate.WaitAsync(_Ending.Token).ConfigureAwait(false);
                held = true;
                if (_Server == null || !ReferenceEquals(_Server.SharedState, lapsed)) return;
                _Logging?.Warn(_Header + "the lease of SMB instance " + InstanceId + " lapsed, so its opens and locks were released; every SMB connection is closed and the listener starts again");
                try
                {
                    await UnlistenAsync(false).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "stopping the lapsed SMB listener: " + ex.Message);
                }

                TimeSpan delay = _FirstRestartDelay;
                while (true)
                {
                    _Ending.Token.ThrowIfCancellationRequested();
                    InstanceId = NewInstanceId();
                    try
                    {
                        Listen();
                        break;
                    }
                    catch (InvalidOperationException ex)
                    {
                        _Logging?.Warn(_Header + ex.Message + "; next try in " + delay.TotalSeconds + " seconds");
                    }
                    await Task.Delay(delay, _Ending.Token).ConfigureAwait(false);
                    delay = delay * 2 < _LongestRestartDelay ? delay * 2 : _LongestRestartDelay;
                }
                Interlocked.Increment(ref _LapsedRestarts);
                _Logging?.Info(_Header + "SMB listening again as instance " + InstanceId);
            }
            catch (OperationCanceledException)
            {
                // The frontend stops.
            }
            finally
            {
                if (held) _ListenGate.Release();
            }
        }

        private async Task<int> CountAccountsAsync(CancellationToken token)
        {
            try
            {
                return (int)(await Accounts.EnumerateAsync(new SmbAccountQuery { MaxResults = 1 }, token).ConfigureAwait(false)).TotalRecords;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging?.Debug(_Header + "could not count accounts: " + ex.Message);
                return Accounts.SettingsAccountCount;
            }
        }

        private void RefreshTick()
        {
            _ = RefreshQuietlyAsync();
        }

        private async Task RefreshQuietlyAsync()
        {
            try
            {
                await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
                _Live?.Tick();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _Live?.Fail(ex.Message);
                _Logging?.Debug(_Header + "share refresh failed: " + ex.Message);
            }
        }

        private async Task StopCoreAsync(bool crash)
        {
            Timer? timer = Interlocked.Exchange(ref _RefreshTimer, null);
            timer?.Dispose();
            _Live?.Dispose();
            if (crash) _Store.Sever();
            _Ending.Cancel();
            await _ListenGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await UnlistenAsync(crash).ConfigureAwait(false);
            }
            finally
            {
                _ListenGate.Release();
            }
            foreach (SmbFileSystem fileSystem in _FileSystems.Values) fileSystem.Revoked = true;
            _FileSystems.Clear();
            _Logging?.Info(_Header + (crash ? "SMB listener aborted" : "SMB listener stopped"));
        }

        #endregion
    }
}
