namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Switchboard.Core.Tcp;
    using SyslogLogging;

    /// <summary>
    /// Creates a <see cref="RespSessionHandler"/> for every connection on the RESP listener (W12.1) and holds what they
    /// share: authentication, authorization, the container resolver, audit, and the open sessions, which it rechecks
    /// when an authorization version moves (W5.8, W12.7). Register it under <see cref="DataPlaneIds.RespHandler"/>.
    /// Thread-safe.
    /// </summary>
    public sealed class RespSessionHandlerFactory : ITcpSessionHandlerFactory, IDisposable
    {
        /// <summary>
        /// Authentication.
        /// </summary>
        public AuthenticationService Authentication { get; }

        /// <summary>
        /// Authorization.
        /// </summary>
        public AuthorizationEvaluator Authorization { get; }

        /// <summary>
        /// Container resolver.
        /// </summary>
        public IRespContainerResolver Resolver { get; }

        /// <summary>
        /// Options.
        /// </summary>
        public RespSessionOptions Options { get; }

        /// <summary>
        /// Audit service for Warden's own denials (the evaluator audits its own), or null.
        /// </summary>
        public AuditService? Audit { get; }

        /// <summary>
        /// Logging, or null.
        /// </summary>
        public LoggingModule? Logging { get; }

        /// <summary>
        /// Open sessions.
        /// </summary>
        public int OpenSessions
        {
            get
            {
                return _Sessions.Count;
            }
        }

        /// <summary>
        /// The rules for commands inside scripts, per principal.
        /// </summary>
        public RespScriptPolicyCache ScriptPolicies { get; }

        private readonly AuthzVersionMonitor? _Monitor;
        private readonly ConcurrentDictionary<RespSessionHandler, byte> _Sessions = new ConcurrentDictionary<RespSessionHandler, byte>();
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="authentication">Authentication.</param>
        /// <param name="authorization">Authorization.</param>
        /// <param name="resolver">Container resolver; null uses <see cref="UnavailableRespContainerResolver"/>.</param>
        /// <param name="options">Options; null for defaults.</param>
        /// <param name="audit">Audit service, or null.</param>
        /// <param name="monitor">Authorization version monitor whose changes recheck open sessions, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="authentication"/> or <paramref name="authorization"/> is null.</exception>
        public RespSessionHandlerFactory(
            AuthenticationService authentication,
            AuthorizationEvaluator authorization,
            IRespContainerResolver? resolver,
            RespSessionOptions? options,
            AuditService? audit,
            AuthzVersionMonitor? monitor,
            LoggingModule? logging)
        {
            Authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            Authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
            Resolver = resolver ?? new UnavailableRespContainerResolver();
            Options = options ?? new RespSessionOptions();
            Audit = audit;
            Logging = logging;
            ScriptPolicies = new RespScriptPolicyCache(new RespScriptPolicyBuilder(Authorization, Resolver));
            _Monitor = monitor;
            if (_Monitor != null) _Monitor.Changed += OnAuthorizationChanged;
        }

        /// <inheritdoc />
        public ITcpSessionHandler Create(TcpSessionContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return new RespSessionHandler(this, context);
        }

        /// <summary>
        /// Recheck every open session of a scope now, as an authorization version change does: sessions whose
        /// credentials no longer authenticate are closed after an error reply, and the rest drop their cached permits.
        /// </summary>
        /// <param name="scope">A tenant ID, or <see cref="AuthzScopes.Global"/> for every session.</param>
        public void Recheck(string scope)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            ScriptPolicies.Invalidate(scope);
            bool all = String.Equals(scope, AuthzScopes.Global, StringComparison.Ordinal);
            foreach (KeyValuePair<RespSessionHandler, byte> entry in _Sessions)
            {
                RespSessionHandler session = entry.Key;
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

        internal void Track(RespSessionHandler session)
        {
            _Sessions.TryAdd(session, 0);
            _Monitor?.Watch(session.TenantId);
        }

        internal void Untrack(RespSessionHandler session)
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
                Logging?.Warn("[RespSessionHandlerFactory] recheck failed: " + ex.Message);
            }
        }
    }
}
