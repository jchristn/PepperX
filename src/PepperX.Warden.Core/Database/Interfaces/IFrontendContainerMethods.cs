namespace PepperX.Warden.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Data access for <see cref="FrontendContainer"/> (<c>containers</c>, W7). Tenant methods take the tenant ID first
    /// and never read or write another tenant's rows; methods documented as system methods (backend name lookups and
    /// the reconciler's scans) are the only exceptions. Container writes do not change the authorization version.
    /// </summary>
    public interface IFrontendContainerMethods
    {
        /// <summary>
        /// Insert a record. The unique indexes on (tenant, name) and on the backend name decide concurrent inserts:
        /// exactly one wins.
        /// </summary>
        /// <param name="obj">Record, with its tenant, name, backend name, and state set.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored record, or null when the tenant already has a container with that name or the backend
        /// name is already mapped.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="obj"/> is null.</exception>
        /// <exception cref="ArgumentException">The tenant, name, or backend name is empty.</exception>
        Task<FrontendContainer?> CreateAsync(FrontendContainer obj, CancellationToken token = default);

        /// <summary>
        /// Read a record by ID within a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Container ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when it does not exist in that tenant.</returns>
        Task<FrontendContainer?> ReadAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Read a record by frontend name within a tenant, in any state.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        Task<FrontendContainer?> ReadByNameAsync(string tenantId, string name, CancellationToken token = default);

        /// <summary>
        /// Read a record by backend name in any tenant. A system method: responses from PepperX carry backend names
        /// only, and the caller checks the tenant.
        /// </summary>
        /// <param name="backendName">Backend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        Task<FrontendContainer?> ReadByBackendNameAsync(string backendName, CancellationToken token = default);

        /// <summary>
        /// Read a tenant's records for several frontend names, in any state. Names with no record are skipped.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="names">Frontend names; any number (queried in batches).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records found. Never null.</returns>
        Task<List<FrontendContainer>> ReadByNamesAsync(string tenantId, IReadOnlyCollection<string> names, CancellationToken token = default);

        /// <summary>
        /// Read the records for several backend names in any tenant (a system method). Names with no record are
        /// skipped.
        /// </summary>
        /// <param name="backendNames">Backend names; any number (queried in batches).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records found. Never null.</returns>
        Task<List<FrontendContainer>> ReadByBackendNamesAsync(IReadOnlyCollection<string> backendNames, CancellationToken token = default);

        /// <summary>
        /// Move a record from one state to another, only if it is still in <paramref name="fromState"/>, and set the
        /// last update time. A compare-and-set, so two replicas cannot both act on one transition.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Container ID.</param>
        /// <param name="fromState">Expected current state.</param>
        /// <param name="toState">New state.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record was in <paramref name="fromState"/> and moved.</returns>
        Task<bool> TransitionAsync(string tenantId, string id, ContainerStateEnum fromState, ContainerStateEnum toState, CancellationToken token = default);

        /// <summary>
        /// Change how NFS and SMB clients may use a container (FP29.2), and set the last update time. A null keeps the value.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Container ID.</param>
        /// <param name="nfs">Offer it over NFS.</param>
        /// <param name="smb">Offer it over SMB.</param>
        /// <param name="readOnly">Read-only for both.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the tenant has the container.</returns>
        Task<bool> ChangeFileAccessAsync(string tenantId, string id, bool? nfs, bool? smb, bool? readOnly, CancellationToken token = default);

        /// <summary>
        /// Replace the backend name of a record that is still <see cref="ContainerStateEnum.Provisioning"/> (the retry
        /// after a backend name collision, W7.2).
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Container ID.</param>
        /// <param name="backendName">New backend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when changed; false when the record is gone, no longer provisioning, or the name is mapped.</returns>
        Task<bool> ChangeBackendNameAsync(string tenantId, string id, string backendName, CancellationToken token = default);

        /// <summary>
        /// Delete a record and its RESP index mappings in one transaction.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Container ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the record existed in that tenant.</returns>
        Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default);

        /// <summary>
        /// Delete a record and its RESP index mappings only if it is still in <paramref name="state"/>.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="id">Container ID.</param>
        /// <param name="state">Expected state.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a record in that state was deleted.</returns>
        Task<bool> DeleteInStateAsync(string tenantId, string id, ContainerStateEnum state, CancellationToken token = default);

        /// <summary>
        /// Enumerate one tenant's containers in every state. <see cref="EnumerationQuery.Search"/> matches the name.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="query">Query, or null for defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page. Never null.</returns>
        /// <exception cref="EnumerationQueryException">The continuation token or ordering is not valid here.</exception>
        Task<EnumerationResult<FrontendContainer>> EnumerateAsync(string tenantId, EnumerationQuery? query, CancellationToken token = default);

        /// <summary>
        /// Records in <see cref="ContainerStateEnum.Provisioning"/> or <see cref="ContainerStateEnum.Deleting"/> last
        /// updated before a time, oldest first, in any tenant. A system method for the reconciler.
        /// </summary>
        /// <param name="beforeUtc">Only records last updated before this time (UTC).</param>
        /// <param name="maxResults">Most records returned, 1 to 1000.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records. Never null.</returns>
        Task<List<FrontendContainer>> ListPendingAsync(DateTime beforeUtc, int maxResults, CancellationToken token = default);

        /// <summary>
        /// One page of every record in any tenant, ordered by ID, after an ID (keyset paging). A system method for the
        /// reconciler.
        /// </summary>
        /// <param name="afterId">Return records with IDs after this one, or null to start.</param>
        /// <param name="maxResults">Most records returned, 1 to 1000.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records. Never null; fewer than <paramref name="maxResults"/> means the end.</returns>
        Task<List<FrontendContainer>> ListPageAsync(string? afterId, int maxResults, CancellationToken token = default);

        /// <summary>
        /// Count records by state across every tenant (a system method, for <c>warden_containers_total</c>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count per state; every state is present. Never null.</returns>
        Task<Dictionary<ContainerStateEnum, long>> CountByStateAsync(CancellationToken token = default);
    }
}
