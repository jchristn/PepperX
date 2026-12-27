namespace PepperX.Warden.Server.DataPlane.Smb
{
    using System.Diagnostics;
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenCIFS.Protocol;
    using OpenCIFS.Server;
    using PepperX.Core.FileState;
    using PepperX.Core.Smb;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// One SMB connection to Warden (FP10.1, FP10.2, FP10.3): its sign-ins, the shares of its tenant, and the authorization of
    /// every request on it. The first sign-in ties the connection to its tenant; a sign-in to another tenant on it is refused.
    /// Thread-safe.
    /// </summary>
    internal sealed partial class WardenSmbConnection : IOpenCifsCredentialResolver, IOpenCifsKerberosAcceptor
    {
        /// <summary>
        /// How long a principal and its permissions are used before they are read again, when no change is announced.
        /// </summary>
        public static readonly TimeSpan CheckTtl = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Most containers of a tenant offered as shares.
        /// </summary>
        public const int MaxShares = 16384;

        /// <summary>
        /// The request being served by the calling flow, or null.
        /// </summary>
        public WardenSmbOperation? Current
        {
            get
            {
                return _Current.Value;
            }
        }

        /// <summary>
        /// ID of the connection's opens in the state store.
        /// </summary>
        public string InstanceId { get; } = "warden-" + Guid.NewGuid().ToString("N");

        /// <summary>
        /// The registration with the nodes the connection was made under (<see cref="WardenSmbStateStore.Generation"/>).
        /// </summary>
        public int Generation { get; }

        /// <summary>
        /// The tenant the connection is tied to, or null before the first sign-in.
        /// </summary>
        public string? TenantId { get; private set; } = null;

        /// <summary>
        /// When the client connected, UTC.
        /// </summary>
        public DateTime ConnectedUtc { get; } = DateTime.UtcNow;

        /// <summary>
        /// Requests authorized, permitted or not.
        /// </summary>
        public long Requests
        {
            get
            {
                return Interlocked.Read(ref _Requests);
            }
        }

        /// <summary>
        /// Requests refused.
        /// </summary>
        public long Denials
        {
            get
            {
                return Interlocked.Read(ref _Denials);
            }
        }

        /// <summary>
        /// The first session, or null before one signed in.
        /// </summary>
        public WardenSmbSession? First { get; private set; } = null;

        /// <summary>
        /// The client's address, or null.
        /// </summary>
        public string? ClientAddress
        {
            get
            {
                // Kept, because the relay for the PROXY protocol forgets a connection as it ends.
                _Address ??= _Frontend.AddressOf(_Host);
                return _Address?.ToString();
            }
        }

        /// <summary>
        /// The OpenCIFS host, or null before it is built.
        /// </summary>
        public OpenCifsServerHost? Host
        {
            get
            {
                return _Host;
            }
        }

        private const long _WatchCacheMs = 5000;
        private const int _MaxUnrecorded = 65536;
        private const int _MaxPermits = 16384;
        private const string _FailureMarker = "session setup failed";
        private const string _OtherTenant = "the connection belongs to another tenant";
        private const string _AgainMarker = "session setup reauthenticated session";
        private const string _SignedInMarker = "session setup authenticated session";
        private static readonly AsyncLocal<WardenSmbOperation?> _Current = new AsyncLocal<WardenSmbOperation?>();
        private readonly WardenSmbFrontend _Frontend;
        private readonly ConcurrentDictionary<string, WardenSmbSession> _ByKey = new ConcurrentDictionary<string, WardenSmbSession>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<ulong, WardenSmbSession> _BySession = new ConcurrentDictionary<ulong, WardenSmbSession>();
        private readonly ConcurrentDictionary<string, WardenSmbOpen> _Opens = new ConcurrentDictionary<string, WardenSmbOpen>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, WardenSmbOpen> _Unrecorded = new ConcurrentDictionary<string, WardenSmbOpen>(StringComparer.Ordinal);
        private readonly object _SignInLock = new object();
        private readonly List<SmbSignIn> _Pending = new List<SmbSignIn>();
        private readonly Dictionary<string, FrontendContainer> _Containers = new Dictionary<string, FrontendContainer>(StringComparer.Ordinal);
        private readonly Dictionary<string, FrontendContainer> _Shares = new Dictionary<string, FrontendContainer>(StringComparer.OrdinalIgnoreCase);
        // By the containers' names on the nodes.
        private readonly ConcurrentDictionary<string, WardenSmbFileSystem> _ByBackend = new ConcurrentDictionary<string, WardenSmbFileSystem>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, WardenSmbVerdict> _MayWatch = new ConcurrentDictionary<string, WardenSmbVerdict>(StringComparer.Ordinal);
        private volatile IPAddress? _Address = null;
        private OpenCifsServerHost? _Host = null;
        private long _Requests = 0;
        private long _Denials = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="frontend">Frontend.</param>
        public WardenSmbConnection(WardenSmbFrontend frontend)
        {
            _Frontend = frontend ?? throw new ArgumentNullException(nameof(frontend));
            Generation = frontend.State.Generation;
        }

        /// <summary>
        /// Build the connection's OpenCIFS host. Each connection has its own shared state object, over the common store: OpenCIFS
        /// sends change notifications to every host of one by share name, and names repeat between tenants.
        /// </summary>
        /// <param name="options">Options, for this connection alone.</param>
        /// <returns>The host.</returns>
        public OpenCifsServerHost CreateHost(OpenCifsServerOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            options.CredentialResolver = this;
            // Offered to every client that connects, whose tenant nobody knows yet; a client without a ticket goes on with NTLM.
            if (_Frontend.Protocols.Limits.AllowedSmbMethods.Contains(SmbAuthMethodEnum.Kerberos))
            {
                options.KerberosAcceptor = this;
                options.KerberosReplayCache = _Frontend.Replays;
            }

            options.InstanceId = InstanceId;
            options.SharedStateStore = new WardenSmbConnectionStore(_Frontend.State, this);
            options.DiagnosticLogger = OnDiagnostic;
            // OpenCIFS decides whether to encrypt a session as it ends the sign-in; until the tenant is known it is off, so that
            // a client that cannot encrypt reaches the tenant's policy instead of being held to SMB 2.1.
            options.RequireEncryptionForSmb3 = false;
            options.RequestCallbacks = new OpenCifsServerRequestCallbacks
            {
                AuthenticatedSessionCallback = OnAuthenticated,
                CreateCallback = OnCreate,
                SetInfoCallback = OnSetInfo
            };
            OpenCifsServerHost host = new OpenCifsServerHost(options, new OpenCifsServerSharedState(options));
            // A host without shares would serve a local folder under Options.ShareName. This one is never reachable.
            FrontendContainer none = new FrontendContainer { Name = Guid.NewGuid().ToString("N"), State = ContainerStateEnum.Deleting, Active = false };
            WardenSmbFileSystem closed = new WardenSmbFileSystem(_Frontend, this, none);
            host.RegisterShare(new OpenCifsServerShare(none.Name, closed, closed));
            _Host = host;
            return host;
        }

        /// <summary>
        /// Whether a session of the connection is still signed in.
        /// </summary>
        /// <returns>True when one is.</returns>
        public bool IsAlive()
        {
            OpenCifsServerHost? host = _Host;
            if (host == null) return false;
            foreach (KeyValuePair<ulong, WardenSmbSession> pair in _BySession)
            {
                if (host.TryGetSessionIdentity(pair.Key, out OpenCifsServerSessionIdentity? identity) && identity != null) return true;
                // OpenCIFS lists the session only after the callback that put it here.
                if (Environment.TickCount64 - pair.Value.CheckedMs < WardenSmbFrontend.SettleMs) return true;
            }

            return false;
        }

        /// <inheritdoc />
        public async ValueTask<OpenCifsServerCredential?> ResolveAsync(OpenCifsServerCredentialRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            RequestContext context = NewContext("SESSION_SETUP", null);
            int epoch = _Frontend.Epoch;
            SmbSignIn signIn = await _Frontend.Authentication.BeginNtlmAsync(request.UserName, context, cancellationToken).ConfigureAwait(false);
            lock (_SignInLock) _Pending.Add(signIn);
            if (signIn.Refusal != null || signIn.NtHash == null || context.TenantId == null) return null;

            SmbTenantSettings settings = await _Frontend.Protocols.SmbInForceAsync(context.TenantId, cancellationToken).ConfigureAwait(false);
            signIn.Refusal = PolicyRefusal(settings, signIn.Method);
            if (signIn.Refusal == null && TenantId != null && !String.Equals(TenantId, context.TenantId, StringComparison.Ordinal)) signIn.Refusal = _OtherTenant;
            if (signIn.Refusal != null) return null;

            WardenSmbSession session = await ExpectAsync(signIn, context.TenantId, settings, epoch, cancellationToken).ConfigureAwait(false);
            return OpenCifsServerCredential.FromNtHash(signIn.NtHash, session.Key);
        }

        // A session that begins once OpenCIFS has checked the client, with the shares of its tenant.
        private async Task<WardenSmbSession> ExpectAsync(SmbSignIn signIn, string tenantId, SmbTenantSettings settings, int epoch, CancellationToken token)
        {
            WardenSmbSession session = new WardenSmbSession(signIn, settings, epoch);
            List<FrontendContainer> containers = await _Frontend.ContainersAsync(tenantId, token).ConfigureAwait(false);
            lock (_SignInLock)
            {
                if (TenantId == null)
                {
                    foreach (FrontendContainer container in containers) _Containers.TryAdd(container.Id, container);
                }
            }

            _ByKey[session.Key] = session;
            return session;
        }

        /// <summary>
        /// The session of a call, checked: signed in, still allowed to act, and encrypted when its tenant says so.
        /// </summary>
        /// <param name="principal">The principal OpenCIFS has for the session.</param>
        /// <param name="sessionId">Session ID.</param>
        /// <param name="dialect">Dialect.</param>
        /// <param name="encrypted">Whether the session encrypts.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The session. Never null.</returns>
        /// <exception cref="OpenCifsFileSystemException">The session may not act.</exception>
        public async Task<WardenSmbSession> SessionAsync(string? principal, ulong sessionId, SmbDialect? dialect, bool encrypted, CancellationToken token)
        {
            if (principal == null || !_ByKey.TryGetValue(principal, out WardenSmbSession? session)) throw Denied("The session is not signed in to a tenant.");
            if (!session.Completed) Complete(session);
            if (TenantId != null && !String.Equals(TenantId, session.TenantId, StringComparison.Ordinal))
            {
                // A session that signed in again as someone of another tenant: OpenCIFS does not ask before accepting that.
                End(session, _OtherTenant);
            }

            _BySession[sessionId] = session;
            await CheckAsync(session, token).ConfigureAwait(false);
            if (session.Ended == null && !encrypted && session.Encryption == SmbEncryptionEnum.Required && dialect.HasValue && dialect.Value >= SmbDialect.Smb30)
            {
                End(session, "the tenant requires encryption for SMB 3, and the session is not encrypted");
            }

            if (session.Ended != null)
            {
                Interlocked.Increment(ref _Requests);
                Interlocked.Increment(ref _Denials);
                throw Denied("The session may not act any more: " + session.Ended + ".");
            }

            return session;
        }

        /// <summary>
        /// Authorize an operation on a container; a refusal is audited.
        /// </summary>
        /// <param name="session">Session.</param>
        /// <param name="operation">Operation, as <see cref="OperationScopeMap.SmbOperations"/> names it.</param>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="OpenCifsFileSystemException">Refused (STATUS_ACCESS_DENIED).</exception>
        public async Task AuthorizeAsync(WardenSmbSession session, string operation, FrontendContainer container, CancellationToken token)
        {
            Interlocked.Increment(ref _Requests);
            OperationScope scope = OperationScopeMap.ClassifySmb(operation);
            string key = PermitKey(scope, container);
            int epoch = _Frontend.Epoch;
            string? refusal = await RefusalAsync(session, scope, container, token).ConfigureAwait(false);
            if (refusal == null && session.CheckedEpoch == epoch && session.Permits.TryGetValue(key, out long until) && until > Environment.TickCount64) return;
            RequestContext context = NewContext(operation, container.Name);
            context.TenantId = session.TenantId;
            context.Authentication = session.Authentication;
            long started = Stopwatch.GetTimestamp();
            AuthorizationDecision decision = await _Frontend.Authorization.AuthorizeAsync(context, scope, container.Id, token, refusal).ConfigureAwait(false);
            WardenFileCall.Stage(ProtocolEnum.Smb, RequestStageEnum.Authorize, started);
            if (!decision.IsPermitted)
            {
                Interlocked.Increment(ref _Denials);
                throw Denied(session.Display + " may not " + operation + " in container '" + container.Name + "'" + (decision.IsThrottled ? " (too many refused requests)" : refusal != null ? ": " + refusal : String.Empty) + ".");
            }

            Permit(session, key, epoch);
        }

        /// <summary>
        /// Whether a session may do an operation, for a decision that is not a refusal: nothing is audited.
        /// </summary>
        /// <param name="session">Session.</param>
        /// <param name="operation">Operation.</param>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it may.</returns>
        public async Task<bool> MayAsync(WardenSmbSession session, string operation, FrontendContainer container, CancellationToken token)
        {
            if (session.Ended != null) return false;
            RequestContext context = new RequestContext { TenantId = session.TenantId, Authentication = session.Authentication };
            OperationScope scope = OperationScopeMap.ClassifySmb(operation);
            if (await RefusalAsync(session, scope, container, token).ConfigureAwait(false) != null) return false;
            if (context.IsAdmin || context.IsTenantAdmin) return true;
            int epoch = _Frontend.Epoch;
            if (session.CheckedEpoch == epoch && session.Permits.TryGetValue(PermitKey(scope, container), out long until) && until > Environment.TickCount64) return true;
            AuthorizationDecision decision = await _Frontend.Authorization.EvaluateAsync(session.TenantId, session.Authentication.PrincipalType ?? PrincipalTypeEnum.Credential, session.Authentication.PrincipalId ?? String.Empty, scope.ResourceType, scope.OperationType, container.Id, scope.IsAdminClass, token).ConfigureAwait(false);
            return decision.IsPermitted;
        }

        /// <summary>
        /// The connection's share of a container of its tenant.
        /// </summary>
        /// <param name="backendName">The container's name on the nodes.</param>
        /// <returns>The share, or null when the container is not of the connection's tenant or the client is not signed in.</returns>
        public WardenSmbFileSystem? ShareOf(string backendName)
        {
            return _ByBackend.TryGetValue(backendName, out WardenSmbFileSystem? share) ? share : null;
        }

        /// <summary>
        /// Whether a session of the connection may list a container's folders, and so hear of changes in them.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when one may.</returns>
        public async Task<bool> MayWatchAsync(FrontendContainer container, CancellationToken token)
        {
            int epoch = _Frontend.Epoch;
            if (_MayWatch.TryGetValue(container.Id, out WardenSmbVerdict? known) && known.Epoch == epoch && known.UntilMs > Environment.TickCount64) return known.Permitted;
            bool may = false;
            foreach (WardenSmbSession session in _BySession.Values)
            {
                await CheckAsync(session, token).ConfigureAwait(false);
                if (!await MayAsync(session, "QUERY_DIRECTORY", container, token).ConfigureAwait(false)) continue;
                may = true;
                break;
            }

            _MayWatch[container.Id] = new WardenSmbVerdict(may, epoch, Environment.TickCount64 + _WatchCacheMs);
            return may;
        }

        /// <summary>
        /// Remember whose an open is.
        /// </summary>
        /// <param name="openId">Open ID.</param>
        /// <param name="containerId">Container ID.</param>
        /// <param name="operation">The CREATE request.</param>
        public void NoteOpen(string openId, string containerId, WardenSmbOperation operation)
        {
            WardenSmbOpen open = new WardenSmbOpen(operation.Session, ContainerOf(containerId) ?? new FrontendContainer { Id = containerId, TenantId = operation.Session.TenantId });
            if (operation.Recorded)
            {
                _Opens[openId] = open;
                return;
            }

            // Kept only to name the caller when it asks for a lock; OpenCIFS does not say when such an open closes.
            if (_Unrecorded.Count >= _MaxUnrecorded) _Unrecorded.Clear();
            _Unrecorded[openId] = open;
        }

        /// <summary>
        /// Forget an open that closes.
        /// </summary>
        /// <param name="openId">Open ID.</param>
        /// <returns>The open, or null when it is not of this connection.</returns>
        public WardenSmbOpen? ForgetOpen(string openId)
        {
            return _Opens.TryRemove(openId, out WardenSmbOpen? open) ? open : null;
        }

        /// <summary>
        /// Whether an open may take a byte-range lock now (<c>LOCK</c>, <c>Object:Update</c>). A refusal is audited.
        /// </summary>
        /// <param name="openId">Open ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it may.</returns>
        public async Task<bool> MayLockAsync(string openId, CancellationToken token)
        {
            bool recorded = _Opens.TryGetValue(openId, out WardenSmbOpen? open);
            if (!recorded && !_Unrecorded.TryGetValue(openId, out open)) return false;
            try
            {
                await CheckAsync(open!.Session, token).ConfigureAwait(false);
                if (open.Session.Ended != null) return false;
                await AuthorizeAsync(open.Session, "LOCK", open.Container, token).ConfigureAwait(false);
                // An open made while its caller could only read is in no share mode; its locks would be the only trace of it.
                return recorded;
            }
            catch (OpenCifsFileSystemException)
            {
                return false;
            }
        }

        /// <summary>
        /// The recorded opens whose session may no longer hold up writers.
        /// </summary>
        /// <param name="into">Set to add the open IDs to.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task CollectRelaxedAsync(HashSet<string> into, CancellationToken token)
        {
            Dictionary<string, bool> answers = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, WardenSmbOpen> pair in _Opens)
            {
                WardenSmbSession session = pair.Value.Session;
                string key = session.Key + "|" + pair.Value.Container.Id;
                if (!answers.TryGetValue(key, out bool may))
                {
                    await CheckAsync(session, token).ConfigureAwait(false);
                    may = await MayAsync(session, "LOCK", pair.Value.Container, token).ConfigureAwait(false);
                    answers[key] = may;
                }

                if (!may) into.Add(pair.Key);
            }
        }

        /// <summary>
        /// Decide how the open being created takes part in share modes, and rewrite its request to match. A caller with
        /// <c>Object:Update</c> takes part in full. One with only <c>Object:Delete</c> is recorded, so that deletes wait for its
        /// handle, but shares everything. Any other caller is not recorded.
        /// </summary>
        /// <param name="session">Session.</param>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task DecideSharingAsync(WardenSmbSession session, FrontendContainer container, CancellationToken token)
        {
            WardenSmbOperation? operation = Current;
            if (operation == null || operation.Create == null || operation.Shares != null) return;
            bool update = await MayAsync(session, "CREATE:Share", container, token).ConfigureAwait(false);
            operation.Shares = update;
            operation.Recorded = update || await MayAsync(session, "SET_INFO:Delete", container, token).ConfigureAwait(false);
            if (!update) operation.Create.ShareAccess = WardenSmbAccess.ShareAll;
        }

        /// <summary>
        /// A request context, for authorization and audit.
        /// </summary>
        /// <param name="operation">Operation.</param>
        /// <param name="container">Container name, or null.</param>
        /// <returns>The context. Never null.</returns>
        public RequestContext NewContext(string operation, string? container)
        {
            RequestContext context = new RequestContext();
            context.Protocol = ProtocolEnum.Smb;
            context.Method = operation;
            context.RawUrl = "/smb" + (container != null ? "/" + container : String.Empty);
            context.SourceIp = ClientAddress;
            context.UserAgent = "smb";
            return context;
        }

        private FrontendContainer? ContainerOf(string containerId)
        {
            lock (_SignInLock) return _Containers.TryGetValue(containerId, out FrontendContainer? container) ? container : null;
        }

        // What the container's own file access says now: a share and an open keep the container as it was when they began.
        private async Task<string?> RefusalAsync(WardenSmbSession session, OperationScope scope, FrontendContainer container, CancellationToken token)
        {
            FrontendContainer? now = await _Frontend.ContainerAsync(session.TenantId, container.Id, token).ConfigureAwait(false);
            return now == null ? "the container was deleted or disabled" : now.FileAccess.Refusal(ProtocolEnum.Smb, scope.OperationType);
        }

        private static string? PolicyRefusal(SmbTenantSettings settings, SmbAuthMethodEnum method)
        {
            if (!settings.Enabled) return "the tenant does not offer SMB";
            if (!settings.Accepts(method)) return "the tenant does not accept " + (method == SmbAuthMethodEnum.Kerberos ? "Kerberos" : method == SmbAuthMethodEnum.Password ? "SMB passwords" : "access keys") + " for SMB";
            return null;
        }

        private static OpenCifsFileSystemException Denied(string message)
        {
            return new OpenCifsFileSystemException(NtStatus.AccessDenied, message);
        }

        private static string PermitKey(OperationScope scope, FrontendContainer container)
        {
            return scope.ResourceType + ":" + scope.OperationType + "|" + container.Id;
        }

        private void Permit(WardenSmbSession session, string key, int epoch)
        {
            // A permit found before a change must not outlive it: it counts only while the session was checked in this epoch.
            if (epoch != _Frontend.Epoch || session.CheckedEpoch != epoch) return;
            if (session.Permits.Count >= _MaxPermits) session.Permits.Clear();
            session.Permits[key] = Environment.TickCount64 + (long)CheckTtl.TotalMilliseconds;
        }

        // Read the principal, its tenant, and the tenant's SMB settings again when something may have changed.
        private async Task CheckAsync(WardenSmbSession session, CancellationToken token)
        {
            if (session.Ended != null || IsFresh(session)) return;
            await session.Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (session.Ended != null || IsFresh(session)) return;
                int epoch = _Frontend.Epoch;
                bool kerberos = session.SignIn.Method == SmbAuthMethodEnum.Kerberos;
                AuthenticationContext? now = kerberos
                    ? await RecheckKerberosAsync(session.SignIn, token).ConfigureAwait(false)
                    : await _Frontend.Authentication.RecheckNtlmAsync(session.SignIn, token).ConfigureAwait(false);
                if (now == null)
                {
                    End(session, kerberos ? "its realm, user, or tenant is no longer active, or its principal maps to another user" : "its credential, user, or tenant is no longer active, or its secret changed");
                    return;
                }

                SmbTenantSettings settings = await _Frontend.Protocols.SmbInForceAsync(session.TenantId, token).ConfigureAwait(false);
                string? refusal = PolicyRefusal(settings, session.SignIn.Method);
                if (refusal != null)
                {
                    End(session, refusal);
                    return;
                }

                session.Authentication = now;
                session.Encryption = settings.Encryption;
                session.Permits.Clear();
                session.CheckedMs = Environment.TickCount64;
                session.CheckedEpoch = epoch;
            }
            finally
            {
                session.Gate.Release();
            }
        }

        private bool IsFresh(WardenSmbSession session)
        {
            return session.CheckedEpoch == _Frontend.Epoch && Environment.TickCount64 - session.CheckedMs < (long)CheckTtl.TotalMilliseconds;
        }

        private void End(WardenSmbSession session, string reason)
        {
            if (session.Ended != null) return;
            session.Ended = reason;
            session.Permits.Clear();
            RequestContext context = NewContext("SESSION", null);
            context.TenantId = session.TenantId;
            context.Authentication = session.Authentication;
            _Frontend.Audit?.Post(AuditEventTypeEnum.AuthFailure, context, "SMB session of " + session.Display + " refused: " + reason, 403);
            _Frontend.LogInfo("SMB session of " + session.Display + " from " + (context.SourceIp ?? "unknown") + " refused: " + reason);
        }

        private void Complete(WardenSmbSession session)
        {
            lock (_SignInLock)
            {
                if (session.Completed) return;
                session.Completed = true;
                _Pending.Remove(session.SignIn);
            }

            _Frontend.Authentication.CompleteSmb(session.SignIn);
            session.Authentication = session.SignIn.Context.Authentication;
        }

        // OpenCIFS checked the client's proof and asks whether to accept the session.
        private NtStatus? OnAuthenticated(OpenCifsServerAuthenticatedSessionContext context)
        {
            string? key = context.Identity?.Principal;
            if (key == null || !_ByKey.TryGetValue(key, out WardenSmbSession? session)) return NtStatus.AccessDenied;
            OpenCifsServerHost host = _Host!;
            bool first = false;
            bool refused = false;
            lock (_SignInLock)
            {
                if (TenantId != null && !String.Equals(TenantId, session.TenantId, StringComparison.Ordinal))
                {
                    refused = true;
                    _Pending.Remove(session.SignIn);
                }
                else if (TenantId == null)
                {
                    first = true;
                    TenantId = session.TenantId;
                    First = session;
                    foreach (FrontendContainer container in _Containers.Values)
                    {
                        if (!String.Equals(container.TenantId, TenantId, StringComparison.Ordinal) || !_Shares.TryAdd(container.Name, container)) continue;
                        WardenSmbFileSystem fileSystem = new WardenSmbFileSystem(_Frontend, this, container);
                        host.RegisterShare(new OpenCifsServerShare(container.Name, fileSystem, fileSystem));
                        if (!String.IsNullOrEmpty(container.BackendName)) _ByBackend[container.BackendName] = fileSystem;
                    }
                }
            }

            if (refused)
            {
                _ByKey.TryRemove(key, out _);
                _ = FailAsync(session.SignIn, _OtherTenant);
                return NtStatus.AccessDenied;
            }

            Complete(session);
            session.CheckedMs = Environment.TickCount64;
            _BySession[context.SessionId] = session;
            host.Options.RequireEncryptionForSmb3 = session.Encryption != SmbEncryptionEnum.Off;
            if (first) _Frontend.Opened(this);
            _Frontend.LogInfo("SMB session of " + session.Display + " (tenant " + session.TenantId + ") by " + session.SignIn.Method + " from " + (ClientAddress ?? "unknown"));
            return null;
        }

        /// <summary>
        /// A sign-in is over and its session has its keys: the next one on this connection starts without a policy. OpenCIFS
        /// refuses a sign-in on a connection that cannot encrypt while the option is on, whatever its tenant's policy; under
        /// <see cref="SmbEncryptionEnum.Required"/> <see cref="SessionAsync"/> ends such a session.
        /// </summary>
        public void SignInSettled()
        {
            OpenCifsServerHost? host = _Host;
            if (host != null) host.Options.RequireEncryptionForSmb3 = false;
        }

        private NtStatus? OnCreate(OpenCifsServerCreateContext context)
        {
            // No oplocks or leases for anyone (and so no durable handles): what a client does in its cache would reach neither the
            // permission checks and the audit log nor a container's withdrawal, and nodes cannot ask a client of Warden to give one up.
            context.Request.RequestedOplockLevel = Smb2OplockLevel.None;
            if (!_BySession.TryGetValue(context.SessionId, out WardenSmbSession? session)) return NtStatus.AccessDenied;
            _Current.Value = new WardenSmbOperation(session, context.Request);
            // The nodes may refuse the open for one of another protocol; the store then tells it to this request alone.
            CifsStateFlow.Begin();
            CifsStateFlow.NameClient(session.Display, _Address ??= _Frontend.AddressOf(_Host));
            return null;
        }

        private NtStatus? OnSetInfo(OpenCifsServerSetInfoContext context)
        {
            if (!_BySession.TryGetValue(context.SessionId, out WardenSmbSession? session)) return NtStatus.AccessDenied;
            _Current.Value = new WardenSmbOperation(session, null);
            Smb2SetInfoRequest request = context.Request;
            bool disposition = request.InfoType == Smb2InfoType.File
                && (request.FileInfoClass == FileInformationClass.DispositionInformation || request.FileInfoClass == FileInformationClass.DispositionInformationEx);
            if (!disposition || request.Buffer.Length == 0 || (request.Buffer[0] & 1) == 0) return null;
            FrontendContainer? container;
            lock (_SignInLock) _Shares.TryGetValue(context.ShareName, out container);
            if (container == null) return NtStatus.AccessDenied;
            try
            {
                // OpenCIFS asks no file system before it marks a file for deletion, and this callback is not async. The answer
                // is almost always cached.
                MayMarkAsync(session, container).GetAwaiter().GetResult();
                return null;
            }
            catch (OpenCifsFileSystemException ex)
            {
                return ex.Status;
            }
        }

        private async Task MayMarkAsync(WardenSmbSession session, FrontendContainer container)
        {
            await CheckAsync(session, CancellationToken.None).ConfigureAwait(false);
            if (session.Ended != null) throw Denied("The session may not act any more.");
            await AuthorizeAsync(session, "SET_INFO:Delete", container, CancellationToken.None).ConfigureAwait(false);
        }

        // A session that signs in again keeps the identity it has, whoever signed in; OpenCIFS calls no callback for it.
        private void OnSignedInAgain(string message)
        {
            SmbSignIn? again = null;
            lock (_SignInLock)
            {
                foreach (SmbSignIn pending in _Pending)
                {
                    if (message.Contains("\\" + pending.UserName + "'; the session keeps", StringComparison.Ordinal)) again = pending;
                }

                if (again == null) return;
                _Pending.Remove(again);
            }

            foreach (KeyValuePair<string, WardenSmbSession> pair in _ByKey)
            {
                if (ReferenceEquals(pair.Value.SignIn, again)) _ByKey.TryRemove(pair.Key, out _);
            }

            _Frontend.Authentication.CompleteSmb(again);
        }

        // OpenCIFS reports a finished and a failed sign-in only as a diagnostic line. They contain the markers; WardenSmbSuite
        // fails when a new OpenCIFS words them another way.
        private void OnDiagnostic(string message)
        {
            _Frontend.LogDebug(message);
            if (message != null && message.Contains(_SignedInMarker, StringComparison.OrdinalIgnoreCase)) SignInSettled();
            if (message != null && message.Contains(_AgainMarker, StringComparison.OrdinalIgnoreCase)) OnSignedInAgain(message);
            if (message == null || message.IndexOf(_FailureMarker, StringComparison.OrdinalIgnoreCase) < 0) return;
            if (message.Contains(_KerberosFailure, StringComparison.OrdinalIgnoreCase))
            {
                OnKerberosFailed(message);
                return;
            }

            SmbSignIn? failed = null;
            lock (_SignInLock)
            {
                // The line ends with the user name, where it has one; else the newest sign-in is the one that failed.
                foreach (SmbSignIn pending in _Pending)
                {
                    if (message.EndsWith("\\" + pending.UserName + "'.", StringComparison.Ordinal)) failed = pending;
                }

                if (failed == null && _Pending.Count > 0) failed = _Pending[_Pending.Count - 1];
                if (failed != null) _Pending.Remove(failed);
            }

            if (failed != null) _ = FailAsync(failed, null);
            else _ = FailAsync(new SmbSignIn(NewContext("SESSION_SETUP", null)) { Refusal = "malformed, anonymous, or incomplete sign-in" }, null);
        }

        private async Task FailAsync(SmbSignIn signIn, string? reason)
        {
            try
            {
                Interlocked.Increment(ref _Denials);
                await _Frontend.Authentication.FailSmbAsync(signIn, reason, CancellationToken.None).ConfigureAwait(false);
                _Frontend.SignInFailed(this, signIn);
                _Frontend.LogInfo("SMB sign-in from " + (signIn.Context.SourceIp ?? "unknown") + " refused: " + (signIn.Refusal ?? reason ?? "wrong password"));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _Frontend.LogInfo("a refused SMB sign-in could not be recorded: " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
