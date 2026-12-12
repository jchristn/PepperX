namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// What a REST decision hands to its response transform and to request history (the decision <c>State</c>): the
    /// tenant and principal, the frontend path, the rewrite mode, and every container the response may name (backend
    /// name to frontend view). The MCP over HTTP surface extends it, so the shared container helpers serve both. Not
    /// thread-safe; one per request.
    /// </summary>
    public class RestRequestState : RequestHistoryState
    {
        /// <summary>
        /// Request type from the operation scope map, or null before classification.
        /// </summary>
        public string? RequestType { get; set; } = null;

        /// <summary>
        /// The request's <c>Origin</c> header, or null, for the CORS headers on answers Warden builds itself.
        /// </summary>
        public string? Origin { get; set; } = null;

        /// <summary>
        /// The container the request addresses, or null: its Warden ID replaces a backend container ID on a reply
        /// object that names no container (an object write's reply).
        /// </summary>
        public RestContainerRef? Target { get; set; } = null;

        /// <summary>
        /// What the transform does with the response.
        /// </summary>
        public RestRewriteModeEnum Mode { get; set; } = RestRewriteModeEnum.None;

        /// <summary>
        /// The context of a permitted permanent version delete (<c>ObjectVersion:Delete</c>), audited as
        /// <c>ObjectVersionDeleted</c> when the node accepts it (<see cref="RestSurface.AuditVersionDelete"/>); null for
        /// every other request.
        /// </summary>
        public RequestContext? VersionDeleteContext { get; set; } = null;

        /// <summary>
        /// Whether list rows naming a backend container outside <see cref="Containers"/> are dropped.
        /// </summary>
        public bool DropUnmapped { get; set; } = true;

        /// <summary>
        /// Backend name to the tenant's view of the container, for every container the response may name. Never null.
        /// </summary>
        public Dictionary<string, RestContainerRef> Containers { get; } = new Dictionary<string, RestContainerRef>(StringComparer.Ordinal);

        /// <summary>
        /// Record a container the response may name.
        /// </summary>
        /// <param name="container">Frontend container.</param>
        /// <param name="respIndex">The tenant's RESP index, or null.</param>
        /// <returns>The view added.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="container"/> is null.</exception>
        public RestContainerRef Touch(FrontendContainer container, int? respIndex = null)
        {
            ArgumentNullException.ThrowIfNull(container);
            RestContainerRef view = new RestContainerRef(container, respIndex);
            if (!String.IsNullOrEmpty(view.BackendName)) Containers[view.BackendName] = view;
            return view;
        }
    }
}
