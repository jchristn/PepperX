namespace PepperX.Warden.Core.Services
{
    using System;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Builds <see cref="AuditRecord"/> values from a <see cref="RequestContext"/> (W6.2), so every emitting call site
    /// records the request, correlation, and trace IDs and the resolved principal, tenant, and authorization facts the
    /// same way. Never copies secrets: only IDs, names of schemes and results, and the caller's reason text.
    /// Thread-safe.
    /// </summary>
    public static class AuditRecordFactory
    {
        /// <summary>
        /// <see cref="AuditRecord.ResourceType"/> of a failed sign-in as an existing administrator, whose ID is the
        /// <see cref="AuditRecord.ResourceId"/>.
        /// </summary>
        public const string AdministratorResource = "Administrator";

        /// <summary>
        /// Build a record of a request event. The status description names the version IDs of a permanent version
        /// delete (<see cref="RequestContext.VersionIds"/>), and is null otherwise.
        /// </summary>
        /// <param name="eventType">Event type.</param>
        /// <param name="context">Request context.</param>
        /// <returns>The record, not yet stored. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public static AuditRecord FromContext(AuditEventTypeEnum eventType, RequestContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            AuthenticationContext authn = context.Authentication;
            AuthorizationContext authz = context.Authorization;

            AuditRecord record = new AuditRecord();
            record.EventType = eventType;
            record.RequestId = context.RequestId;
            record.CorrelationId = String.IsNullOrEmpty(context.CorrelationId) ? context.RequestId : context.CorrelationId;
            record.TraceId = context.TraceId ?? WardenTelemetry.CurrentTraceId();
            record.Protocol = context.Protocol;
            record.AuthScheme = authn.Scheme;
            record.PrincipalType = authn.PrincipalType;
            record.PrincipalId = PrincipalIdOf(authn);
            record.SessionId = authn.SessionId;
            record.IsDelegated = authn.IsDelegated;

            // Without authentication, the tenant that a request names is only a claim.
            string? proven = authn.Tenant?.Id ?? authn.User?.TenantId ?? authn.Credential?.TenantId ?? authn.Failed?.TenantId;
            record.TenantId = context.IsAuthenticated ? context.TenantId ?? proven : proven;
            string? claimed = context.TenantId ?? authn.ClaimedTenantId;
            if (record.TenantId == null && !context.IsAuthenticated && !String.IsNullOrEmpty(claimed)) record.Details = "claimed tenant: " + claimed;
            record.ResourceId = authz.ResourceId;
            record.UserId = context.UserId ?? authn.Failed?.UserId;
            record.CredentialId = authn.Credential?.Id ?? authn.Failed?.CredentialId;
            record.RequestType = context.RequestType;
            record.HttpMethod = String.IsNullOrEmpty(context.Method) ? null : context.Method;
            record.UrlPath = PathOf(context);
            record.SourceIp = context.SourceIp;
            record.AuthenticationResult = authn.Result == AuthenticationResultEnum.None ? null : authn.Result;
            record.AuthorizationResult = authz.Result == AuthorizationResultEnum.None ? null : authz.Result;
            record.DenialReason = authn.Result != AuthenticationResultEnum.Success && authn.Result != AuthenticationResultEnum.None ? authn.FailureReason : null;
            record.BypassReason = authz.Bypass;
            // The same resourceType:operationType text as a denial's details.requiredPermission.
            record.RequiredPermission = authz.ResourceType != null && authz.OperationType != null
                ? EnumText.Permission(authz.ResourceType.Value, authz.OperationType.Value)
                : EnumText.OfNullable(authz.OperationType);
            record.ResourceType = EnumText.OfNullable(authz.ResourceType);
            if (authn.Failed?.AdministratorId != null)
            {
                record.ResourceType = AdministratorResource;
                record.ResourceId = authn.Failed.AdministratorId;
            }

            record.StatusDescription = VersionDeleteAudit.Describe(context.VersionIds);
            record.CreatedUtc = DateTime.UtcNow;
            record.LastUpdateUtc = record.CreatedUtc;
            return record;
        }

        /// <summary>
        /// Build a record of an event that has no request (a restart, a reconciler finding, a scheduled change).
        /// </summary>
        /// <param name="eventType">Event type.</param>
        /// <param name="tenantId">Tenant the event concerns, or null for a platform event.</param>
        /// <param name="description">Short description (up to 256 characters are kept), or null.</param>
        /// <returns>The record, not yet stored. Never null.</returns>
        public static AuditRecord System(AuditEventTypeEnum eventType, string? tenantId, string? description)
        {
            AuditRecord record = new AuditRecord();
            record.EventType = eventType;
            record.TenantId = tenantId;
            record.StatusDescription = description;
            record.TraceId = WardenTelemetry.CurrentTraceId();
            record.CreatedUtc = DateTime.UtcNow;
            record.LastUpdateUtc = record.CreatedUtc;
            return record;
        }

        internal static string? PrincipalIdOf(AuthenticationContext authn)
        {
            if (authn.PrincipalId != null) return authn.PrincipalId;
            if (authn.PrincipalType == PrincipalTypeEnum.Administrator) return authn.Administrator?.Id;
            if (authn.PrincipalType == PrincipalTypeEnum.Credential) return authn.Credential?.Id;
            if (authn.PrincipalType == PrincipalTypeEnum.User) return authn.User?.Id;
            return null;
        }

        private static string? PathOf(RequestContext context)
        {
            if (!String.IsNullOrEmpty(context.Url.Path)) return context.Url.Path;
            if (String.IsNullOrEmpty(context.RawUrl)) return null;
            int query = context.RawUrl.IndexOf('?');
            return query >= 0 ? context.RawUrl.Substring(0, query) : context.RawUrl;
        }
    }
}
