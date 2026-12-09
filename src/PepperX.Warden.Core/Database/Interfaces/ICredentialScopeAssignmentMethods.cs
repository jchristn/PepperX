namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Data access for <see cref="CredentialScopeAssignment"/> (<c>credentialscopeassignments</c>). Every method takes the tenant ID first and never reads or writes another tenant's rows; methods documented as system methods are the only exceptions.
    /// </summary>
    public interface ICredentialScopeAssignmentMethods
    {
        /// <summary>
        /// Create a record in one transaction that also increments the authorization version.
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record. Never null.</returns>
        Task<CredentialScopeAssignment> CreateAsync(CredentialScopeAssignment obj, CancellationToken token = default);

        /// <summary>
        /// Read a record by ID within a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when it does not exist in that tenant.</returns>
        Task<CredentialScopeAssignment?> ReadAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Update every column except the ID, tenant, and creation time; sets the last update time. The record is matched by ID within its tenant.
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record, or null when it does not exist in that tenant.</returns>
        Task<CredentialScopeAssignment?> UpdateAsync(CredentialScopeAssignment obj, CancellationToken token = default);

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
        Task<EnumerationResult<CredentialScopeAssignment>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Enumerate one credential's grants.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="credentialId">CredentialId.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<CredentialScopeAssignment>> EnumerateByCredentialAsync(string tenantId, string credentialId, EnumerationQuery query, CancellationToken token = default);
    }
}
