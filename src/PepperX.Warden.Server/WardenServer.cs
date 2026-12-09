namespace PepperX.Warden.Server
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Routes;
    using PepperX.Warden.Server.Serialization;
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
        /// Authorization (W5): the evaluator over the effective permission resolver, its cache, and the authorization
        /// version monitor. Created by <see cref="RunAsync"/> after the built-in roles are seeded; null before then.
        /// </summary>
        public AuthorizationEvaluator? Authorization { get; private set; } = null;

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
        private AuthzVersionMonitor? _AuthzMonitor = null;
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

            Database = await DatabaseDriverFactory.CreateAndInitializeAsync(_Settings.Database, _Logging, token).ConfigureAwait(false);
            _Logging.Info(_Header + "database " + Database.DatabaseType + " at schema version " + Database.SchemaVersion);
            _DatabaseCheck = new DatabaseHealthCheck(Database);
            Readiness.Add(_DatabaseCheck);

            await new BuiltInRoleSeeder(Database, _Logging).SeedAsync(token).ConfigureAwait(false);
            AuthorizationOptions authorizationOptions = new AuthorizationOptions();
            _AuthzMonitor = new AuthzVersionMonitor(Database.AuthzVersions, authorizationOptions.VersionPollIntervalMs, null, _Logging);
            _AuthzMonitor.Start();
            EffectivePermissionResolver resolver = new EffectivePermissionResolver(Database, authorizationOptions, _AuthzMonitor, new AuthorizationCache(authorizationOptions.CacheMaxEntries));
            Authorization = new AuthorizationEvaluator(resolver, null, _Logging);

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
            _AuthzMonitor?.Dispose();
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
            _Management.UseOpenApi(api =>
            {
                api.Info.Title = Constants.ProductName + " Management API";
                api.Info.Version = Constants.ProductVersion;
                api.Info.Description = "Tenants, identity, RBAC, audit, and proxy status for PepperX.Warden.";
                api.EnableSwaggerUi = true;
                api.Tags.Add(new OpenApiTag { Name = "Health", Description = "Liveness and readiness" });
            });

            new HealthRoutes(_StartUtc, Readiness, () => _DatabaseCheck).Register(_Management);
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
            _AuthzMonitor?.Dispose();
            if (Database != null) await Database.CloseAsync(CancellationToken.None).ConfigureAwait(false);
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

        private static Task PreRoutingAsync(HttpContextBase context)
        {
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
