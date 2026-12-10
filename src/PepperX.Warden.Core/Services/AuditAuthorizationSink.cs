namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Sends authorization denials and bypasses (W5) to the audit store (W6.2) and the denial metric. Audit writes run
    /// in the background: the evaluator's caller is not delayed, and <see cref="AuditService"/> never throws.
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
            _ = Task.Run(() => _Audit.RecordBypassAsync(context));
        }

        /// <inheritdoc />
        public void Denied(RequestContext context, OperationScope scope, AuthorizationDecision decision)
        {
            WardenTelemetry.RecordDenial(context.Authorization.Result.ToString(), scope.ResourceType + ":" + scope.OperationType, scope.ResourceType.ToString());
            _ = Task.Run(() => _Audit.RecordDenialAsync(context, decision.Reason, context.IsAuthenticated ? 403 : 401));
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
            _ = Task.Run(() => _Audit.RecordDenialAsync(context, reason, statusCode));
        }
    }
}
