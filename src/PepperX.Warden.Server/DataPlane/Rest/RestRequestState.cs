namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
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
        /// <c>ObjectVersionDeleted</c> when the node accepts it (<see cref="RestSurface.AuditAccepted"/>); null for
        /// every other request.
        /// </summary>
        public RequestContext? VersionDeleteContext { get; set; } = null;

        /// <summary>
        /// A record that is written when the node accepts the request, or null.
        /// </summary>
        public AuditRecord? AcceptedAudit { get; set; } = null;

        /// <summary>
        /// Snapshot or backup ownership to record, or forget, when the node accepts the request
        /// (<see cref="RestSurface.SettleOwnershipAsync"/>), or null.
        /// </summary>
        public PendingOwnership? AcceptedOwnership { get; set; } = null;

        /// <summary>
        /// Whether errors of the node must not say how many storage nodes there are.
        /// </summary>
        public bool HidesCluster { get; set; } = false;

        /// <summary>
        /// Protection policies whose names the caller may see in the answer, by ID. Null: the answer is not about protection, or the caller may see all.
        /// </summary>
        public HashSet<string>? VisiblePolicies { get; set; } = null;

        /// <summary>
        /// The script call the node still has to report on, or null. <see cref="TakeScript"/> takes it once.
        /// </summary>
        public RestScriptCall? Script
        {
            get
            {
                return _Script;
            }
            set
            {
                _Script = value;
            }
        }

        /// <summary>
        /// Whether list rows naming a backend container outside <see cref="Containers"/> are dropped.
        /// </summary>
        public bool DropUnmapped { get; set; } = true;

        /// <summary>
        /// Backend name to the tenant's view of the container, for every container the response may name. Never null.
        /// </summary>
        public Dictionary<string, RestContainerRef> Containers { get; } = new Dictionary<string, RestContainerRef>(StringComparer.Ordinal);

        /// <summary>
        /// Takes the request's slot in its tenant's share; null on a surface without shares.
        /// </summary>
        internal Func<CancellationToken, Task<bool>>? Slot { get; set; } = null;

        private RestScriptCall? _Script = null;

        /// <summary>
        /// Take the request's slot in its tenant's share. Called before anything is changed for a request that is then
        /// forwarded, because a forwarded request over the share is refused.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="TenantShareException">The tenant has as many requests under way as it may have.</exception>
        internal async Task TakeSlotAsync(CancellationToken token)
        {
            if (Slot != null && !await Slot(token).ConfigureAwait(false)) throw new TenantShareException(this);
        }

        /// <summary>
        /// Take <see cref="Script"/>, so that the response and the end of the request do not both audit it.
        /// </summary>
        /// <returns>The call, or null when there is none or it was taken.</returns>
        public RestScriptCall? TakeScript()
        {
            return Interlocked.Exchange(ref _Script, null);
        }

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
