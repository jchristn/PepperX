namespace PepperX.Sdk.Warden
{
    using System;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A tenant's frontend containers in Warden's registry (<c>/v1.0/tenants/{tenantGuid}/containers</c>). Containers are
    /// created and deleted through the data plane; here they are listed, read, adopted from an existing backend
    /// container, released, given a RESP database index, and offered to NFS and SMB clients or withdrawn. Thread-safe.
    /// </summary>
    public sealed class WardenContainerCollection : WardenPagedCollection<WardenContainer, WardenEnumerationQuery>
    {
        #region Constructors-and-Factories

        internal WardenContainerCollection(WardenTransport transport, string tenantPath)
            : base(transport, tenantPath + "/containers")
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a container.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null when it does not exist (404).</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request with a status other than 404.</exception>
        public Task<WardenContainer?> ReadAsync(string containerId, CancellationToken token = default)
        {
            return Transport.ReadAsync<WardenContainer>(ItemPath(containerId), token);
        }

        /// <summary>
        /// Adopt an existing backend container into the tenant under a frontend name.
        /// </summary>
        /// <param name="backendName">The container's name in PepperX.</param>
        /// <param name="name">The tenant-visible name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The registry entry.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenContainer> AdoptAsync(string backendName, string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(backendName)) throw new ArgumentNullException(nameof(backendName));
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            WardenContainerAdoptRequest body = new WardenContainerAdoptRequest { BackendName = backendName, Name = name };
            return Transport.SendAsync<WardenContainer>(HttpMethod.Post, Path + "/adopt", body, token);
        }

        /// <summary>
        /// Release a container from the tenant: the mapping is removed and the backend container is kept.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/> is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task ReleaseAsync(string containerId, CancellationToken token = default)
        {
            return Transport.SendNoContentAsync(HttpMethod.Post, ItemPath(containerId) + "/release", null, token);
        }

        /// <summary>
        /// Map the container to a RESP database index of the tenant.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="index">RESP database index. Minimum 0.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated registry entry.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/> is null or empty.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative.</exception>
        /// <exception cref="WardenException">The server refused the request.</exception>
        public Task<WardenContainer> SetRespIndexAsync(string containerId, int index, CancellationToken token = default)
        {
            if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
            WardenRespIndexRequest body = new WardenRespIndexRequest { Index = index };
            return Transport.SendAsync<WardenContainer>(HttpMethod.Put, ItemPath(containerId) + "/resp-index", body, token);
        }

        /// <summary>
        /// Offer the container to NFS and SMB clients, withdraw it, or let them only read. Connected clients follow. Needs
        /// Update on the container, which tenant administrators and the container's administrators have.
        /// </summary>
        /// <param name="containerId">Container ID.</param>
        /// <param name="request">The fields to change; those left null keep their values.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated registry entry.</returns>
        /// <exception cref="ArgumentNullException">An argument is null or empty.</exception>
        /// <exception cref="WardenException">The server refused the request; with 400 when no field is set.</exception>
        public Task<WardenContainer> SetFileAccessAsync(string containerId, WardenContainerFileAccessRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Transport.SendAsync<WardenContainer>(HttpMethod.Put, ItemPath(containerId) + "/file-access", request, token);
        }

        #endregion
    }
}
