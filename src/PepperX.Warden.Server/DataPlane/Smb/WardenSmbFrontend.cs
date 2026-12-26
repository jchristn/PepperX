namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Server;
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
    /// required. Share modes and locks are kept in this replica. Thread-safe.
    /// </summary>
    public sealed class WardenSmbFrontend : IAsyncDisposable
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
        public WardenSmbStateStore State { get; } = new WardenSmbStateStore();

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

        internal AuthenticationService Authentication { get; }

        internal AuthorizationEvaluator Authorization { get; }

        internal FileProtocolService Protocols { get; }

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
        private readonly ConcurrentDictionary<string, long> _Sizes = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private OpenCifsDirectTcpServer? _Server = null;
        private CancellationTokenSource? _Stop = null;
        private Task? _Run = null;
        private Task? _Sweep = null;
        private int _Epoch = 0;

        /// <summary>
        /// Instantiate. Call <see cref="Start"/> to listen.
        /// </summary>
        /// <param name="settings">Listener settings, read once.</param>
        /// <param name="database">Driver.</param>
        /// <param name="authentication">Authentication service.</param>
        /// <param name="authorization">Authorization evaluator; its audit sink records refusals.</param>
        /// <param name="protocols">Tenant file-protocol settings.</param>
        /// <param name="posix">POSIX ids, which own new files.</param>
        /// <param name="node">Node filesystem client that keeps node error codes.</param>
        /// <param name="audit">Audit, or null.</param>
        /// <param name="monitor">Authorization change monitor, or null.</param>
        /// <param name="history">Request history now, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public WardenSmbFrontend(SmbListenerSettings settings, DatabaseDriverBase database, AuthenticationService authentication, AuthorizationEvaluator authorization, FileProtocolService protocols, PosixIdService posix, NfsNodeClient node, AuditService? audit, AuthzVersionMonitor? monitor, Func<RequestHistoryRecorder?> history, LoggingModule? logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            Authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            Authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
            Protocols = protocols ?? throw new ArgumentNullException(nameof(protocols));
            _Posix = posix ?? throw new ArgumentNullException(nameof(posix));
            Node = node ?? throw new ArgumentNullException(nameof(node));
            Snapshots = new WardenSnapshotTree(Node);
            _History = history ?? throw new ArgumentNullException(nameof(history));
            Audit = audit;
            _Monitor = monitor;
            _Logging = logging;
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
            OpenCifsServerOptions options = CreateOptions();
            _Server = new OpenCifsDirectTcpServer(options, new OpenCifsServerSharedState(options), _ => new WardenSmbConnection(this).CreateHost(CreateOptions()), ex => LogDebug("connection failed: " + ex.Message));
            _Stop = new CancellationTokenSource();
            _Run = _Server.RunAsync(_Stop.Token);
            if (_Run.IsFaulted)
            {
                Exception failure = _Run.Exception!.GetBaseException();
                _Server = null;
                throw new InvalidOperationException("SMB could not listen on " + _Settings.Hostname + ":" + _Settings.Port + ": " + failure.Message, failure);
            }

            _Sweep = SweepAsync(_Stop.Token);
            LogInfo("SMB listening on " + _Settings.Hostname + ":" + _Settings.Port + " (dialects " + _Settings.MinDialect + " to " + _Settings.MaxDialect + ", signing required)");
        }

        /// <summary>
        /// Stop listening and close every connection.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            if (_Monitor != null) _Monitor.Changed -= OnChanged;
            CancellationTokenSource? stop = Interlocked.Exchange(ref _Stop, null);
            if (stop == null) return;
            stop.Cancel();
            foreach (Task? task in new Task?[] { _Run, _Sweep })
            {
                if (task == null) continue;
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

            foreach (WardenSmbConnection connection in _Connections.Values) Closed(connection);
            stop.Dispose();
        }

        /// <summary>
        /// The active containers of a tenant, up to <see cref="WardenSmbConnection.MaxShares"/>.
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
        /// Remember the size of a file with uncommitted writes; the node's records show the committed one.
        /// </summary>
        internal void NoteSize(string containerId, long objectId, long size)
        {
            if (_Sizes.Count >= _MaxCached) _Sizes.Clear();
            _Sizes[containerId + ":" + objectId] = size;
        }

        internal void ForgetSize(string containerId, long objectId)
        {
            _Sizes.TryRemove(containerId + ":" + objectId, out _);
        }

        internal long? PendingSize(string containerId, long objectId)
        {
            return _Sizes.TryGetValue(containerId + ":" + objectId, out long size) ? size : null;
        }

        /// <summary>
        /// A connection signed in for the first time.
        /// </summary>
        internal void Opened(WardenSmbConnection connection)
        {
            _Connections[connection.InstanceId] = connection;
            WardenTelemetry.ConnectionOpened(ProtocolEnum.Smb);
        }

        /// <summary>
        /// A sign-in failed: it goes to the request history, as a connection that never signed in has no entry of its own.
        /// </summary>
        internal void SignInFailed(WardenSmbConnection connection, NtlmSignIn signIn)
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
                BindAddress = _Settings.Hostname == "*" ? _AnyAddress : _Settings.Hostname,
                BindPort = _Settings.Port,
                MinimumDialect = SmbFrontend.DialectOf(_Settings.MinDialect),
                MaximumDialect = SmbFrontend.DialectOf(_Settings.MaxDialect),
                RequireSigning = true,
                RequireNtlmV2 = true,
                AllowGuest = false,
                AllowAnonymous = false,
                MapUnknownUsersToGuest = false,
                EnableSmb1 = false,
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
            State.Release(connection.InstanceId);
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
                        State.Relax(relaxed);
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
