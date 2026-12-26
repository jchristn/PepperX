namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using SyslogLogging;

    /// <summary>
    /// Authorizes requests (W5.4, W5.5, W5.9; <c>AUTHENTICATION.md</c>, Multi-Tenant Authorization Model and
    /// Authorization Bypass Rules). Order: the gate (anonymous operations pass, unauthenticated callers and unmapped
    /// operations are denied), then the bypasses (administrator, <c>IsAdmin</c>, then <c>IsTenantAdmin</c> in the
    /// user's own tenant), then the tenant check (the principal's tenant must be the request's), then
    /// authenticated-only operations, self access, and finally RBAC over the principal's effective permissions with
    /// explicit deny winning. System-only operations are never permitted by tenant RBAC. Every bypass and denial goes
    /// to the <see cref="IAuthorizationAuditSink"/>. Thread-safe.
    /// </summary>
    public class AuthorizationEvaluator
    {
        /// <summary>
        /// Bypass name for an administrator principal (or administrator API key).
        /// </summary>
        public const string BypassAdministrator = "Administrator";

        /// <summary>
        /// Bypass name for a user with <c>IsAdmin</c>.
        /// </summary>
        public const string BypassIsAdmin = "IsAdmin";

        /// <summary>
        /// Bypass name for a user with <c>IsTenantAdmin</c> in its own tenant.
        /// </summary>
        public const string BypassIsTenantAdmin = "IsTenantAdmin";

        /// <summary>
        /// The resolver. Never null.
        /// </summary>
        public EffectivePermissionResolver Resolver { get; }

        /// <summary>
        /// The audit sink, or null. Set once at startup (W6 wires the audit store).
        /// </summary>
        public IAuthorizationAuditSink? AuditSink { get; set; }

        /// <summary>
        /// Checks made.
        /// </summary>
        public long Checks
        {
            get
            {
                return Interlocked.Read(ref _Checks);
            }
        }

        /// <summary>
        /// Checks denied.
        /// </summary>
        public long Denials
        {
            get
            {
                return Interlocked.Read(ref _Denials);
            }
        }

        /// <summary>
        /// Checks permitted through a bypass (the data-plane bypass counter, W5.5).
        /// </summary>
        public long Bypasses
        {
            get
            {
                return Interlocked.Read(ref _Bypasses);
            }
        }

        private const string _Header = "[AuthorizationEvaluator] ";
        private readonly LoggingModule? _Logging;
        private long _Checks = 0;
        private long _Denials = 0;
        private long _Bypasses = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="resolver">Resolver.</param>
        /// <param name="auditSink">Audit sink, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="resolver"/> is null.</exception>
        public AuthorizationEvaluator(EffectivePermissionResolver resolver, IAuthorizationAuditSink? auditSink = null, LoggingModule? logging = null)
        {
            Resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
            AuditSink = auditSink;
            _Logging = logging;
        }

        /// <summary>
        /// Authorize a classified request and fill <see cref="RequestContext.Authorization"/> and
        /// <see cref="RequestContext.RequestType"/>.
        /// </summary>
        /// <param name="context">The request, authenticated (W4) and with its tenant resolved.</param>
        /// <param name="scope">The operation, from <see cref="OperationScopeMap"/>.</param>
        /// <param name="resourceId">Target resource ID (a frontend container ID for container resources; the target
        /// user or credential ID for self-access routes), or null for tenant-level operations.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="refusal">Why the target refuses the operation whoever asks, or null. A caller its permissions allow is
        /// then denied for this reason.</param>
        /// <returns>The decision. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="scope"/> is null.</exception>
        public async Task<AuthorizationDecision> AuthorizeAsync(RequestContext context, OperationScope scope, string? resourceId, CancellationToken token = default, string? refusal = null)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(scope);
            Interlocked.Increment(ref _Checks);
            context.RequestType = scope.RequestType;
            context.Authorization.ResourceType = scope.ResourceType;
            context.Authorization.OperationType = scope.OperationType;
            context.Authorization.ResourceId = resourceId;

            // A caller refused too often is refused without an evaluation, and its request is only counted.
            IAuthorizationAuditSink? sink = AuditSink;
            int? retry = sink != null && !(scope.Gate == OperationGateEnum.Anonymous && scope.IsMapped) ? sink.Throttled(context) : null;
            if (retry != null)
            {
                AuthorizationDecision throttled = AuthorizationDecision.Throttle(retry.Value);
                context.Authorization.Result = throttled.Result;
                Interlocked.Increment(ref _Denials);
                return throttled;
            }

            AuthorizationDecision decision = await DecideAsync(context, scope, resourceId, token).ConfigureAwait(false);
            if (refusal != null && decision.IsPermitted) decision = AuthorizationDecision.Deny(AuthorizationResultEnum.DeniedExplicit, refusal);
            context.Authorization.Result = decision.Result;
            context.Authorization.Bypass = decision.Bypass;
            context.Authorization.MatchedPermissions = new List<string>(decision.MatchedPermissions);

            if (!decision.IsPermitted)
            {
                Interlocked.Increment(ref _Denials);
                Notify(context, scope, decision, false);
            }
            else if (decision.Bypass != null)
            {
                Interlocked.Increment(ref _Bypasses);
                Notify(context, scope, decision, true);
            }

            // Permitted operations too, because some of them are audited when they are done.
            if (AuditSink != null) await AuditSink.WaitAsync(context, token).ConfigureAwait(false);
            return decision;
        }

        /// <summary>
        /// RBAC alone for the tuple <c>(TenantGUID, PrincipalType, PrincipalGUID, ResourceType, OperationType,
        /// ResourceGUID?)</c>: no gate and no bypass. For effective permission inspection and the dashboard's
        /// "can this user do X" checks.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="principalType">User or credential.</param>
        /// <param name="principalId">Principal ID.</param>
        /// <param name="resourceType">Resource type.</param>
        /// <param name="operation">Operation.</param>
        /// <param name="resourceId">Resource ID, or null.</param>
        /// <param name="adminClass">Admin-class (no fallback).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        /// <exception cref="ArgumentException">An ID is null or empty, or the principal is an administrator.</exception>
        public async Task<AuthorizationDecision> EvaluateAsync(string tenantId, PrincipalTypeEnum principalType, string principalId, ResourceTypeEnum resourceType, OperationTypeEnum operation, string? resourceId, bool adminClass, CancellationToken token = default)
        {
            EffectivePermissionSet set = await Resolver.ResolveAsync(tenantId, principalType, principalId, token).ConfigureAwait(false);
            return PermissionEvaluator.Evaluate(set, resourceType, operation, resourceId, adminClass);
        }

        private async Task<AuthorizationDecision> DecideAsync(RequestContext context, OperationScope scope, string? resourceId, CancellationToken token)
        {
            if (scope.Gate == OperationGateEnum.Anonymous && scope.IsMapped) return AuthorizationDecision.Permit("anonymous operation");
            if (!context.IsAuthenticated) return AuthorizationDecision.Deny(AuthorizationResultEnum.DeniedImplicit, "not authenticated");
            if (!scope.IsMapped) return AuthorizationDecision.Deny(AuthorizationResultEnum.DeniedImplicit, "the operation is not mapped");

            AuthenticationContext auth = context.Authentication;
            if (auth.PrincipalType == null) return AuthorizationDecision.Deny(AuthorizationResultEnum.DeniedImplicit, "no principal");
            if (auth.PrincipalType == PrincipalTypeEnum.Administrator) return AuthorizationDecision.ByBypass(BypassAdministrator);
            if (context.IsAdmin) return AuthorizationDecision.ByBypass(BypassIsAdmin);
            if (scope.Gate == OperationGateEnum.SystemOnly) return AuthorizationDecision.Deny(AuthorizationResultEnum.DeniedImplicit, "system administrators only");

            string? principalTenant = auth.PrincipalType == PrincipalTypeEnum.Credential ? auth.Credential?.TenantId : auth.User?.TenantId;
            string? principalId = auth.PrincipalType == PrincipalTypeEnum.Credential ? (auth.Credential?.Id ?? auth.PrincipalId) : (auth.User?.Id ?? auth.PrincipalId);
            if (String.IsNullOrEmpty(context.TenantId)) return AuthorizationDecision.Deny(AuthorizationResultEnum.DeniedImplicit, "no tenant");
            if (String.IsNullOrEmpty(principalTenant) || String.IsNullOrEmpty(principalId)) return AuthorizationDecision.Deny(AuthorizationResultEnum.DeniedImplicit, "no principal");
            if (!String.Equals(principalTenant, context.TenantId, StringComparison.Ordinal)) return AuthorizationDecision.Deny(AuthorizationResultEnum.Conflict, "the principal belongs to another tenant");

            if (context.IsTenantAdmin) return AuthorizationDecision.ByBypass(BypassIsTenantAdmin);
            if (scope.Gate == OperationGateEnum.Authenticated) return AuthorizationDecision.Permit("authenticated operation");
            if (scope.AllowSelf && resourceId != null && String.Equals(resourceId, principalId, StringComparison.Ordinal)) return AuthorizationDecision.Permit("self");

            EffectivePermissionSet set = await Resolver.ResolveAsync(context.TenantId, auth.PrincipalType.Value, principalId, token).ConfigureAwait(false);
            return PermissionEvaluator.Evaluate(set, scope.ResourceType, scope.OperationType, resourceId, scope.IsAdminClass, scope.IsCollection);
        }

        private void Notify(RequestContext context, OperationScope scope, AuthorizationDecision decision, bool bypass)
        {
            IAuthorizationAuditSink? sink = AuditSink;
            if (sink == null) return;
            try
            {
                if (bypass) sink.Bypassed(context, scope, decision);
                else sink.Denied(context, scope, decision);
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + "audit sink failed: " + ex.Message);
            }
        }
    }
}
