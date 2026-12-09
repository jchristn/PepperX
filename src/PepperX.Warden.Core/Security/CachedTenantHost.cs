namespace PepperX.Warden.Core.Security
{
    using System;

    /// <summary>
    /// A cached host-to-tenant lookup, including a miss.
    /// </summary>
    public class CachedTenantHost
    {
        /// <summary>
        /// Tenant, or null when no tenant owns the host.
        /// </summary>
        public string? TenantId { get; }

        /// <summary>
        /// When the entry expires (UTC).
        /// </summary>
        public DateTime ExpiresUtc { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="tenantId">Tenant, or null.</param>
        /// <param name="expiresUtc">Expiry.</param>
        public CachedTenantHost(string? tenantId, DateTime expiresUtc)
        {
            TenantId = tenantId;
            ExpiresUtc = expiresUtc;
        }
    }
}
