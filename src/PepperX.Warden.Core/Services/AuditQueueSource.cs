namespace PepperX.Warden.Core.Services
{
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Which share of the audit queue an event uses, and which caller in it. Nothing that a request only names counts: a
    /// share is chosen by a credential that was verified, or by stored data.
    /// </summary>
    internal readonly struct AuditQueueSource
    {
        /// <summary>
        /// Administrators, administrator API keys, and Warden itself.
        /// </summary>
        internal const string Administrators = "administrators";

        /// <summary>
        /// Requests without a valid credential that name no existing key or user.
        /// </summary>
        internal const string Anonymous = "anonymous";

        private const string _Tenant = "tenant:";
        private const string _Refused = "refused:";

        internal string Share { get; }

        internal string Caller { get; }

        private AuditQueueSource(string share, string caller)
        {
            Share = share;
            Caller = caller;
        }

        /// <summary>
        /// The share of a tenant's own principals.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <returns>Name of the share.</returns>
        internal static string OfTenant(string tenantId)
        {
            return _Tenant + tenantId;
        }

        /// <summary>
        /// The share of refused attempts on a tenant's keys, users, and sessions. Apart from the tenant's own, because anyone
        /// can cause them.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <returns>Name of the share.</returns>
        internal static string OfRefused(string? tenantId)
        {
            return _Refused + tenantId;
        }

        internal static AuditQueueSource Of(AuditRecord record)
        {
            // The principal is known after its credential was verified. A replayed signature is verified and still refused.
            AuthenticationResultEnum? result = record.AuthenticationResult;
            if (result == AuthenticationResultEnum.Success || result == AuthenticationResultEnum.Conflict || result == AuthenticationResultEnum.NotFound)
            {
                if (record.PrincipalType == PrincipalTypeEnum.Administrator) return new AuditQueueSource(Administrators, record.PrincipalId ?? "(API key)");
                if (record.PrincipalId != null && record.TenantId != null) return new AuditQueueSource(OfTenant(record.TenantId), record.PrincipalId);
            }

            if (result == null && record.SourceIp == null && record.RequestId == null)
            {
                return new AuditQueueSource(record.TenantId == null ? Administrators : OfTenant(record.TenantId), "(system)");
            }

            if (record.TenantId != null) return new AuditQueueSource(OfRefused(record.TenantId), record.CredentialId ?? record.UserId ?? "(other)");
            if (record.ResourceType == AuditRecordFactory.AdministratorResource && record.ResourceId != null) return new AuditQueueSource(OfRefused(null), record.ResourceId);
            return new AuditQueueSource(Anonymous, AddressGroup.Of(record.SourceIp) ?? "(unknown)");
        }
    }
}
