namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Switchboard.Core.Settings;
    using Switchboard.Core.Tcp;
    using SyslogLogging;

    /// <summary>
    /// The embedded Switchboard (W14.1): built with <c>AutoStart = false</c>, no default administrator, no settings
    /// file, and an in-memory store; every hook assigned and the configuration applied before the first listener
    /// binds. A <c>HookHandlerNotRegistered</c> warning fails the start. Also a readiness check (ready once started).
    /// Not thread-safe for concurrent start and stop.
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

        private const string _Header = "[SwitchboardHost] ";
        private readonly WardenSettings _Settings;
        private SwitchboardDaemon? _Daemon = null;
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
            SwitchboardDaemon daemon = new SwitchboardDaemon(SwitchboardSettingsBuilder.Settings(_Settings), options);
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
                }

                await daemon.StartAsync(token).ConfigureAwait(false);
                _Daemon = daemon;
            }
            catch
            {
                daemon.Dispose();
                throw;
            }

            _Logging.Info(_Header + "data plane started");
        }

        /// <summary>
        /// Stop gracefully: stop accepting, close intercepted WebSockets, and drain.
        /// </summary>
        /// <returns>A task.</returns>
        public async Task StopAsync()
        {
            SwitchboardDaemon? daemon = Interlocked.Exchange(ref _Daemon, null);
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
            bool ready = daemon != null && daemon.IsStarted;
            return Task.FromResult(new ReadinessCheckResult(Name, ready, ready ? "listening" : "not started"));
        }

        /// <inheritdoc />
        public void Dispose()
        {
            SwitchboardDaemon? daemon = Interlocked.Exchange(ref _Daemon, null);
            daemon?.Dispose();
        }

        private SwitchboardCallbacks BuildCallbacks()
        {
            SwitchboardCallbacks callbacks = new SwitchboardCallbacks();
            callbacks.HookTimeoutMs = _Settings.DataPlane.HookTimeoutMs;
            callbacks.DecideRequest = Gate.DecideAsync;
            foreach (KeyValuePair<string, IWebSocketInterceptorFactory> kv in _Interceptors) callbacks.WebSocketInterceptors[kv.Key] = kv.Value;
            foreach (KeyValuePair<string, ITcpSessionHandlerFactory> kv in _TcpHandlers) callbacks.TcpSessionHandlers[kv.Key] = kv.Value;
            callbacks.RequestCompleted = OnRequestCompleted;
            callbacks.TcpSessionCompleted = OnTcpSessionCompleted;
            return callbacks;
        }

        private void OnRequestCompleted(GatewayRequestSummary summary)
        {
            RequestCompleted?.Invoke(summary);
        }

        private void OnTcpSessionCompleted(TcpSessionSummary summary)
        {
            TcpSessionCompleted?.Invoke(summary);
        }
    }
}
