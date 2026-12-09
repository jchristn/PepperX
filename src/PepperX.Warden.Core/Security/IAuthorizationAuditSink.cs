namespace PepperX.Warden.Core.Security
{
    /// <summary>
    /// Receives the authorization events that must be accounted (W5.5, W5.9): every denial (a persisted
    /// <c>AuthorizationDenied</c> audit record) and every bypass (an <c>AuthorizationBypass</c> audit record on
    /// control-plane routes, a counter on data-plane routes). W6 implements it over the audit store. Calls are made on
    /// the request path and must not block; implementations queue and return. Exceptions are swallowed by the caller.
    /// </summary>
    public interface IAuthorizationAuditSink
    {
        /// <summary>
        /// A request was permitted through a bypass rule.
        /// </summary>
        /// <param name="context">The request, with its authorization context filled. Never null.</param>
        /// <param name="scope">The operation. Never null.</param>
        /// <param name="decision">The decision. Never null.</param>
        void Bypassed(RequestContext context, OperationScope scope, AuthorizationDecision decision);

        /// <summary>
        /// A request was denied.
        /// </summary>
        /// <param name="context">The request, with its authorization context filled. Never null.</param>
        /// <param name="scope">The operation. Never null.</param>
        /// <param name="decision">The decision. Never null.</param>
        void Denied(RequestContext context, OperationScope scope, AuthorizationDecision decision);
    }
}
