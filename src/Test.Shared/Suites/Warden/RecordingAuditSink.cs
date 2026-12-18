namespace Test.Shared.Suites.Warden
{
    using System.Collections.Concurrent;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// An audit sink that records what it receives.
    /// </summary>
    public sealed class RecordingAuditSink : IAuthorizationAuditSink
    {
        /// <summary>
        /// Bypasses received, as request types.
        /// </summary>
        public ConcurrentQueue<string> Bypasses { get; } = new ConcurrentQueue<string>();

        /// <summary>
        /// Denials received, as request types.
        /// </summary>
        public ConcurrentQueue<string> Denials { get; } = new ConcurrentQueue<string>();

        /// <inheritdoc />
        public void Bypassed(RequestContext context, OperationScope scope, AuthorizationDecision decision)
        {
            Bypasses.Enqueue(scope.RequestType + ":" + decision.Bypass);
        }

        /// <inheritdoc />
        public void Denied(RequestContext context, OperationScope scope, AuthorizationDecision decision)
        {
            Denials.Enqueue(scope.RequestType + ":" + decision.Result);
        }

        /// <inheritdoc />
        public void NotFound(RequestContext context, OperationScope? scope, string reason, int statusCode = 404)
        {
            Denials.Enqueue((scope?.RequestType ?? "Unknown") + ":NotFound");
        }

        /// <inheritdoc />
        public int? Throttled(RequestContext context)
        {
            return null;
        }

        /// <inheritdoc />
        public ValueTask WaitAsync(RequestContext context, CancellationToken token)
        {
            return ValueTask.CompletedTask;
        }
    }
}
