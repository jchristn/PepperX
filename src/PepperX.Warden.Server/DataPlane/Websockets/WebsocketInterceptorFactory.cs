namespace PepperX.Warden.Server.DataPlane.Websockets
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using SyslogLogging;

    /// <summary>
    /// Creates a <see cref="WebsocketInterceptor"/> for every WebSocket connection whose upgrade Warden authenticated
    /// (W11.1), and holds what they share: the operation handling, authentication, the options, and the open
    /// connections, which it rechecks when an authorization version moves (W5.8) and on a timer
    /// (<c>DataPlane.WebsocketProtocol.RecheckIntervalSeconds</c>), so revoked and expired sessions are closed (W11.4).
    /// A connection without Warden's upgrade state is closed on its first message with 1008 (fails closed). Register it
    /// under <see cref="DataPlaneIds.WebsocketHandler"/>. Thread-safe.
    /// </summary>
    public sealed class WebsocketInterceptorFactory : IWebSocketInterceptorFactory, IDisposable
    {
        /// <summary>
        /// Operation handling.
        /// </summary>
        public WebsocketOperations Operations { get; }

        /// <summary>
        /// Authentication, for rechecks.
        /// </summary>
        public AuthenticationService Authentication { get; }

        /// <summary>
        /// Options.
        /// </summary>
        public WebsocketProtocolSettings Options { get; }

        /// <summary>
        /// Logging, or null.
        /// </summary>
        public LoggingModule? Logging { get; }

        /// <summary>
        /// Open connections.
        /// </summary>
        public int OpenConnections
        {
            get
            {
                return _Connections.Count;
            }
        }

        private readonly AuthzVersionMonitor? _Monitor;
        private readonly ConcurrentDictionary<WebsocketInterceptor, byte> _Connections = new ConcurrentDictionary<WebsocketInterceptor, byte>();
        private readonly Timer _Timer;
        private int _Disposed = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="operations">Operation handling.</param>
        /// <param name="authentication">Authentication.</param>
        /// <param name="options">Options.</param>
        /// <param name="monitor">Authorization version monitor whose changes recheck open connections, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public WebsocketInterceptorFactory(WebsocketOperations operations, AuthenticationService authentication, WebsocketProtocolSettings options, AuthzVersionMonitor? monitor, LoggingModule? logging)
        {
            Operations = operations ?? throw new ArgumentNullException(nameof(operations));
            Authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            Options = options ?? throw new ArgumentNullException(nameof(options));
            Logging = logging;
            _Monitor = monitor;
            if (_Monitor != null) _Monitor.Changed += OnAuthorizationChanged;
            TimeSpan interval = TimeSpan.FromSeconds(options.RecheckIntervalSeconds);
            _Timer = new Timer(OnTimer, null, interval, interval);
        }

        /// <inheritdoc />
        public IWebSocketInterceptor Create(WebSocketInterceptorContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            WebsocketConnectionState? state = context.State as WebsocketConnectionState;
            if (state == null)
            {
                Logging?.Warn("[WebsocketInterceptorFactory] connection " + context.RequestId + " has no Warden upgrade state; closing it");
                return new ClosedInterceptor();
            }

            WebsocketInterceptor interceptor = new WebsocketInterceptor(this, context, state);
            _Connections.TryAdd(interceptor, 0);
            _Monitor?.Watch(interceptor.TenantId);
            return interceptor;
        }

        /// <summary>
        /// Recheck every open connection of a scope now, as an authorization version change does.
        /// </summary>
        /// <param name="scope">A tenant ID, or <see cref="AuthzScopes.Global"/> for every connection.</param>
        public void Recheck(string scope)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            bool all = String.Equals(scope, AuthzScopes.Global, StringComparison.Ordinal);
            foreach (KeyValuePair<WebsocketInterceptor, byte> entry in _Connections)
            {
                WebsocketInterceptor connection = entry.Key;
                if (all || connection.TenantId == null || String.Equals(connection.TenantId, scope, StringComparison.Ordinal)) connection.ScheduleRecheck();
            }
        }

        /// <summary>
        /// The open connections, for tests and status.
        /// </summary>
        /// <returns>A snapshot. Never null.</returns>
        public List<WebsocketInterceptor> Connections()
        {
            return new List<WebsocketInterceptor>(_Connections.Keys);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) == 1) return;
            if (_Monitor != null) _Monitor.Changed -= OnAuthorizationChanged;
            _Timer.Dispose();
        }

        internal void Untrack(WebsocketInterceptor connection)
        {
            _Connections.TryRemove(connection, out _);
        }

        private void OnAuthorizationChanged(object? sender, AuthzVersionChangedEventArgs e)
        {
            try
            {
                Recheck(e.Scope);
            }
            catch (Exception ex)
            {
                Logging?.Warn("[WebsocketInterceptorFactory] recheck failed: " + ex.Message);
            }
        }

        private void OnTimer(object? unused)
        {
            try
            {
                Recheck(AuthzScopes.Global);
            }
            catch (Exception ex)
            {
                Logging?.Warn("[WebsocketInterceptorFactory] timed recheck failed: " + ex.Message);
            }
        }
    }
}
