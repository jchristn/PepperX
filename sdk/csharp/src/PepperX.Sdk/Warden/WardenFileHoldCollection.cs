namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// The files that NFS and SMB clients have open in a tenant's containers and the byte ranges they have locked
    /// (<c>/v1.0/tenants/{tenantGuid}/file-protocols/holds</c>), the oldest first, and their release. Container names are the
    /// tenant's. What a client holds outside the tenant's containers is neither listed nor released. Needs Admin on Tenant.
    /// Thread-safe.
    /// </summary>
    public sealed class WardenFileHoldCollection : WardenPagedCollection<FileHold, WardenFileHoldQuery>
    {
        #region Constructors-and-Factories

        internal WardenFileHoldCollection(WardenTransport transport, string path)
            : base(transport, path)
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Release one open file or lock (<see cref="FileHoldReleaseRequest.Id"/>), or everything a client holds in the tenant's
        /// containers (<see cref="FileHoldReleaseRequest.ClientId"/>). Meant for a client that is known to be gone: nothing checks
        /// that it is. A client that is still there loses its lock or open file without being asked, and another client may change
        /// the file. An open takes its locks along. The call takes up to about 10 seconds; what the server that serves the client has
        /// not answered by then is <see cref="FileHoldReleaseOutcomeEnum.Pending"/>, and that server does it when it can. Audited as
        /// <see cref="WardenAuditEventTypeEnum.FileHoldsReleased"/>.
        /// </summary>
        /// <param name="request">What to release: exactly one of <see cref="FileHoldReleaseRequest.Id"/> and
        /// <see cref="FileHoldReleaseRequest.ClientId"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome of each open file and lock.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        /// <exception cref="WardenException">The request names neither or both of the two, or the client ID of 32 zeros (400);
        /// nothing in the tenant's containers matches any more (404); or no node answered (503), and the release may have been
        /// done.</exception>
        public Task<FileHoldReleaseResult> ReleaseAsync(FileHoldReleaseRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Transport.SendAsync<FileHoldReleaseResult>(HttpMethod.Post, Path + "/release", request, token);
        }

        #endregion

        #region Protected-Methods

        /// <summary>
        /// Add the <c>GET</c> query parameters: paging and the filters the list route accepts.
        /// </summary>
        /// <param name="parameters">Parameters to add to.</param>
        /// <param name="query">Query.</param>
        /// <exception cref="ArgumentException">The query names more than one container, or sets the creation bounds or the search
        /// text.</exception>
        protected override void AppendListParameters(List<KeyValuePair<string, string>> parameters, WardenFileHoldQuery query)
        {
            if (!String.IsNullOrEmpty(query.Search)) throw new ArgumentException("Open files and locks cannot be searched.", nameof(query));
            if (query.Containers != null && query.Containers.Count != 1) throw new ArgumentException("The GET list accepts one container; use EnumerateAsync for more.", nameof(query));
            base.AppendListParameters(parameters, query);
            if (query.Kind != null) Add(parameters, "kind", WardenJson.EnumText(query.Kind.Value));
            if (query.Protocol != null) Add(parameters, "protocol", WardenJson.EnumText(query.Protocol.Value));
            Add(parameters, "clientId", query.ClientId);
            Add(parameters, "nodeId", query.NodeId);
            if (query.Containers != null) Add(parameters, "container", query.Containers[0]);
        }

        #endregion
    }
}
