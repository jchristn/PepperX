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
    /// Data access for <see cref="Tenant"/> (<c>tenants</c>). These records have no tenant; every method is a system method.
    /// </summary>
    public interface ITenantMethods
    {
        /// <summary>
        /// Create a record in one transaction that also increments the authorization version.
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record. Never null.</returns>
        Task<Tenant> CreateAsync(Tenant obj, CancellationToken token = default);

        /// <summary>
        /// Read a record by ID.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        Task<Tenant?> ReadAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Update every column except the ID, tenant, and creation time; sets the last update time. The record is matched by ID .
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record, or null when it does not exist.</returns>
        Task<Tenant?> UpdateAsync(Tenant obj, CancellationToken token = default);

        /// <summary>
        /// Delete a record and everything beneath it, in one transaction.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record existed.</returns>
        Task<bool> DeleteAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Enumerate every record. A system method.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<Tenant>> EnumerateAsync(EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Read the tenant whose REST or S3 base domain is <paramref name="host"/>. A system method: the host comes before any tenant is known.
        /// </summary>
        /// <param name="host">Host.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        Task<Tenant?> ReadByDomainAsync(string host, CancellationToken token = default);

        /// <summary>
        /// Every tenant whose name equals <paramref name="name"/> ignoring case (UT-11), oldest first. A system method.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records. Never null.</returns>
        Task<List<Tenant>> ReadByNameAsync(string name, CancellationToken token = default);

        /// <summary>
        /// Every tenant whose name, ignoring case, another tenant also has (UT-11): duplicates created before names
        /// were unique. A system method.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records, grouped by name. Never null.</returns>
        Task<List<Tenant>> ReadDuplicateNamesAsync(CancellationToken token = default);

        /// <summary>
        /// Enumerate the tenants of one account.
        /// </summary>
        /// <param name="accountId">AccountId.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<Tenant>> EnumerateByAccountAsync(string accountId, EnumerationQuery query, CancellationToken token = default);

        /// <summary>
        /// Delete a tenant's rows in the tables the identity cascade does not cover: RESP index mappings, backup
        /// and snapshot ownership, MCP sessions, signed-request nonces, and protection policy publications, in one transaction. Used by the tenant nuke after the
        /// tenant's containers are gone; frontend container records, audit records, and request history have their
        /// own methods. The tenant record itself is untouched.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task PurgeAuxiliaryAsync(string tenantId, CancellationToken token = default);
    }
}
