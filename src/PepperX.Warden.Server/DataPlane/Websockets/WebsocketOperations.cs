namespace PepperX.Warden.Server.DataPlane.Websockets
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane.Rest;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;

    /// <summary>
    /// Decides one WebSocket request of a tenant connection (W11.2): authorizes it with the operation scope map (payload
    /// operations from their payload; anything unmapped is refused, D6), resolves the containers it names in the
    /// tenant's namespace (W7), and either answers it (container create, list, and delete, and every refusal) or
    /// builds the canonical envelope for the node with backend container names. The operations that have a REST twin
    /// with Warden-specific handling (container create, list, and delete, cross-container search, analytics, backups)
    /// run through the REST data plane's own code (W8), so both surfaces enforce the same rules. Thread-safe.
    /// </summary>
    public sealed class WebsocketOperations
    {
        /// <summary>
        /// The REST data plane's shared services.
        /// </summary>
        public RestSurface Surface { get; }

        private static readonly OperationScope _ObjectRead = OperationScopeMap.ClassifyWebSocket("ObjectRead");
        private readonly RestContainerApi _Containers;
        private readonly RestCollectionRoutes _Collections;
        private readonly RestSnapshotRoutes _Snapshots;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">The REST data plane's shared services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="surface"/> is null.</exception>
        public WebsocketOperations(RestSurface surface)
        {
            Surface = surface ?? throw new ArgumentNullException(nameof(surface));
            _Containers = new RestContainerApi(surface);
            _Collections = new RestCollectionRoutes(surface, _Containers);
            _Snapshots = new RestSnapshotRoutes(surface, _Containers);
        }

        /// <summary>
        /// Decide one request of a tenant connection.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="context">A fresh request context for this message, authenticated, with its tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The dispatch. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public async Task<WebsocketDispatch> DecideAsync(WebsocketRequest request, RequestContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(context);
            RestRequestState state = new RestRequestState();
            state.FrontendPath = "/";
            state.RequestType = request.Scope.RequestType;
            context.RequestType = request.Scope.RequestType;
            OperationScope scope = request.Scope;
            if (!scope.IsMapped)
            {
                AuthorizationDecision unmapped = await Surface.AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
                return Answer(state, Surface.Denied(state, context, OperationScopeMap.Unmapped, unmapped), null);
            }

            if (scope.Gate == OperationGateEnum.Authenticated)
            {
                WebsocketPending pending = Pending(request, state, RestRewriteModeEnum.None);
                if (request.Operation == "Unsubscribe")
                {
                    JsonObject? body = request.Body as JsonObject;
                    pending.UnsubscribeId = body == null ? null : RestPayload.GetString(body, "SubscriptionId");
                    if (body != null) WebsocketEnvelope.Canonicalize(body, "SubscriptionId");
                }

                return WebsocketDispatch.Send(WebsocketEnvelope.Canonical(request, null), pending);
            }

            if (scope.Gate == OperationGateEnum.SystemOnly)
            {
                AuthorizationDecision system = await Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
                if (!system.IsPermitted) return Answer(state, Surface.Denied(state, context, scope, system), null);
                state.AcceptedAudit = StorageChanges.NodeRecord(context, scope.RequestType, WebsocketEnvelope.StringOf(request.Key));
                if (FileHoldAudit.IsRelease(scope.RequestType))
                {
                    JsonObject? release = request.BodyObject();
                    if (release == null) return BadRequest("Body must be an object with an Id or a ClientId.");
                    state.AcceptedAudit = FileHoldAudit.Record(context, release);
                }

                return WebsocketDispatch.Send(WebsocketEnvelope.Canonical(request, request.Container), Pending(request, state, RestRewriteModeEnum.None));
            }

            switch (request.Operation)
            {
                case "ContainerCreate":
                    return await CreateAsync(request, state, context, scope, token).ConfigureAwait(false);
                case "ContainerList":
                case "ContainerEnumerate":
                    return await ListAsync(request, state, context, scope, token).ConfigureAwait(false);
                case "ContainerDelete":
                    return await DeleteAsync(request, state, context, scope, token).ConfigureAwait(false);
                case "SearchEnumerate":
                    return await SearchAsync(request, state, context, scope, token).ConfigureAwait(false);
                case "Subscribe":
                    return await SubscribeAsync(request, state, context, scope, token).ConfigureAwait(false);
                case "Analytics":
                    return await AnalyticsAsync(request, state, context, token).ConfigureAwait(false);
                case "BackupCreate":
                case "BackupList":
                    return await BackupCollectionAsync(request, state, context, scope, token).ConfigureAwait(false);
                case "BackupRead":
                case "BackupDelete":
                case "BackupRestore":
                    return await BackupByIdAsync(request, state, context, scope, token).ConfigureAwait(false);
                case "SnapshotList":
                    if (String.IsNullOrEmpty(request.Container)) return await SnapshotListAllAsync(request, state, context, scope, token).ConfigureAwait(false);
                    return await SnapshotAsync(request, state, context, scope, token).ConfigureAwait(false);
                case "SnapshotCreate":
                case "SnapshotRead":
                case "SnapshotObjectList":
                case "SnapshotObjectRead":
                case "SnapshotDelete":
                case "SnapshotRestore":
                case "SnapshotSpace":
                case "SnapshotScheduleList":
                case "SnapshotScheduleRead":
                case "CloneRead":
                case "ContainerLineage":
                    return await SnapshotAsync(request, state, context, scope, token).ConfigureAwait(false);
                case "CloneCreate":
                    return await CloneAsync(request, state, context, scope, token).ConfigureAwait(false);
            }

            if (scope.ResourceParameter == "container") return await ContainerOperationAsync(request, state, context, scope, token).ConfigureAwait(false);

            // A mapped operation Warden has no rewrite for is never forwarded (D6).
            AuthorizationDecision unknown = await Surface.AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
            return Answer(state, Surface.Denied(state, context, OperationScopeMap.Unmapped, unknown), null);
        }

        /// <summary>
        /// A refusal Warden builds itself, outside the operation flows: a 400 for an envelope that cannot be read.
        /// </summary>
        /// <param name="message">Message.</param>
        /// <returns>The dispatch. Never null.</returns>
        public static WebsocketDispatch BadRequest(string message)
        {
            return WebsocketDispatch.Answer(WebsocketEnvelope.Fail(400, "BadRequest", message), 400);
        }

        private static string? VersionIdOf(WebsocketRequest request)
        {
            JsonNode? node = request.VersionId;
            JsonObject? body = request.Body as JsonObject;
            if (node == null && body != null) node = RestPayload.Get(body, "VersionId");
            if (node == null) return null;
            return WebsocketEnvelope.StringOf(node) ?? node.ToJsonString();
        }

        private async Task<WebsocketDispatch> ContainerOperationAsync(WebsocketRequest request, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            string? name = request.Container;
            if (String.IsNullOrEmpty(name)) return BadRequest("Container is required.");
            string tenantId = context.TenantId!;
            if (scope.ResourceType == ResourceTypeEnum.ObjectVersion) VersionDeleteAudit.Add(context, VersionIdOf(request));

            List<OperationScope> scopes = new List<OperationScope>();
            ScriptingSettings? scripting = scope.IsPayloadDependent ? Surface.Scripts?.Current() : null;
            if (scope.IsPayloadDependent)
            {
                JsonObject? body = request.Body as JsonObject;
                if (body == null)
                {
                    scopes.Add(OperationScopeMap.Unmapped);
                }
                else if (request.Operation == "Command")
                {
                    WebsocketEnvelope.Canonicalize(body, "Command", "Arguments", "ArgumentEncoding", "Key", "KeyBase64");
                    scopes.Add(RestPayload.ClassifyCommand(body, scripting != null));
                }
                else
                {
                    WebsocketEnvelope.Canonicalize(body, "Commands", "Watch");
                    JsonArray? commands = RestPayload.Get(body, "Commands") as JsonArray;
                    if (commands != null)
                    {
                        foreach (JsonNode? item in commands)
                        {
                            JsonObject? entry = item as JsonObject;
                            if (entry != null) WebsocketEnvelope.Canonicalize(entry, "Command", "Arguments", "ArgumentEncoding", "Key", "KeyBase64");
                        }
                    }

                    scopes.AddRange(RestPayload.ClassifyTransaction(body, scripting != null));
                }

                foreach (OperationScope s in scopes)
                {
                    if (!s.IsMapped)
                    {
                        AuthorizationDecision unmapped = await Surface.AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
                        return Answer(state, Surface.Denied(state, context, OperationScopeMap.Unmapped, unmapped), null);
                    }
                }
            }
            else
            {
                scopes.Add(scope);

                // FP6: a rename that replaces its target also removes that target, so it needs Object:Delete too.
                if (String.Equals(request.Operation, "FileRename", StringComparison.Ordinal) && request.Body is JsonObject rename && RestPayload.GetBool(rename, "Replace"))
                {
                    scopes.Add(OperationScopeMap.FileRenameReplace);
                }
            }

            OperationScope? script = scripting == null ? null : RestScripts.ScopeOf(scopes);
            if (script != null) scopes.Add(OperationScopeMap.ScriptContainer);
            FrontendContainer? container = await Surface.Namespace.ResolveAsync(tenantId, name, token).ConfigureAwait(false);
            if (container == null)
            {
                if (scope.IsPayloadDependent && Writes(scopes) && ContainerNameRules.IsValidName(name))
                {
                    // The command interface creates its container on the first write, as REST and RESP do (W7.2).
                    ContainerOperationResult created = await Surface.Provisioning.CreateAsync(context, name, null, null, token).ConfigureAwait(false);
                    container = created.IsSuccess ? created.Container : null;
                    if (container == null && created.Outcome == ContainerOperationResultEnum.Conflict) container = await Surface.Namespace.ResolveAsync(tenantId, name, token).ConfigureAwait(false);
                    if (container == null) return Answer(state, _Containers.Failure(state, context, created, ContainerProvisioningService.CreateScope), null);
                }
                else
                {
                    AuthorizationDecision missing = await Surface.AuthorizeAsync(context, scopes[0], null, token).ConfigureAwait(false);
                    if (!missing.IsPermitted) return Answer(state, Surface.Denied(state, context, scopes[0], missing), null);
                    if (request.Operation == "ContainerExists")
                    {
                        JsonObject result = new JsonObject();
                        result["Exists"] = false;
                        return WebsocketDispatch.Answer(WebsocketEnvelope.Ok(200, result), 200);
                    }

                    return Answer(state, Surface.Error(state, context, 404, "NotFound", "The container does not exist."), null);
                }
            }

            int? respIndex = scope.ResourceType == ResourceTypeEnum.Container ? await Surface.RespIndexes.GetIndexAsync(tenantId, container.Id, token).ConfigureAwait(false) : null;
            state.Touch(container, respIndex);
            HashSet<string> checkedScopes = new HashSet<string>(StringComparer.Ordinal);
            foreach (OperationScope s in scopes)
            {
                if (!checkedScopes.Add(s.ResourceType + ":" + s.OperationType)) continue;
                AuthorizationDecision decision = await Surface.AuthorizeAsync(context, s, s.ResourceType == ResourceTypeEnum.Script ? null : container.Id, token).ConfigureAwait(false);
                if (!decision.IsPermitted) return Answer(state, Surface.Denied(state, context, s, decision), null);
            }

            if (scope.ResourceType == ResourceTypeEnum.ObjectVersion) state.VersionDeleteContext = context;
            await StorageChanges.LimitPoliciesAsync(Surface, state, context, request.Operation, container.TenantId, token).ConfigureAwait(false);
            if (request.Operation == StorageChanges.ProtectionUpdate)
            {
                JsonObject? change = request.BodyObject();
                if (change == null) return BadRequest("Body must be an object.");
                GatewayDecision? refusal = await StorageChanges.CheckProtectionAsync(Surface, state, context, container, change, token).ConfigureAwait(false);
                if (refusal != null) return Answer(state, refusal, null);
            }

            if (request.Operation == "ObjectList" || request.Operation == "ObjectEnumerate" || request.Operation == "ObjectVersionList")
            {
                JsonObject? body = request.BodyObject();
                if (body == null) return BadRequest("Body must be an enumeration query object.");
                RestPayload.Remove(body, "Containers");
                RestPayload.Remove(body, "Names");
                CapMax(body);
            }

            if (script != null)
            {
                state.Script = await Surface.Scripts!.ApplyAsync((JsonObject)request.Body!, request.Operation == "Transaction", context, container, script, scripting!, token).ConfigureAwait(false);
                if (state.Script == null)
                {
                    RestScripts.NotConfirmed(Surface, context, script);
                    return Answer(state, Surface.Error(state, context, 403, AuthorizationFailure.DeniedCode, RestScripts.UnavailableMessage), null);
                }
            }

            RestRewriteModeEnum mode = RestRewriteModeEnum.Json;
            if (request.Operation == "ObjectRead" || scope.IsPayloadDependent) mode = RestRewriteModeEnum.ErrorsOnly;
            RestSurface.Fill(state, context);
            return WebsocketDispatch.Send(WebsocketEnvelope.Canonical(request, container.BackendName), Pending(request, state, mode));
        }

        private async Task<WebsocketDispatch> CreateAsync(WebsocketRequest request, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            JsonObject? body = request.BodyObject();
            if (body == null) return BadRequest("Body must be an object with the container's Name.");
            GatewayDecision answer = await _Containers.CreateAsync(Gateway(context, "PUT", "/v1.0/containers", null, body), state, context, scope, token).ConfigureAwait(false);
            return Answer(state, answer, null);
        }

        private async Task<WebsocketDispatch> ListAsync(WebsocketRequest request, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            JsonObject? body = request.BodyObject();
            if (body == null) return BadRequest("Body must be an enumeration query object.");
            GatewayDecision answer = await _Containers.ListAsync(Gateway(context, "POST", "/v1.0/containers/enumerate", null, body), state, context, scope, token).ConfigureAwait(false);
            return Answer(state, answer, null);
        }

        private async Task<WebsocketDispatch> DeleteAsync(WebsocketRequest request, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            string? name = request.Container;
            if (String.IsNullOrEmpty(name)) return BadRequest("Container is required.");
            GatewayDecision answer = await _Containers.DeleteAsync(Gateway(context, "DELETE", "/v1.0/containers/" + Uri.EscapeDataString(name), null, null), state, context, scope, name, token).ConfigureAwait(false);
            JsonObject deleted = new JsonObject();
            deleted["Deleted"] = true;
            return Answer(state, answer, deleted);
        }

        private async Task<WebsocketDispatch> SearchAsync(WebsocketRequest request, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            JsonObject? body = request.BodyObject();
            if (body == null) return BadRequest("Body must be an enumeration query object.");
            GatewayDecision decision = await _Collections.SearchAsync(Gateway(context, "POST", "/v1.0/objects/enumerate", null, body), state, context, scope, token).ConfigureAwait(false);
            return Continue(request, state, decision, null);
        }

        private async Task<WebsocketDispatch> SubscribeAsync(WebsocketRequest request, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            AuthorizationDecision decision = await Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Answer(state, Surface.Denied(state, context, scope, decision), null);
            JsonObject? body = request.BodyObject();
            if (body == null) return BadRequest("Body must be an event filter object.");
            bool valid;
            List<string>? names = RestPayload.GetStrings(body, "Containers", out valid);
            if (!valid) return BadRequest("Containers must be an array of strings.");

            List<FrontendContainer> all = await Surface.TenantContainersAsync(context.TenantId!, token).ConfigureAwait(false);
            List<FrontendContainer> readable = await Surface.PermittedAsync(context, decision.Bypass, all, ResourceTypeEnum.Object, OperationTypeEnum.Read, false, token).ConfigureAwait(false);
            List<FrontendContainer> selected = new List<FrontendContainer>();
            if (names == null || names.Count == 0)
            {
                selected = readable;
                if (selected.Count == 0) return Answer(state, Surface.DeniedNone(state, context, _ObjectRead, "the caller can read no container to subscribe to"), null);
            }
            else
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string name in names)
                {
                    if (!seen.Add(name)) continue;
                    FrontendContainer? found = Find(readable, name);
                    if (found == null)
                    {
                        if (Find(all, name) == null) return Answer(state, Surface.Error(state, context, 404, "NotFound", "The container does not exist."), null);
                        return Answer(state, Surface.DeniedNone(state, context, _ObjectRead, "the caller cannot read a named container"), null);
                    }

                    selected.Add(found);
                }
            }

            JsonArray backends = new JsonArray();
            foreach (FrontendContainer container in selected)
            {
                state.Touch(container);
                backends.Add(container.BackendName);
            }

            RestPayload.Set(body, "Containers", backends);
            WebsocketEnvelope.Canonicalize(body, "KeyPrefix", "EventTypes", "ValueTypes");
            RestSurface.Fill(state, context);
            WebsocketPending pending = Pending(request, state, RestRewriteModeEnum.Json);
            pending.Subscription = new WebsocketSubscription(selected);
            return WebsocketDispatch.Send(WebsocketEnvelope.Canonical(request, null), pending);
        }

        private async Task<WebsocketDispatch> AnalyticsAsync(WebsocketRequest request, RestRequestState state, RequestContext context, CancellationToken token)
        {
            JsonObject? body = request.BodyObject();
            if (body == null) return BadRequest("Body must be an object naming the View.");
            WebsocketEnvelope.Canonicalize(body, "View", "Container", "Containers");
            string? view = RestPayload.GetString(body, "View");
            OperationScope scope = OperationScopeMap.ClassifyAnalyticsView(view);
            state.RequestType = scope.RequestType;
            context.RequestType = scope.RequestType;
            if (!scope.IsMapped)
            {
                AuthorizationDecision unmapped = await Surface.AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
                return Answer(state, Surface.Denied(state, context, OperationScopeMap.Unmapped, unmapped), null);
            }

            if (scope.Gate == OperationGateEnum.SystemOnly)
            {
                AuthorizationDecision system = await Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
                if (!system.IsPermitted) return Answer(state, Surface.Denied(state, context, scope, system), null);
                return WebsocketDispatch.Send(WebsocketEnvelope.Canonical(request, null), Pending(request, state, RestRewriteModeEnum.None));
            }

            string? single;
            string? many;
            string? problem = AnalyticsNames(body, out single, out many);
            if (problem != null) return BadRequest(problem);
            StringBuilder query = new StringBuilder();
            if (!String.IsNullOrEmpty(single)) query.Append("container=").Append(Uri.EscapeDataString(single));
            if (!String.IsNullOrEmpty(many))
            {
                if (query.Length > 0) query.Append('&');
                query.Append("containers=").Append(Uri.EscapeDataString(many));
            }

            string path = "/v1.0/admin/analytics/" + Uri.EscapeDataString(view ?? String.Empty);
            GatewayDecision decision = await _Collections.AnalyticsAsync(Gateway(context, "GET", path, query.ToString(), null), state, context, scope, path, token).ConfigureAwait(false);
            if (decision.Kind != GatewayDecisionKindEnum.Continue) return Answer(state, decision, null);

            // The REST flow put the authorized backend names in its query; carry them into the body.
            GatewayDecisionContext rewritten = new GatewayDecisionContext { QueryString = decision.RewriteQuery ?? String.Empty };
            NameValueCollection names = RestSurface.Query(rewritten);
            string? backendSingle = names.Get("container");
            string? backendMany = names.Get("containers");
            if (String.IsNullOrEmpty(backendSingle)) RestPayload.Remove(body, "Container");
            else RestPayload.Set(body, "Container", backendSingle);
            JsonArray list = new JsonArray();
            if (!String.IsNullOrEmpty(backendMany))
            {
                foreach (string backend in backendMany.Split(',', StringSplitOptions.RemoveEmptyEntries)) list.Add(backend);
            }

            RestPayload.Set(body, "Containers", list);
            return WebsocketDispatch.Send(WebsocketEnvelope.Canonical(request, null), Pending(request, state, RestRewriteModeEnum.Json));
        }

        private async Task<WebsocketDispatch> BackupCollectionAsync(WebsocketRequest request, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            JsonObject? body = request.BodyObject();
            if (body == null) return BadRequest("Body must be an object.");

            // PepperX takes the envelope's Container when the body names none.
            if (RestPayload.Get(body, "Container") == null && !String.IsNullOrEmpty(request.Container)) RestPayload.Set(body, "Container", request.Container);
            GatewayDecision decision;
            if (request.Operation == "BackupCreate")
            {
                decision = await _Collections.BackupCreateAsync(Gateway(context, "POST", "/v1.0/backups", null, body), state, context, scope, token).ConfigureAwait(false);
            }
            else
            {
                if (RestPayload.Get(body, "MaxResults") == null) RestPayload.Set(body, "MaxResults", 100);
                decision = await _Collections.BackupListAsync(Gateway(context, "POST", "/v1.0/backups/enumerate", null, body), state, context, scope, token).ConfigureAwait(false);
            }

            request.Container = null;
            return Continue(request, state, decision, null);
        }

        private async Task<WebsocketDispatch> BackupByIdAsync(WebsocketRequest request, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            string? id = WebsocketEnvelope.StringOf(request.Key);
            if (String.IsNullOrEmpty(id)) return BadRequest("Key (the backup id) is required.");
            string path = "/v1.0/backups/" + Uri.EscapeDataString(id);
            string method = "GET";
            JsonObject? body = null;
            if (request.Operation != "BackupRestore") request.Body = null;
            if (request.Operation == "BackupDelete")
            {
                method = "DELETE";
            }
            else if (request.Operation == "BackupRestore")
            {
                method = "POST";
                path += "/restore";
                body = request.BodyObject();
                if (body == null) return BadRequest("Body must be an object.");
                WebsocketEnvelope.Canonicalize(body, "TargetContainer", "SourceContainer", "ClearTarget");
            }

            GatewayDecision decision = await _Collections.BackupByIdAsync(Gateway(context, method, path, null, body), state, context, scope, id, path, token).ConfigureAwait(false);
            request.Container = null;
            return Continue(request, state, decision, null);
        }

        private async Task<WebsocketDispatch> SnapshotAsync(WebsocketRequest request, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            string? name = request.Container;
            if (String.IsNullOrEmpty(name)) return BadRequest("Container is required.");
            string tenantId = context.TenantId!;

            // A snapshot outlives its container: the operations that read, delete, or restore snapshots also take the name
            // of one the tenant deleted, as their REST routes do.
            FrontendContainer? container = await RestSnapshotRoutes.FindAsync(Surface, tenantId, name, scope.RequestType, request.Snapshot, token).ConfigureAwait(false);
            AuthorizationDecision decision = await Surface.AuthorizeAsync(context, scope, container?.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Answer(state, Surface.Denied(state, context, scope, decision), null);
            if (container == null)
            {
                Surface.AuditNotFound(context, scope, "The container does not exist.");
                return Answer(state, Surface.Error(state, context, 404, "NotFound", "The container does not exist."), null);
            }

            state.Target = state.Touch(container);
            switch (request.Operation)
            {
                case "SnapshotList":
                case "SnapshotObjectList":
                case "SnapshotScheduleList":
                    {
                        JsonObject? body = request.BodyObject();
                        if (body == null) return BadRequest("Body must be an object.");
                        CapMax(body);
                        if (request.Operation == "SnapshotList")
                        {
                            // The name may have had containers before this one: their snapshots are listed with its own.
                            List<FrontendContainer> named = await _Snapshots.SelectAsync(context, decision.Bypass, name, null, token).ConfigureAwait(false);
                            if (named.Count > 1 && named.Count <= 1000) return await SnapshotListOfAsync(state, context, body, named, token).ConfigureAwait(false);
                        }

                        break;
                    }

                case "SnapshotCreate":
                    {
                        JsonObject? body = request.Body as JsonObject;
                        state.AcceptedAudit = RestSnapshotRoutes.AuditOf(context, "SnapshotCreate", container, body == null ? null : RestPayload.GetString(body, "Name"));
                        state.AcceptedOwnership = PendingOwnership.Record(OwnershipKindEnum.Snapshot, container, "Id");
                        break;
                    }

                case "SnapshotDelete":
                    {
                        string? ambiguous = await RestSnapshotRoutes.AmbiguousDeleteAsync(Surface, tenantId, name, scope.RequestType, request.Snapshot, token).ConfigureAwait(false);
                        if (ambiguous != null) return Answer(state, Surface.Error(state, context, 409, "Conflict", ambiguous), null);
                        string? id = await _Snapshots.SnapshotIdAsync(container, request.Snapshot, token).ConfigureAwait(false);
                        if (id != null) state.AcceptedOwnership = PendingOwnership.Forget(OwnershipKindEnum.Snapshot, container, id);
                        state.AcceptedAudit = RestSnapshotRoutes.AuditOf(context, "SnapshotDelete", container, request.Snapshot);
                        break;
                    }

                case "SnapshotRestore":
                    {
                        JsonObject? body = request.BodyObject();
                        if (body == null) return BadRequest("Body must be an object.");
                        WebsocketEnvelope.Canonicalize(body, "Keys", "KeysBase64", "Prefix", "All", "TargetContainer", "Overwrite");
                        bool retired = !await _Snapshots.IsLiveAsync(tenantId, container, token).ConfigureAwait(false);
                        GatewayDecision? refusal = await _Snapshots.RestoreTargetAsync(state, context, scope, body, container, request.Snapshot, retired, token).ConfigureAwait(false);
                        if (refusal != null) return Answer(state, refusal, null);
                        state.AcceptedAudit = RestSnapshotRoutes.AuditOf(context, "SnapshotRestore", container, request.Snapshot);
                        break;
                    }

                case "CloneRead":
                case "ContainerLineage":
                    {
                        // Clone and lineage records name other containers: the tenant's own by their frontend names, any
                        // other is hidden by the rewriter.
                        List<FrontendContainer> all = await Surface.TenantContainersAsync(tenantId, token).ConfigureAwait(false);
                        foreach (FrontendContainer c in all) state.Touch(c);
                        foreach (FrontendContainer c in await RestSnapshotRoutes.RetiredAsync(Surface, tenantId, all, token).ConfigureAwait(false)) state.Touch(c);
                        break;
                    }
            }

            RestRewriteModeEnum mode = request.Operation == "SnapshotObjectRead" ? RestRewriteModeEnum.ErrorsOnly : RestRewriteModeEnum.Json;
            RestSurface.Fill(state, context);
            return WebsocketDispatch.Send(WebsocketEnvelope.Canonical(request, container.BackendName), Pending(request, state, mode));
        }

        private async Task<WebsocketDispatch> CloneAsync(WebsocketRequest request, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            string? name = request.Container;
            if (String.IsNullOrEmpty(name)) return BadRequest("Container is required.");

            // With a Snapshot it is a clone of that snapshot (POST .../snapshots/{s}/clone), without one of the container now
            // (POST .../clone); Warden provisions the new container and answers itself, as for those routes.
            string? snapshot = String.IsNullOrEmpty(request.Snapshot) ? null : request.Snapshot;
            if (snapshot != null)
            {
                scope = OperationScopeMap.CloneFromSnapshot;
                state.RequestType = scope.RequestType;
                context.RequestType = scope.RequestType;
            }

            FrontendContainer? container = await RestSnapshotRoutes.FindAsync(Surface, context.TenantId!, name, scope.RequestType, snapshot, token).ConfigureAwait(false);
            AuthorizationDecision decision = await Surface.AuthorizeAsync(context, scope, container?.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Answer(state, Surface.Denied(state, context, scope, decision), null);
            if (container == null)
            {
                Surface.AuditNotFound(context, scope, "The container does not exist.");
                return Answer(state, Surface.Error(state, context, 404, "NotFound", "The container does not exist."), null);
            }

            state.Target = state.Touch(container);
            JsonObject? body = request.BodyObject();
            if (body == null) return BadRequest("Body must be an object with the new container's Name.");
            WebsocketEnvelope.Canonicalize(body, "Name", "KeepSnapshot", "Wait");
            GatewayDecision answer = await _Snapshots.CloneAsync(state, context, container, snapshot, body, token).ConfigureAwait(false);
            return Answer(state, answer, null);
        }

        private async Task<WebsocketDispatch> SnapshotListAllAsync(WebsocketRequest request, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            // The node's SnapshotList without a Container lists every container's snapshots with no filter, so Warden
            // answers from the node's REST list filtered to the containers whose snapshots the caller may read.
            AuthorizationDecision decision = await Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Answer(state, Surface.Denied(state, context, scope, decision), null);
            JsonObject? body = request.BodyObject();
            if (body == null) return BadRequest("Body must be an object.");
            List<FrontendContainer> selected = await _Snapshots.SelectAsync(context, decision.Bypass, null, null, token).ConfigureAwait(false);
            if (selected.Count > 1000) return Answer(state, Surface.Error(state, context, 400, "TooManyContainers", "The list would span more than 1000 containers; name one in Container."), null);
            CapMax(body);
            return await SnapshotListOfAsync(state, context, body, selected, token).ConfigureAwait(false);
        }

        private async Task<WebsocketDispatch> SnapshotListOfAsync(RestRequestState state, RequestContext context, JsonObject body, List<FrontendContainer> selected, CancellationToken token)
        {
            foreach (FrontendContainer container in selected) state.Touch(container);
            string query = Mcp.McpToolRouter.SnapshotListQuery(selected, RestPayload.GetInt(body, "MaxResults"), RestPayload.GetString(body, "ContinuationToken"), RestPayload.GetString(body, "Kind"));
            BackendResult read = await Surface.Node.SendAsync(HttpMethod.Get, "/v1.0/snapshots?" + query, null, "snapshot.list", token).ConfigureAwait(false);
            if (read.Outcome == BackendOutcomeEnum.Unavailable) return Answer(state, Surface.Error(state, context, 503, "BackendUnavailable", "The node did not answer."), null);
            string text = Surface.Rewriter.RewriteJson(read.Body, state.Containers, read.IsSuccess);
            return Answer(state, Surface.Answer(state, context, read.StatusCode, text, null), null);
        }

        private WebsocketDispatch Continue(WebsocketRequest request, RestRequestState state, GatewayDecision decision, JsonNode? emptyResult)
        {
            if (decision.Kind != GatewayDecisionKindEnum.Continue) return Answer(state, decision, emptyResult);
            if (decision.ReplacementBody != null)
            {
                JsonNode? replaced = RestPayload.ParseObject(decision.ReplacementBody);
                if (replaced == null) return WebsocketDispatch.Answer(WebsocketEnvelope.Fail(500, "InternalError", "The request could not be processed."), 500);
                request.Body = replaced;
            }

            return WebsocketDispatch.Send(WebsocketEnvelope.Canonical(request, request.Container), Pending(request, state, state.Mode));
        }

        private WebsocketDispatch Answer(RestRequestState state, GatewayDecision decision, JsonNode? emptyResult)
        {
            JsonObject envelope = WebsocketEnvelope.FromAnswer(decision, emptyResult);
            int status = decision.ResponseStatusCode;

            // Warden's own answers are built from frontend names; rewrite them anyway so nothing backend-shaped leaves.
            JsonNode? result = envelope["Result"];
            if (result != null) envelope["Result"] = Rewrite(result, state.Containers, false);
            JsonNode? error = envelope["Error"];
            if (error != null) envelope["Error"] = Rewrite(error, state.Containers, false);
            return WebsocketDispatch.Answer(envelope, status);
        }

        /// <summary>
        /// Rewrite a JSON value's backend container names to the tenant's (W8.4's rewriter).
        /// </summary>
        /// <param name="node">The value.</param>
        /// <param name="containers">Backend name to the tenant's view.</param>
        /// <param name="dropUnmapped">Drop list rows that name another container.</param>
        /// <returns>The rewritten value, or <paramref name="node"/> when nothing changed.</returns>
        public JsonNode? Rewrite(JsonNode? node, IReadOnlyDictionary<string, RestContainerRef> containers, bool dropUnmapped)
        {
            if (node == null) return null;
            string text = node.ToJsonString();
            string rewritten = Surface.Rewriter.RewriteJson(text, containers, dropUnmapped);
            if (ReferenceEquals(rewritten, text)) return node;
            return JsonNode.Parse(rewritten);
        }

        private static WebsocketPending Pending(WebsocketRequest request, RestRequestState state, RestRewriteModeEnum mode)
        {
            state.Mode = mode;
            return new WebsocketPending(request.ClientRequestId, request.Operation, state);
        }

        private static GatewayDecisionContext Gateway(RequestContext context, string method, string path, string? query, JsonObject? body)
        {
            byte[] bytes = body == null ? Array.Empty<byte>() : RestPayload.ToBytes(body);
            return new GatewayDecisionContext
            {
                RequestId = context.RequestId,
                TraceId = context.TraceId,
                ListenerId = DataPlaneIds.WebsocketListener,
                HandlerKey = DataPlaneIds.WebsocketHandler,
                Method = method,
                Path = path,
                QueryString = query ?? String.Empty,
                ClientIp = context.SourceIp,
                ContentLength = bytes.Length,
                BodyState = body == null ? GatewayBodyStateEnum.None : GatewayBodyStateEnum.Buffered,
                Body = bytes
            };
        }

        private void CapMax(JsonObject body)
        {
            int? max = RestPayload.GetInt(body, "MaxResults");
            if (max != null && max.Value > Surface.Options.MaxListResults) RestPayload.Set(body, "MaxResults", Surface.Options.MaxListResults);
        }

        private static string? AnalyticsNames(JsonObject body, out string? single, out string? many)
        {
            single = null;
            many = null;
            JsonNode? one = RestPayload.Get(body, "Container");
            if (one != null)
            {
                JsonArray? array = one as JsonArray;
                if (array != null)
                {
                    if (array.Count > 1) return "Container names one container; use Containers for several.";
                    if (array.Count == 1) single = WebsocketEnvelope.StringOf(array[0]);
                    if (array.Count == 1 && single == null) return "Container must be a string.";
                }
                else
                {
                    single = WebsocketEnvelope.StringOf(one);
                    if (single == null) return "Container must be a string.";
                }
            }

            JsonNode? several = RestPayload.Get(body, "Containers");
            if (several != null)
            {
                JsonArray? array = several as JsonArray;
                if (array == null)
                {
                    many = WebsocketEnvelope.StringOf(several);
                    if (many == null) return "Containers must be an array of strings or a comma-separated string.";
                }
                else
                {
                    List<string> names = new List<string>();
                    foreach (JsonNode? item in array)
                    {
                        string? name = WebsocketEnvelope.StringOf(item);
                        if (name == null) return "Containers must be an array of strings or a comma-separated string.";
                        names.Add(name);
                    }

                    many = String.Join(",", names);
                }
            }

            return null;
        }

        private static bool Writes(List<OperationScope> scopes)
        {
            foreach (OperationScope s in scopes)
            {
                if (s.OperationType != OperationTypeEnum.Read) return true;
            }

            return false;
        }

        private static FrontendContainer? Find(List<FrontendContainer> containers, string name)
        {
            foreach (FrontendContainer container in containers)
            {
                if (String.Equals(container.Name, name, StringComparison.Ordinal)) return container;
            }

            return null;
        }
    }
}
