namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Kerberos realms of tenants and their principal mappings (<c>kerberosrealms</c>, <c>kerberosprincipalmaps</c>,
    /// archive/FILE_PROTOCOLS_PLAN.md FP9.2a). Every write publishes the tenant's authorization version. Implementations are
    /// thread-safe.
    /// </summary>
    public interface IKerberosRealmMethods
    {
        /// <summary>
        /// Store a realm.
        /// </summary>
        /// <param name="obj">Realm.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored realm.</returns>
        Task<KerberosRealm> CreateAsync(KerberosRealm obj, CancellationToken token = default);

        /// <summary>
        /// Read one realm of a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Realm record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The realm, or null.</returns>
        Task<KerberosRealm?> ReadAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Find a realm by name, in any tenant.
        /// </summary>
        /// <param name="realm">Realm name, upper case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The realm, or null.</returns>
        Task<KerberosRealm?> ReadByRealmAsync(string realm, CancellationToken token = default);

        /// <summary>
        /// Every active realm that has a keytab, for the Kerberos acceptor. Bounded by the number of tenants.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Realms.</returns>
        Task<List<KerberosRealm>> ReadAcceptingAsync(CancellationToken token = default);

        /// <summary>
        /// Replace a realm's fields (keytab included).
        /// </summary>
        /// <param name="obj">Realm.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The realm, or null when it does not exist.</returns>
        Task<KerberosRealm?> UpdateAsync(KerberosRealm obj, CancellationToken token = default);

        /// <summary>
        /// Delete a realm and its principal mappings.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Realm record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it existed.</returns>
        Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// List a tenant's realms, one page.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        Task<EnumerationResult<KerberosRealm>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Store a principal mapping.
        /// </summary>
        /// <param name="obj">Mapping.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored mapping.</returns>
        Task<KerberosPrincipalMap> CreateMapAsync(KerberosPrincipalMap obj, CancellationToken token = default);

        /// <summary>
        /// Read one mapping of a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Mapping.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mapping, or null.</returns>
        Task<KerberosPrincipalMap?> ReadMapAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// The mapping of a principal in a realm.
        /// </summary>
        /// <param name="realmId">Realm record.</param>
        /// <param name="principal">Principal name without the realm.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mapping, or null.</returns>
        Task<KerberosPrincipalMap?> ReadMapByPrincipalAsync(string realmId, string principal, CancellationToken token = default);

        /// <summary>
        /// Delete a mapping.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Mapping.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it existed.</returns>
        Task<bool> DeleteMapAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// List a realm's mappings, one page.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="realmId">Realm record.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page.</returns>
        Task<EnumerationResult<KerberosPrincipalMap>> EnumerateMapsAsync(string tenantId, string realmId, EnumerationQuery query, CancellationToken token = default);
    }
}
