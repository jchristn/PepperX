namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using SyslogLogging;

    /// <summary>
    /// Binds MCP over HTTP sessions to the principal that opened them (W10.1), in the shared <c>mcpsessions</c> table, so
    /// every Warden replica refuses a session ID presented by anyone else. A binding is made when a node answers
    /// <c>initialize</c> with a session ID, extended while the session is used, and removed when the session ends. When a
    /// binding ends, lapses, or cannot be made, the embedded Switchboard's learned route for the session is forgotten
    /// too (<see cref="ForgetRoute"/>, Switchboard 7.2 SB-3), on every replica that shares the store. Thread-safe.
    /// </summary>
    public sealed class McpSessionBinder
    {
        /// <summary>
        /// The tenant recorded for a system administrator without a tenant.
        /// </summary>
        public const string SystemTenant = "*";

        /// <summary>
        /// Longest session ID that can be bound (the column width).
        /// </summary>
        public const int MaxSessionIdLength = 128;

        /// <summary>
        /// Lifetime of a binding without use.
        /// </summary>
        public TimeSpan Ttl { get; }

        /// <summary>
        /// Forgets the learned route (session ID to node) of a session whose binding ended, or null. Set by the server to
        /// the embedded Switchboard's <c>LearnedAffinity.ForgetAsync</c> for the MCP endpoint. Failures are logged and
        /// never fail the caller: an unforgotten route only expires on its own.
        /// </summary>
        public Func<string, CancellationToken, Task>? ForgetRoute { get; set; } = null;

        private const string _Header = "[McpSessionBinder] ";
        private readonly DatabaseDriverBase _Database;
        private readonly LoggingModule? _Logging;
        private readonly Func<DateTime> _Clock;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Warden's database.</param>
        /// <param name="ttl">Lifetime of a binding without use; at least one minute.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="clock">UTC clock for tests, or null for <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="ttl"/> is under one minute.</exception>
        public McpSessionBinder(DatabaseDriverBase database, TimeSpan ttl, LoggingModule? logging = null, Func<DateTime>? clock = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            if (ttl < TimeSpan.FromMinutes(1)) throw new ArgumentOutOfRangeException(nameof(ttl), "The binding lifetime must be at least one minute.");
            Ttl = ttl;
            _Logging = logging;
            _Clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <summary>
        /// The principal ID a request binds sessions to: the credential, user, or administrator behind it.
        /// </summary>
        /// <param name="context">The authenticated request.</param>
        /// <returns>The ID, or null when unauthenticated.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public static string? PrincipalKey(RequestContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            AuthenticationContext auth = context.Authentication;
            if (auth.PrincipalType == null) return null;
            switch (auth.PrincipalType.Value)
            {
                case PrincipalTypeEnum.Credential:
                    return auth.Credential?.Id ?? auth.PrincipalId;
                case PrincipalTypeEnum.Administrator:
                    return auth.Administrator?.Id ?? auth.PrincipalId;
                default:
                    return auth.User?.Id ?? auth.PrincipalId;
            }
        }

        /// <summary>
        /// Check a presented session ID against its binding; a valid binding with less than half its lifetime left is
        /// extended.
        /// </summary>
        /// <param name="context">The authenticated request.</param>
        /// <param name="mcpSessionId">The presented session ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public async Task<McpSessionCheckEnum> CheckAsync(RequestContext context, string mcpSessionId, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (String.IsNullOrEmpty(mcpSessionId) || mcpSessionId.Length > MaxSessionIdLength) return McpSessionCheckEnum.Unknown;
            McpSession? session = await _Database.McpSessions.ReadAsync(mcpSessionId, token).ConfigureAwait(false);
            if (session == null) return McpSessionCheckEnum.Unknown;
            string tenant = String.IsNullOrEmpty(context.TenantId) ? SystemTenant : context.TenantId;
            string? principal = PrincipalKey(context);
            bool owner = String.Equals(session.TenantId, tenant, StringComparison.Ordinal)
                && session.PrincipalType == context.Authentication.PrincipalType
                && String.Equals(session.PrincipalId, principal, StringComparison.Ordinal);
            if (!owner) return McpSessionCheckEnum.Foreign;
            DateTime now = _Clock();
            if (session.ExpiresUtc <= now)
            {
                await _Database.McpSessions.DeleteAsync(mcpSessionId, token).ConfigureAwait(false);
                await ForgetAsync(mcpSessionId, token).ConfigureAwait(false);
                return McpSessionCheckEnum.Expired;
            }

            if (session.ExpiresUtc - now < TimeSpan.FromTicks(Ttl.Ticks / 2))
            {
                await _Database.McpSessions.RenewAsync(mcpSessionId, now + Ttl, token).ConfigureAwait(false);
            }

            return McpSessionCheckEnum.Valid;
        }

        /// <summary>
        /// Bind a session the node issued to the principal of the request that opened it. A session ID already bound to
        /// another principal is left alone and logged.
        /// </summary>
        /// <param name="mcpSessionId">The issued session ID.</param>
        /// <param name="tenantId">Tenant, or null for a system administrator without one.</param>
        /// <param name="principalType">Principal type.</param>
        /// <param name="principalId">Principal ID.</param>
        /// <param name="authSessionId">Warden authentication session, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the session is bound to this principal.</returns>
        public async Task<bool> BindAsync(string mcpSessionId, string? tenantId, PrincipalTypeEnum principalType, string principalId, string? authSessionId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(mcpSessionId) || String.IsNullOrEmpty(principalId)) return false;
            if (mcpSessionId.Length > MaxSessionIdLength)
            {
                _Logging?.Warn(_Header + "the node issued a session ID longer than " + MaxSessionIdLength + " characters; it cannot be bound and will be refused");
                await ForgetAsync(mcpSessionId, token).ConfigureAwait(false);
                return false;
            }

            McpSession session = new McpSession();
            session.McpSessionId = mcpSessionId;
            session.TenantId = String.IsNullOrEmpty(tenantId) ? SystemTenant : tenantId;
            session.PrincipalType = principalType;
            session.PrincipalId = principalId;
            session.SessionId = authSessionId;
            session.ExpiresUtc = _Clock() + Ttl;
            McpSession stored = await _Database.McpSessions.CreateAsync(session, token).ConfigureAwait(false);
            bool mine = String.Equals(stored.Id, session.Id, StringComparison.Ordinal)
                || (String.Equals(stored.PrincipalId, principalId, StringComparison.Ordinal) && stored.PrincipalType == principalType && String.Equals(stored.TenantId, session.TenantId, StringComparison.Ordinal));
            if (!mine)
            {
                // The session is withheld from this caller, so the route Switchboard learned from this answer must not
                // point the other principal's session elsewhere: forget it (the owner's next request learns it again).
                _Logging?.Warn(_Header + "a session ID the node issued is already bound to another principal; the binding is kept");
                await ForgetAsync(mcpSessionId, token).ConfigureAwait(false);
            }

            return mine;
        }

        /// <summary>
        /// Remove a binding when its session ends.
        /// </summary>
        /// <param name="mcpSessionId">Session ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task EndAsync(string mcpSessionId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(mcpSessionId) || mcpSessionId.Length > MaxSessionIdLength) return;
            await _Database.McpSessions.DeleteAsync(mcpSessionId, token).ConfigureAwait(false);
            await ForgetAsync(mcpSessionId, token).ConfigureAwait(false);
        }

        private async Task ForgetAsync(string mcpSessionId, CancellationToken token)
        {
            Func<string, CancellationToken, Task>? forget = ForgetRoute;
            if (forget == null) return;
            try
            {
                await forget(mcpSessionId, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                _Logging?.Debug(_Header + "the learned route of an ended session was not forgotten (it expires on its own): " + e.GetType().Name);
            }
        }

        /// <summary>
        /// Remove lapsed bindings. Called periodically by the server.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task PruneAsync(CancellationToken token)
        {
            await _Database.McpSessions.PruneAsync(_Clock(), token).ConfigureAwait(false);
        }
    }
}
