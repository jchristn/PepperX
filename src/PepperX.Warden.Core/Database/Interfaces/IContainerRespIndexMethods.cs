namespace PepperX.Warden.Core.Database.Interfaces
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// Data access for <see cref="ContainerRespIndex"/> (<c>containerrespindexes</c>, W7.5). Every method takes the
    /// tenant ID first and never reads or writes another tenant's rows.
    /// </summary>
    public interface IContainerRespIndexMethods
    {
        /// <summary>
        /// Read the mapping of an index.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="respIndex">Index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mapping, or null.</returns>
        Task<ContainerRespIndex?> ReadAsync(string tenantId, int respIndex, CancellationToken token = default);

        /// <summary>
        /// Read the mapping of a container.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="containerId">Container ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mapping, or null.</returns>
        Task<ContainerRespIndex?> ReadByContainerAsync(string tenantId, string containerId, CancellationToken token = default);

        /// <summary>
        /// Map an index to a container, replacing the container's previous index. The unique index on (tenant, index)
        /// decides concurrent claims.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="containerId">Container ID.</param>
        /// <param name="respIndex">Index; not negative.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mapping, or null when another container in the tenant holds the index.</returns>
        Task<ContainerRespIndex?> AssignAsync(string tenantId, string containerId, int respIndex, CancellationToken token = default);

        /// <summary>
        /// Remove a container's index mapping.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="containerId">Container ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a mapping existed.</returns>
        Task<bool> ClearAsync(string tenantId, string containerId, CancellationToken token = default);

        /// <summary>
        /// Every mapping in a tenant, by index.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mappings. Never null.</returns>
        Task<List<ContainerRespIndex>> ListAsync(string tenantId, CancellationToken token = default);
    }
}
