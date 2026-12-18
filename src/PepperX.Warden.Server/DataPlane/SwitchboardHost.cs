namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.Security;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Models.Analytics;
    using Switchboard.Core.Services;
    using Switchboard.Core.Settings;
    using Switchboard.Core.SharedState;
    using Switchboard.Core.Tcp;
    using SyslogLogging;

    /// <summary>
    /// The embedded Switchboard (W14.1): built with <c>AutoStart = false</c>, no default administrator, no settings
    /// file, and an in-memory store; every hook assigned and the configuration applied before the first listener
    /// binds. A <c>HookHandlerNotRegistered</c> warning fails the start. Also a readiness check: ready once started
    /// and Switchboard sees at least one healthy node for every enabled surface. Not thread-safe for concurrent start
    /// and stop.
    /// </summary>
    public sealed class SwitchboardHost : IReadinessCheck, IDisposable
    {
        /// <summary>
        /// The code Switchboard uses for a handler key nothing resolves.
        /// </summary>
        public const string HookHandlerNotRegisteredCode = "HookHandlerNotRegistered";

        /// <inheritdoc />
        public string Name
        {
            get
            {
                return "dataplane";
            }
        }

        /// <summary>
        /// The decision gate. Surfaces register their handlers here.
        /// </summary>
        public DataPlaneGate Gate { get; }

        /// <summary>
        /// The daemon, or null before <see cref="StartAsync"/> and after <see cref="StopAsync"/>.
        /// </summary>
        public SwitchboardDaemon? Daemon
        {
            get
            {
                return _Daemon;
            }
        }

        /// <summary>
        /// Called with each HTTP completion summary (W6.4), or null.
        /// </summary>
        public Action<GatewayRequestSummary>? RequestCompleted { get; set; } = null;

        /// <summary>
        /// Called with each TCP completion summary (W6.4), or null.
        /// </summary>
        public Action<TcpSessionSummary>? TcpSessionCompleted { get; set; } = null;

        /// <summary>
        /// The store the embedded Switchboard keeps learned session affinity in (W10.5): Warden's shared store when
        /// <c>SharedState.Enabled</c>, so every replica routes an <c>MCP-Session-Id</c> to the node that issued it; null
        /// (the default) keeps learned affinity in this replica's memory. Read at <see cref="StartAsync"/>; never disposed
        /// here.
        /// </summary>
        public ISharedStateStore? AffinityStore { get; set; } = null;

        /// <summary>
        /// The listener certificates (HTTP listeners with <c>Ssl</c> serve theirs), or null when no listener uses TLS.
        /// Read at <see cref="StartAsync"/>; owned and disposed by the caller.
        /// </summary>
        public ListenerCertificates? Certificates { get; set; } = null;

        /// <summary>
        /// Called with each warning Switchboard returns when configuration is applied (at start and on a settings
        /// change), as <c>CODE: message</c>; Warden audits them as <c>ConfigurationWarning</c>. Null to only log them.
        /// </summary>
        public Action<string>? ConfigurationWarning { get; set; } = null;

        private const string _Header = "[SwitchboardHost] ";
        private const int _CompletionQueueCapacity = 100000;
        private WardenSettings _Settings;
        private static readonly TimeSpan _CollectDropped = TimeSpan.FromSeconds(10);
        private SwitchboardDaemon? _Daemon = null;
        private DroppedReportWatch? _Dropped = null;
        private readonly LoggingModule _Logging;
        private readonly ConcurrentDictionary<string, ITcpSessionHandlerFactory> _TcpHandlers = new ConcurrentDictionary<string, ITcpSessionHandlerFactory>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, IWebSocketInterceptorFactory> _Interceptors = new ConcurrentDictionary<string, IWebSocketInterceptorFactory>(StringComparer.Ordinal);

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Warden settings.</param>
        /// <param name="logging">Logging.</param>
        /// <param name="gate">Decision gate.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public SwitchboardHost(WardenSettings settings, LoggingModule logging, DataPlaneGate gate)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            Gate = gate ?? throw new ArgumentNullException(nameof(gate));
            Gate.InFlight = InFlight;
            Gate.DroppedReports = () => _Dropped?.Total ?? 0;
            _TcpHandlers[DataPlaneIds.RespHandler] = new ClosedTcpHandlerFactory();
            _TcpHandlers[DataPlaneIds.McpTcpHandler] = new ClosedTcpHandlerFactory();
            _Interceptors[DataPlaneIds.WebsocketHandler] = new ClosedInterceptorFactory();
        }

        /// <summary>
        /// Register or replace a TCP surface's session handler factory. Takes effect for new connections.
        /// </summary>
        /// <param name="key">Handler key.</param>
        /// <param name="factory">Factory.</param>
        public void RegisterTcpHandler(string key, ITcpSessionHandlerFactory factory)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(factory);
            _TcpHandlers[key] = factory;
            SwitchboardDaemon? daemon = Daemon;
            if (daemon != null) daemon.Callbacks.TcpSessionHandlers[key] = factory;
        }

        /// <summary>
        /// Register or replace a WebSocket interceptor factory. Takes effect for new upgrades.
        /// </summary>
        /// <param name="key">Interceptor key.</param>
        /// <param name="factory">Factory.</param>
        public void RegisterInterceptor(string key, IWebSocketInterceptorFactory factory)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(factory);
            _Interceptors[key] = factory;
            SwitchboardDaemon? daemon = Daemon;
            if (daemon != null) daemon.Callbacks.WebSocketInterceptors[key] = factory;
        }

        /// <summary>
        /// Build the daemon, assign hooks, apply the configuration, and start listening.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="WardenConfigurationException">A handler key does not resolve or the configuration is invalid.</exception>
        /// <exception cref="InvalidOperationException">Already started.</exception>
        public async Task StartAsync(CancellationToken token = default)
        {
            if (Daemon != null) throw new InvalidOperationException("The data plane is already started.");
            SwitchboardHostOptions options = new SwitchboardHostOptions();
            options.AutoStart = false;
            options.SeedDefaultAdmin = false;
            options.PersistGeneratedSecrets = false;
            options.SettingsFilePath = null;
            options.LearnedAffinityStore = AffinityStore;
            DroppedReportWatch dropped = new DroppedReportWatch(line => _Logging.Warn(line), _CollectDropped);
            SwitchboardDaemon daemon = new SwitchboardDaemon(SwitchboardSettingsBuilder.Settings(_Settings, Certificates), options);
            try
            {
                daemon.Callbacks = BuildCallbacks();
                List<ConfigurationIssue> warnings;
                try
                {
                    warnings = await daemon.ApplyConfigurationAsync(SwitchboardSettingsBuilder.Configuration(_Settings), token).ConfigureAwait(false);
                }
                catch (SwitchboardConfigurationException e)
                {
                    throw new WardenConfigurationException("The data plane configuration is invalid: " + String.Join("; ", e.Issues) + ".");
                }

                foreach (ConfigurationIssue warning in warnings)
                {
                    if (warning.Code == HookHandlerNotRegisteredCode) throw new WardenConfigurationException("Data plane handler not registered: " + warning.Message);
                    _Logging.Warn(_Header + "configuration warning " + warning.Code + ": " + warning.Message);
                    ConfigurationWarning?.Invoke(warning.Code + ": " + warning.Message);
                }

                _Dropped = dropped;
                await daemon.StartAsync(token).ConfigureAwait(false);
                _Daemon = daemon;
            }
            catch
            {
                _Dropped = null;
                dropped.Dispose();
                daemon.Dispose();
                throw;
            }

            _Logging.Info(_Header + "data plane started");
        }

        /// <summary>
        /// Apply new settings to the running data plane (W14.2): origins, endpoints, and TCP endpoints change at once
        /// through <c>ApplyConfigurationAsync</c>; listener changes are reported as restart-required and not applied.
        /// </summary>
        /// <param name="settings">New Warden settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Warnings and restart-required settings.</returns>
        /// <exception cref="InvalidOperationException">The data plane is not started.</exception>
        /// <exception cref="WardenConfigurationException">The configuration is invalid or names an unregistered handler; nothing changed.</exception>
        public async Task<DataPlaneApplyResult> ApplyAsync(WardenSettings settings, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            SwitchboardDaemon daemon = Daemon ?? throw new InvalidOperationException("The data plane is not started.");
            DataPlaneApplyResult result = new DataPlaneApplyResult();
            result.RestartRequired = ListenerChanges(_Settings, settings);
            WardenSettings effective = settings;
            if (result.RestartRequired.Count > 0)
            {
                effective = WithListeners(settings, _Settings);
            }

            List<ConfigurationIssue> warnings;
            try
            {
                warnings = await daemon.ApplyConfigurationAsync(SwitchboardSettingsBuilder.Configuration(effective), token).ConfigureAwait(false);
            }
            catch (SwitchboardConfigurationException e)
            {
                throw new WardenConfigurationException("The data plane configuration is invalid: " + String.Join("; ", e.Issues) + ".");
            }

            foreach (ConfigurationIssue warning in warnings)
            {
                result.Warnings.Add(warning.Code + ": " + warning.Message);
                _Logging.Warn(_Header + "configuration warning " + warning.Code + ": " + warning.Message);
                ConfigurationWarning?.Invoke(warning.Code + ": " + warning.Message);
            }

            foreach (string field in result.RestartRequired) _Logging.Warn(_Header + field + " changed; restart to apply");
            _Settings = effective;
            return result;
        }

        /// <summary>
        /// The listener settings that differ between two settings objects.
        /// </summary>
        /// <param name="current">Running settings.</param>
        /// <param name="next">New settings.</param>
        /// <returns>Field names such as <c>DataPlane.Rest.Port</c>. Never null.</returns>
        public static List<string> ListenerChanges(WardenSettings current, WardenSettings next)
        {
            ArgumentNullException.ThrowIfNull(current);
            ArgumentNullException.ThrowIfNull(next);
            List<string> changes = new List<string>();
            Compare(changes, "DataPlane.Rest", current.DataPlane.Rest, next.DataPlane.Rest);
            Compare(changes, "DataPlane.S3", current.DataPlane.S3, next.DataPlane.S3);
            Compare(changes, "DataPlane.Websockets", current.DataPlane.Websockets, next.DataPlane.Websockets);
            Compare(changes, "DataPlane.McpHttp", current.DataPlane.McpHttp, next.DataPlane.McpHttp);
            Compare(changes, "DataPlane.McpTcp", current.DataPlane.McpTcp, next.DataPlane.McpTcp);
            Compare(changes, "DataPlane.Resp", current.DataPlane.Resp, next.DataPlane.Resp);
            if (current.DataPlane.HookTimeoutMs != next.DataPlane.HookTimeoutMs) changes.Add("DataPlane.HookTimeoutMs");
            if (current.DataPlane.HookBufferBudgetBytes != next.DataPlane.HookBufferBudgetBytes) changes.Add("DataPlane.HookBufferBudgetBytes");
            return changes;
        }

        /// <summary>
        /// Stop gracefully: stop accepting, close intercepted WebSockets, and drain.
        /// </summary>
        /// <returns>A task.</returns>
        public async Task StopAsync()
        {
            SwitchboardDaemon? daemon = Interlocked.Exchange(ref _Daemon, null);
            Interlocked.Exchange(ref _Dropped, null)?.Dispose();
            if (daemon == null) return;
            try
            {
                await daemon.StopAsync().ConfigureAwait(false);
            }
            finally
            {
                daemon.Dispose();
            }
        }

        /// <inheritdoc />
        public Task<ReadinessCheckResult> CheckAsync(CancellationToken token)
        {
            SwitchboardDaemon? daemon = Daemon;
            if (daemon == null || !daemon.IsStarted) return Task.FromResult(new ReadinessCheckResult(Name, false, "not started"));

            // Ready only once Switchboard itself sees a healthy node for every enabled surface's origin: until then a
            // forwarded request to that surface would fail with "no origin servers available", even when Warden's own
            // node probe (and the REST origin) already succeed. The other origins take their health from the REST
            // origin, so they follow it a moment later.
            // With Backend.Nodes a surface has one origin per node (node-rest@name), so health is gathered per surface.
            int healthy = 0;
            int total = 0;
            List<string> surfaces = new List<string>();
            HashSet<string> healthySurfaces = new HashSet<string>(StringComparer.Ordinal);
            foreach (OriginStatus status in daemon.Origins.List())
            {
                string surface = DataPlaneIds.SurfaceOriginOf(status.Identifier) ?? status.Identifier;
                bool isRest = String.Equals(surface, DataPlaneIds.RestOrigin, StringComparison.Ordinal);
                if (!surfaces.Contains(surface)) surfaces.Add(surface);
                if (status.Health.Instances != null && status.Health.Instances.Count > 0)
                {
                    foreach (OriginServerHealthStatus instance in status.Health.Instances)
                    {
                        if (instance.IsHealthy) healthySurfaces.Add(surface);
                        if (!isRest) continue;
                        total++;
                        if (instance.IsHealthy) healthy++;
                    }
                }
                else
                {
                    if (status.Health.IsHealthy) healthySurfaces.Add(surface);
                    if (isRest)
                    {
                        total++;
                        if (status.Health.IsHealthy) healthy++;
                    }
                }
            }

            List<string> waiting = new List<string>();
            foreach (string surface in surfaces)
            {
                if (!healthySurfaces.Contains(surface)) waiting.Add(surface);
            }

            bool ready = healthy > 0 && waiting.Count == 0;
            string detail;
            if (ready) detail = "listening, " + healthy + " of " + total + " nodes healthy";
            else if (healthy == 0) detail = "listening, no healthy node yet (" + healthy + " of " + total + ")";
            else detail = "listening, " + healthy + " of " + total + " nodes healthy; waiting for " + String.Join(", ", waiting);
            return Task.FromResult(new ReadinessCheckResult(Name, ready, detail));
        }

        /// <inheritdoc />
        public void Dispose()
        {
            SwitchboardDaemon? daemon = Interlocked.Exchange(ref _Daemon, null);
            Interlocked.Exchange(ref _Dropped, null)?.Dispose();
            daemon?.Dispose();
        }

        private static void Compare(List<string> changes, string prefix, ListenerSettings a, ListenerSettings b)
        {
            if (a.Enabled != b.Enabled) changes.Add(prefix + ".Enabled");
            if (!String.Equals(a.Hostname, b.Hostname, StringComparison.OrdinalIgnoreCase)) changes.Add(prefix + ".Hostname");
            if (a.Port != b.Port) changes.Add(prefix + ".Port");
            if (a.Ssl != b.Ssl) changes.Add(prefix + ".Ssl");
            if (!String.Equals(a.PfxCertificateFile, b.PfxCertificateFile, StringComparison.Ordinal)) changes.Add(prefix + ".PfxCertificateFile");
            if (!String.Equals(a.PfxCertificatePassword, b.PfxCertificatePassword, StringComparison.Ordinal)) changes.Add(prefix + ".PfxCertificatePassword");
            if (!String.Equals(a.PemCertificateFile, b.PemCertificateFile, StringComparison.Ordinal)) changes.Add(prefix + ".PemCertificateFile");
            if (!String.Equals(a.PemPrivateKeyFile, b.PemPrivateKeyFile, StringComparison.Ordinal)) changes.Add(prefix + ".PemPrivateKeyFile");
            if (a.AcceptProxyProtocol != b.AcceptProxyProtocol) changes.Add(prefix + ".AcceptProxyProtocol");
            if (!SameList(a.TrustedProxies, b.TrustedProxies)) changes.Add(prefix + ".TrustedProxies");
        }

        private static bool SameList(List<string> a, List<string> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!String.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
            }

            return true;
        }

        private static WardenSettings WithListeners(WardenSettings next, WardenSettings running)
        {
            WardenSettings merged = new WardenSettings();
            merged.Backend = next.Backend;
            merged.SharedState = next.SharedState;
            merged.Logging = next.Logging;
            merged.DataPlane = running.DataPlane;
            return merged;
        }

        private SwitchboardCallbacks BuildCallbacks()
        {
            SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
            callbacks.HookTimeoutMs = _Settings.DataPlane.HookTimeoutMs;
            callbacks.DecideRequest = Gate.DecideAsync;
            Gate.Attach(callbacks);
            foreach (KeyValuePair<string, IWebSocketInterceptorFactory> kv in _Interceptors) callbacks.WebSocketInterceptors[kv.Key] = kv.Value;
            foreach (KeyValuePair<string, ITcpSessionHandlerFactory> kv in _TcpHandlers) callbacks.TcpSessionHandlers[kv.Key] = kv.Value;
            callbacks.RequestCompleted = OnRequestCompleted;

            // A report that finds the queue full is lost, and a tenant's slot with it, at least until its listener serves
            // nothing else (TenantSlots.EndLost), so the queue holds far more than the callbacks, which only queue, ever
            // leave in it.
            callbacks.CompletionQueueCapacity = _CompletionQueueCapacity;
            callbacks.TcpSessionCompleted = OnTcpSessionCompleted;
            return callbacks;
        }

        private int InFlight(string listenerId)
        {
            SwitchboardDaemon? daemon = _Daemon;
            if (daemon == null) return Int32.MaxValue;
            foreach (GatewayListener listener in daemon.Listeners)
            {
                if (String.Equals(listener.Id, listenerId, StringComparison.Ordinal)) return listener.InFlightRequests;
            }

            return Int32.MaxValue;
        }

        private void OnRequestCompleted(GatewayRequestSummary summary)
        {
            Gate.Completed(summary.RequestId);

            // The backend stage: time to the origin's first byte, for responses a node produced. It includes the
            // policy stages that ran before the request was forwarded; those are recorded on their own.
            if (summary.ResponseSource == ResponseSourceEnum.Origin && summary.TimeToFirstByteMs > 0)
            {
                WardenTelemetry.RecordStage(DataPlaneIds.ProtocolOf(summary.ListenerId), RequestStageEnum.Backend, summary.TimeToFirstByteMs / 1000.0);
            }

            RequestCompleted?.Invoke(summary);
        }

        private void OnTcpSessionCompleted(TcpSessionSummary summary)
        {
            TcpSessionCompleted?.Invoke(summary);
        }
    }
}
