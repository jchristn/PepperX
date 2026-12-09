namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Data access for <see cref="AuthSession"/> (<c>authsessions</c>). Every tenant method takes the tenant ID first and never reads or writes another tenant's rows; methods documented as system methods are the only exceptions.
    /// </summary>
    public interface IAuthSessionMethods
    {
        /// <summary>
        /// Create a record in one transaction.
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record. Never null.</returns>
        Task<AuthSession> CreateAsync(AuthSession obj, CancellationToken token = default);

        /// <summary>
        /// Read a record by ID within a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when it does not exist in that tenant.</returns>
        Task<AuthSession?> ReadAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Update every column except the ID, tenant, and creation time; sets the last update time. The record is matched by ID within its tenant.
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record, or null when it does not exist in that tenant.</returns>
        Task<AuthSession?> UpdateAsync(AuthSession obj, CancellationToken token = default);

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
        Task<EnumerationResult<AuthSession>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Read a session by ID in any tenant. A system method: token validation has the ID from a decrypted token.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        Task<AuthSession?> ReadAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Record a use. Does not change the authorization version.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="lastUsedUtc">LastUsedUtc.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record was found.</returns>
        Task<bool> TouchAsync(string id, DateTime lastUsedUtc, CancellationToken token = default);

        /// <summary>
        /// Replace a live session's token ID and expiry (token refresh, a system method), so earlier tokens for the session stop working. Does not change the authorization version.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="tokenId">TokenId.</param>
        /// <param name="expiresUtc">ExpiresUtc.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record was found.</returns>
        Task<bool> RenewAsync(string id, string tokenId, DateTime expiresUtc, CancellationToken token = default);

        /// <summary>
        /// Revoke one session by ID in any tenant (a system method). Increments the authorization version.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="reason">Revocation reason.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sessions revoked (0 or 1).</returns>
        Task<int> RevokeAsync(string id, string reason, CancellationToken token = default);

        /// <summary>
        /// Revoke every live session of a user.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="userId">User ID.</param>
        /// <param name="reason">Revocation reason.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sessions revoked.</returns>
        Task<int> RevokeByUserAsync(string tenantId, string userId, string reason, CancellationToken token = default);

        /// <summary>
        /// Revoke every live session of a credential.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="credentialId">Credential ID.</param>
        /// <param name="reason">Revocation reason.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sessions revoked.</returns>
        Task<int> RevokeByCredentialAsync(string tenantId, string credentialId, string reason, CancellationToken token = default);

        /// <summary>
        /// Revoke every live session in a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="reason">Revocation reason.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sessions revoked.</returns>
        Task<int> RevokeByTenantAsync(string tenantId, string reason, CancellationToken token = default);

        /// <summary>
        /// Revoke every live session of an administrator (a system method).
        /// </summary>
        /// <param name="administratorId">Administrator ID.</param>
        /// <param name="reason">Revocation reason.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sessions revoked.</returns>
        Task<int> RevokeByAdministratorAsync(string administratorId, string reason, CancellationToken token = default);

        /// <summary>
        /// Delete sessions that expired or were revoked before a time (a system method).
        /// </summary>
        /// <param name="beforeUtc">Cutoff (UTC).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Sessions deleted.</returns>
        Task<int> DeleteExpiredAsync(DateTime beforeUtc, CancellationToken token = default);
    }
}
