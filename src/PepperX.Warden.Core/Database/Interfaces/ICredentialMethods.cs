namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Data access for <see cref="Credential"/> (<c>credentials</c>). Every method takes the tenant ID first and never reads or writes another tenant's rows; methods documented as system methods are the only exceptions.
    /// </summary>
    public interface ICredentialMethods
    {
        /// <summary>
        /// Create a record in one transaction that also increments the authorization version.
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record. Never null.</returns>
        Task<Credential> CreateAsync(Credential obj, CancellationToken token = default);

        /// <summary>
        /// Read a record by ID within a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when it does not exist in that tenant.</returns>
        Task<Credential?> ReadAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Update every column except the ID, tenant, and creation time; sets the last update time. The record is matched by ID within its tenant.
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record, or null when it does not exist in that tenant.</returns>
        Task<Credential?> UpdateAsync(Credential obj, CancellationToken token = default);

        /// <summary>
        /// Delete a record and everything beneath it within a tenant, in one transaction.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record existed in that tenant.</returns>
        Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Enumerate one tenant's records.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<Credential>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Read a credential by access key in any tenant. A system method: authentication finds the tenant from the credential.
        /// </summary>
        /// <param name="accessKey">AccessKey.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        Task<Credential?> ReadByAccessKeyAsync(string accessKey, CancellationToken token = default);

        /// <summary>
        /// Enumerate one user's credentials.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="userId">UserId.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<Credential>> EnumerateByUserAsync(string tenantId, string userId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Record a use. Does not change the authorization version.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">ID.</param>
        /// <param name="lastUsedUtc">LastUsedUtc.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record was found.</returns>
        Task<bool> TouchAsync(string tenantId, string id, DateTime lastUsedUtc, CancellationToken token = default);
    }
}
