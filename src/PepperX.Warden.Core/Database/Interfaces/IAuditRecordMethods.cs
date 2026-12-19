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
    /// Data access for <see cref="AuditRecord"/> (<c>auditrecords</c>; <c>AUTHENTICATION.md</c>, Audit Store API). Tenant
    /// methods take the tenant ID first and never read or delete another tenant's records, nor records with no tenant;
    /// methods documented as system methods span every tenant and are for system administrators and maintenance.
    /// Records are append-only: there is no update. Implementations are thread-safe.
    /// </summary>
    public interface IAuditRecordMethods
    {
        /// <summary>
        /// Insert a record.
        /// </summary>
        /// <param name="record">Record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="record"/> is null.</exception>
        Task<AuditRecord> CreateAsync(AuditRecord record, CancellationToken token = default);

        /// <summary>
        /// Insert several records in one transaction: all of them, or none.
        /// </summary>
        /// <param name="records">Records.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="records"/> is null.</exception>
        Task CreateManyAsync(IReadOnlyList<AuditRecord> records, CancellationToken token = default);

        /// <summary>
        /// Read a record by ID within a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when it does not exist in that tenant.</returns>
        Task<AuditRecord?> ReadAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Read a record by ID in any tenant (a system method).
        /// </summary>
        /// <param name="id">Record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        Task<AuditRecord?> ReadAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Search one tenant's records. <see cref="AuditFilter.TenantId"/> is ignored.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="filter">Filter; null for none.</param>
        /// <param name="query">Paging and ordering; null for the defaults. Search matches the path, request type,
        /// denial reason, and status description.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<AuditRecord>> EnumerateAsync(string tenantId, AuditFilter? filter, EnumerationQuery? query, CancellationToken token = default);

        /// <summary>
        /// Search records in every tenant, or in <see cref="AuditFilter.TenantId"/> when set (a system method).
        /// </summary>
        /// <param name="filter">Filter; null for none.</param>
        /// <param name="query">Paging and ordering; null for the defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<AuditRecord>> EnumerateAsync(AuditFilter? filter, EnumerationQuery? query, CancellationToken token = default);

        /// <summary>
        /// Delete a record by ID within a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record existed in that tenant.</returns>
        Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Delete a record by ID in any tenant (a system method).
        /// </summary>
        /// <param name="id">Record ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record existed.</returns>
        Task<bool> DeleteAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Delete every record of one tenant that matches a filter. <see cref="AuditFilter.TenantId"/> is ignored.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="filter">Filter; null deletes every record of the tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records deleted.</returns>
        Task<long> DeleteManyAsync(string tenantId, AuditFilter? filter, CancellationToken token = default);

        /// <summary>
        /// Delete every record that matches a filter, in every tenant or in <see cref="AuditFilter.TenantId"/> when
        /// set (a system method).
        /// </summary>
        /// <param name="filter">Filter; null deletes every record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records deleted.</returns>
        Task<long> DeleteManyAsync(AuditFilter? filter, CancellationToken token = default);

        /// <summary>
        /// Delete every record created before a cutoff, in every tenant (a system method, for retention).
        /// </summary>
        /// <param name="olderThanUtc">Cutoff (UTC); records created strictly before it are deleted.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records deleted.</returns>
        Task<long> PruneAsync(DateTime olderThanUtc, CancellationToken token = default);
    }
}
