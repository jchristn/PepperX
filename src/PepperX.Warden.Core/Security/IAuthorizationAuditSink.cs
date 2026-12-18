namespace PepperX.Warden.Core.Security
{
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Receives the authorization events that must be accounted (W5.5, W5.9): every denial (a persisted
    /// <c>AuthorizationDenied</c> audit record, including requests answered 404 because the resource is not in the
    /// caller's tenant) and every bypass (an <c>AuthorizationBypass</c> audit record on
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

        /// <summary>
        /// An authenticated request named something that does not exist in its tenant (a container, backup, or other
        /// resource): Warden answers 404, which is also what another tenant's resource looks like
        /// (<c>AUTHENTICATION.md</c>), so the attempt is accounted as a denial with the <c>NotFound</c> result.
        /// Requests that are not authenticated are ignored.
        /// </summary>
        /// <param name="context">The request. Never null.</param>
        /// <param name="scope">The operation, or null when unknown.</param>
        /// <param name="reason">What was not found; never a secret.</param>
        /// <param name="statusCode">The status the caller gets: 404, 501 for an S3 operation PepperX does not
        /// implement, or the status of a refused S3 request header (400, 403, or 501; S15).</param>
        void NotFound(RequestContext context, OperationScope? scope, string reason, int statusCode = 404);

        /// <summary>
        /// Called before every decision: whether the caller is throttled after too many refusals, so the request is
        /// refused without being evaluated. A throttled request is counted in the caller's throttle record and must not
        /// be reported as a denial.
        /// </summary>
        /// <param name="context">The request, authenticated. Never null.</param>
        /// <returns>Seconds until the throttle ends, or null when the caller is not throttled.</returns>
        int? Throttled(RequestContext context);

        /// <summary>
        /// Called after every decision, before the caller gets it: wait while its tenant has too many records
        /// that are not stored yet.
        /// </summary>
        /// <param name="context">Request context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        ValueTask WaitAsync(RequestContext context, CancellationToken token);
    }
}
