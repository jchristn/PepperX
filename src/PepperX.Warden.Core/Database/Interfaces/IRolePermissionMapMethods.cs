namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Data access for <see cref="RolePermissionMap"/> (<c>rolepermissionmaps</c>). Every tenant method takes the tenant ID first and never reads or writes another tenant's rows; built-in records (null tenant) have their own <c>BuiltIn</c> methods.
    /// </summary>
    public interface IRolePermissionMapMethods
    {
        /// <summary>
        /// Create a record (built-in when its tenant is null) in one transaction that also increments the authorization version.
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record. Never null.</returns>
        Task<RolePermissionMap> CreateAsync(RolePermissionMap obj, CancellationToken token = default);

        /// <summary>
        /// Read a record by ID within a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when it does not exist in that tenant.</returns>
        Task<RolePermissionMap?> ReadAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Read a built-in record (null tenant) by ID.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        Task<RolePermissionMap?> ReadBuiltInAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Update every column except the ID, tenant, and creation time; sets the last update time. The record is matched by ID within its tenant.
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record, or null when it does not exist in that tenant.</returns>
        Task<RolePermissionMap?> UpdateAsync(RolePermissionMap obj, CancellationToken token = default);

        /// <summary>
        /// Delete a record and everything beneath it within a tenant, in one transaction.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record existed in that tenant.</returns>
        Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Delete a built-in record (null tenant) and its built-in mappings.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record existed.</returns>
        Task<bool> DeleteBuiltInAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Enumerate one tenant's records.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<RolePermissionMap>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Enumerate built-in records (null tenant).
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<RolePermissionMap>> EnumerateBuiltInAsync(EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Enumerate one role's mappings.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="roleId">RoleId.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<RolePermissionMap>> EnumerateByRoleAsync(string tenantId, string roleId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Enumerate one role's mappings among built-in records.
        /// </summary>
        /// <param name="roleId">RoleId.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<RolePermissionMap>> EnumerateBuiltInByRoleAsync(string roleId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Enumerate one permission's mappings.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="permissionId">PermissionId.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<RolePermissionMap>> EnumerateByPermissionAsync(string tenantId, string permissionId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Enumerate one permission's mappings among built-in records.
        /// </summary>
        /// <param name="permissionId">PermissionId.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<RolePermissionMap>> EnumerateBuiltInByPermissionAsync(string permissionId, EnumerationQuery query, CancellationToken token = default);
    }
}
