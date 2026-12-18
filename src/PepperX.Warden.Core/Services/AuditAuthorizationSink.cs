namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Sends authorization denials and bypasses (W5) to the audit store (W6.2) and the denial metric. They are
    /// queued, so the caller is delayed only when its tenant has too many that are not stored yet.
    /// </summary>
    public sealed class AuditAuthorizationSink : IAuthorizationAuditSink
    {
        private readonly AuditService _Audit;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="audit">Audit service.</param>
        public AuditAuthorizationSink(AuditService audit)
        {
            _Audit = audit ?? throw new ArgumentNullException(nameof(audit));
        }

        /// <inheritdoc />
        public void Bypassed(RequestContext context, OperationScope scope, AuthorizationDecision decision)
        {
            _Audit.PostBypass(context);
        }

        /// <inheritdoc />
        public void Denied(RequestContext context, OperationScope scope, AuthorizationDecision decision)
        {
            WardenTelemetry.RecordDenial(context.Authorization.Result.ToString(), scope.ResourceType + ":" + scope.OperationType, scope.ResourceType.ToString());
            _Audit.PostDenial(context, decision.Reason, context.IsAuthenticated ? 403 : 401);
        }

        /// <inheritdoc />
        public void NotFound(RequestContext context, OperationScope? scope, string reason, int statusCode = 404)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (!context.IsAuthenticated) return;
            if (scope != null)
            {
                if (String.IsNullOrEmpty(context.RequestType)) context.RequestType = scope.RequestType;
                context.Authorization.ResourceType = scope.ResourceType;
                context.Authorization.OperationType = scope.OperationType;
            }

            context.Authorization.Result = AuthorizationResultEnum.NotFound;
            _Audit.PostDenial(context, reason, statusCode);
        }

        /// <inheritdoc />
        public int? Throttled(RequestContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return _Audit.IsThrottling ? _Audit.Throttled(context) : null;
        }

        /// <inheritdoc />
        public ValueTask WaitAsync(RequestContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            return _Audit.WaitAsync(context, token);
        }
    }
}
