namespace PepperX.Warden.Server.DataPlane.Websockets
{
    using System;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// What the WebSocket upgrade decision (W11.1) hands to the connection's interceptor through Switchboard's
    /// <c>State</c>, and to request history when the connection ends: the authenticated request context, the
    /// authentication request to recheck it with, and whether the connection runs unrewritten (a system administrator
    /// naming no tenant). The counters count the connection's messages and denials. Thread-safe after construction.
    /// </summary>
    public sealed class WebsocketConnectionState : RequestHistoryState
    {
        /// <summary>
        /// The upgrade's request context, authenticated, with its tenant. Never null.
        /// </summary>
        public RequestContext Context { get; }

        /// <summary>
        /// The upgrade's authentication request (a query token moved into the <c>Authorization</c> header), used to
        /// recheck the connection's credentials. Never null.
        /// </summary>
        public AuthenticationRequest Authentication { get; }

        /// <summary>
        /// The connection is forwarded without container rewriting: a system administrator that named no tenant, with
        /// <c>Security.RequireTenantHeaderForAdmins</c> off.
        /// </summary>
        public bool IsRaw { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="context">The upgrade's request context, authenticated.</param>
        /// <param name="authentication">The upgrade's authentication request.</param>
        /// <param name="isRaw">See <see cref="IsRaw"/>.</param>
        /// <param name="frontendPath">The upgrade's path, without its query.</param>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="authentication"/> is null.</exception>
        public WebsocketConnectionState(RequestContext context, AuthenticationRequest authentication, bool isRaw, string frontendPath)
        {
            Context = context ?? throw new ArgumentNullException(nameof(context));
            Authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            IsRaw = isRaw;
            FrontendPath = frontendPath;
            TenantId = context.TenantId;
            UserId = context.UserId;
            PrincipalName = PrincipalNameOf(context);
        }
    }
}
