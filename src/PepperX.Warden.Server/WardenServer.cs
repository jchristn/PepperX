namespace PepperX.Warden.Server
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.SharedState;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.Mcp;
    using PepperX.Warden.Server.DataPlane.Rest;
    using PepperX.Warden.Server.DataPlane.S3;
    using PepperX.Warden.Server.DataPlane.Resp;
    using PepperX.Warden.Server.Routes;
    using PepperX.Warden.Server.Security;
    using PepperX.Warden.Server.Serialization;
    using PepperX.Warden.Server.Services;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// One Warden instance: the management listener now; the embedded Switchboard data plane is added by W14.
    /// Runs until its token is cancelled, then shuts down gracefully (W1.7). Not thread-safe for concurrent
    /// <see cref="RunAsync"/> calls; call it once.
    /// </summary>
    public sealed class WardenServer : IDisposable
    {
        /// <summary>
        /// The readiness service. Other components register their checks here before <see cref="RunAsync"/>.
        /// </summary>
        public ReadinessService Readiness { get; } = new ReadinessService();

        /// <summary>
        /// Warden's database, opened and migrated by <see cref="RunAsync"/>. Null before then.
        /// </summary>
        public DatabaseDriverBase? Database { get; private set; } = null;

        /// <summary>
        /// Authentication, built by <see cref="RunAsync"/> once the database opens. Null before then.
        /// </summary>
        public AuthenticationService? Authentication { get; private set; } = null;

        /// <summary>
        /// The embedded Switchboard data plane, started by <see cref="RunAsync"/> when any data-plane listener is
        /// enabled. Null before then or when every listener is disabled.
        /// </summary>
        public SwitchboardHost? DataPlane { get; private set; } = null;

        /// <summary>
        /// This replica's leases for singleton jobs (W14.3). Null before <see cref="RunAsync"/> opens the database.
        /// </summary>
        public LeaseKeeper? Leases { get; private set; } = null;

        /// <summary>
        /// The shared state store on the nodes (W14.4), or null when <c>SharedState.Enabled</c> is false.
        /// </summary>
        public RespSharedStore? SharedStore { get; private set; } = null;

        /// <summary>
        /// Lease name for the maintenance job (pruning sessions and nonces).
        /// </summary>
        public const string MaintenanceLease = "maintenance";

        /// <summary>
        /// Authorization (W5): the evaluator over the effective permission resolver, its cache, and the authorization
        /// version monitor. Created by <see cref="RunAsync"/> after the built-in roles are seeded; null before then.
        /// </summary>
        public AuthorizationEvaluator? Authorization { get; private set; } = null;

        /// <summary>
        /// The audit service (W6.1, W6.2), created by <see cref="RunAsync"/> with the database. Null before then.
        /// Authentication, authorization, and the container namespace record their events through it.
        /// </summary>
        public AuditService? Audit { get; private set; } = null;

        /// <summary>
        /// The request history recorder (W6.4), created by <see cref="RunAsync"/> with the database. Null before then.
        /// The management PostRouting hook feeds it; W14's Switchboard host calls its <c>RecordRequestCompleted</c> and
        /// <c>RecordTcpSessionCompleted</c>.
        /// </summary>
        public RequestHistoryRecorder? RequestHistory { get; private set; } = null;

        /// <summary>
        /// The container namespace as the S3 surface sees it (W9, backed by W7). Set before <see cref="RunAsync"/>; when
        /// null the S3 surface stays closed (503, fails closed) because buckets cannot be resolved.
        /// </summary>
        public IS3ContainerResolver? S3Containers { get; set; } = null;

        /// <summary>
        /// The S3 decision handler (W9), registered by <see cref="RunAsync"/> when <see cref="S3Containers"/> is set and
        /// the S3 listener is enabled. Null otherwise.
        /// </summary>
        public S3DecisionHandler? S3 { get; private set; } = null;

        /// <summary>
        /// The REST decision handler (W8), registered by <see cref="RunAsync"/> when the REST listener is enabled. Null
        /// otherwise.
        /// </summary>
        public RestDecisionHandler? Rest { get; private set; } = null;

        /// <summary>
        /// The MCP over HTTP decision handler (W10), registered by <see cref="RunAsync"/> when the MCP over HTTP listener
        /// is enabled. Null otherwise.
        /// </summary>
        public McpDecisionHandler? Mcp { get; private set; } = null;

        /// <summary>
        /// Resolves RESP container selection (<c>SELECT n</c>, <c>PEPPERX.SELECT name</c>) for tenants (W12.4). Set
        /// before <see cref="RunAsync"/>; null uses <see cref="UnavailableRespContainerResolver"/>, which resolves
        /// nothing, so tenant container commands are refused until the container namespace (W7) is wired.
        /// </summary>
        public IRespContainerResolver? RespContainerResolver { get; set; } = null;

        /// <summary>
        /// The RESP data plane's session handler factory (W12), created by <see cref="RunAsync"/> when the RESP
        /// listener is enabled. Null before then.
        /// </summary>
        public RespSessionHandlerFactory? RespSessions { get; private set; } = null;

        /// <summary>
        /// The container namespace (W7.1): frontend to backend name resolution per tenant, cached per replica and
        /// invalidated over the shared store's container channel. Built by <see cref="RunAsync"/> after authorization;
        /// null before then. Shared by every data plane.
        /// </summary>
        public ContainerNamespaceService? Namespace { get; private set; } = null;

        /// <summary>
        /// The container create, delete, adoption, and release flows (W7.2, W7.3, W7.6, W7.7) over PepperX's REST
        /// container routes on <c>Backend.NodeHostname</c>. Built by <see cref="RunAsync"/>; null before then.
        /// </summary>
        public ContainerProvisioningService? Provisioning { get; private set; } = null;

        /// <summary>
        /// Per-tenant RESP database indexes (W7.5). Built by <see cref="RunAsync"/>; null before then.
        /// </summary>
        public RespIndexService? RespIndexes { get; private set; } = null;

        /// <summary>
        /// The container reconciler (W7.4), run only on the replica holding the
        /// <see cref="ContainerReconciler.LeaseName"/> lease. Built and started by <see cref="RunAsync"/>; null before
        /// then.
        /// </summary>
        public ContainerReconciler? Reconciler { get; private set; } = null;

        /// <summary>
        /// The PepperX REST client the container flows and the reconciler use. Built by <see cref="RunAsync"/>; null
        /// before then.
        /// </summary>
        public RestBackendContainerClient? BackendContainers { get; private set; } = null;

        /// <summary>
        /// The authorization version monitor (W5.8), created by <see cref="RunAsync"/>. Null before then.
        /// </summary>
        public AuthzVersionMonitor? AuthorizationVersions
        {
            get
            {
                return _AuthzMonitor;
            }
        }

        /// <summary>
        /// Raised once the management listener accepts requests. Used by tests and the bootstrapper.
        /// </summary>
        public event EventHandler? Started;

        private const string _Header = "[WardenServer] ";
        private readonly WardenSettings _Settings;
        private readonly LoggingModule _Logging;
        private readonly DateTime _StartUtc = DateTime.UtcNow;
        private readonly NodeHealthCheck _NodeCheck;
        private Webserver? _Management;
        private DatabaseHealthCheck? _DatabaseCheck = null;
        private Task? _Maintenance = null;
        private static readonly TimeSpan _PruneInterval = TimeSpan.FromMinutes(5);
        private DateTime _LastPruneUtc = DateTime.MinValue;
        private AuthzVersionMonitor? _AuthzMonitor = null;
        private SharedStoreAuthzChannel? _AuthzChannel = null;
        private RestNodeClient? _RestNode = null;
        private SharedStoreContainerChannel? _ContainerChannel = null;
        private EffectivePermissionResolver? _Resolver = null;
        private HealthRoutes _HealthRoutes = null!;
        private ManagementRequestCapture? _Capture = null;
        private AccountingPruner? _Pruner = null;
        private WardenTelemetryExporter? _Telemetry = null;
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate the server.
        /// </summary>
        /// <param name="settings">Validated settings.</param>
        /// <param name="logging">Logging module.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public WardenServer(WardenSettings settings, LoggingModule logging)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(logging);
            _Settings = settings;
            _Logging = logging;

            Readiness.CheckTimeoutMs = Math.Max(100, settings.Backend.HealthCheckTimeoutMs + 500);
            _NodeCheck = new NodeHealthCheck(settings.Backend.NodeHostname, settings.Backend.RestPort, settings.Backend.HealthCheckTimeoutMs);
            Readiness.Add(_NodeCheck);
        }

        /// <summary>
        /// Start the listeners and run until <paramref name="token"/> is cancelled, then drain and stop.
        /// </summary>
        /// <param name="token">Cancelled to begin shutdown.</param>
        /// <returns>A task that completes after shutdown.</returns>
        /// <exception cref="ObjectDisposedException">The server was disposed.</exception>
        public async Task RunAsync(CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);

            _Telemetry = WardenTelemetryExporter.Start(_Settings.Telemetry, Environment.MachineName, _Logging);
            Database = await DatabaseDriverFactory.CreateAndInitializeAsync(_Settings.Database, _Logging, token).ConfigureAwait(false);
            _Logging.Info(_Header + "database " + Database.DatabaseType + " at schema version " + Database.SchemaVersion);
            _DatabaseCheck = new DatabaseHealthCheck(Database);
            _HealthRoutes = new HealthRoutes(_StartUtc, Readiness, () => _DatabaseCheck);
            Readiness.Add(_DatabaseCheck);
            StartAccounting(Database);

            if (_Settings.SharedState.Enabled)
            {
                SharedStore = new RespSharedStore(_Settings.Backend.NodeHostname, _Settings.Backend.RespPort, _Settings.SharedState.Container);
                Readiness.Add(SharedStore);
            }

            Authentication = BuildAuthentication(Database);
            Leases = new LeaseKeeper(Database);
            Leases.Track(MaintenanceLease);

            await new BuiltInRoleSeeder(Database, _Logging).SeedAsync(token).ConfigureAwait(false);
            AuthorizationOptions authorizationOptions = new AuthorizationOptions();
            if (SharedStore != null) _AuthzChannel = new SharedStoreAuthzChannel(SharedStore, _Settings.SharedState.AuthzChannel);
            _AuthzMonitor = new AuthzVersionMonitor(Database.AuthzVersions, authorizationOptions.VersionPollIntervalMs, _AuthzChannel, _Logging);
            _AuthzMonitor.Start();
            _Resolver = new EffectivePermissionResolver(Database, authorizationOptions, _AuthzMonitor, new AuthorizationCache(authorizationOptions.CacheMaxEntries));
            Authorization = new AuthorizationEvaluator(_Resolver, Audit != null ? new AuditAuthorizationSink(Audit) : null, _Logging);
            StartNamespace(Database, Authorization);

            StartManagement();
            if (SwitchboardSettingsBuilder.AnyEnabled(_Settings))
            {
                SwitchboardHost host = new SwitchboardHost(_Settings, _Logging, new DataPlaneGate(new TokenApi(Authentication, _Resolver), _HealthRoutes));
                host.RequestCompleted = summary => RequestHistory?.RecordRequestCompleted(summary, DataPlaneIds.ProtocolOf(summary.ListenerId));
                host.TcpSessionCompleted = summary => RequestHistory?.RecordTcpSessionCompleted(summary, DataPlaneIds.ProtocolOf(summary.ListenerId));
                if (S3Containers != null && Authorization != null && _Settings.DataPlane.S3.Enabled)
                {
                    S3 = new S3DecisionHandler(Authentication, Authorization, S3Containers, _Settings.DataPlane.S3Protocol, _Logging);
                    S3.Register(host.Gate);
                }

                if ((_Settings.DataPlane.Rest.Enabled || _Settings.DataPlane.McpHttp.Enabled) && Authorization != null && Namespace != null && Provisioning != null && RespIndexes != null)
                {
                    string nodeUrl = "http://" + HostForUrl(_Settings.Backend.NodeHostname) + ":" + _Settings.Backend.RestPort;
                    _RestNode = new RestNodeClient(nodeUrl, TimeSpan.FromMilliseconds(_Settings.Backend.RequestTimeoutMs));
                    RestSurface surface = new RestSurface(Authentication, Authorization, Namespace, Provisioning, RespIndexes, _RestNode, _Settings.DataPlane.RestProtocol, _Settings.Security.RequireTenantHeaderForAdmins, _Logging);
                    if (_Settings.DataPlane.Rest.Enabled)
                    {
                        Rest = new RestDecisionHandler(surface);
                        Rest.Register(host.Gate);
                    }

                    if (_Settings.DataPlane.McpHttp.Enabled)
                    {
                        McpSessionBinder bindings = new McpSessionBinder(Database, TimeSpan.FromSeconds(_Settings.DataPlane.McpProtocol.SessionTtlSeconds), _Logging);
                        Mcp = new McpDecisionHandler(surface, bindings, _Settings.DataPlane.McpProtocol);
                        Mcp.Register(host.Gate);
                    }
                }

                if (_Settings.DataPlane.Resp.Enabled)
                {
                    RespSessionOptions respOptions = new RespSessionOptions();
                    respOptions.DatabasesPerTenant = _Settings.Namespace.RespDatabasesPerTenant;
                    respOptions.IsTls = _Settings.DataPlane.Resp.Ssl;
                    respOptions.ListenerPort = _Settings.DataPlane.Resp.Port;
                    RespSessions = new RespSessionHandlerFactory(Authentication, Authorization!, RespContainerResolver, respOptions, Audit, _AuthzMonitor, _Logging);
                    host.RegisterTcpHandler(DataPlaneIds.RespHandler, RespSessions);
                }

                await host.StartAsync(token).ConfigureAwait(false);
                DataPlane = host;
                Readiness.Add(host);
            }

            _Maintenance = Task.Run(() => MaintainAsync(token), CancellationToken.None);
            _Logging.Info(_Header + "management API listening on " + Scheme(_Settings.Management.Ssl) + _Settings.Management.Hostname + ":" + _Settings.Management.Port);
            Started?.Invoke(this, EventArgs.Empty);

            try
            {
                await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            await ShutdownAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Stop listeners and release resources.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            DataPlane?.Dispose();
            RespSessions?.Dispose();
            StopNamespace();
            SharedStore?.Dispose();
            StopManagement();
            _NodeCheck.Dispose();
            _AuthzMonitor?.Dispose();
            _AuthzChannel?.Dispose();
            _Pruner?.Dispose();
            RequestHistory?.Dispose();
            Interlocked.Exchange(ref _Telemetry, null)?.Dispose();
            Database?.Dispose();
        }

        private void StartManagement()
        {
            WebserverSettings webserverSettings = new WebserverSettings(_Settings.Management.Hostname, _Settings.Management.Port, _Settings.Management.Ssl);
            webserverSettings.IO.EnableKeepAlive = true;
            webserverSettings.Headers.DefaultHeaders.Clear();

            _Management = new Webserver(webserverSettings, DefaultRouteAsync);
            _Management.Serializer = new WardenWatsonSerializer();
            _Management.Routes.PreRouting = PreRoutingAsync;
            _Management.Routes.PostRouting = PostRoutingAsync;
            _Management.UseOpenApi(api =>
            {
                api.Info.Title = Constants.ProductName + " Management API";
                api.Info.Version = Constants.ProductVersion;
                api.Info.Description = "Tenants, identity, RBAC, audit, and proxy status for PepperX.Warden.";
                api.EnableSwaggerUi = true;
                api.Tags.Add(new OpenApiTag { Name = "Health", Description = "Liveness and readiness" });
                api.Tags.Add(new OpenApiTag { Name = "Authentication", Description = "Session tokens and the current caller" });
                api.Tags.Add(new OpenApiTag { Name = "Request History", Description = "Captured requests and summaries" });
            });

            _HealthRoutes.Register(_Management);
            if (Authentication != null) new TokenRoutes(new TokenApi(Authentication, _Resolver), _Settings.Management.Ssl).Register(_Management);
            if (Database != null) new RequestHistoryRoutes(Database, _Settings.RequestHistory, ContextOf).Register(_Management);
            _Management.Start();
        }

        private async Task ShutdownAsync()
        {
            _Logging.Info(_Header + "shutting down: reporting not ready for " + _Settings.Shutdown.ReadinessGraceMs + " ms");
            Readiness.BeginDraining();
            if (_Settings.Shutdown.ReadinessGraceMs > 0)
            {
                await Task.Delay(_Settings.Shutdown.ReadinessGraceMs).ConfigureAwait(false);
            }

            if (DataPlane != null) await DataPlane.StopAsync().ConfigureAwait(false);
            RespSessions?.Dispose();
            if (Reconciler != null) await Reconciler.DisposeAsync().ConfigureAwait(false);
            StopNamespace();
            StopManagement();
            _AuthzMonitor?.Dispose();
            _AuthzChannel?.Dispose();
            if (_Maintenance != null)
            {
                try
                {
                    await _Maintenance.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            if (Leases != null)
            {
                try
                {
                    await Leases.ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    _Logging.Warn(_Header + "lease release failed: " + e.Message);
                }
            }

            SharedStore?.Dispose();
            if (_Pruner != null) await _Pruner.DisposeAsync().ConfigureAwait(false);
            if (RequestHistory != null) await RequestHistory.StopAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
            if (Database != null) await Database.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            Interlocked.Exchange(ref _Telemetry, null)?.Dispose();
            _Logging.Info(_Header + "stopped");
        }

        private void StopManagement()
        {
            Webserver? management = Interlocked.Exchange(ref _Management, null);
            if (management == null) return;
            try
            {
                management.Stop();
            }
            catch (ObjectDisposedException)
            {
            }

            management.Dispose();
        }

        private void StartNamespace(DatabaseDriverBase database, AuthorizationEvaluator authorization)
        {
            NamespaceOptions options = _Settings.Namespace.ToOptions();
            if (SharedStore != null) _ContainerChannel = new SharedStoreContainerChannel(SharedStore, _Settings.SharedState.ContainerChannel);
            Namespace = new ContainerNamespaceService(database, options, _ContainerChannel);
            string baseUrl = "http://" + HostForUrl(_Settings.Backend.NodeHostname) + ":" + _Settings.Backend.RestPort;
            BackendContainers = new RestBackendContainerClient(baseUrl, TimeSpan.FromMilliseconds(_Settings.Backend.RequestTimeoutMs));
            Provisioning = new ContainerProvisioningService(Namespace, BackendContainers, authorization, Audit, _Logging);
            RespIndexes = new RespIndexService(Provisioning, authorization);
            Reconciler = new ContainerReconciler(database, BackendContainers, options, Namespace, Audit, _Logging);
            if (Leases != null)
            {
                LeaseKeeper leases = Leases;
                leases.Track(ContainerReconciler.LeaseName);
                Reconciler.ShouldRun = () => leases.IsHeld(ContainerReconciler.LeaseName);
            }

            Reconciler.Start();
        }

        private void StopNamespace()
        {
            Reconciler?.Dispose();
            Namespace?.Dispose();
            _ContainerChannel?.Dispose();
            _ContainerChannel = null;
            BackendContainers?.Dispose();
            _RestNode?.Dispose();
            _RestNode = null;
        }

        private static string HostForUrl(string host)
        {
            if (host.Contains(':', StringComparison.Ordinal) && !host.StartsWith("[", StringComparison.Ordinal)) return "[" + host + "]";
            return host;
        }

        private AuthenticationService BuildAuthentication(DatabaseDriverBase database)
        {
            byte[]? tokenKey;
            byte[]? secretKey;
            if (!KeyMaterial.TryDecode(_Settings.Auth.TokenEncryptionKey, out tokenKey) || tokenKey == null) throw new WardenConfigurationException("Auth.TokenEncryptionKey is not a valid key.");
            if (!KeyMaterial.TryDecode(_Settings.Auth.SecretEncryptionKey, out secretKey) || secretKey == null) throw new WardenConfigurationException("Auth.SecretEncryptionKey is not a valid key.");
            List<byte[]> previous = new List<byte[]>();
            foreach (string text in _Settings.Auth.PreviousTokenEncryptionKeys)
            {
                byte[]? key;
                if (KeyMaterial.TryDecode(text, out key) && key != null) previous.Add(key);
            }

            AuthenticationOptions options = new AuthenticationOptions();
            options.UserTokenLifetimeSeconds = _Settings.Auth.AccessTokenLifetimeSeconds;
            options.CredentialTokenLifetimeSeconds = _Settings.Auth.AccessTokenLifetimeSeconds;
            options.AdministratorTokenLifetimeSeconds = Math.Min(900, _Settings.Auth.AccessTokenLifetimeSeconds);
            options.SessionLifetimeSeconds = _Settings.Auth.SessionLifetimeSeconds;
            options.SignedRequestClockSkewSeconds = _Settings.Auth.SignedRequestClockSkewSeconds;
            options.RateLimitAttempts = _Settings.Auth.LoginRateLimitAttempts;
            options.RateLimitWindowSeconds = _Settings.Auth.LoginRateLimitWindowSeconds;
            options.AllowSecretsWithoutTls = _Settings.Security.AllowSecretsWithoutTls;
            options.AdminApiKeys = new List<string>(_Settings.Auth.AdminApiKeys);

            IRateLimiter limiter = new InMemoryRateLimiter(options.RateLimitAttempts, TimeSpan.FromSeconds(options.RateLimitWindowSeconds));
            if (SharedStore != null) limiter = new SharedRateLimiter(SharedStore, options.RateLimitAttempts, TimeSpan.FromSeconds(options.RateLimitWindowSeconds), limiter);
            SecretProtector protector = new SecretProtector(secretKey);
            return new AuthenticationService(
                database,
                new TokenCodec(tokenKey, previous),
                new CredentialService(database, protector),
                new UserService(database),
                new AdministratorService(database),
                options,
                limiter,
                null,
                Audit);
        }

        private async Task MaintainAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (Leases != null)
                    {
                        await Leases.TickAsync(token).ConfigureAwait(false);
                        if (Leases.IsHeld(MaintenanceLease) && DateTime.UtcNow - _LastPruneUtc >= _PruneInterval && Authentication != null)
                        {
                            _LastPruneUtc = DateTime.UtcNow;
                            await Authentication.PruneAsync(token).ConfigureAwait(false);
                            if (Mcp != null) await Mcp.Sessions.PruneAsync(token).ConfigureAwait(false);
                        }

                        await Task.Delay(Leases.RenewInterval, token).ConfigureAwait(false);
                    }
                    else
                    {
                        await Task.Delay(_PruneInterval, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception e)
                {
                    _Logging.Warn(_Header + "maintenance failed: " + e.Message);
                }
            }
        }

        private void StartAccounting(DatabaseDriverBase database)
        {
            Audit = new AuditService(database, _Logging);

            RequestHistoryOptions options = new RequestHistoryOptions();
            options.Enabled = _Settings.RequestHistory.Enabled;
            options.CaptureDataPlaneBodies = _Settings.RequestHistory.CaptureDataPlaneBodies;
            options.MaxBodyBytes = _Settings.RequestHistory.MaxBodyBytes;
            options.DataPlaneSampleRate = _Settings.RequestHistory.DataPlaneSampleRate;
            options.QueueCapacity = _Settings.RequestHistory.QueueCapacity;
            RequestHistory = new RequestHistoryRecorder(database.RequestHistory, options, _Logging);
            RequestHistory.Start();
            _Capture = new ManagementRequestCapture(RequestHistory, _Settings.RequestHistory);

            _Pruner = new AccountingPruner(database, () => _Settings.RequestHistory.RetentionDays, () => _Settings.Audit.RetentionDays, _Logging);
            _Pruner.Interval = TimeSpan.FromMinutes(_Settings.RequestHistory.PruneIntervalMinutes);
            _Pruner.ShouldRun = () => Leases == null || Leases.IsHeld(MaintenanceLease);
            _Pruner.Start();
        }

        private static RequestContext? ContextOf(HttpContextBase context)
        {
            return context.Metadata as RequestContext;
        }

        private Task PostRoutingAsync(HttpContextBase context)
        {
            try
            {
                context.Timestamp.End = DateTime.UtcNow;
                if (context.Request.Method != HttpMethod.OPTIONS)
                {
                    WardenTelemetry.RecordRequest(ProtocolEnum.Management, WardenTelemetry.OutcomeOf(context.Response.StatusCode));
                }

                _Capture?.Capture(context);
            }
            catch (Exception ex)
            {
                _Logging.Debug(_Header + "post-routing raised " + ex.GetType().Name + ": " + ex.Message);
            }

            return Task.CompletedTask;
        }

        private async Task PreRoutingAsync(HttpContextBase context)
        {
            context.Timestamp.Start = DateTime.UtcNow;
            context.Response.ContentType = Constants.JsonContentType;
            context.Response.Headers.Add("Access-Control-Allow-Origin", "*");
            AuthenticationService? auth = Authentication;
            if (auth == null) return;
            string method = context.Request.Method.ToString().ToUpperInvariant();
            string path = context.Request.Url.RawWithoutQuery;
            if (method == "OPTIONS" || TokenApi.IsTokenRoute(method, path)) return;
            if (path.StartsWith(Constants.HealthPath, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Constants.ReadyPath, StringComparison.OrdinalIgnoreCase)) return;
            RequestContext request = ManagementRequestBuilder.Context(context);
            try
            {
                await auth.AuthenticateAsync(ManagementRequestBuilder.Authentication(context, _Settings.Management.Ssl), request, context.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "authentication raised " + ex.GetType().Name + ": " + ex.Message);
            }

            context.Metadata = request;
        }

        private async Task DefaultRouteAsync(HttpContextBase context)
        {
            context.Response.StatusCode = 404;
            context.Response.ContentType = Constants.JsonContentType;
            ErrorResponse error = new ErrorResponse("NotFound", "No route matches " + context.Request.Method + " " + context.Request.Url.RawWithoutQuery + ".", null);
            await context.Response.Send(new WardenSerializer().SerializeJson(error)).ConfigureAwait(false);
        }

        private static string Scheme(bool ssl)
        {
            return ssl ? "https://" : "http://";
        }
    }
}
