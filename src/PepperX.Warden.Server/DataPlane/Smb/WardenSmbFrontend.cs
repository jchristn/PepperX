namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Server;
    using FileHoldOrder = PepperX.Core.Models.FileHoldOrder;
    using PepperX.Core.Enums;
    using PepperX.Core.Nfs;
    using PepperX.Core.Services;
    using PepperX.Core.Smb;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using PepperX.Warden.Server.DataPlane.Snapshots;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;

    /// <summary>
    /// Warden's SMB listener (FP10.1): OpenCIFS serving SMB 2.0.2 to 3.1.1 on <c>DataPlane.Smb.Port</c>. A client signs in as a
    /// credential or user of a tenant that turned SMB on and sees that tenant's containers as shares. Signing is always
    /// required. Share modes, locks, and delete marks are kept by the nodes (<see cref="WardenSmbStateStore"/>). Thread-safe.
    /// </summary>
    public sealed class WardenSmbFrontend : IAsyncDisposable, IFileStateHost
    {
        /// <summary>
        /// Port.
        /// </summary>
        public int Port
        {
            get
            {
                return _Settings.Port;
            }
        }

        /// <summary>
        /// Connections with a signed-in session.
        /// </summary>
        public int ConnectionCount
        {
            get
            {
                return _Connections.Count;
            }
        }

        /// <summary>
        /// Share modes, locks, and delete marks.
        /// </summary>
        public WardenSmbStateStore State { get; }

        /// <summary>
        /// How long after its sign-in a session may be missing from OpenCIFS's list, in milliseconds.
        /// </summary>
        internal const long SettleMs = 2000;

        /// <summary>
        /// Moves with every authorization change; nothing found permitted before is used after.
        /// </summary>
        internal int Epoch
        {
            get
            {
                return Volatile.Read(ref _Epoch);
            }
        }

        internal ICollection<WardenSmbConnection> Connections
        {
            get
            {
                return _Connections.Values;
            }
        }

        internal AuthenticationService Authentication { get; }

        internal AuthorizationEvaluator Authorization { get; }

        internal FileProtocolService Protocols { get; }

        internal KerberosRealmService Kerberos { get; }

        /// <summary>
        /// The address of the client of a connection: with the PROXY protocol, what the load balancer said.
        /// </summary>
        /// <param name="host">The connection's host, or null.</param>
        /// <returns>Address, or null.</returns>
        internal IPAddress? AddressOf(OpenCifsServerHost? host)
        {
            IPEndPoint? remote = WardenSmbHostAccess.ClientOf(host);
            WardenSmbProxyRelay? relay = _Relay;
            IPAddress? address = relay == null ? remote?.Address : relay.ClientOf(remote);
            return address != null && address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        }

        /// <summary>
        /// The Kerberos authenticators accepted in the last minutes, over all connections. Another Warden does not see them: a replay there
        /// signs in, but every session is signed, so without the ticket's session key it can do nothing.
        /// </summary>
        internal IOpenCifsKerberosReplayCache Replays { get; } = new OpenCifsKerberosInMemoryReplayCache();

        internal NfsNodeClient Node { get; }

        /// <summary>
        /// Snapshots, for previous versions.
        /// </summary>
        internal WardenSnapshotTree Snapshots { get; }

        internal SmbListenerSettings Settings
        {
            get
            {
                return _Settings;
            }
        }

        internal AuditService? Audit { get; }

        private const string _Header = "[WardenSmb] ";
        private const string _AnyAddress = "0.0.0.0";
        private const string _ServerName = "WARDEN";
        private const int _SecretBytes = 32;
        private const int _PageSize = 1000;
        private const int _MaxCached = 65536;
        private const long _ContainerCacheMs = 5000;
        private const int _Unauthorized = 401;
        private const int _Ok = 200;
        private static readonly TimeSpan _SweepInterval = TimeSpan.FromSeconds(1);
        private readonly SmbListenerSettings _Settings;
        private readonly DatabaseDriverBase _Database;
        private readonly PosixIdService _Posix;
        private readonly AuthzVersionMonitor? _Monitor;
        private readonly Func<RequestHistoryRecorder?> _History;
        private readonly LoggingModule? _Logging;
        private readonly ConcurrentDictionary<string, WardenSmbConnection> _Connections = new ConcurrentDictionary<string, WardenSmbConnection>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, WardenNfsCachedContainer> _Containers = new ConcurrentDictionary<string, WardenNfsCachedContainer>(StringComparer.Ordinal);
        private readonly FileStateInstanceClient _Instance;
        private readonly NodeEventFeed? _Events;
        private OpenCifsDirectTcpServer? _Server = null;
        private CancellationTokenSource? _Stop = null;
        private CancellationTokenSource? _StopServer = null;
        private Task? _Run = null;
        private Task? _Sweep = null;
        private Task? _Settle = null;
        private WardenSmbNotifier? _Notifier = null;
        private int _Epoch = 0;
        private const int _LoopbackAttempts = 5;
        private WardenSmbProxyRelay? _Relay = null;

        /// <summary>
        /// Instantiate. Call <see cref="Start"/> to listen.
        /// </summary>
        /// <param name="settings">Listener settings, read once.</param>
        /// <param name="database">Driver.</param>
        /// <param name="authentication">Authentication service.</param>
        /// <param name="authorization">Authorization evaluator; its audit sink records refusals.</param>
        /// <param name="protocols">Tenant file-protocol settings.</param>
        /// <param name="kerberos">Kerberos realms of the tenants, with their keytabs.</param>
        /// <param name="posix">POSIX ids, which own new files.</param>
        /// <param name="node">Node filesystem client that keeps node error codes.</param>
        /// <param name="state">Node client for the calls about share modes and locks, apart from <paramref name="node"/> so that they never
        /// wait behind file data.</param>
        /// <param name="events">The nodes' object events, for change notifications, or null for none from outside a connection.</param>
        /// <param name="audit">Audit, or null.</param>
        /// <param name="monitor">Authorization change monitor, or null.</param>
        /// <param name="history">Request history now, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public WardenSmbFrontend(SmbListenerSettings settings, DatabaseDriverBase database, AuthenticationService authentication, AuthorizationEvaluator authorization, FileProtocolService protocols, KerberosRealmService kerberos, PosixIdService posix, NfsNodeClient node, NfsNodeClient state, NodeEventFeed? events, AuditService? audit, AuthzVersionMonitor? monitor, Func<RequestHistoryRecorder?> history, LoggingModule? logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            Authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            Authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
            Protocols = protocols ?? throw new ArgumentNullException(nameof(protocols));
            Kerberos = kerberos ?? throw new ArgumentNullException(nameof(kerberos));
            _Posix = posix ?? throw new ArgumentNullException(nameof(posix));
            Node = node ?? throw new ArgumentNullException(nameof(node));
            Snapshots = new WardenSnapshotTree(Node);
            _History = history ?? throw new ArgumentNullException(nameof(history));
            Audit = audit;
            _Monitor = monitor;
            _Logging = logging;
            _Events = events;
            _Instance = new FileStateInstanceClient(state, FileStateProtocolEnum.Smb, this, logging);
            State = new WardenSmbStateStore(_Instance, logging);
            if (_Monitor != null) _Monitor.Changed += OnChanged;
        }

        /// <summary>
        /// Start listening.
        /// </summary>
        /// <exception cref="InvalidOperationException">Already started, or the port could not be bound.</exception>
        public void Start()
        {
            if (_Server != null) throw new InvalidOperationException("The SMB listener is already started.");
            if (SmbFrontend.DialectOf(_Settings.MinDialect) > SmbFrontend.DialectOf(_Settings.MaxDialect))
                throw new InvalidOperationException("DataPlane.Smb.MinDialect is newer than DataPlane.Smb.MaxDialect.");
            Listen();
            _Stop = new CancellationTokenSource();
            _Sweep = SweepAsync(_Stop.Token);
            _Settle = Task.WhenAll(State.RunAsync(_Stop.Token), _Instance.RunReleasesAsync(ReleaseAsync, _Stop.Token));
            if (_Events != null) _Notifier = new WardenSmbNotifier(this, _Events);
            _Instance.Start();
            LogInfo("SMB listening on " + _Settings.Hostname + ":" + _Settings.Port + " (dialects " + _Settings.MinDialect + " to " + _Settings.MaxDialect + ", signing required)"
                + (_Settings.ProxyProtocol.Enabled ? "; PROXY protocol accepted from " + String.Join(", ", _Settings.ProxyProtocol.TrustedProxies) : String.Empty));
        }

        /// <summary>
        /// Stop listening, close every connection, and release what they held.
        /// </summary>
        /// <returns>Task.</returns>
        public ValueTask DisposeAsync()
        {
            return new ValueTask(StopAsync(true));
        }

        /// <summary>
        /// Stop as if the process had died: what the connections held stays on the nodes until the lease ends.
        /// </summary>
        /// <returns>Task.</returns>
        public Task AbortAsync()
        {
            return StopAsync(false);
        }

        /// <inheritdoc />
        Task<FileStateIdentity> IFileStateHost.IdentifyAsync(string? refused, CancellationToken token)
        {
            // SMB clients cannot reclaim, so nothing is gained by keeping a name.
            return Task.FromResult(new FileStateIdentity(FileSystemApiService.RemoteInstancePrefix + Guid.NewGuid().ToString("N"), Convert.ToHexString(RandomNumberGenerator.GetBytes(_SecretBytes))));
        }

        /// <inheritdoc />
        async Task IFileStateHost.RegisteredAsync(PepperX.Core.Models.FileStateInstance instance, bool again, CancellationToken token)
        {
            if (!again) return;
            // What the clients hold open is no longer held on the nodes. They connect again and open their files anew.
            LogInfo("closing " + _Connections.Count + " SMB connections: their share modes and locks were released by the nodes");
            await UnlistenAsync().ConfigureAwait(false);
            State.Reset();
        }

        /// <inheritdoc />
        async Task IFileStateHost.ReadyAsync(bool again, CancellationToken token)
        {
            while (again)
            {
                try
                {
                    Listen();
                    return;
                }
                catch (InvalidOperationException ex)
                {
                    LogInfo(ex.Message + "; trying again");
                    await Task.Delay(_SweepInterval, token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// The active containers of a tenant, up to <see cref="WardenSmbConnection.MaxShares"/>. One that is not offered over SMB
        /// is among them, so that a client that is connected already can use it when it is offered; until then it is refused.
        /// </summary>
        internal async Task<List<FrontendContainer>> ContainersAsync(string tenantId, CancellationToken token)
        {
            List<FrontendContainer> found = new List<FrontendContainer>();
            string? continuation = null;
            while (found.Count < WardenSmbConnection.MaxShares)
            {
                PepperX.Warden.Core.Requests.EnumerationQuery query = new PepperX.Warden.Core.Requests.EnumerationQuery { MaxResults = _PageSize, ContinuationToken = continuation };
                PepperX.Warden.Core.Responses.EnumerationResult<FrontendContainer> page = await _Database.Containers.EnumerateAsync(tenantId, query, token).ConfigureAwait(false);
                foreach (FrontendContainer container in page.Objects)
                {
                    if (container.Active && container.State == ContainerStateEnum.Active) found.Add(container);
                }

                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) return found;
                continuation = page.ContinuationToken;
            }

            LogInfo("tenant " + tenantId + " has more containers than SMB offers as shares (" + WardenSmbConnection.MaxShares + ")");
            return found;
        }

        /// <summary>
        /// An active container of a tenant as it is now, or null.
        /// </summary>
        internal async Task<FrontendContainer?> ContainerAsync(string tenantId, string containerId, CancellationToken token)
        {
            string key = tenantId + "/" + containerId;
            long now = Environment.TickCount64;
            if (_Containers.TryGetValue(key, out WardenNfsCachedContainer? cached) && now - cached.ReadMs < _ContainerCacheMs) return cached.Container;
            int epoch = Epoch;
            FrontendContainer? container = await _Database.Containers.ReadAsync(tenantId, containerId, token).ConfigureAwait(false);
            if (container != null && (!container.Active || container.State != ContainerStateEnum.Active)) container = null;
            if (_Containers.Count >= _MaxCached) _Containers.Clear();
            if (epoch == Epoch) _Containers[key] = new WardenNfsCachedContainer(container, now);
            return container;
        }

        /// <summary>
        /// The POSIX ids that own what a session creates.
        /// </summary>
        internal async Task<PosixIdentity> OwnerAsync(WardenSmbSession session, CancellationToken token)
        {
            AuthenticationContext auth = session.Authentication;
            if (auth.PrincipalType == PrincipalTypeEnum.Credential && auth.Credential != null)
            {
                if (auth.Credential.PosixUid.HasValue && auth.Credential.PosixGid.HasValue) return new PosixIdentity(auth.Credential.PosixUid.Value, auth.Credential.PosixGid.Value);
                return await _Posix.EnsureCredentialAsync(session.TenantId, auth.Credential.Id, token).ConfigureAwait(false);
            }

            if (auth.User == null) throw new InvalidOperationException("The session is neither a credential nor a user.");
            if (auth.User.PosixUid.HasValue && auth.User.PosixGid.HasValue) return new PosixIdentity(auth.User.PosixUid.Value, auth.User.PosixGid.Value);
            return await _Posix.EnsureUserAsync(session.TenantId, auth.User.Id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// A connection signed in for the first time.
        /// </summary>
        internal void Opened(WardenSmbConnection connection)
        {
            _Connections[connection.InstanceId] = connection;
            _Monitor?.Watch(connection.TenantId);
            WardenTelemetry.ConnectionOpened(ProtocolEnum.Smb);
        }

        /// <summary>
        /// A sign-in failed: it goes to the request history, as a connection that never signed in has no entry of its own.
        /// </summary>
        internal void SignInFailed(WardenSmbConnection connection, SmbSignIn signIn)
        {
            WardenTelemetry.RecordRequest(ProtocolEnum.Smb, WardenTelemetry.OutcomeOf(_Unauthorized));
            if (_Connections.ContainsKey(connection.InstanceId)) return;
            RequestHistoryEntry entry = NewEntry(connection, _Unauthorized);
            entry.TenantId = signIn.Context.Authentication.Failed?.TenantId;
            entry.SessionDenials = 1;
            _History()?.Enqueue(entry);
        }

        internal void LogInfo(string message)
        {
            _Logging?.Info(_Header + message);
        }

        internal void LogDebug(string message)
        {
            _Logging?.Debug(_Header + message);
        }

        // An administrator ordered it (archive/FILE_PROTOCOLS_PLAN.md FP16.6).
        private async Task<string?> ReleaseAsync(FileHoldOrder order)
        {
            string? openId = State.LocalOpenId(order.OpenId);
            if (openId == null) return "The open is not of this Warden's current registration.";
            if (order.Kind == FileHoldKindEnum.Lock)
            {
                await State.ReleaseLocksAsync(openId).ConfigureAwait(false);
                return null;
            }

            // OpenCIFS names an open after its connection: <instance>:<number>.
            int colon = openId.LastIndexOf(':');
            OpenCifsServerHost? host = colon > 0 && _Connections.TryGetValue(openId.Substring(0, colon), out WardenSmbConnection? connection) ? connection.Host : null;
            if (host != null)
            {
                if (SmbOpenCloser.Missing != null) return "This Warden's OpenCIFS version has no way to close a client's file: " + SmbOpenCloser.Missing;
                await SmbOpenCloser.CloseAsync(host, openId, CancellationToken.None).ConfigureAwait(false);
            }

            await State.RelaxAsync(new HashSet<string>(StringComparer.Ordinal) { openId }).ConfigureAwait(false);
            return null;
        }

        // With the PROXY protocol on, clients reach a relay on the port, and OpenCIFS listens behind it on loopback.
        private void Listen()
        {
            if (!_Settings.ProxyProtocol.Enabled)
            {
                Listen(_Settings.Hostname == "*" ? _AnyAddress : _Settings.Hostname, _Settings.Port);
                return;
            }

            for (int attempt = 1; ; attempt++)
            {
                int port = FreeLoopbackPort();
                try
                {
                    Listen(IPAddress.Loopback.ToString(), port);
                }
                catch (InvalidOperationException) when (attempt < _LoopbackAttempts)
                {
                    // Something else took the port since.
                    continue;
                }

                WardenSmbProxyRelay relay = new WardenSmbProxyRelay(_Settings.ProxyProtocol, _Logging);
                try
                {
                    relay.Relay(_Settings.Hostname == "*" ? IPAddress.Any : IPAddress.Parse(_Settings.Hostname), _Settings.Port, port);
                }
                catch (SocketException ex)
                {
                    CancellationTokenSource? stop = Interlocked.Exchange(ref _StopServer, null);
                    stop?.Cancel();
                    throw new InvalidOperationException("SMB could not listen on " + _Settings.Hostname + ":" + _Settings.Port + ": " + ex.Message, ex);
                }

                _Relay = relay;
                return;
            }
        }

        private static int FreeLoopbackPort()
        {
            using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                return ((IPEndPoint)socket.LocalEndPoint!).Port;
            }
        }

        private void Listen(string address, int port)
        {
            OpenCifsServerOptions options = CreateOptions();
            options.BindAddress = address;
            options.BindPort = port;
            OpenCifsDirectTcpServer server = new OpenCifsDirectTcpServer(options, new OpenCifsServerSharedState(options), _ => new WardenSmbConnection(this).CreateHost(CreateOptions()), ex => LogDebug("connection failed: " + ex.Message));
            CancellationTokenSource stop = new CancellationTokenSource();
            Task run = server.RunAsync(stop.Token);
            if (run.IsFaulted)
            {
                Exception failure = run.Exception!.GetBaseException();
                stop.Dispose();
                throw new InvalidOperationException("SMB could not listen on " + address + ":" + port + ": " + failure.Message, failure);
            }

            _Server = server;
            _StopServer = stop;
            _Run = run;
        }

        private async Task UnlistenAsync()
        {
            CancellationTokenSource? stop = Interlocked.Exchange(ref _StopServer, null);
            if (stop == null) return;
            WardenSmbProxyRelay? relay = Interlocked.Exchange(ref _Relay, null);
            if (relay != null) await relay.DisposeAsync().ConfigureAwait(false);
            stop.Cancel();
            await EndAsync(_Run).ConfigureAwait(false);
            foreach (WardenSmbConnection connection in _Connections.Values) Closed(connection);
            stop.Dispose();
        }

        private async Task EndAsync(Task? task)
        {
            if (task == null) return;
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogInfo("stopping SMB: " + ex.Message);
            }
        }

        private async Task StopAsync(bool release)
        {
            if (_Monitor != null) _Monitor.Changed -= OnChanged;
            CancellationTokenSource? stop = Interlocked.Exchange(ref _Stop, null);
            if (stop == null) return;
            // Without its registration, nothing the connections let go of as they end reaches the nodes.
            if (!release) await _Instance.StopAsync(false).ConfigureAwait(false);
            stop.Cancel();
            await EndAsync(_Sweep).ConfigureAwait(false);
            await EndAsync(_Settle).ConfigureAwait(false);
            await UnlistenAsync().ConfigureAwait(false);
            if (_Notifier != null) await _Notifier.DisposeAsync().ConfigureAwait(false);
            await _Instance.StopAsync(release).ConfigureAwait(false);
            stop.Dispose();
        }

        private static RequestHistoryEntry NewEntry(WardenSmbConnection connection, int status)
        {
            DateTime now = DateTime.UtcNow;
            return new RequestHistoryEntry
            {
                Protocol = ProtocolEnum.Smb,
                Method = RequestHistoryEntry.SessionMethod,
                Path = "/smb",
                Url = "/smb",
                StatusCode = status,
                SourceIp = connection.ClientAddress,
                CreatedUtc = connection.ConnectedUtc,
                CompletedUtc = now,
                DurationMs = (now - connection.ConnectedUtc).TotalMilliseconds
            };
        }

        private OpenCifsServerOptions CreateOptions()
        {
            return new OpenCifsServerOptions
            {
                ServerName = _ServerName,
                MinimumDialect = SmbFrontend.DialectOf(_Settings.MinDialect),
                MaximumDialect = SmbFrontend.DialectOf(_Settings.MaxDialect),
                RequireSigning = true,
                RequireNtlmV2 = true,
                AllowGuest = false,
                AllowAnonymous = false,
                MapUnknownUsersToGuest = false,
                EnableSmb1 = false,
                EnableDirectoryLeasing = false,
                MaximumConnections = _Settings.MaxConnections
            };
        }

        private void OnChanged(object? sender, AuthzVersionChangedEventArgs args)
        {
            Interlocked.Increment(ref _Epoch);
            _Containers.Clear();
        }

        private void Closed(WardenSmbConnection connection)
        {
            if (!_Connections.TryRemove(connection.InstanceId, out _)) return;
            _ = ReleaseAsync(connection.InstanceId);
            WardenTelemetry.ConnectionClosed(ProtocolEnum.Smb);
            RequestHistoryEntry entry = NewEntry(connection, _Ok);
            WardenSmbSession? session = connection.First;
            if (session != null)
            {
                RequestContext context = session.SignIn.Context;
                entry.TenantId = context.TenantId;
                entry.UserId = context.UserId;
                entry.PrincipalName = RequestHistoryState.PrincipalNameOf(context);
            }

            entry.SessionCommands = connection.Requests;
            entry.SessionDenials = connection.Denials;
            _History()?.Enqueue(entry);
        }

        private async Task ReleaseAsync(string instanceId)
        {
            try
            {
                await State.ReleaseAsync(instanceId).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogInfo("releasing what a closed SMB connection held failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        // OpenCIFS does not say when a connection ends, so ended ones are found here; and share modes and locks of callers who
        // lost the right to hold up writers are dropped.
        private async Task SweepAsync(CancellationToken token)
        {
            int epoch = Epoch;
            long last = Environment.TickCount64;
            using (PeriodicTimer timer = new PeriodicTimer(_SweepInterval))
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    try
                    {
                        foreach (WardenSmbConnection connection in _Connections.Values)
                        {
                            if (!connection.IsAlive()) Closed(connection);
                        }

                        if (epoch == Epoch && Environment.TickCount64 - last < (long)WardenSmbConnection.CheckTtl.TotalMilliseconds) continue;
                        epoch = Epoch;
                        last = Environment.TickCount64;
                        HashSet<string> relaxed = new HashSet<string>(StringComparer.Ordinal);
                        foreach (WardenSmbConnection connection in _Connections.Values) await connection.CollectRelaxedAsync(relaxed, token).ConfigureAwait(false);
                        await State.RelaxAsync(relaxed).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
                    {
                        LogInfo("sweeping SMB connections failed: " + ex.GetType().Name + ": " + ex.Message);
                    }
                }
            }
        }
    }
}
