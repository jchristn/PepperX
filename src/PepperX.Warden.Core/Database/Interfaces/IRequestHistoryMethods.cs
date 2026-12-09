namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Data access for <see cref="RequestHistoryEntry"/> (<c>requesthistory</c> and <c>requesthistoryheaders</c>;
    /// <c>BACKEND_ARCHITECTURE.md</c>, IRequestHistoryMethods). Tenant methods take the tenant ID first and never read or
    /// delete another tenant's entries, nor entries with no tenant; methods documented as system methods span every
    /// tenant. Implementations are thread-safe.
    /// </summary>
    public interface IRequestHistoryMethods
    {
        /// <summary>
        /// Insert an entry and its headers in one transaction.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
        Task CreateAsync(RequestHistoryEntry entry, CancellationToken token = default);

        /// <summary>
        /// Read an entry with headers and bodies within a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Entry ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry, or null when it does not exist in that tenant.</returns>
        Task<RequestHistoryEntry?> ReadAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Read an entry with headers and bodies in any tenant (a system method).
        /// </summary>
        /// <param name="id">Entry ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry, or null.</returns>
        Task<RequestHistoryEntry?> ReadAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Page through one tenant's entries. Bodies and headers are omitted. <see cref="RequestHistoryFilter.TenantId"/>
        /// is ignored.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="filter">Filter; null for none.</param>
        /// <param name="query">Paging and ordering; null for the defaults. Search matches the path and URL.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<RequestHistoryEntry>> EnumerateAsync(string tenantId, RequestHistoryFilter? filter, EnumerationQuery? query, CancellationToken token = default);

        /// <summary>
        /// Page through entries in every tenant, or in <see cref="RequestHistoryFilter.TenantId"/> when set (a system
        /// method). Bodies and headers are omitted.
        /// </summary>
        /// <param name="filter">Filter; null for none.</param>
        /// <param name="query">Paging and ordering; null for the defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<RequestHistoryEntry>> EnumerateAsync(RequestHistoryFilter? filter, EnumerationQuery? query, CancellationToken token = default);

        /// <summary>
        /// Bucketed counts and averages for one tenant. Every bucket in the range is returned.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="filter">Filter with <see cref="RequestHistoryFilter.FromUtc"/>, <see cref="RequestHistoryFilter.ToUtc"/>,
        /// and <see cref="RequestHistoryFilter.BucketMinutes"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The summary. Never null.</returns>
        /// <exception cref="ArgumentException">The range is missing or empty, or needs more than
        /// <see cref="RequestHistorySummary.MaxBuckets"/> buckets.</exception>
        Task<RequestHistorySummary> SummarizeAsync(string tenantId, RequestHistoryFilter filter, CancellationToken token = default);

        /// <summary>
        /// Bucketed counts and averages in every tenant, or in <see cref="RequestHistoryFilter.TenantId"/> when set
        /// (a system method).
        /// </summary>
        /// <param name="filter">Filter with the range and bucket width.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The summary. Never null.</returns>
        /// <exception cref="ArgumentException">The range is missing or empty, or needs more than
        /// <see cref="RequestHistorySummary.MaxBuckets"/> buckets.</exception>
        Task<RequestHistorySummary> SummarizeAsync(RequestHistoryFilter filter, CancellationToken token = default);

        /// <summary>
        /// Delete an entry and its headers within a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Entry ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the entry existed in that tenant.</returns>
        Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Delete an entry and its headers in any tenant (a system method).
        /// </summary>
        /// <param name="id">Entry ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the entry existed.</returns>
        Task<bool> DeleteAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Delete every entry of one tenant that matches a filter. <see cref="RequestHistoryFilter.TenantId"/> is ignored.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="filter">Filter; null deletes every entry of the tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries deleted.</returns>
        Task<long> DeleteManyAsync(string tenantId, RequestHistoryFilter? filter, CancellationToken token = default);

        /// <summary>
        /// Delete every entry that matches a filter, in every tenant or in <see cref="RequestHistoryFilter.TenantId"/>
        /// when set (a system method).
        /// </summary>
        /// <param name="filter">Filter; null deletes every entry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries deleted.</returns>
        Task<long> DeleteManyAsync(RequestHistoryFilter? filter, CancellationToken token = default);

        /// <summary>
        /// Delete every entry created before a cutoff, with its headers (a system method, for retention).
        /// </summary>
        /// <param name="olderThanUtc">Cutoff (UTC).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries deleted.</returns>
        Task<long> PruneAsync(DateTime olderThanUtc, CancellationToken token = default);
    }
}
