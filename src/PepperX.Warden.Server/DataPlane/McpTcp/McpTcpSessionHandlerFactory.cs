namespace PepperX.Warden.Server.DataPlane.McpTcp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane.Mcp;
    using PepperX.Warden.Server.DataPlane.Rest;
    using Switchboard.Core.Tcp;
    using SyslogLogging;

    /// <summary>
    /// Creates a <see cref="McpTcpSessionHandler"/> for every connection on the MCP over TCP listener (W13) and holds what
    /// they share: the data plane services, the MCP classifier and reply rewriter of the HTTP surface (W10), and the open
    /// sessions, which it rechecks when an authorization version moves (W5.8, W13.2). Register it under
    /// <see cref="DataPlaneIds.McpTcpHandler"/>. Thread-safe.
    /// </summary>
    public sealed class McpTcpSessionHandlerFactory : ITcpSessionHandlerFactory, IDisposable
    {
        /// <summary>
        /// Shared data plane services: authentication, authorization, the container namespace, and the node client.
        /// </summary>
        public RestSurface Surface { get; }

        /// <summary>
        /// The per-message classifier shared with MCP over HTTP.
        /// </summary>
        public McpMessageClassifier Classifier { get; }

        /// <summary>
        /// The reply rewriter shared with MCP over HTTP.
        /// </summary>
        public McpResponseRewriter Replies { get; }

        /// <summary>
        /// Options.
        /// </summary>
        public McpTcpSessionOptions Options { get; }

        /// <summary>
        /// Logging, or null.
        /// </summary>
        public LoggingModule? Logging { get; }

        /// <summary>
        /// Open sessions that have authenticated.
        /// </summary>
        public int OpenSessions
        {
            get
            {
                return _Sessions.Count;
            }
        }

        private readonly AuthzVersionMonitor? _Monitor;
        private readonly ConcurrentDictionary<McpTcpSessionHandler, byte> _Sessions = new ConcurrentDictionary<McpTcpSessionHandler, byte>();
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">Shared data plane services.</param>
        /// <param name="options">Options; null for defaults.</param>
        /// <param name="monitor">Authorization version monitor whose changes recheck open sessions, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="surface"/> is null.</exception>
        public McpTcpSessionHandlerFactory(RestSurface surface, McpTcpSessionOptions? options, AuthzVersionMonitor? monitor, LoggingModule? logging)
        {
            Surface = surface ?? throw new ArgumentNullException(nameof(surface));
            Options = options ?? new McpTcpSessionOptions();
            Logging = logging;
            Classifier = new McpMessageClassifier(surface, "Name the tenant with tenantGuid in warden/authenticate.");
            Replies = new McpResponseRewriter(surface.Rewriter);
            _Monitor = monitor;
            if (_Monitor != null) _Monitor.Changed += OnAuthorizationChanged;
        }

        /// <inheritdoc />
        public ITcpSessionHandler Create(TcpSessionContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return new McpTcpSessionHandler(this, context);
        }

        /// <summary>
        /// Recheck every open session of a scope now, as an authorization version change does: sessions whose
        /// credentials no longer authenticate are closed after a JSON-RPC error.
        /// </summary>
        /// <param name="scope">A tenant ID, or <see cref="AuthzScopes.Global"/> for every session.</param>
        public void Recheck(string scope)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            bool all = String.Equals(scope, AuthzScopes.Global, StringComparison.Ordinal);
            foreach (KeyValuePair<McpTcpSessionHandler, byte> entry in _Sessions)
            {
                McpTcpSessionHandler session = entry.Key;
                if (all || String.Equals(session.TenantId, scope, StringComparison.Ordinal)) session.AuthorizationChanged();
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            if (_Monitor != null) _Monitor.Changed -= OnAuthorizationChanged;
        }

        internal void Track(McpTcpSessionHandler session)
        {
            _Sessions.TryAdd(session, 0);
            _Monitor?.Watch(session.TenantId);
        }

        internal void Untrack(McpTcpSessionHandler session)
        {
            _Sessions.TryRemove(session, out _);
        }

        private void OnAuthorizationChanged(object? sender, AuthzVersionChangedEventArgs e)
        {
            try
            {
                Recheck(e.Scope);
            }
            catch (Exception ex)
            {
                Logging?.Warn("[McpTcpSessionHandlerFactory] recheck failed: " + ex.Message);
            }
        }
    }
}
