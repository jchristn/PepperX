namespace PepperX.Warden.Server
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.S3;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.SharedState;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.S3;
    using PepperX.Warden.Core.Telemetry;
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
        /// Resolves RESP container selection (<c>SELECT n</c>, <c>PEPPERX.SELECT name</c>) for tenants (W12.4). Set
        /// before <see cref="RunAsync"/>; null uses <see cref="UnavailableRespContainerResolver"/>, which resolves
        /// nothing, so tenant container commands are refused until the container namespace (W7) is wired.
        public IRespContainerResolver? RespContainerResolver { get; set; } = null;

        /// The RESP data plane's session handler factory (W12), created by <see cref="RunAsync"/> when the RESP
        /// listener is enabled. Null before then.
        public RespSessionHandlerFactory? RespSessions { get; private set; } = null;

        /// The authorization version monitor (W5.8), created by <see cref="RunAsync"/>. Null before then.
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

            StartManagement();
            if (SwitchboardSettingsBuilder.AnyEnabled(_Settings))
            {
                SwitchboardHost host = new SwitchboardHost(_Settings, _Logging, new DataPlaneGate(new TokenApi(Authentication, _Resolver), _HealthRoutes));
                host.RequestCompleted = summary => RequestHistory?.RecordRequestCompleted(summary, DataPlaneIds.ProtocolOf(summary.ListenerId));
                host.TcpSessionCompleted = summary => RequestHistory?.RecordTcpSessionCompleted(summary, DataPlaneIds.ProtocolOf(summary.ListenerId));