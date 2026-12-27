namespace PepperX.Warden.Server
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Helpers;
    using PepperX.Warden.Core;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.SharedState;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.Mcp;
    using PepperX.Warden.Server.DataPlane.McpTcp;
    using PepperX.Warden.Server.DataPlane.Nfs;
    using PepperX.Warden.Server.DataPlane.Smb;
    using PepperX.Warden.Server.DataPlane.Rest;
    using PepperX.Warden.Server.DataPlane.Websockets;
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
        /// Proxy status, node drain, and the replica heartbeat (W14.5). Null before <see cref="RunAsync"/> opens the
        /// database.
        /// </summary>
        public ProxyControl? Proxy { get; private set; } = null;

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
        /// Tenant file-protocol settings (FP9.2b), shared by the management API and the NFS data plane. Created by
        /// <see cref="RunAsync"/> with the authorization version monitor; null before then.
        /// </summary>
        public FileProtocolService? FileProtocols { get; private set; } = null;

        /// <summary>
        /// POSIX id allocation (FP9.3), shared by the management API and the NFS data plane. Null before
        /// <see cref="RunAsync"/> creates it.
        /// </summary>
        public PosixIdService? PosixIds { get; private set; } = null;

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
        /// The container namespace as the S3 surface sees it (W9, backed by W7). When null at <see cref="RunAsync"/>,
        /// it is set to a <see cref="NamespaceS3ContainerResolver"/> over <see cref="Namespace"/>; set it before then
        /// only to replace the namespace (tests).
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
        /// The WebSocket data plane (W11), registered by <see cref="RunAsync"/> when the WebSocket listener is enabled.
        /// Null otherwise.
        /// </summary>
        public WebsocketSurface? Websockets { get; private set; } = null;

        /// <summary>
        /// Resolves RESP container selection (<c>SELECT n</c>, <c>PEPPERX.SELECT name</c>) for tenants (W12.4). When null
        /// at <see cref="RunAsync"/>, it is set to a <see cref="NamespaceRespContainerResolver"/> over
        /// <see cref="Provisioning"/> and <see cref="RespIndexes"/>; set it before then only to replace the namespace
        /// (tests).
        /// </summary>
        public IRespContainerResolver? RespContainerResolver { get; set; } = null;

        /// <summary>
        /// The RESP data plane's session handler factory (W12), created by <see cref="RunAsync"/> when the RESP
        /// listener is enabled. Null before then.
        /// </summary>
        public RespSessionHandlerFactory? RespSessions { get; private set; } = null;

        /// <summary>
        /// The NFS data plane (FP9.1), started by <see cref="RunAsync"/> when <c>DataPlane.Nfs.Enabled</c> is on. Null before
        /// then and when it is off.
        /// </summary>
        public WardenNfsFrontend? Nfs { get; private set; } = null;

        /// <summary>
        /// The SMB listener (FP10.1), or null when <c>DataPlane.Smb.Enabled</c> is false.
        /// </summary>
        public WardenSmbFrontend? Smb { get; private set; } = null;

        /// <summary>
        /// The MCP over TCP data plane's session handler factory (W13), created by <see cref="RunAsync"/> when the MCP
        /// over TCP listener is enabled. Null before then.
        /// </summary>
        public McpTcpSessionHandlerFactory? McpTcpSessions { get; private set; } = null;

        /// <summary>
        /// The container namespace (W7.1): frontend to backend name resolution per tenant, cached per replica and
        /// invalidated over the shared store's container channel. Built by <see cref="RunAsync"/> after authorization;
        /// null before then. Shared by every data plane.
        /// </summary>
        public ContainerNamespaceService? Namespace { get; private set; } = null;

        /// <summary>
        /// The container create, delete, adoption, and release flows (W7.2, W7.3, W7.6, W7.7) over PepperX's REST
        /// container routes on <c>Backend.NodeHostname</c> (or the nodes of <c>Backend.Nodes</c>). Built by
        /// <see cref="RunAsync"/>; null before then.
        /// </summary>
        public ContainerProvisioningService? Provisioning { get; private set; } = null;

        /// <summary>
        /// Per-tenant RESP database indexes (W7.5). Built by <see cref="RunAsync"/>; null before then.
        /// </summary>
        public RespIndexService? RespIndexes { get; private set; } = null;

        /// <summary>
        /// Which tenant owns each node snapshot and backup (S10 in <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>), shared by the
        /// container delete flows and every data plane. Built by <see cref="RunAsync"/>; null before then.
        /// </summary>
        public OwnershipService? Ownership { get; private set; } = null;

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
        /// The settings file that <c>PUT /v1.0/settings</c> saves to, or null to keep changes in memory. Set by the
        /// bootstrapper before <see cref="RunAsync"/>.
        /// </summary>
        public string? SettingsFilePath { get; set; } = null;

        /// <summary>
        /// The PepperX container client for provisioning, the reconciler, and the tenant nuke. Set before
        /// <see cref="RunAsync"/> to replace the default <see cref="RestBackendContainerClient"/> on
        /// <c>Backend.NodeHostname</c> and <c>Backend.RestPort</c> (or the nodes of <c>Backend.Nodes</c>).
        /// </summary>
        public IBackendContainerClient? ContainerBackend { get; set; } = null;

        /// <summary>
        /// Whether <see cref="RunAsync"/> returned because <c>POST /v1.0/restart</c> asked for a restart; the bootstrapper
        /// then exits with <see cref="SettingsRoutes.RestartExitCode"/>.
        /// </summary>
        public bool RestartRequested
        {
            get
            {
                return _RestartRequested;
            }
        }

        /// <summary>
        /// What the first-run bootstrap created at this start, or null before <see cref="RunAsync"/> runs it or when
        /// <c>Bootstrap.Enabled</c> is false. Never carries a password.
        /// </summary>
        public FirstRunResult? FirstRun { get; private set; } = null;

        /// <summary>
        /// The first-run example data (an <c>example</c> container with <c>hello.txt</c> in the default tenant), seeded
        /// in the background once the data plane is ready and a node is healthy. Started by <see cref="RunAsync"/> when
        /// <c>Bootstrap.Enabled</c> and <c>Bootstrap.ExampleData</c> are true; null otherwise. Never faults: it ends
        /// with an outcome, or is cancelled when the server stops.
        /// </summary>
        public Task<ExampleDataOutcomeEnum>? ExampleDataSeeding { get; private set; } = null;

        /// <summary>
        /// The management routes' shared services (W15), built by <see cref="RunAsync"/>. Null before then.
        /// </summary>
        public ManagementApi? ManagementRoutes
        {
            get
            {
                return _Api;
            }
        }

        /// <summary>
        /// Warnings found before the server was built (the key warnings of <c>WardenSettingsManager.ValidateKeys</c>),
        /// already logged by the caller. <see cref="RunAsync"/> writes each as a <c>ConfigurationWarning</c> audit record,
        /// together with <c>WardenSettingsManager.Warnings</c>, which it also logs. Never null.
        /// </summary>
        public List<string> StartupWarnings { get; } = new List<string>();

        /// <summary>
        /// Raised once the management listener accepts requests. Used by tests and the bootstrapper.
        /// </summary>
        public event EventHandler? Started;

        // On top of the poll interval: the poll itself, and the check of the open connections after it.
        private const int _ReplicaGraceMs = 1000;
        private const int _StateConnections = 4096;
        private const int _MaxStateTimeoutMs = 10000;
        private const string _Header = "[WardenServer] ";
        private const string _OpenApiDocumentPath = "/openapi.json";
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
        private AccessKeyCache? _KeyCache = null;
        private static readonly TimeSpan _RateCheckReuse = TimeSpan.FromSeconds(1);
        private SharedStoreAuthzChannel? _AuthzChannel = null;
        private RestNodeClient? _RestNode = null;
        private NfsNodeClient? _NfsNode = null;
        private NfsNodeClient? _SmbNode = null;
        private NfsNodeClient? _NfsState = null;
        private NfsNodeClient? _SmbState = null;
        private WardenNfsConnections? _NfsConnections = null;
        private WardenNfsFileSystem? _NfsFileSystem = null;
        private NodeEventFeed? _NodeEvents = null;
        private RestScripts? _RestScripts = null;
        private SharedStoreContainerChannel? _ContainerChannel = null;
        private EffectivePermissionResolver? _Resolver = null;
        private HealthRoutes _HealthRoutes = null!;
        private ManagementRequestCapture? _Capture = null;
        private AccountingPruner? _Pruner = null;
        private WardenTelemetryExporter? _Telemetry = null;
        private ListenerCertificates? _Certificates = null;
        private ManagementApi? _Api = null;
        private CancellationTokenSource? _Run = null;
        private volatile bool _RestartRequested = false;
        private bool _ContainerServicesBuilt = false;
        private ContainerNamespaceService? _ContainerNamespace = null;
        private IBackendContainerClient? _ContainerBackend = null;
        private ContainerProvisioningService? _ContainerProvisioning = null;
        private RespIndexService? _ContainerRespIndexes = null;
        private ContainerReconciler? _ContainerReconciler = null;
        private static readonly HashSet<string> _SelfAuthorizing = new HashSet<string>(StringComparer.Ordinal) { "ContainerAdopt", "ContainerRelease", "ContainerRegistryRespIndex" };
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate the server.
        /// </summary>
        /// <param name="settings">Validated settings.</param>
        /// <param name="logging">Logging module.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="WardenConfigurationException"><c>Backend.Nodes</c> is invalid.</exception>
        public WardenServer(WardenSettings settings, LoggingModule logging)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(logging);
            _Settings = settings;
            _Logging = logging;

            Readiness.CheckTimeoutMs = Math.Max(100, settings.Backend.HealthCheckTimeoutMs + 500);
            _NodeCheck = settings.Backend.HasNodeList()
                ? new NodeHealthCheck(settings.Backend.RestEndpoints(), settings.Backend.HealthCheckTimeoutMs)
                : new NodeHealthCheck(settings.Backend.NodeHostname, settings.Backend.RestPort, settings.Backend.HealthCheckTimeoutMs);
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
            _Run = CancellationTokenSource.CreateLinkedTokenSource(token);
            token = _Run.Token;

            _Certificates = ListenerCertificates.Load(_Settings);
            _Telemetry = WardenTelemetryExporter.Start(_Settings.Telemetry, Environment.MachineName, _Logging);
            Database = await DatabaseDriverFactory.CreateAndInitializeAsync(_Settings.Database, _Logging, token).ConfigureAwait(false);
            _Logging.Info(_Header + "database " + Database.DatabaseType + " at schema version " + Database.SchemaVersion);
            _DatabaseCheck = new DatabaseHealthCheck(Database);
            _HealthRoutes = new HealthRoutes(_StartUtc, Readiness, () => _DatabaseCheck);
            Readiness.Add(_DatabaseCheck);
            StartAccounting(Database);
            await AuditConfigurationWarningsAsync(token).ConfigureAwait(false);

            if (_Settings.SharedState.Enabled)
            {
                SharedStore = new RespSharedStore(_Settings.Backend.RespEndpoints(), _Settings.SharedState.Container);
                Readiness.Add(SharedStore);
            }

            Leases = new LeaseKeeper(Database);
            Leases.Track(MaintenanceLease);
            Leases.Track(ProxyControl.InstanceLeaseName(Leases.HolderId));
            Leases.Track(ProxyControl.VersionLeaseName(Leases.HolderId, PepperX.Warden.Core.Constants.ProductVersion));
            Proxy = new ProxyControl(Database, Leases.HolderId, () => DataPlane, () => _Settings, Readiness, SharedStore, _Logging);
            Readiness.Add(Proxy);

            await new BuiltInRoleSeeder(Database, _Logging).SeedAsync(token).ConfigureAwait(false);
            AuthorizationOptions authorizationOptions = new AuthorizationOptions();
            if (SharedStore != null) _AuthzChannel = new SharedStoreAuthzChannel(SharedStore, _Settings.SharedState.AuthzChannel);
            _AuthzMonitor = new AuthzVersionMonitor(Database.AuthzVersions, authorizationOptions.VersionPollIntervalMs, _AuthzChannel, _Logging);
            _AuthzMonitor.Start();
            Authentication = BuildAuthentication(Database, _AuthzMonitor);
            _Resolver = new EffectivePermissionResolver(Database, authorizationOptions, _AuthzMonitor, new AuthorizationCache(authorizationOptions.CacheMaxEntries));
            Authorization = new AuthorizationEvaluator(_Resolver, Audit != null ? new AuditAuthorizationSink(Audit) : null, _Logging);
            FileProtocols = new FileProtocolService(Database, FileProtocolLimitsNow, _AuthzMonitor);
            PosixIds = new PosixIdService(Database, () => new PosixIdRange(_Settings.Files.PosixIdFirst, Math.Max(_Settings.Files.PosixIdFirst, _Settings.Files.PosixIdLast)));
            if (_Settings.Bootstrap.Enabled) await SeedFirstRunAsync(Database, token).ConfigureAwait(false);
            StartNamespace(Database, Authorization);
            UseNamespaceResolvers(Authorization);
            BuildContainerServices();

            // Readiness must not answer 200 between the management API starting and the data plane listening.
            bool dataPlaneEnabled = SwitchboardSettingsBuilder.AnyEnabled(_Settings);
            Proxy.DataPlaneExpected = dataPlaneEnabled;
            StartManagement();
            if (dataPlaneEnabled)
            {
                DataPlaneGate gate = new DataPlaneGate(new TokenApi(Authentication, _Resolver), _HealthRoutes);
                gate.CorsOrigins = () => _Settings.Management.CorsOrigins;
                int? share = TenantSlots.ShareOf(_Settings.Backend.TenantShare, _Settings.Backend.MaxParallelRequests);
                gate.Slots = share != null ? new TenantSlots(share.Value) : null;
                gate.SlotWait = TimeSpan.FromMilliseconds(Math.Min(2000, _Settings.DataPlane.HookTimeoutMs / 2));
                SwitchboardHost host = new SwitchboardHost(_Settings, _Logging, gate);
                if (SharedStore != null) host.AffinityStore = new SwitchboardStateStore(SharedStore);
                host.Certificates = _Certificates;
                host.ConfigurationWarning = OnDataPlaneWarning;
                host.RequestCompleted = OnRequestCompleted;
                host.TcpSessionCompleted = summary => RequestHistory?.RecordTcpSessionCompleted(summary, DataPlaneIds.ProtocolOf(summary.ListenerId));
                if (S3Containers != null && Authorization != null && _Settings.DataPlane.S3.Enabled)
                {
                    S3 = new S3DecisionHandler(Authentication, Authorization, S3Containers, () => _Settings.DataPlane.S3Protocol, _Logging);
                    S3.Audit = Audit;
                    S3.CorsOrigins = () => _Settings.Management.CorsOrigins;
                    S3.Register(host.Gate);
                }

                RestSurface? surface = null;
                if ((_Settings.DataPlane.Rest.Enabled || _Settings.DataPlane.McpHttp.Enabled || _Settings.DataPlane.Websockets.Enabled || _Settings.DataPlane.McpTcp.Enabled) && Authorization != null && Namespace != null && Provisioning != null && RespIndexes != null)
                {
                    TimeSpan nodeTimeout = TimeSpan.FromMilliseconds(_Settings.Backend.RequestTimeoutMs);
                    _RestNode = _Settings.Backend.HasNodeList()
                        ? new RestNodeClient(_Settings.Backend.RestEndpoints(), nodeTimeout)
                        : new RestNodeClient(_Settings.Backend.RestEndpoints().Current.HttpBaseUrl, nodeTimeout);
                    surface = new RestSurface(Authentication, Authorization, Namespace, Provisioning, RespIndexes, _RestNode, _Settings.DataPlane.RestProtocol, _Settings.Security.RequireTenantHeaderForAdmins, _Logging);
                    surface.CorsOrigins = () => _Settings.Management.CorsOrigins;
                    surface.Audit = Audit;
                    surface.Ownership = Ownership;
                    surface.Scripts = new RestScripts(Authorization, () => _Settings.Scripting, _Logging);
                    surface.Scripts.Audit = Audit;
                    _RestScripts = surface.Scripts;
                }

                if (_Settings.DataPlane.Rest.Enabled && surface != null)
                {
                    Rest = new RestDecisionHandler(surface);
                    Rest.Register(host.Gate);
                }

                if (_Settings.DataPlane.McpHttp.Enabled && surface != null)
                {
                    McpSessionBinder bindings = new McpSessionBinder(Database, TimeSpan.FromSeconds(_Settings.DataPlane.McpProtocol.SessionTtlSeconds), _Logging);
                    bindings.ForgetRoute = ForgetMcpRouteAsync;
                    Mcp = new McpDecisionHandler(surface, bindings, _Settings.DataPlane.McpProtocol);
                    Mcp.Register(host.Gate);
                }

                if (_Settings.DataPlane.Websockets.Enabled && surface != null)
                {
                    Websockets = new WebsocketSurface(surface, _Settings.DataPlane.WebsocketProtocol, _AuthzMonitor, _Logging);
                    Websockets.Register(host);
                }

                if (_Settings.DataPlane.McpTcp.Enabled && surface != null)
                {
                    McpTcpSessionOptions mcpTcpOptions = new McpTcpSessionOptions();
                    mcpTcpOptions.IsTls = _Settings.DataPlane.McpTcp.Ssl;
                    mcpTcpOptions.Certificate = _Certificates.Listener(DataPlaneIds.McpTcpListener);
                    mcpTcpOptions.MaxMessageBytes = _Settings.DataPlane.McpProtocol.DecisionBodyLimitBytes;
                    mcpTcpOptions.MaxReplyBytes = _Settings.DataPlane.McpProtocol.ResponseBufferLimitBytes;
                    McpTcpSessions = new McpTcpSessionHandlerFactory(surface, mcpTcpOptions, _AuthzMonitor, _Logging);
                    host.RegisterTcpHandler(DataPlaneIds.McpTcpHandler, McpTcpSessions);
                }

                if (_Settings.DataPlane.Resp.Enabled)
                {
                    RespSessionOptions respOptions = new RespSessionOptions();
                    respOptions.DatabasesPerTenant = _Settings.Namespace.RespDatabasesPerTenant;
                    respOptions.IsTls = _Settings.DataPlane.Resp.Ssl;
                    respOptions.Certificate = _Certificates.Listener(DataPlaneIds.RespListener);
                    respOptions.ListenerPort = _Settings.DataPlane.Resp.Port;
                    respOptions.Scripting = () => _Settings.Scripting;
                    RespSessions = new RespSessionHandlerFactory(Authentication, Authorization!, RespContainerResolver, respOptions, Audit, _AuthzMonitor, _Logging);
                    host.RegisterTcpHandler(DataPlaneIds.RespHandler, RespSessions);
                }

                // Add the host's check before it starts: it reports "not started" until Switchboard listens, and then
                // waits for Switchboard's own health checks to see a node for every surface.
                Readiness.Add(host);
                await host.StartAsync(token).ConfigureAwait(false);
                DataPlane = host;
                if (_Api != null) _Api.DataPlane = host;
            }

            if (_Settings.DataPlane.Nfs.Enabled || _Settings.DataPlane.Smb.Enabled) _NodeEvents = new NodeEventFeed(_Settings.Backend.WebsocketEndpoints(), _Logging);
            if (_Settings.DataPlane.Nfs.Enabled) await StartNfsAsync(token).ConfigureAwait(false);
            if (_Settings.DataPlane.Smb.Enabled) StartSmb();
            _NodeEvents?.Start();
            _Maintenance = Task.Run(() => MaintainAsync(token), CancellationToken.None);
            if (_Settings.Bootstrap.Enabled && _Settings.Bootstrap.ExampleData) StartExampleData(token);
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
            StopSmbAsync().AsTask().GetAwaiter().GetResult();
            StopNfsAsync().AsTask().GetAwaiter().GetResult();
            StopNodeEventsAsync().AsTask().GetAwaiter().GetResult();
            RespSessions?.Dispose();
            Websockets?.Dispose();
            McpTcpSessions?.Dispose();
            StopNamespace();
            Proxy?.Dispose();
            SharedStore?.Dispose();
            StopManagement();
            _NodeCheck.Dispose();
            _KeyCache?.Dispose();
            _AuthzMonitor?.Dispose();
            _AuthzChannel?.Dispose();
            _Pruner?.Dispose();
            RequestHistory?.Dispose();
            Interlocked.Exchange(ref _Telemetry, null)?.Dispose();
            Interlocked.Exchange(ref _Certificates, null)?.Dispose();
            Database?.Dispose();
            _Run?.Dispose();
        }

        private void StartManagement()
        {
            WebserverSettings webserverSettings = new WebserverSettings(_Settings.Management.Hostname, _Settings.Management.Port, _Settings.Management.Ssl);
            webserverSettings.IO.EnableKeepAlive = true;
            if (_Settings.Management.Ssl && _Certificates?.Management != null) webserverSettings.Ssl.SslCertificate = _Certificates.Management;
            webserverSettings.Headers.DefaultHeaders.Clear();

            _Management = new Webserver(webserverSettings, DefaultRouteAsync);
            _Management.Serializer = new WardenWatsonSerializer();
            _Management.Routes.Preflight = PreflightAsync;
            _Management.Routes.PreRouting = PreRoutingAsync;
            _Management.Routes.PostRouting = PostRoutingAsync;
            _Management.UseOpenApi(api =>
            {
                api.Info.Title = Constants.ProductName + " Management API";
                api.Info.Version = Constants.ProductVersion;
                api.Info.Description = "Tenants, identity, RBAC, audit, containers, settings, and request history for PepperX.Warden. Authenticate with a bearer token (POST /v1.0/token), x-token, x-email and x-password, an access key, or the admin API key.";
                api.EnableSwaggerUi = true;
                api.DocumentPath = _OpenApiDocumentPath;
                foreach (string[] tag in _Tags) api.Tags.Add(new OpenApiTag { Name = tag[0], Description = tag[1] });
                AddSchemas(api.Schemas);
            });

            _HealthRoutes.Register(_Management);
            if (Authentication != null) new TokenRoutes(new TokenApi(Authentication, _Resolver), _Settings.Management.Ssl).Register(_Management);
            if (Database != null) new RequestHistoryRoutes(Database, _Settings.RequestHistory, ContextOf).Register(_Management);
            if (_Api != null)
            {
                new AccountRoutes(_Api).Register(_Management);
                new TenantRoutes(_Api).Register(_Management);
                new ClientCertificateRoutes(_Api).Register(_Management);
                new IdentityRoutes(_Api).Register(_Management);
                new RbacRoutes(_Api).Register(_Management);
                new AuditRoutes(_Api).Register(_Management);
                new ContainerRoutes(_Api).Register(_Management);
                new ProtectionPolicyRoutes(_Api).Register(_Management);
                new FileProtocolRoutes(_Api).Register(_Management);
                new KerberosRoutes(_Api).Register(_Management);
                new SettingsRoutes(_Api).Register(_Management);
                new ProxyRoutes(_Api).Register(_Management);
                List<string> unmapped = _Api.UnmappedRoutes();
                if (unmapped.Count > 0) throw new InvalidOperationException("Management routes without an operation scope map row (they could never be authorized): " + String.Join(", ", unmapped));
            }

            _Management.Start();
        }

        private static readonly string[][] _Tags = new string[][]
        {
            new string[] { "Health", "Liveness and readiness" },
            new string[] { "Authentication", "Session tokens and the current caller" },
            new string[] { "Accounts", "Accounts (system administrators)" },
            new string[] { "Administrators", "Administrators (system administrators)" },
            new string[] { "Tenants", "Tenants, tenant delete, and the tenant nuke" },
            new string[] { "Users", "Users, their admin flags, effective permissions, and the user nuke" },
            new string[] { "Credentials", "Access keys and secrets" },
            new string[] { "Sessions", "Sessions and revocation" },
            new string[] { "Roles", "Roles, built-in roles, clone, and role-permission maps" },
            new string[] { "Permissions", "Permissions" },
            new string[] { "Assignments", "User role assignments, user role maps, and credential scopes" },
            new string[] { "Audit", "Audit records" },
            new string[] { "Containers", "The container registry, RESP indexes, findings, adopt, and release" },
            new string[] { "Protection Policies", "Which tenants may choose which protection policy" },
            new string[] { "File Protocols", "Whether a tenant offers NFS and SMB, how its clients authenticate, and its Kerberos realms" },
            new string[] { "Settings", "Settings and restart" },
            new string[] { "Proxy", "PepperX nodes, node drain, and Warden replicas" },
            new string[] { "Request History", "Captured requests and summaries" }
        };

        private static void AddSchemas(Dictionary<string, OpenApiSchemaMetadata> schemas)
        {
            ManagementOpenApi.AddSchema(schemas, typeof(ErrorResponse), ManagementOpenApi.ErrorSchema);
            Type[] listed = new Type[]
            {
                typeof(Account), typeof(Administrator), typeof(Tenant), typeof(User), typeof(Credential), typeof(AuthSession), typeof(UserRole),
                typeof(Permission), typeof(RolePermissionMap), typeof(UserRoleAssignment), typeof(UserRoleMap), typeof(CredentialScopeAssignment),
                typeof(AuditRecord), typeof(ContainerRegistryEntry), typeof(ReconcileFinding), typeof(ProxyNode), typeof(WardenInstance), typeof(TenantProtectionPolicy),
                typeof(ClientCertificate), typeof(KerberosRealm), typeof(KerberosPrincipalMap)
            };
            foreach (Type type in listed)
            {
                ManagementOpenApi.AddSchema(schemas, type);
                ManagementOpenApi.AddEnumeration(schemas, type.Name);
            }

            Type[] others = new Type[]
            {
                typeof(EnumerationQuery), typeof(AuditQuery), typeof(AccountRequest), typeof(AdministratorRequest), typeof(TenantRequest), typeof(UserRequest),
                typeof(CredentialRequest), typeof(RoleRequest), typeof(PermissionRequest), typeof(RolePermissionMapRequest), typeof(UserRoleAssignmentRequest),
                typeof(UserRoleMapRequest), typeof(CredentialScopeAssignmentRequest), typeof(ContainerAdoptRequest), typeof(RespIndexRequest), typeof(ContainerFileAccess), typeof(ContainerFileAccessRequest),
                typeof(AuditPruneRequest), typeof(TenantNukeRequest), typeof(CredentialSecret), typeof(EffectivePermissionsResponse), typeof(TenantNukeResult),
                typeof(UserNukeResult), typeof(DeleteCountResponse), typeof(SettingsUpdateResult), typeof(ProxyNodeSurface),
                typeof(ProtectionPolicyPublicationRequest), typeof(ProtectionPolicyPublicationResponse),
                typeof(TenantFileProtocols), typeof(NfsTenantSettings), typeof(FileProtocolLimits), typeof(TenantFileProtocolsRequest), typeof(NfsTenantSettingsRequest),
                typeof(SmbTenantSettings), typeof(SmbTenantSettingsRequest), typeof(SmbPasswordRequest), typeof(FileProtocolsConnect), typeof(NfsConnect), typeof(SmbConnect),
                typeof(ClientCertificateRequest), typeof(KerberosRealmRequest), typeof(KerberosKeytabRequest), typeof(KerberosPrincipalMapRequest), typeof(KerberosKeytabEntry)
            };
            foreach (Type type in others) ManagementOpenApi.AddSchema(schemas, type);
            foreach (Type type in new Type[] { typeof(PepperX.Core.Models.FileHold), typeof(PepperX.Core.Models.FileHoldQuery), typeof(PepperX.Core.Models.FileHoldReleaseRequest), typeof(PepperX.Core.Models.FileHoldReleaseResult) })
                ManagementOpenApi.AddSchema(schemas, type);
            ManagementOpenApi.AddEnumeration(schemas, nameof(PepperX.Core.Models.FileHold));
            SettingsRoutes.AddSchemas(schemas);
        }

        private ManagementApi BuildManagementApi(DatabaseDriverBase database)
        {
            byte[]? secretKey;
            if (!KeyMaterial.TryDecode(_Settings.Auth.SecretEncryptionKey, out secretKey) || secretKey == null) throw new WardenConfigurationException("Auth.SecretEncryptionKey is not a valid key.");
            ManagementApi api = new ManagementApi(_Settings, database, Authorization!, new IdentityOptions(), new SecretProtector(secretKey), Audit, _AuthzMonitor, _Logging);
            api.Namespace = _ContainerNamespace;
            api.Provisioning = _ContainerProvisioning;
            api.RespIndexes = _ContainerRespIndexes;
            if (_ContainerBackend is IBackendPolicyClient policies) api.Publications = new ProtectionPublicationService(database, policies);
            if (_ContainerBackend is IBackendFileHoldClient holds) api.FileHolds = new FileHoldService(database, holds);
            api.Reconciler = _ContainerReconciler;
            api.FileProtocols = FileProtocols;
            api.PosixIds = PosixIds;
            if (_ContainerBackend != null) api.TenantNuke = new TenantNukeService(database, _ContainerBackend, _ContainerNamespace, Audit, _AuthzMonitor, _Logging);
            if (_Settings.DataPlane.Resp.Enabled)
            {
                api.Scripts = new ScriptScopeCleaner(_Settings.Backend.RespEndpoints(), () => _Settings.Scripting.Enabled, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds((_AuthzMonitor?.PollIntervalMs ?? 0) + _ReplicaGraceMs));
                if (api.TenantNuke != null) api.TenantNuke.Scripts = api.Scripts;
            }

            api.DataPlane = DataPlane;
            api.Proxy = Proxy;
            api.SettingsFilePath = SettingsFilePath;
            api.RequestRestart = RequestRestart;
            return api;
        }

        private FileProtocolLimits FileProtocolLimitsNow()
        {
            FileProtocolLimits limits = new FileProtocolLimits();
            limits.NfsListening = _Settings.DataPlane.Nfs.Enabled;
            limits.AllowedNfsMethods = new List<NfsAuthMethodEnum>(_Settings.Files.AllowedNfsMethods);
            limits.NfsHostnames = _Settings.DataPlane.Nfs.ServerHostnames.Count > 0 ? new List<string>(_Settings.DataPlane.Nfs.ServerHostnames) : new List<string> { System.Net.Dns.GetHostName() };
            limits.NfsPort = _Settings.DataPlane.Nfs.Port;
            limits.SmbListening = _Settings.DataPlane.Smb.Enabled;
            limits.AllowedSmbMethods = new List<SmbAuthMethodEnum>(_Settings.Files.AllowedSmbMethods);
            limits.SmbKerberosAvailable = true;
            limits.SmbHostnames = _Settings.DataPlane.Smb.ServerHostnames.Count > 0 ? new List<string>(_Settings.DataPlane.Smb.ServerHostnames) : new List<string> { System.Net.Dns.GetHostName() };
            limits.SmbPort = _Settings.DataPlane.Smb.Port;
            limits.SmbMinDialect = _Settings.DataPlane.Smb.MinDialect;
            return limits;
        }

        private void RequestRestart()
        {
            _RestartRequested = true;
            _Logging.Info(_Header + "restart requested through the management API");
            try
            {
                _Run?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// Build the W7 container services once: the namespace (with the shared-store invalidation channel when shared
        /// state is on), the PepperX container client, provisioning, RESP indexes, and the reconciler, which runs only on
        /// the replica holding the <c>reconciler</c> lease. Then the management routes' shared services.
        /// </summary>
        private void BuildContainerServices()
        {
            if (_ContainerServicesBuilt || Database == null || Authorization == null) return;
            _ContainerServicesBuilt = true;
            _ContainerNamespace = Namespace;
            _ContainerProvisioning = Provisioning;
            _ContainerRespIndexes = RespIndexes;
            _ContainerReconciler = Reconciler;
            _Api = BuildManagementApi(Database);
        }

        private async Task SeedFirstRunAsync(DatabaseDriverBase database, CancellationToken token)
        {
            BootstrapSettings bootstrap = _Settings.Bootstrap;
            FirstRunOptions options = new FirstRunOptions();
            options.AccountName = bootstrap.AccountName;
            options.TenantName = bootstrap.TenantName;
            options.AdministratorEmail = bootstrap.AdministratorEmail;
            options.AdministratorPassword = bootstrap.AdministratorPassword;

            // A generated password is written to its file before the administrator exists, so a failed write can never
            // leave an administrator nobody can sign in as. The password itself is never logged.
            string? passwordFile = null;
            if (String.IsNullOrEmpty(options.AdministratorPassword))
            {
                EnumerationQuery one = new EnumerationQuery();
                one.MaxResults = 1;
                options.CreateAdministrator = false;
                if ((await database.Administrators.EnumerateAsync(one, token).ConfigureAwait(false)).TotalRecords == 0)
                {
                    string generated = FirstRunSeeder.Generate(24);
                    string target = Path.GetFullPath(bootstrap.PasswordFile);
                    try
                    {
                        // Created owner-only before the password is written into it, and flushed with its directory entry,
                        // so a crash right after the administrator is created cannot lose the only copy of the password.
                        DurableFile.WriteAllText(target, "email: " + options.AdministratorEmail + Environment.NewLine + "password: " + generated + Environment.NewLine,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite);
                        options.AdministratorPassword = generated;
                        options.CreateAdministrator = true;
                        passwordFile = target;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        _Logging.Warn(_Header + "the bootstrap administrator was not created: its generated password could not be written to " + target + " (" + ex.Message + "). Set a non-empty Bootstrap.AdministratorPassword (PEPPERX_WARDEN_BOOTSTRAP_PASSWORD) or fix the path.");
                    }
                }
            }

            FirstRunResult result = await new FirstRunSeeder(database, new IdentityOptions(), _Logging).SeedAsync(options, token).ConfigureAwait(false);
            if (passwordFile != null && !result.AdministratorCreated)
            {
                try
                {
                    File.Delete(passwordFile);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    _Logging.Debug(_Header + "could not remove the unused password file: " + ex.Message);
                }
            }

            result.GeneratedPassword = null;
            FirstRun = result;
            if (result.AdministratorCreated)
            {
                if (passwordFile != null) _Logging.Info(_Header + "bootstrap administrator " + result.AdministratorEmail + " created; its generated password is in " + passwordFile + " (readable only by this user). Sign in, change it, and delete the file.");
                else if (!result.DefaultPassword) _Logging.Info(_Header + "bootstrap administrator " + result.AdministratorEmail + " created with the configured password");
            }
        }

        /// <summary>
        /// Seed the example container in the background (<see cref="ExampleDataSeeder"/>): it waits for readiness (the
        /// data plane listening and at least one node healthy), retries with backoff, and never blocks or fails startup.
        /// </summary>
        private void StartExampleData(CancellationToken token)
        {
            if (Database == null || Provisioning == null || Leases == null) return;
            ExampleDataOptions options = new ExampleDataOptions();
            options.AdministratorEmail = _Settings.Bootstrap.AdministratorEmail;
            options.RestPort = _Settings.DataPlane.Rest.Port;
            options.S3Port = _Settings.DataPlane.S3.Port;
            if (_Settings.DataPlane.S3Protocol.Regions.Count > 0) options.S3Region = _Settings.DataPlane.S3Protocol.Regions[0];
            ExampleDataSeeder seeder = new ExampleDataSeeder(Database, Provisioning, Leases.HolderId, options, _Logging);
            ExampleDataSeeding = Task.Run(() => SeedExampleDataAsync(seeder, token), CancellationToken.None);
        }

        private async Task<ExampleDataOutcomeEnum> SeedExampleDataAsync(ExampleDataSeeder seeder, CancellationToken token)
        {
            try
            {
                return await seeder.SeedAsync(async t => (await Readiness.CheckAsync(t).ConfigureAwait(false)).Ready, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return ExampleDataOutcomeEnum.GaveUp;
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "the example container was not seeded: " + ex.GetType().Name + ": " + ex.Message);
                return ExampleDataOutcomeEnum.GaveUp;
            }
        }

        private async Task ForgetMcpRouteAsync(string mcpSessionId, CancellationToken token)
        {
            Switchboard.Core.SwitchboardDaemon? daemon = DataPlane?.Daemon;
            if (daemon == null || !daemon.IsStarted) return;
            await daemon.LearnedAffinity.ForgetAsync(DataPlaneIds.McpHttpEndpoint, mcpSessionId, token).ConfigureAwait(false);
        }

        private async Task ShutdownAsync()
        {
            _Logging.Info(_Header + "shutting down: reporting not ready for " + _Settings.Shutdown.ReadinessGraceMs + " ms");
            Readiness.BeginDraining();
            if (Proxy != null)
            {
                using (CancellationTokenSource mark = new CancellationTokenSource(2000))
                {
                    await Proxy.MarkDrainingAsync(TimeSpan.FromMilliseconds(_Settings.Shutdown.ReadinessGraceMs + _Settings.Shutdown.DrainTimeoutMs + 30000), mark.Token).ConfigureAwait(false);
                }
            }
            if (_Settings.Shutdown.ReadinessGraceMs > 0)
            {
                await Task.Delay(_Settings.Shutdown.ReadinessGraceMs).ConfigureAwait(false);
            }

            if (DataPlane != null) await DataPlane.StopAsync().ConfigureAwait(false);
            await StopSmbAsync().ConfigureAwait(false);
            await StopNfsAsync().ConfigureAwait(false);
            await StopNodeEventsAsync().ConfigureAwait(false);
            RespSessions?.Dispose();
            Websockets?.Dispose();
            McpTcpSessions?.Dispose();
            if (Reconciler != null) await Reconciler.DisposeAsync().ConfigureAwait(false);
            StopNamespace();
            StopManagement();
            _KeyCache?.Dispose();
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

            Proxy?.Dispose();
            SharedStore?.Dispose();
            if (_Pruner != null) await _Pruner.DisposeAsync().ConfigureAwait(false);
            if (RequestHistory != null) await RequestHistory.StopAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
            if (Audit != null) await Audit.FinishAsync(CancellationToken.None).ConfigureAwait(false);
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
                // A server that never started (its port was busy) is not listening; Stop would throw.
                if (management.IsListening) management.Stop();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException ex)
            {
                _Logging.Debug(_Header + "management stop: " + ex.Message);
            }

            try
            {
                management.Dispose();
            }
            catch (Exception ex)
            {
                _Logging.Debug(_Header + "management dispose raised " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void StartNamespace(DatabaseDriverBase database, AuthorizationEvaluator authorization)
        {
            NamespaceOptions options = _Settings.Namespace.ToOptions();
            if (SharedStore != null) _ContainerChannel = new SharedStoreContainerChannel(SharedStore, _Settings.SharedState.ContainerChannel);
            Namespace = new ContainerNamespaceService(database, options, _ContainerChannel);
            IBackendContainerClient backend;
            if (ContainerBackend != null)
            {
                backend = ContainerBackend;
            }
            else
            {
                TimeSpan timeout = TimeSpan.FromMilliseconds(_Settings.Backend.RequestTimeoutMs);
                BackendContainers = _Settings.Backend.HasNodeList()
                    ? new RestBackendContainerClient(_Settings.Backend.RestEndpoints(), timeout)
                    : new RestBackendContainerClient(_Settings.Backend.RestEndpoints().Current.HttpBaseUrl, timeout);
                backend = BackendContainers;
            }

            _ContainerBackend = backend;
            Provisioning = new ContainerProvisioningService(Namespace, backend, authorization, Audit, _Logging);
            RespIndexes = new RespIndexService(Provisioning, authorization);
            Reconciler = new ContainerReconciler(database, backend, options, Namespace, Audit, _Logging);

            // A test double for the container API reads no snapshots or backups; the REST clients do.
            Ownership = new OwnershipService(database, backend as IBackendOwnershipReader, _Logging);
            Provisioning.Ownership = Ownership;
            Reconciler.Ownership = Ownership;
            if (Leases != null)
            {
                LeaseKeeper leases = Leases;
                leases.Track(ContainerReconciler.LeaseName);
                Reconciler.ShouldRun = () => leases.IsHeld(ContainerReconciler.LeaseName);
            }

            Reconciler.Start();
        }

        private void UseNamespaceResolvers(AuthorizationEvaluator authorization)
        {
            if (S3Containers == null && Namespace != null) S3Containers = new NamespaceS3ContainerResolver(Namespace) { Ownership = Ownership };
            if (RespContainerResolver == null && Provisioning != null && RespIndexes != null)
            {
                RespContainerResolver = new NamespaceRespContainerResolver(Provisioning, RespIndexes, authorization) { Ownership = Ownership };
            }
        }

        private async Task StartNfsAsync(CancellationToken token)
        {
            if (Database == null || Authentication == null || Authorization == null || FileProtocols == null || PosixIds == null)
                throw new WardenConfigurationException("DataPlane.Nfs.Enabled needs the database, authentication, and authorization to be running.");
            byte[]? secretKey;
            if (!KeyMaterial.TryDecode(_Settings.Auth.SecretEncryptionKey, out secretKey) || secretKey == null) throw new WardenConfigurationException("Auth.SecretEncryptionKey is not a valid key.");
            NfsListenerSettings nfs = _Settings.DataPlane.Nfs;
            if (nfs.RequireTls && !nfs.TlsConfigured) throw new WardenConfigurationException("DataPlane.Nfs.RequireTls needs DataPlane.Nfs.PemCertificateFile.");
            if (!nfs.TlsConfigured) _Logging.Warn(_Header + "NFS is on without DataPlane.Nfs.PemCertificateFile: callers cannot present client certificates, and AUTH_SYS is never accepted, so only Kerberos callers can mount");
            KerberosRealmService kerberos = new KerberosRealmService(Database, new SecretProtector(secretKey));
            WardenNfsAuthenticator auth = new WardenNfsAuthenticator(Database, Authentication, FileProtocols, PosixIds, kerberos, Audit, _AuthzMonitor, () => _Settings.DataPlane.Nfs.RequireTls, _Logging);
            _NfsNode = new NfsNodeClient(_Settings.Backend.RestEndpoints(), nfs.NodeConnections, TimeSpan.FromMilliseconds(nfs.NodeTimeoutMs), connectTimeoutMs: _Settings.Backend.ConnectTimeoutMs);
            WardenNfsFileSystem fileSystem = new WardenNfsFileSystem(auth, Authorization, Database, _NfsNode, new WardenNfsHandleCodec(secretKey), () => _Settings.DataPlane.Nfs, () => _Settings.Files, _AuthzMonitor, _Logging, _NodeEvents);
            _NfsConnections = new WardenNfsConnections(() => RequestHistory, auth.AddressOf);
            fileSystem.Connections = _NfsConnections;
            _NfsFileSystem = fileSystem;
            _NfsState = NewStateClient(nfs.NodeTimeoutMs, "nfs");
            WardenNfsIdentity identity = new WardenNfsIdentity(Database, new SecretProtector(secretKey), Environment.MachineName + ":" + nfs.Port, _Logging);
            Nfs = await WardenNfsFrontend.StartAsync(fileSystem, auth, new WardenNfsKerberosAcceptor(kerberos, FileProtocols, Audit, _Logging), nfs, _NfsState, identity, _Logging, token).ConfigureAwait(false);
        }

        private async ValueTask StopNfsAsync()
        {
            WardenNfsFrontend? nfs = Nfs;
            Nfs = null;
            if (nfs != null) await nfs.DisposeAsync().ConfigureAwait(false);
            _NfsConnections?.Dispose();
            _NfsConnections = null;
            _NfsFileSystem?.Dispose();
            _NfsFileSystem = null;
            _NfsNode?.Dispose();
            _NfsNode = null;
            _NfsState?.Dispose();
            _NfsState = null;
        }

        private async ValueTask StopNodeEventsAsync()
        {
            NodeEventFeed? events = _NodeEvents;
            _NodeEvents = null;
            if (events != null) await events.DisposeAsync().ConfigureAwait(false);
        }

        private void StartSmb()
        {
            if (Database == null || Authentication == null || Authorization == null || FileProtocols == null || PosixIds == null)
                throw new WardenConfigurationException("DataPlane.Smb.Enabled needs the database, authentication, and authorization to be running.");
            byte[]? secretKey;
            if (!KeyMaterial.TryDecode(_Settings.Auth.SecretEncryptionKey, out secretKey) || secretKey == null) throw new WardenConfigurationException("Auth.SecretEncryptionKey is not a valid key.");
            SmbListenerSettings smb = _Settings.DataPlane.Smb;
            if (!smb.ProxyProtocol.Validate("DataPlane.Smb.ProxyProtocol", out string? invalid)) throw new WardenConfigurationException(invalid!);
            _SmbNode = new NfsNodeClient(_Settings.Backend.RestEndpoints(), smb.NodeConnections, TimeSpan.FromMilliseconds(smb.NodeTimeoutMs), "smb", true, _Settings.Backend.ConnectTimeoutMs);
            _SmbState = NewStateClient(smb.NodeTimeoutMs, "smb");
            WardenSmbFrontend frontend = new WardenSmbFrontend(smb, Database, Authentication, Authorization, FileProtocols, new KerberosRealmService(Database, new SecretProtector(secretKey)), PosixIds, _SmbNode, _SmbState, _NodeEvents, Audit, _AuthzMonitor, () => RequestHistory, _Logging);
            frontend.Start();
            Smb = frontend;
        }

        // Locks that wait keep a connection each, and must not take those that file data goes over.
        private NfsNodeClient NewStateClient(int timeoutMs, string surface)
        {
            return new NfsNodeClient(_Settings.Backend.RestEndpoints(), _StateConnections, TimeSpan.FromMilliseconds(Math.Min(timeoutMs, _MaxStateTimeoutMs)), surface, connectTimeoutMs: _Settings.Backend.ConnectTimeoutMs);
        }

        private async ValueTask StopSmbAsync()
        {
            WardenSmbFrontend? smb = Smb;
            Smb = null;
            if (smb != null) await smb.DisposeAsync().ConfigureAwait(false);
            _SmbNode?.Dispose();
            _SmbNode = null;
            _SmbState?.Dispose();
            _SmbState = null;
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

        private AuthenticationService BuildAuthentication(DatabaseDriverBase database, AuthzVersionMonitor versions)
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
            options.CredentialUsedAuditInterval = TimeSpan.FromSeconds(_Settings.Audit.CredentialUsedIntervalSeconds);

            // UT-05: with the key cache on, a key's failed-sign-in count is read from the shared store at most once a
            // second per replica (a failure recorded here rereads it at once); with it off, on every request as before.
            bool keyCache = _Settings.Auth.KeyCacheSeconds > 0;
            IRateLimiter limiter = new InMemoryRateLimiter(options.RateLimitAttempts, TimeSpan.FromSeconds(options.RateLimitWindowSeconds));
            if (SharedStore != null) limiter = new SharedRateLimiter(SharedStore, options.RateLimitAttempts, TimeSpan.FromSeconds(options.RateLimitWindowSeconds), limiter, keyCache ? _RateCheckReuse : TimeSpan.Zero);
            _KeyCache?.Dispose();
            _KeyCache = keyCache ? new AccessKeyCache(versions, TimeSpan.FromSeconds(_Settings.Auth.KeyCacheSeconds)) : null;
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
                Audit,
                _KeyCache);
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
                        if (Proxy != null) await Proxy.SyncAsync(token).ConfigureAwait(false);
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
            CallerThrottleOptions throttle = new CallerThrottleOptions();
            throttle.Refusals = _Settings.Audit.ThrottleRefusals;
            throttle.Window = TimeSpan.FromSeconds(_Settings.Audit.ThrottleWindowSeconds);
            throttle.Period = TimeSpan.FromSeconds(_Settings.Audit.ThrottleSeconds);
            Audit = new AuditService(database, _Logging, null, throttle);

            RequestHistoryOptions options = new RequestHistoryOptions();
            options.Enabled = _Settings.RequestHistory.Enabled;
            options.CaptureDataPlaneBodies = _Settings.RequestHistory.CaptureDataPlaneBodies;
            options.MaxBodyBytes = _Settings.RequestHistory.MaxBodyBytes;
            options.DataPlaneSampleRate = _Settings.RequestHistory.DataPlaneSampleRate;
            options.QueueCapacity = _Settings.RequestHistory.QueueCapacity;
            options.CaptureHealthChecks = _Settings.RequestHistory.CaptureHealthChecks;
            RequestHistory = new RequestHistoryRecorder(database.RequestHistory, options, _Logging);
            RequestHistory.Start();
            _Capture = new ManagementRequestCapture(RequestHistory, _Settings.RequestHistory);

            _Pruner = new AccountingPruner(database, () => _Settings.RequestHistory.RetentionDays, () => _Settings.Audit.RetentionDays, _Logging);
            _Pruner.Interval = TimeSpan.FromMinutes(_Settings.RequestHistory.PruneIntervalMinutes);
            _Pruner.ShouldRun = () => Leases == null || Leases.IsHeld(MaintenanceLease);
            _Pruner.Start();
        }

        private async Task AuditConfigurationWarningsAsync(CancellationToken token)
        {
            List<string> warnings = new List<string>(StartupWarnings);
            foreach (string warning in WardenSettingsManager.Warnings(_Settings))
            {
                _Logging.Warn(_Header + warning);
                if (!warnings.Contains(warning)) warnings.Add(warning);
            }

            foreach (string warning in await DuplicateTenantNameWarningsAsync(token).ConfigureAwait(false))
            {
                _Logging.Warn(_Header + warning);
                warnings.Add(warning);
            }

            AuditService? audit = Audit;
            if (audit == null) return;
            foreach (string warning in warnings)
            {
                await audit.RecordSystemAsync(AuditEventTypeEnum.ConfigurationWarning, null, warning, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// One warning per tenant name that more than one tenant has, ignoring case (UT-11). Such tenants were created
        /// before names were unique; they are left as they are, and an operator renames all but one.
        /// </summary>
        private async Task<List<string>> DuplicateTenantNameWarningsAsync(CancellationToken token)
        {
            List<string> warnings = new List<string>();
            if (Database == null) return warnings;
            try
            {
                List<Tenant> duplicates = await new TenantService(Database).DuplicateNamesAsync(token).ConfigureAwait(false);
                Dictionary<string, List<Tenant>> groups = new Dictionary<string, List<Tenant>>(StringComparer.OrdinalIgnoreCase);
                List<string> order = new List<string>();
                foreach (Tenant tenant in duplicates)
                {
                    List<Tenant>? group;
                    if (!groups.TryGetValue(tenant.Name, out group))
                    {
                        group = new List<Tenant>();
                        groups[tenant.Name] = group;
                        order.Add(tenant.Name);
                    }

                    group.Add(tenant);
                }

                foreach (string name in order)
                {
                    List<Tenant> group = groups[name];
                    if (group.Count < 2) continue;
                    List<string> ids = group.ConvertAll(t => t.Id);
                    warnings.Add(group.Count + " tenants share the name '" + name + "' (ignoring case): " + String.Join(", ", ids) + ". Tenant names are unique from this version on; rename all but one with PUT /v1.0/tenants/{tenantGuid}.");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging.Warn(_Header + "could not check tenant names for duplicates: " + ex.Message);
            }

            return warnings;
        }

        private void OnRequestCompleted(Switchboard.Core.GatewayRequestSummary summary)
        {
            RequestHistory?.RecordRequestCompleted(summary, DataPlaneIds.ProtocolOf(summary.ListenerId));

            // Still here when the node's answer never arrived, for example because the client left.
            RestScriptCall? script = (summary.State as RestRequestState)?.TakeScript();
            if (script != null) _RestScripts?.Missed(script);
        }

        private void OnDataPlaneWarning(string warning)
        {
            AuditService? audit = Audit;
            if (audit == null) return;
            audit.Post(AuditRecordFactory.System(AuditEventTypeEnum.ConfigurationWarning, null, "Data plane: " + warning));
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

        private static bool IsOpenApiDocument(HttpContextBase context)
        {
            return context.Request.Method == HttpMethod.GET
                && String.Equals(context.Request.Url.RawWithoutQuery, _OpenApiDocumentPath, StringComparison.OrdinalIgnoreCase);
        }

        private Task PreflightAsync(HttpContextBase context)
        {
            return CorsPolicy.PreflightAsync(context, _Settings.Management.CorsOrigins);
        }

        /// <summary>
        /// Authentication and authorization for every management request (W15.1, W15.3): CORS headers, then the
        /// operation scope map classifies the route. Anonymous routes pass; token routes authenticate themselves; an
        /// unmapped path is authenticated and falls through to 404. Every other route is authenticated (failures answer
        /// with the outcome's status), bound to the route's tenant (another tenant's routes answer 404 unless the caller
        /// is a system administrator), and authorized through <see cref="AuthorizationEvaluator"/> with the W5.6 map,
        /// so admin-class routes never use the unassigned fallback (W5.7). Adopt, release, and the RESP index are left
        /// to the W7 services, which authorize themselves.
        /// </summary>
        private async Task PreRoutingAsync(HttpContextBase context)
        {
            context.Timestamp.Start = DateTime.UtcNow;
            context.Response.ContentType = Constants.JsonContentType;

            // Watson's OpenAPI document handler adds its own "Access-Control-Allow-Origin: *" after pre-routing;
            // adding ours as well would send the header twice, which browsers reject. The document is public.
            if (!IsOpenApiDocument(context)) CorsPolicy.Apply(context, _Settings.Management.CorsOrigins);
            AuthenticationService? auth = Authentication;
            if (auth == null) return;
            string method = context.Request.Method.ToString().ToUpperInvariant();
            string path = context.Request.Url.RawWithoutQuery;
            if (method == "OPTIONS") return;
            Dictionary<string, string>? parameters;
            OperationScope scope = OperationScopeMap.ClassifyManagement(method, path, out parameters);
            if (scope.IsMapped && scope.Gate == OperationGateEnum.Anonymous) return;
            if (TokenApi.IsTokenRoute(method, path)) return;

            RequestContext request = ManagementRequestBuilder.Context(context);
            AuthenticationRequest authRequest = ManagementRequestBuilder.Authentication(context, _Settings.Management.Ssl);
            string? routeTenant = null;
            if (parameters != null && parameters.TryGetValue("tenantGuid", out string? tenantParameter)) routeTenant = tenantParameter;
            authRequest.RouteTenantId = null;
            AuthenticationOutcome outcome;
            try
            {
                outcome = await auth.AuthenticateAsync(authRequest, request, context.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging.Warn(_Header + "authentication raised " + ex.GetType().Name + ": " + ex.Message);
                context.Metadata = request;
                await RefuseAsync(context, 500, new ErrorResponse("InternalError", "Authentication failed unexpectedly.", request.RequestId)).ConfigureAwait(false);
                return;
            }

            context.Metadata = request;
            if (!scope.IsMapped) return;
            if (!outcome.Continue)
            {
                if (outcome.RetryAfterSeconds != null) context.Response.Headers.Add("Retry-After", outcome.RetryAfterSeconds.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                string code = outcome.StatusCode == 401 ? "NotAuthorized" : outcome.StatusCode == 404 ? "NotFound" : outcome.StatusCode == 429 ? "TooManyRequests" : "BadRequest";
                await RefuseAsync(context, outcome.StatusCode, new ErrorResponse(code, outcome.Message ?? "Authentication failed.", request.RequestId)).ConfigureAwait(false);
                return;
            }

            if (!request.IsAuthenticated)
            {
                await RefuseAsync(context, 401, new ErrorResponse("NotAuthorized", "Authentication is required.", request.RequestId)).ConfigureAwait(false);
                return;
            }

            if (routeTenant != null && !await BindTenantAsync(request, routeTenant, context.Token).ConfigureAwait(false))
            {
                await RefuseAsync(context, 404, new ErrorResponse("NotFound", "Not found.", request.RequestId)).ConfigureAwait(false);
                return;
            }

            if (scope.RequestType != null && _SelfAuthorizing.Contains(scope.RequestType)) return;

            AuthorizationEvaluator? authorization = Authorization;
            if (authorization == null)
            {
                await RefuseAsync(context, 503, new ErrorResponse("Unavailable", "Authorization is not ready.", request.RequestId)).ConfigureAwait(false);
                return;
            }

            string? resourceId = null;
            if (scope.ResourceParameter != null && parameters != null)
            {
                string? value;
                if (parameters.TryGetValue(scope.ResourceParameter, out value) && value != null) resourceId = Uri.UnescapeDataString(value);
            }

            // The nuke's own records are system-level (no tenant), so they survive the purge of the tenant's audit.
            bool nuke = String.Equals(scope.RequestType, "TenantNuke", StringComparison.Ordinal);
            if (nuke) request.TenantId = null;
            AuthorizationDecision decision = await authorization.AuthorizeAsync(request, scope, resourceId, context.Token).ConfigureAwait(false);
            if (nuke) request.TenantId = routeTenant;
            if (!decision.IsPermitted)
            {
                await RefuseAsync(context, AuthorizationFailure.StatusCode(request, decision), AuthorizationFailure.Build(request, scope, decision)).ConfigureAwait(false);
            }
        }

        private async Task<bool> BindTenantAsync(RequestContext request, string routeTenant, CancellationToken token)
        {
            AuthenticationContext a = request.Authentication;
            if (a.PrincipalType == PrincipalTypeEnum.Administrator || (request.IsAdmin && !String.Equals(request.TenantId, routeTenant, StringComparison.Ordinal)))
            {
                Tenant? tenant = await Database!.Tenants.ReadAsync(routeTenant, token).ConfigureAwait(false);
                if (tenant == null) return false;
                if (a.PrincipalType == PrincipalTypeEnum.Administrator) a.Tenant = tenant;
                request.TenantId = tenant.Id;
                return true;
            }

            if (String.Equals(request.TenantId, routeTenant, StringComparison.Ordinal)) return true;
            AuditService? audit = Audit;
            if (audit != null)
            {
                string? home = request.TenantId;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await audit.RecordAsync(AuditEventTypeEnum.TenantConflict, request, "the route names tenant " + routeTenant + ", not the caller's tenant " + home, 404, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _Logging.Debug(_Header + "tenant conflict audit failed: " + ex.Message);
                    }
                });
            }

            return false;
        }

        private static async Task RefuseAsync(HttpContextBase context, int status, ErrorResponse error)
        {
            RequestContext? request = context.Metadata as RequestContext;
            error.RequestId ??= request?.RequestId;
            error.TraceId ??= request?.TraceId;
            context.Response.StatusCode = status;
            context.Response.ContentType = Constants.JsonContentType;
            await context.Response.Send(new WardenSerializer().SerializeJson(error)).ConfigureAwait(false);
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
