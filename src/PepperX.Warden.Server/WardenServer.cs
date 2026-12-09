namespace PepperX.Warden.Server
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.Routes;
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
            Readiness.Add(_DatabaseCheck);
            StartAccounting(Database);

            StartManagement();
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
            StopManagement();
            _NodeCheck.Dispose();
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
                api.Tags.Add(new OpenApiTag { Name = "Request History", Description = "Captured requests and summaries" });
            });

            new HealthRoutes(_StartUtc, Readiness, () => _DatabaseCheck).Register(_Management);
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

            StopManagement();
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

        private static Task PreRoutingAsync(HttpContextBase context)
        {
            context.Timestamp.Start = DateTime.UtcNow;
            context.Response.ContentType = Constants.JsonContentType;
            context.Response.Headers.Add("Access-Control-Allow-Origin", "*");
            return Task.CompletedTask;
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
