namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Switchboard.Core;

    /// <summary>
    /// The snapshot and clone routes (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN13). A snapshot belongs to the tenant that owns its
    /// container. The node keeps snapshots after their container is deleted and finds them by the container's old name, so
    /// the routes that only read or remove snapshots, restore them into another container, or clone them also accept the
    /// frontend name of one of the tenant's deleted containers, found through the ownership records
    /// (<see cref="OwnershipService"/>). A clone is a new container: Warden creates it through
    /// <see cref="ContainerProvisioningService.CloneAsync"/> so the tenant owns it, and answers the request itself.
    /// Thread-safe.
    /// </summary>
    public sealed class RestSnapshotRoutes
    {
        private const int _MaxNames = 1000;
        private static readonly HashSet<string> _RetiredAllowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "SnapshotList", "SnapshotEnumerate", "SnapshotObjectEnumerate", "SnapshotRead", "SnapshotDelete", "SnapshotObjectList", "SnapshotObjectRead", "SnapshotObjectHead", "SnapshotObjectReadMetadata", "SnapshotRestore", OperationScopeMap.CloneFromSnapshotRequestType
        };

        private readonly RestSurface _Surface;
        private readonly RestContainerApi _Containers;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">Shared services.</param>
        /// <param name="containers">Container routes (for failures of the create flow).</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public RestSnapshotRoutes(RestSurface surface, RestContainerApi containers)
        {
            _Surface = surface ?? throw new ArgumentNullException(nameof(surface));
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
        }

        /// <summary>
        /// Whether a request type is one of the snapshot routes this class handles.
        /// </summary>
        /// <param name="requestType">Request type.</param>
        /// <returns>True for the snapshot, clone, lineage, and snapshot schedule routes.</returns>
        public static bool Handles(string? requestType)
        {
            if (String.IsNullOrEmpty(requestType)) return false;
            return requestType.StartsWith("Snapshot", StringComparison.Ordinal)
                || requestType == OperationScopeMap.CloneFromSnapshotRequestType
                || requestType == OperationScopeMap.CloneFromContainerRequestType
                || requestType == "CloneRead"
                || requestType == "ContainerLineageRead";
        }

        /// <summary>
        /// Whether a request type may name a container the tenant has deleted (its snapshots outlive it).
        /// </summary>
        /// <param name="requestType">Request type.</param>
        /// <returns>True for the routes that read, delete, restore, or clone existing snapshots.</returns>
        public static bool AllowsRetired(string? requestType)
        {
            return requestType != null && _RetiredAllowed.Contains(requestType);
        }

        /// <summary>
        /// A container of the tenant by frontend name: a live one, or else (when <see cref="AllowsRetired"/>) a
        /// deleted one whose snapshots or backups the tenant still owns. A name can have had several containers: with a
        /// <paramref name="snapshot"/>, the one that holds it is found, the live one first and then the newest.
        /// A delete by name is about the live container only while there is one, so that repeating it removes nothing else.
        /// </summary>
        /// <param name="surface">Shared services.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="requestType">Request type, which decides whether a deleted container counts.</param>
        /// <param name="snapshot">Name or ID of the snapshot the request is about, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null.</returns>
        public static async Task<FrontendContainer?> FindAsync(RestSurface surface, string tenantId, string name, string? requestType, string? snapshot, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(surface);
            FrontendContainer? live = await surface.Namespace.ResolveAsync(tenantId, name, token).ConfigureAwait(false);
            if (!AllowsRetired(requestType) || surface.Ownership == null || (live != null && String.IsNullOrEmpty(snapshot))) return live;
            if (live != null && DeletesByName(requestType, snapshot)) return live;
            List<FrontendContainer> all = await surface.TenantContainersAsync(tenantId, token).ConfigureAwait(false);
            List<FrontendContainer> candidates = await surface.Ownership.FindAllRetiredAsync(tenantId, name, all, token).ConfigureAwait(false);
            if (live != null)
            {
                candidates.RemoveAll(candidate => String.Equals(candidate.BackendName, live.BackendName, StringComparison.Ordinal));
                candidates.Insert(0, live);
            }

            if (candidates.Count == 0) return null;
            if (candidates.Count == 1 || String.IsNullOrEmpty(snapshot)) return candidates[0];
            foreach (FrontendContainer candidate in candidates)
            {
                if (await HoldsAsync(surface, candidate, snapshot, token).ConfigureAwait(false)) return candidate;
            }

            return candidates[0];
        }

        /// <summary>
        /// Why a delete by name is refused (409 <c>Conflict</c>): the container is deleted, and several of the tenant's
        /// deleted containers of that name have a snapshot of that name, so a repeated delete would remove another one.
        /// </summary>
        /// <param name="surface">Shared services.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="requestType">Request type; anything but a delete is never refused.</param>
        /// <param name="snapshot">Snapshot name or ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The message, or null when the delete may go on.</returns>
        public static async Task<string?> AmbiguousDeleteAsync(RestSurface surface, string tenantId, string name, string? requestType, string? snapshot, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(surface);
            if (surface.Ownership == null || !DeletesByName(requestType, snapshot)) return null;
            if (await surface.Namespace.ResolveAsync(tenantId, name, token).ConfigureAwait(false) != null) return null;
            List<FrontendContainer> all = await surface.TenantContainersAsync(tenantId, token).ConfigureAwait(false);
            List<FrontendContainer> candidates = await surface.Ownership.FindAllRetiredAsync(tenantId, name, all, token).ConfigureAwait(false);
            if (candidates.Count < 2) return null;
            int holders = 0;
            foreach (FrontendContainer candidate in candidates)
            {
                if (await HoldsAsync(surface, candidate, snapshot!, token).ConfigureAwait(false) && ++holders > 1)
                    return "Several deleted containers named '" + name + "' have a snapshot named '" + snapshot + "'. Delete it by its identifier.";
            }

            return null;
        }

        private static bool DeletesByName(string? requestType, string? snapshot)
        {
            return requestType == "SnapshotDelete" && !String.IsNullOrEmpty(snapshot) && !snapshot.StartsWith("snp_", StringComparison.Ordinal);
        }

        private static async Task<bool> HoldsAsync(RestSurface surface, FrontendContainer container, string snapshot, CancellationToken token)
        {
            BackendResult read = await surface.Node.SendAsync(HttpMethod.Get, "/v1.0/containers/" + Uri.EscapeDataString(container.BackendName) + "/snapshots/" + Uri.EscapeDataString(snapshot), null, "snapshot.read", token).ConfigureAwait(false);
            return read.IsSuccess;
        }

        /// <summary>
        /// A container of the tenant by backend name, live or deleted.
        /// </summary>
        /// <param name="surface">Shared services.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="backendName">Backend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null.</returns>
        public static async Task<FrontendContainer?> FindBackendAsync(RestSurface surface, string tenantId, string backendName, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(surface);
            if (String.IsNullOrEmpty(backendName)) return null;
            FrontendContainer? live = await surface.Namespace.ResolveBackendAsync(tenantId, backendName, token).ConfigureAwait(false);
            if (live != null || surface.Ownership == null) return live;
            List<FrontendContainer> all = await surface.TenantContainersAsync(tenantId, token).ConfigureAwait(false);
            return await surface.Ownership.FindRetiredByBackendAsync(tenantId, backendName, all, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The tenant's deleted containers whose snapshots or backups it still owns.
        /// </summary>
        /// <param name="surface">Shared services.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="live">The tenant's containers now.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The containers. Never null.</returns>
        public static async Task<List<FrontendContainer>> RetiredAsync(RestSurface surface, string tenantId, List<FrontendContainer> live, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(surface);
            if (surface.Ownership == null) return new List<FrontendContainer>();
            return await surface.Ownership.ListRetiredAsync(tenantId, live, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The audit record written when the node accepts a snapshot change, or null for a request that changes nothing.
        /// </summary>
        /// <param name="context">Request.</param>
        /// <param name="requestType">Request type.</param>
        /// <param name="container">The snapshot's container.</param>
        /// <param name="snapshot">Snapshot name or ID, or null.</param>
        /// <returns>The record, or null.</returns>
        public static AuditRecord? AuditOf(RequestContext context, string? requestType, FrontendContainer? container, string? snapshot)
        {
            ArgumentNullException.ThrowIfNull(context);
            AuditEventTypeEnum type;
            string verb;
            switch (requestType)
            {
                case "SnapshotCreate":
                    type = AuditEventTypeEnum.SnapshotCreated;
                    verb = "created";
                    break;
                case "SnapshotDelete":
                case "SnapshotDeleteById":
                    type = AuditEventTypeEnum.SnapshotDeleted;
                    verb = "deleted";
                    break;
                case "SnapshotRollback":
                    type = AuditEventTypeEnum.SnapshotRolledBack;
                    verb = "rolled back to";
                    break;
                case "SnapshotRestore":
                    type = AuditEventTypeEnum.SnapshotRestored;
                    verb = "restored from";
                    break;
                default:
                    return null;
            }

            AuditRecord record = AuditRecordFactory.FromContext(type, context);
            record.ResourceType = EnumText.Of(ResourceTypeEnum.Snapshot);
            record.ResourceId = snapshot ?? container?.Id;
            string subject = snapshot == null ? "snapshot" : "snapshot " + snapshot;
            string of = container == null ? String.Empty : " of container " + container.Name + " (" + container.Id + ")";
            record.StatusDescription = requestType == "SnapshotRollback"
                ? "container " + (container?.Name ?? String.Empty) + " " + verb + " " + subject
                : requestType == "SnapshotRestore" ? "objects " + verb + " " + subject + of : subject + of + " " + verb;
            return record;
        }

        /// <summary>
        /// The audit record of a clone Warden created.
        /// </summary>
        /// <param name="context">Request.</param>
        /// <param name="source">Source container.</param>
        /// <param name="snapshot">Source snapshot, or null for a clone of the live container.</param>
        /// <param name="clone">The new container.</param>
        /// <param name="status">Status code answered.</param>
        /// <returns>The record. Never null.</returns>
        public static AuditRecord CloneAudit(RequestContext context, FrontendContainer source, string? snapshot, FrontendContainer clone, int status)
        {
            AuditRecord record = AuditRecordFactory.FromContext(AuditEventTypeEnum.ContainerCloned, context);
            record.ResourceType = EnumText.Of(ResourceTypeEnum.Container);
            record.ResourceId = clone.Id;
            record.StatusCode = status;
            record.StatusDescription = "container " + clone.Name + " (" + clone.Id + ") cloned from container " + source.Name + " (" + source.Id + ")" + (snapshot == null ? String.Empty : " snapshot " + snapshot);
            return record;
        }

        /// <summary>
        /// A container-scoped snapshot route (<c>/v1.0/containers/{container}/snapshots...</c>, <c>/clone</c>,
        /// <c>/snapshot-space</c>, <c>/lineage</c>, <c>/snapshot-schedules...</c>).
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="route">Matched route.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="parameters">Route parameters.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        public async Task<GatewayDecision> ContainerRouteAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, RouteTemplate route, OperationScope scope, Dictionary<string, string> parameters, CancellationToken token)
        {
            string tenantId = context.TenantId!;
            string name = parameters["container"];
            string? snapshot;
            parameters.TryGetValue("snapshot", out snapshot);
            FrontendContainer? container = await FindAsync(_Surface, tenantId, name, scope.RequestType, snapshot, token).ConfigureAwait(false);
            AuthorizationDecision decision = await _Surface.AuthorizeAsync(context, scope, container?.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return _Surface.Denied(state, context, scope, decision);
            if (container == null)
            {
                _Surface.AuditNotFound(context, scope, "The container does not exist.");
                return _Surface.Error(state, context, 404, "NotFound", "The container does not exist.");
            }

            bool retired = !await IsLiveAsync(tenantId, container, token).ConfigureAwait(false);
            if (scope.RequestType == "SnapshotList" || scope.RequestType == "SnapshotEnumerate")
            {
                // The name may have had containers before this one: their snapshots are listed with its own.
                List<FrontendContainer> named = await SelectAsync(context, decision.Bypass, name, null, token).ConfigureAwait(false);
                if (named.Count > 1 && named.Count <= _MaxNames)
                {
                    if (scope.RequestType == "SnapshotEnumerate")
                    {
                        JsonObject? listed;
                        GatewayDecision? invalid = _Surface.ReadJson(gateway, state, context, out listed);
                        return invalid ?? ForwardList(state, context, null, listed, named);
                    }

                    return ForwardList(state, context, RestSurface.Query(gateway), null, named);
                }
            }

            state.Target = state.Touch(container);
            string path = RestDecisionHandler.CanonicalPath(route, gateway.Path, container.BackendName);
            string? query = null;
            JsonObject? body = null;
            switch (scope.RequestType)
            {
                case OperationScopeMap.CloneFromSnapshotRequestType:
                case OperationScopeMap.CloneFromContainerRequestType:
                    return await CloneAsync(gateway, state, context, container, snapshot, path, token).ConfigureAwait(false);

                case "SnapshotCreate":
                    state.AcceptedOwnership = PendingOwnership.Record(OwnershipKindEnum.Snapshot, container, "Id");
                    break;

                case "SnapshotRollback":
                    state.AcceptedOwnership = PendingOwnership.Record(OwnershipKindEnum.Snapshot, container, "SafetySnapshotId");
                    break;

                case "SnapshotDelete":
                    string? ambiguous = await AmbiguousDeleteAsync(_Surface, tenantId, name, scope.RequestType, snapshot, token).ConfigureAwait(false);
                    if (ambiguous != null) return _Surface.Error(state, context, 409, "Conflict", ambiguous);
                    string? id = await SnapshotIdAsync(container, snapshot, token).ConfigureAwait(false);
                    if (id != null) state.AcceptedOwnership = PendingOwnership.Forget(OwnershipKindEnum.Snapshot, container, id);
                    break;

                case "SnapshotRestore":
                    GatewayDecision? refusal = _Surface.ReadJson(gateway, state, context, out body);
                    if (refusal != null) return refusal;
                    refusal = await RestoreTargetAsync(state, context, scope, body!, container, snapshot, retired, token).ConfigureAwait(false);
                    if (refusal != null) return refusal;
                    break;

                case "SnapshotList":
                case "SnapshotObjectList":
                case "SnapshotScheduleList":
                    query = CapQuery(RestSurface.Query(gateway));
                    break;

                case "SnapshotEnumerate":
                case "SnapshotObjectEnumerate":
                case "SnapshotScheduleEnumerate":
                    // The POST forms carry their paging in the body; container names are only in the path.
                    GatewayDecision? unreadable = _Surface.ReadJson(gateway, state, context, out body);
                    if (unreadable != null) return unreadable;
                    CapMax(body!);
                    break;

                case "ContainerLineageRead":
                case "CloneRead":
                    // Lineage and clone records name other containers (sources, ancestors, descendants): the tenant's own
                    // are shown by their frontend names, any other is hidden by the rewriter.
                    List<FrontendContainer> all = await _Surface.TenantContainersAsync(tenantId, token).ConfigureAwait(false);
                    foreach (FrontendContainer c in all) state.Touch(c);
                    foreach (FrontendContainer c in await RetiredAsync(_Surface, tenantId, all, token).ConfigureAwait(false)) state.Touch(c);
                    break;
            }

            state.AcceptedAudit = AuditOf(context, scope.RequestType, container, snapshot);
            state.Mode = scope.RequestType == "SnapshotObjectHead" ? RestRewriteModeEnum.Headers
                : scope.RequestType == "SnapshotObjectRead" ? RestRewriteModeEnum.ErrorsOnly : RestRewriteModeEnum.Json;
            bool list = scope.RequestType == "SnapshotList" || scope.RequestType == "SnapshotObjectList" || scope.RequestType == "SnapshotScheduleList"
                || scope.RequestType == "SnapshotEnumerate" || scope.RequestType == "SnapshotObjectEnumerate" || scope.RequestType == "SnapshotScheduleEnumerate";
            GatewayDecision forward = _Surface.Forward(state, context, path, query, list);
            if (body != null) forward.ReplaceBody(RestPayload.ToBytes(body), PepperX.Warden.Core.Constants.JsonContentType);
            return forward;
        }

        /// <summary>
        /// <c>GET /v1.0/snapshots</c>: filtered through the node's <c>containers</c> filter to the containers whose
        /// snapshots the caller may read, the tenant's deleted containers included. <c>container</c> narrows it to one
        /// frontend name (a live container and deleted ones that had the name).
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        public async Task<GatewayDecision> ListAllAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            AuthorizationDecision decision = await _Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return _Surface.Denied(state, context, scope, decision);
            bool post = String.Equals(gateway.Method, "POST", StringComparison.OrdinalIgnoreCase);
            NameValueCollection query = RestSurface.Query(gateway);
            JsonObject? body = null;
            string? single;
            List<string>? names;
            if (post)
            {
                GatewayDecision? refusal = _Surface.ReadJson(gateway, state, context, out body);
                if (refusal != null) return refusal;
                single = RestPayload.GetString(body!, "Container");
                bool valid;
                names = RestPayload.GetStrings(body!, "Containers", out valid);
                if (!valid) return _Surface.Error(state, context, 400, "BadRequest", "Containers must be an array of strings.");
            }
            else
            {
                single = query.Get("container");
                string? many = query.Get("containers");
                names = String.IsNullOrEmpty(many) ? null : new List<string>(many.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }

            if (names != null && names.Count > _MaxNames) return _Surface.Error(state, context, 400, "BadRequest", "containers accepts at most 1000 names.");
            List<FrontendContainer> selected = await SelectAsync(context, decision.Bypass, single, names, token).ConfigureAwait(false);
            if (selected.Count > _MaxNames) return _Surface.Error(state, context, 400, "TooManyContainers", "Name at most 1000 containers.");
            return ForwardList(state, context, post ? null : query, body, selected);
        }

        // The node-wide list, narrowed to containers: by the query of a GET, or by the body of the POST form.
        private GatewayDecision ForwardList(RestRequestState state, RequestContext context, NameValueCollection? query, JsonObject? body, List<FrontendContainer> selected)
        {
            foreach (FrontendContainer container in selected) state.Touch(container);
            if (query == null)
            {
                JsonArray backends = new JsonArray();
                foreach (FrontendContainer container in selected) backends.Add(container.BackendName);
                if (selected.Count == 0) backends.Add(ContainerSelection.NoMatchBackendName);
                RestPayload.Set(body!, "Containers", backends);
                RestPayload.Remove(body!, "Container");
                CapMax(body!);
                state.Mode = RestRewriteModeEnum.Json;
                GatewayDecision forward = _Surface.Forward(state, context, "/v1.0/snapshots/enumerate", null, true);
                forward.ReplaceBody(RestPayload.ToBytes(body!), PepperX.Warden.Core.Constants.JsonContentType);
                return forward;
            }

            Dictionary<string, string> replace = new Dictionary<string, string>(StringComparer.Ordinal);

            // No container selected: still ask the node, with a name that matches nothing, so its own answer (an empty
            // page, or NotSupportedInMode on a node that keeps no snapshots) reaches the caller.
            replace["containers"] = selected.Count == 0 ? ContainerSelection.NoMatchBackendName : ContainerSelection.JoinBackendNames(selected);
            replace["container"] = String.Empty;
            string? max = query.Get("maxResults");
            int value;
            if (max != null && Int32.TryParse(max, out value) && value > _Surface.Options.MaxListResults) replace["maxResults"] = _Surface.Options.MaxListResults.ToString(System.Globalization.CultureInfo.InvariantCulture);
            state.Mode = RestRewriteModeEnum.Json;
            return _Surface.Forward(state, context, "/v1.0/snapshots", RebuildQuery(query, replace), true);
        }

        /// <summary>
        /// The containers a cross-container snapshot list covers: those (live and deleted) whose snapshots the caller may
        /// read, narrowed to <paramref name="single"/> and <paramref name="names"/> when given.
        /// </summary>
        /// <param name="context">Request.</param>
        /// <param name="bypass">The caller's RBAC bypass, or null.</param>
        /// <param name="single">One frontend name, or null.</param>
        /// <param name="names">Frontend names, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The containers. Never null.</returns>
        public async Task<List<FrontendContainer>> SelectAsync(RequestContext context, string? bypass, string? single, List<string>? names, CancellationToken token)
        {
            string tenantId = context.TenantId!;
            List<FrontendContainer> all = await _Surface.TenantContainersAsync(tenantId, token).ConfigureAwait(false);
            List<FrontendContainer> candidates = new List<FrontendContainer>(all);
            candidates.AddRange(await RetiredAsync(_Surface, tenantId, all, token).ConfigureAwait(false));
            List<FrontendContainer> readable = await _Surface.PermittedAsync(context, bypass, candidates, ResourceTypeEnum.Snapshot, OperationTypeEnum.Read, false, token).ConfigureAwait(false);
            List<FrontendContainer> selected = new List<FrontendContainer>();
            foreach (FrontendContainer container in readable)
            {
                if (!String.IsNullOrEmpty(single) && !String.Equals(container.Name, single, StringComparison.Ordinal)) continue;
                if (names != null && !names.Contains(container.Name)) continue;
                selected.Add(container);
            }

            return selected;
        }

        /// <summary>
        /// <c>GET</c> and <c>DELETE /v1.0/snapshots/{id}</c>: the snapshot is read from the node first; its container must
        /// be one of the tenant's, live or deleted (otherwise 404), and the operation is authorized on it.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="id">Snapshot ID.</param>
        /// <param name="path">Path to forward.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        public async Task<GatewayDecision> ByIdAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, OperationScope scope, string id, string path, CancellationToken token)
        {
            BackendResult read = await _Surface.Node.SendAsync(HttpMethod.Get, "/v1.0/snapshots/" + Uri.EscapeDataString(id), null, "snapshot.read", token).ConfigureAwait(false);
            if (read.Outcome == BackendOutcomeEnum.NotFound) return NotFound(state, context, scope);
            if (read.Outcome == BackendOutcomeEnum.Unavailable) return _Surface.Error(state, context, 503, "BackendUnavailable", "The node did not answer.");
            if (!read.IsSuccess)
            {
                if (read.StatusCode >= 400 && read.StatusCode < 500) _Surface.AuditNotFound(context, scope, "The snapshot could not be read; the node answered " + read.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
                return _Surface.Answer(state, context, read.StatusCode, _Surface.Rewriter.RewriteJson(read.Body, state.Containers, false), null);
            }

            JsonObject? record = null;
            try
            {
                record = String.IsNullOrEmpty(read.Body) ? null : JsonNode.Parse(read.Body) as JsonObject;
            }
            catch (JsonException)
            {
                record = null;
            }

            if (record == null) return _Surface.Error(state, context, 502, "BadGateway", "The node's snapshot record could not be read.");
            string? backendName = RestPayload.GetString(record, "ContainerName");
            FrontendContainer? container = String.IsNullOrEmpty(backendName) ? null : await FindBackendAsync(_Surface, context.TenantId!, backendName, token).ConfigureAwait(false);
            if (container == null) return NotFound(state, context, scope);
            AuthorizationDecision decision = await _Surface.AuthorizeAsync(context, scope, container.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return _Surface.Denied(state, context, scope, decision);
            state.Target = state.Touch(container);
            state.Mode = RestRewriteModeEnum.Json;
            if (scope.RequestType == "SnapshotDeleteById")
            {
                state.AcceptedOwnership = PendingOwnership.Forget(OwnershipKindEnum.Snapshot, container, id);
                state.AcceptedAudit = AuditOf(context, scope.RequestType, container, id);
            }

            return _Surface.Forward(state, context, path, null, false);
        }

        private async Task<GatewayDecision> CloneAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, FrontendContainer source, string? snapshot, string path, CancellationToken token)
        {
            JsonObject? body;
            GatewayDecision? refusal = _Surface.ReadJson(gateway, state, context, out body);
            if (refusal != null) return refusal;
            return await CloneAsync(state, context, source, snapshot, path, body!, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a clone of <paramref name="source"/> as a new container of the tenant (the WebSocket form of the clone
        /// routes): the body's <c>Name</c> is a frontend name, provisioned as a container create, and the controller is
        /// asked to clone into its backend name. Warden answers the request itself.
        /// </summary>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="source">Source container, authorized for the clone's scope.</param>
        /// <param name="snapshot">Source snapshot name or ID, or null to clone the container as it is now.</param>
        /// <param name="body">The <c>CloneCreateRequest</c> body (<c>Name</c>, <c>KeepSnapshot</c>, <c>Wait</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision: the controller's clone record (202 or 201), or a refusal. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public Task<GatewayDecision> CloneAsync(RestRequestState state, RequestContext context, FrontendContainer source, string? snapshot, JsonObject body, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(body);
            return CloneAsync(state, context, source, snapshot, ClonePath(source, snapshot), body, token);
        }

        /// <summary>
        /// Create a clone of <paramref name="source"/> as a new container of the tenant, for a caller that builds its own
        /// answer (MCP). The caller authorized the clone's scope on the source and took its slot.
        /// </summary>
        /// <param name="context">Request.</param>
        /// <param name="source">Source container.</param>
        /// <param name="snapshot">Source snapshot name or ID, or null to clone the container as it is now.</param>
        /// <param name="body">The <c>CloneCreateRequest</c> body; <c>Name</c> is the new container's frontend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The provisioning result, and on success the controller's clone record (with backend names) and its status.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public async Task<(ContainerOperationResult Result, string? Body, int StatusCode)> ProvisionCloneAsync(RequestContext context, FrontendContainer source, string? snapshot, JsonObject body, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(body);
            return await ProvisionCloneAsync(context, source, snapshot, ClonePath(source, snapshot), body, token).ConfigureAwait(false);
        }

        private async Task<GatewayDecision> CloneAsync(RestRequestState state, RequestContext context, FrontendContainer source, string? snapshot, string path, JsonObject body, CancellationToken token)
        {
            string? name = RestPayload.GetString(body, "Name");
            if (String.IsNullOrEmpty(name)) return _Surface.Error(state, context, 400, "BadRequest", "Name (the new container's name) is required.");
            await state.TakeSlotAsync(token).ConfigureAwait(false);
            (ContainerOperationResult result, string? answer, int status) = await ProvisionCloneAsync(context, source, snapshot, path, body, token).ConfigureAwait(false);
            if (!result.IsSuccess || result.Container == null) return _Containers.Failure(state, context, result, ContainerProvisioningService.CreateScope);
            state.Touch(result.Container);
            return _Surface.Answer(state, context, status, _Surface.Rewriter.RewriteJson(answer, state.Containers, false), null);
        }

        private async Task<(ContainerOperationResult Result, string? Body, int StatusCode)> ProvisionCloneAsync(RequestContext context, FrontendContainer source, string? snapshot, string path, JsonObject body, CancellationToken token)
        {
            ContainerOperationResult result = await _Surface.Provisioning.CloneAsync(context, RestPayload.GetString(body, "Name") ?? String.Empty, async (backendName, cancel) =>
            {
                JsonObject sent = (JsonObject)body.DeepClone();
                RestPayload.Set(sent, "Name", backendName);
                return await _Surface.Node.SendAsync(HttpMethod.Post, path, RestPayload.ToText(sent), "snapshot.clone", cancel).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            if (!result.IsSuccess || result.Container == null) return (result, null, 0);
            FrontendContainer clone = result.Container;
            _Surface.Audit?.Post(CloneAudit(context, source, snapshot, clone, result.StatusCode));
            string? answer = result.Backend?.Body;
            if (String.IsNullOrEmpty(answer) || result.Backend == null || !result.Backend.IsSuccess)
            {
                // The node's answer was lost but the container exists: show the clone's own record.
                BackendResult read = await _Surface.Node.SendAsync(HttpMethod.Get, "/v1.0/containers/" + Uri.EscapeDataString(clone.BackendName) + "/clone", null, "snapshot.clone.read", token).ConfigureAwait(false);
                return (result, read.IsSuccess ? read.Body : null, 202);
            }

            return (result, answer, result.StatusCode);
        }

        private static string ClonePath(FrontendContainer source, string? snapshot)
        {
            string path = "/v1.0/containers/" + Uri.EscapeDataString(source.BackendName);
            return String.IsNullOrEmpty(snapshot) ? path + "/clone" : path + "/snapshots/" + Uri.EscapeDataString(snapshot) + "/clone";
        }

        /// <summary>
        /// Resolve a restore body's <c>TargetContainer</c> in the tenant's namespace, creating it when missing, authorize
        /// <paramref name="scope"/> on it, and rewrite it to the backend name. Without one, a deleted source container is
        /// refused (there is nothing to restore into).
        /// </summary>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The restore's classification.</param>
        /// <param name="body">The restore body, rewritten in place.</param>
        /// <param name="container">The snapshot's container.</param>
        /// <param name="snapshot">Snapshot name or ID.</param>
        /// <param name="retired">Whether the snapshot's container was deleted.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A refusal, or null to go on.</returns>
        public async Task<GatewayDecision?> RestoreTargetAsync(RestRequestState state, RequestContext context, OperationScope scope, JsonObject body, FrontendContainer container, string? snapshot, bool retired, CancellationToken token)
        {
            string? target = RestPayload.GetString(body, "TargetContainer");
            if (String.IsNullOrEmpty(target))
            {
                if (retired) return _Surface.Error(state, context, 400, "BadRequest", "The container was deleted: name a TargetContainer to restore into.");
                return null;
            }

            FrontendContainer? into = await _Surface.Namespace.ResolveAsync(context.TenantId!, target, token).ConfigureAwait(false);
            if (into == null)
            {
                (int status, string error, string message)? refused = await RestoreRefusalAsync(container, snapshot, body, token).ConfigureAwait(false);
                if (refused != null) return _Surface.Error(state, context, refused.Value.status, refused.Value.error, refused.Value.message);
                await state.TakeSlotAsync(token).ConfigureAwait(false);
                ContainerOperationResult created = await _Surface.Provisioning.CreateAsync(context, target, null, null, token).ConfigureAwait(false);
                if (!created.IsSuccess || created.Container == null) return _Containers.Failure(state, context, created, ContainerProvisioningService.CreateScope);
                into = created.Container;
            }

            AuthorizationDecision intoDecision = await _Surface.AuthorizeAsync(context, scope, into.Id, token).ConfigureAwait(false);
            if (!intoDecision.IsPermitted) return _Surface.Denied(state, context, scope, intoDecision);
            state.Touch(into);
            RestPayload.Set(body, "TargetContainer", into.BackendName);
            return null;
        }

        /// <summary>
        /// Why the node would refuse a restore, so that no empty target container is created for it: nothing is selected, or
        /// the snapshot does not exist or is not ready.
        /// </summary>
        /// <param name="container">The snapshot's container.</param>
        /// <param name="snapshot">Snapshot name or ID.</param>
        /// <param name="body">The restore body or arguments (names in any case).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Status, error code, and message, or null to go on.</returns>
        public async Task<(int Status, string Error, string Message)?> RestoreRefusalAsync(FrontendContainer container, string? snapshot, JsonObject body, CancellationToken token)
        {
            bool selected = RestPayload.GetBool(body, "All") || !String.IsNullOrEmpty(RestPayload.GetString(body, "Prefix"))
                || RestPayload.Get(body, "Keys") is JsonArray { Count: > 0 } || RestPayload.Get(body, "KeysBase64") is JsonArray { Count: > 0 };
            if (!selected) return (400, "BadRequest", "Name Keys, KeysBase64, or Prefix, or set All to restore every object.");
            if (String.IsNullOrEmpty(snapshot)) return (400, "BadRequest", "Name the snapshot.");
            BackendResult read = await _Surface.Node.SendAsync(HttpMethod.Get, "/v1.0/containers/" + Uri.EscapeDataString(container.BackendName) + "/snapshots/" + Uri.EscapeDataString(snapshot), null, "snapshot.read", token).ConfigureAwait(false);
            if (read.StatusCode == 404) return (404, "SnapshotNotFound", "Container '" + container.Name + "' has no snapshot '" + snapshot + "'.");
            if (!read.IsSuccess || String.IsNullOrEmpty(read.Body)) return null;
            string? state = JsonNode.Parse(read.Body) is JsonObject found ? RestPayload.GetString(found, "State") : null;
            if (state != null && !String.Equals(state, "Ready", StringComparison.OrdinalIgnoreCase)) return (409, "SnapshotNotReady", "Snapshot '" + snapshot + "' is not ready (" + state + ").");
            return null;
        }

        /// <summary>
        /// Whether a container of the tenant (found by <see cref="FindAsync"/>) is live rather than deleted.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="container">The container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when live.</returns>
        public async Task<bool> IsLiveAsync(string tenantId, FrontendContainer container, CancellationToken token)
        {
            FrontendContainer? live = await _Surface.Namespace.ResolveBackendAsync(tenantId, container.BackendName, token).ConfigureAwait(false);
            return live != null;
        }

        /// <summary>
        /// A snapshot's ID: <paramref name="snapshot"/> when it is one, else read from the controller by name.
        /// </summary>
        /// <param name="container">The snapshot's container.</param>
        /// <param name="snapshot">Snapshot name or ID, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The ID, or null when it cannot be found.</returns>
        public async Task<string?> SnapshotIdAsync(FrontendContainer container, string? snapshot, CancellationToken token)
        {
            if (String.IsNullOrEmpty(snapshot)) return null;
            if (snapshot.StartsWith("snp_", StringComparison.Ordinal)) return snapshot;
            BackendResult read = await _Surface.Node.SendAsync(HttpMethod.Get, "/v1.0/containers/" + Uri.EscapeDataString(container.BackendName) + "/snapshots/" + Uri.EscapeDataString(snapshot), null, "snapshot.read", token).ConfigureAwait(false);
            if (!read.IsSuccess || String.IsNullOrEmpty(read.Body)) return null;
            try
            {
                JsonObject? obj = JsonNode.Parse(read.Body) as JsonObject;
                return obj == null ? null : RestPayload.GetString(obj, "Id");
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private GatewayDecision NotFound(RestRequestState state, RequestContext context, OperationScope scope)
        {
            _Surface.AuditNotFound(context, scope, "The snapshot does not exist in the tenant.");
            return _Surface.Error(state, context, 404, "NotFound", "The snapshot does not exist.");
        }

        private void CapMax(JsonObject body)
        {
            int? max = RestPayload.GetInt(body, "MaxResults");
            if (max != null && max.Value > _Surface.Options.MaxListResults) RestPayload.Set(body, "MaxResults", _Surface.Options.MaxListResults);
        }

                private string? CapQuery(NameValueCollection query)
        {
            string? raw = query.Get("maxResults");
            int value;
            if (raw == null || !Int32.TryParse(raw, out value) || value <= _Surface.Options.MaxListResults) return null;
            Dictionary<string, string> replace = new Dictionary<string, string>(StringComparer.Ordinal);
            replace["maxResults"] = _Surface.Options.MaxListResults.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return RebuildQuery(query, replace);
        }

        private static string RebuildQuery(NameValueCollection query, Dictionary<string, string> replace)
        {
            StringBuilder sb = new StringBuilder();
            HashSet<string> done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string? key in query.AllKeys)
            {
                if (key == null) continue;
                string? replacement = null;
                foreach (KeyValuePair<string, string> pair in replace)
                {
                    if (String.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)) replacement = pair.Value;
                }

                if (replacement != null)
                {
                    if (done.Add(key) && replacement.Length > 0) Append(sb, key, replacement);
                    continue;
                }

                string[]? values = query.GetValues(key);
                if (values == null) continue;
                foreach (string value in values) Append(sb, key, value);
            }

            foreach (KeyValuePair<string, string> pair in replace)
            {
                if (!done.Contains(pair.Key) && pair.Value.Length > 0) Append(sb, pair.Key, pair.Value);
            }

            return sb.ToString();
        }

        private static void Append(StringBuilder sb, string key, string value)
        {
            if (sb.Length > 0) sb.Append('&');
            sb.Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
        }
    }
}
