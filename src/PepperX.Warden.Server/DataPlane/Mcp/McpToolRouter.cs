namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text.Json;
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
    using PepperX.Warden.Server.Serialization;

    /// <summary>
    /// Routes one <c>tools/call</c> of a caller with a tenant (W10.2): every container argument is resolved in the
    /// caller's namespace (W7) and authorized (W5), then rewritten to the backend name; command and transaction payloads
    /// are classified from their commands; container create, delete, and list are answered by Warden through the
    /// namespace; <c>pepperx_search</c>, analytics, and backup lists are narrowed to the containers the caller may use;
    /// backups by ID are checked against the backup's container. The node never sees a frontend name, and a refusal is
    /// a JSON-RPC error (authorization) or a tool error (a missing container), never a forward. Thread-safe.
    /// </summary>
    public sealed class McpToolRouter
    {
        private const int _MaxNames = 1000;
        private static readonly HashSet<string> _ListArguments = new HashSet<string>(StringComparer.Ordinal) { "prefix", "names", "maxResults", "continuationToken" };
        private readonly RestSurface _Surface;
        private readonly RestContainerApi _Containers;
        private readonly RestSnapshotRoutes _Snapshots;
        private readonly WardenSerializer _Serializer = new WardenSerializer();

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">Shared data plane services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="surface"/> is null.</exception>
        public McpToolRouter(RestSurface surface)
        {
            _Surface = surface ?? throw new ArgumentNullException(nameof(surface));
            _Containers = new RestContainerApi(surface);
            _Snapshots = new RestSnapshotRoutes(surface, _Containers);
        }

        /// <summary>
        /// Route one tool call. The call's arguments are rewritten in place when it is forwarded.
        /// </summary>
        /// <param name="message">The <c>tools/call</c> request, with its tool mapped and its arguments an object.</param>
        /// <param name="scope">The tool's classification.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">The authenticated request, with its tenant.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The outcome. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public async Task<McpOutcome> RouteAsync(McpMessage message, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(message);
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(context);
            JsonObject args = message.Arguments!;
            switch (message.ToolName)
            {
                case "pepperx_container_create":
                    return await CreateAsync(message, args, scope, state, context, token).ConfigureAwait(false);
                case "pepperx_container_delete":
                    return await DeleteAsync(message, args, scope, state, context, token).ConfigureAwait(false);
                case "pepperx_container_list":
                case "pepperx_container_enumerate":
                    return await ListAsync(message, args, scope, state, context, token).ConfigureAwait(false);
                case "pepperx_search":
                    return await SearchAsync(message, args, scope, state, context, token).ConfigureAwait(false);
                case "pepperx_analytics":
                    return await AnalyticsAsync(message, args, state, context, token).ConfigureAwait(false);
                case "pepperx_backup_create":
                    return await BackupCreateAsync(message, args, scope, state, context, token).ConfigureAwait(false);
                case "pepperx_backup_list":
                    return await BackupListAsync(message, args, scope, state, context, token).ConfigureAwait(false);
                case "pepperx_backup_read":
                case "pepperx_backup_delete":
                case "pepperx_backup_restore":
                    return await BackupByIdAsync(message, args, scope, state, context, token).ConfigureAwait(false);
                case "pepperx_snapshot_list":
                    if (String.IsNullOrEmpty(RestPayload.GetString(args, "container"))) return await SnapshotListAllAsync(message, args, scope, state, context, token).ConfigureAwait(false);
                    return await SnapshotToolAsync(message, args, scope, state, context, token).ConfigureAwait(false);
                case "pepperx_snapshot_create":
                case "pepperx_snapshot_read":
                case "pepperx_snapshot_object_list":
                case "pepperx_snapshot_object_read":
                case "pepperx_snapshot_delete":
                case "pepperx_snapshot_restore":
                case "pepperx_snapshot_space":
                case "pepperx_snapshot_schedule_list":
                case "pepperx_snapshot_schedule_read":
                case "pepperx_clone_read":
                case "pepperx_container_lineage":
                    return await SnapshotToolAsync(message, args, scope, state, context, token).ConfigureAwait(false);
                case "pepperx_clone_create":
                    return await CloneToolAsync(message, args, scope, state, context, token).ConfigureAwait(false);
            }

            if (String.Equals(scope.ResourceParameter, "container", StringComparison.Ordinal)) return await ContainerToolAsync(message, args, scope, state, context, token).ConfigureAwait(false);

            // A mapped tool Warden has no rewrite for: never forwarded (D6).
            AuthorizationDecision unknown = await AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
            return Denied(message, context, OperationScopeMap.Unmapped, unknown);
        }

        /// <summary>
        /// A JSON-RPC error for an authorization denial, with Warden's failure body as its data.
        /// </summary>
        /// <param name="message">The request.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The operation refused.</param>
        /// <param name="decision">The denial.</param>
        /// <returns>The outcome. Never null.</returns>
        public McpOutcome Denied(McpMessage message, RequestContext context, OperationScope scope, AuthorizationDecision decision)
        {
            ArgumentNullException.ThrowIfNull(message);
            ErrorResponse error = AuthorizationFailure.Build(context, scope, decision);
            JsonNode? data = JsonNode.Parse(_Serializer.SerializeJson(error));
            string text = AuthorizationFailure.StatusCode(context, decision) == 404 ? "Not found." : "The request is not permitted.";
            return McpOutcome.Answer(McpJsonRpc.Error(message.Id, McpErrorCodes.Forbidden, text, data));
        }

        private Task<AuthorizationDecision> AuthorizeAsync(RequestContext context, OperationScope scope, string? resourceId, CancellationToken token)
        {
            return _Surface.AuthorizeAsync(context, scope, resourceId, context.Protocol, token);
        }

        private static McpOutcome ToolResult(McpMessage message, JsonNode structured)
        {
            return McpOutcome.Answer(McpJsonRpc.Result(message.Id, McpJsonRpc.ToolResult(structured)));
        }

        private static string Arguments(McpMessage message)
        {
            // The node's (Voltaic's) prefix for an argument validation message, so Warden's own checks read the same.
            return "Tool '" + (message.ToolName ?? String.Empty) + "' arguments";
        }

        private static string Missing(McpMessage message, string property)
        {
            return Arguments(message) + " is missing required property '" + property + "'.";
        }

        private static McpOutcome ToolError(McpMessage message, string? error, string text)
        {
            return McpOutcome.Answer(McpJsonRpc.Result(message.Id, McpJsonRpc.ToolError(error, text)));
        }

        private McpOutcome Failure(McpMessage message, McpRequestState state, RequestContext context, ContainerOperationResult result, OperationScope scope)
        {
            if (result.Outcome == ContainerOperationResultEnum.Denied && result.Decision != null) return Denied(message, context, scope, result.Decision);
            if (result.Container != null) state.Touch(result.Container, result.RespIndex);
            string? nodeBody = result.Backend?.Body;
            if (result.Outcome == ContainerOperationResultEnum.BackendRejected && !String.IsNullOrEmpty(nodeBody))
            {
                return ToolError(message, result.Error, _Surface.Rewriter.RewriteText(nodeBody, state.Containers));
            }

            if (result.Outcome == ContainerOperationResultEnum.NotFound) _Surface.AuditNotFound(context, scope, result.Message);
            return ToolError(message, result.Error ?? "Error", result.Message);
        }

        private McpOutcome NotFound(McpMessage message, RequestContext context, string text)
        {
            _Surface.AuditNotFound(context, null, text);
            return ToolError(message, "NotFound", text);
        }

        private async Task<McpOutcome> CreateAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            string? name = RestPayload.GetString(args, "name") ?? RestPayload.GetString(args, "container");
            if (String.IsNullOrEmpty(name)) return ToolError(message, "BadRequest", Missing(message, "name"));
            JsonObject body = new JsonObject();
            JsonNode? tags = RestPayload.Get(args, "tags");
            if (tags != null) body["Tags"] = tags.DeepClone();
            JsonNode? ttl = RestPayload.Get(args, "defaultTtlSeconds");
            if (ttl != null) body["DefaultTtlSeconds"] = ttl.DeepClone();
            // The rest of a batch may be forwarded.
            if (state.IsBatch) await state.TakeSlotAsync(token).ConfigureAwait(false);
            ContainerOperationResult created = await _Surface.Provisioning.CreateAsync(context, name, RestPayload.ToText(body), scope, token).ConfigureAwait(false);
            if (!created.IsSuccess || created.Container == null) return Failure(message, state, context, created, scope);
            state.Touch(created.Container);
            string json = _Containers.ContainerJson(created.Backend?.Body, created.Container, null, state);
            return ToolResult(message, JsonNode.Parse(json)!);
        }

        private async Task<McpOutcome> DeleteAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            string? name = RestPayload.GetString(args, "container");
            if (String.IsNullOrEmpty(name)) return ToolError(message, "BadRequest", Missing(message, "container"));
            JsonValue? forceValue = RestPayload.Get(args, "force") as JsonValue;
            bool force = forceValue != null && forceValue.GetValueKind() == JsonValueKind.True;
            FrontendContainer? existing = await _Surface.Namespace.ResolveAsync(context.TenantId!, name, token).ConfigureAwait(false);
            if (existing != null) state.Touch(existing);
            // The rest of a batch may be forwarded.
            if (state.IsBatch) await state.TakeSlotAsync(token).ConfigureAwait(false);
            ContainerOperationResult deleted = await _Surface.Provisioning.DeleteAsync(context, name, force, scope, token).ConfigureAwait(false);
            if (!deleted.IsSuccess) return Failure(message, state, context, deleted, scope);
            JsonObject result = new JsonObject();
            result["Deleted"] = true;
            return ToolResult(message, result);
        }

        private async Task<McpOutcome> ListAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            AuthorizationDecision decision = await AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(message, context, scope, decision);
            foreach (KeyValuePair<string, JsonNode?> property in args)
            {
                if (!_ListArguments.Contains(property.Key)) return ToolError(message, "BadRequest", Arguments(message) + " has unexpected property '" + property.Key + "'; the schema does not allow additional properties.");
            }

            ContainerListQuery query = new ContainerListQuery();
            string? problem = query.FromBody(args, _Surface.Options.MaxListResults);
            if (problem != null) return ToolError(message, "BadRequest", problem);
            ContainerListPage page = await _Containers.ListPageAsync(state, context, decision, query, token).ConfigureAwait(false);
            if (page.Page == null) return ToolError(message, page.Error, page.Message ?? "The list could not be built.");
            return ToolResult(message, page.Page);
        }

        private async Task<McpOutcome> SearchAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            AuthorizationDecision decision = await AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(message, context, scope, decision);
            bool valid;
            List<string>? names = RestPayload.GetStrings(args, "containers", out valid);
            if (!valid) return ToolError(message, "BadRequest", Arguments(message) + ".containers must be a JSON array of strings.");
            if (names != null && names.Count > _MaxNames) return ToolError(message, "BadRequest", Arguments(message) + ".containers must contain at most " + _MaxNames + " items.");
            List<FrontendContainer> all = await _Surface.TenantContainersAsync(context.TenantId!, token).ConfigureAwait(false);
            List<FrontendContainer> readable = await _Surface.PermittedAsync(context, decision.Bypass, all, ResourceTypeEnum.Object, OperationTypeEnum.Read, false, token).ConfigureAwait(false);
            List<FrontendContainer> selected = ContainerSelection.Select(readable, names);
            if (selected.Count == 0) return Denied(message, context, scope, _Surface.RecordDenial(context, scope, "the caller can read none of the named containers"));
            if (selected.Count > _MaxNames) return ToolError(message, "TooManyContainers", "The search would span more than 1000 containers; name at most 1000 in containers.");
            RestPayload.Set(args, "containers", Backends(state, selected));
            CapMax(args);
            return McpOutcome.Send(McpReplyPlanEnum.Json);
        }

        private async Task<McpOutcome> AnalyticsAsync(McpMessage message, JsonObject args, McpRequestState state, RequestContext context, CancellationToken token)
        {
            OperationScope view = OperationScopeMap.ClassifyAnalyticsView(RestPayload.GetString(args, "view"));
            if (!view.IsMapped)
            {
                AuthorizationDecision unmapped = await AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
                return Denied(message, context, OperationScopeMap.Unmapped, unmapped);
            }

            if (view.Gate == OperationGateEnum.SystemOnly)
            {
                AuthorizationDecision system = await AuthorizeAsync(context, view, null, token).ConfigureAwait(false);
                if (!system.IsPermitted) return Denied(message, context, view, system);
                return McpOutcome.Send(McpReplyPlanEnum.None);
            }

            List<FrontendContainer> all = await _Surface.TenantContainersAsync(context.TenantId!, token).ConfigureAwait(false);
            List<FrontendContainer> readable = await _Surface.PermittedAsync(context, RestSurface.BypassOf(context), all, view.ResourceType, view.OperationType, view.IsAdminClass, token).ConfigureAwait(false);
            FrontendContainer? single = null;
            string? singleName = RestPayload.GetString(args, "container");
            if (!String.IsNullOrEmpty(singleName))
            {
                single = ContainerSelection.Find(all, singleName);
                AuthorizationDecision one = await AuthorizeAsync(context, view, single?.Id, token).ConfigureAwait(false);
                if (!one.IsPermitted) return Denied(message, context, view, one);
                if (single == null) return NotFound(message, context, "The container does not exist.");
            }

            bool valid;
            List<string>? names = RestPayload.GetStrings(args, "containers", out valid);
            if (!valid) return ToolError(message, "BadRequest", Arguments(message) + ".containers must be a JSON array of strings.");
            List<FrontendContainer> selected;
            if (names != null && names.Count > 0) selected = ContainerSelection.Select(readable, names);
            else if (single != null) selected = new List<FrontendContainer> { single };
            else selected = readable;

            if (selected.Count == 0 && names != null && names.Count > 0) return Denied(message, context, view, _Surface.RecordDenial(context, view, "the caller can read analytics for none of the named containers"));
            if (selected.Count > _MaxNames) return ToolError(message, "TooManyContainers", "Name at most 1000 containers in containers.");
            if (selected.Count == 0)
            {
                // Nothing named and nothing readable is an empty answer for a caller with tenant-level analytics read (the node gets a
                // filter that matches nothing, never an unscoped query), and a denial for anyone else.
                AuthorizationDecision tenant = await AuthorizeAsync(context, view, null, token).ConfigureAwait(false);
                if (!tenant.IsPermitted) return Denied(message, context, view, tenant);
            }
            else if (single == null)
            {
                AuthorizationDecision first = await AuthorizeAsync(context, view, selected[0].Id, token).ConfigureAwait(false);
                if (!first.IsPermitted) return Denied(message, context, view, first);
            }

            RestPayload.Set(args, "containers", selected.Count == 0 ? new JsonArray { ContainerSelection.NoMatchBackendName } : Backends(state, selected));
            if (single != null)
            {
                state.Touch(single);
                RestPayload.Set(args, "container", single.BackendName);
            }

            return McpOutcome.Send(McpReplyPlanEnum.Json);
        }

        private async Task<McpOutcome> BackupCreateAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            string? name = RestPayload.GetString(args, "container");
            if (String.IsNullOrEmpty(name))
            {
                AuthorizationDecision node = await AuthorizeAsync(context, RestCollectionRoutes.NodeBackupScope, null, token).ConfigureAwait(false);
                if (!node.IsPermitted) return Denied(message, context, RestCollectionRoutes.NodeBackupScope, node);
                return McpOutcome.Send(McpReplyPlanEnum.None);
            }

            List<FrontendContainer> all = await _Surface.TenantContainersAsync(context.TenantId!, token).ConfigureAwait(false);
            FrontendContainer? container = ContainerSelection.Find(all, name);
            AuthorizationDecision decision = await AuthorizeAsync(context, scope, container?.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(message, context, scope, decision);
            if (container == null) return NotFound(message, context, "The container does not exist.");
            state.Touch(container);
            RestPayload.Set(args, "container", container.BackendName);
            return McpOutcome.Send(McpReplyPlanEnum.Json);
        }

        private async Task<McpOutcome> BackupListAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            AuthorizationDecision decision = await AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(message, context, scope, decision);
            bool valid;
            List<string>? names = RestPayload.GetStrings(args, "containers", out valid);
            if (!valid) return ToolError(message, "BadRequest", Arguments(message) + ".containers must be a JSON array of strings.");
            if (names != null && names.Count > _MaxNames) return ToolError(message, "BadRequest", Arguments(message) + ".containers must contain at most " + _MaxNames + " items.");
            string? singleName = RestPayload.GetString(args, "container");
            List<FrontendContainer> all = await _Surface.TenantContainersAsync(context.TenantId!, token).ConfigureAwait(false);
            // The backups of the tenant's deleted containers stay its own (S10).
            List<FrontendContainer> candidates = new List<FrontendContainer>(all);
            candidates.AddRange(await RestSnapshotRoutes.RetiredAsync(_Surface, context.TenantId!, all, token).ConfigureAwait(false));
            List<FrontendContainer> readable = await _Surface.PermittedAsync(context, decision.Bypass, candidates, ResourceTypeEnum.Backup, OperationTypeEnum.Read, true, token).ConfigureAwait(false);
            List<FrontendContainer> selected = ContainerSelection.Select(readable, names);
            if (!String.IsNullOrEmpty(singleName))
            {
                List<FrontendContainer> narrowed = new List<FrontendContainer>();
                foreach (FrontendContainer candidate in selected)
                {
                    if (String.Equals(candidate.Name, singleName, StringComparison.Ordinal)) narrowed.Add(candidate);
                }

                selected = narrowed;
            }

            if (selected.Count > _MaxNames) return ToolError(message, "TooManyContainers", "Name at most 1000 containers.");

            // No container selected: still ask the node, with a name that matches nothing, so its own answer (an empty
            // page, or NotSupportedInMode on a Memory-mode node) reaches the caller.
            JsonArray backends = selected.Count == 0 ? new JsonArray { ContainerSelection.NoMatchBackendName } : Backends(state, selected);
            RestPayload.Set(args, "containers", backends);
            RestPayload.Remove(args, "container");
            CapMax(args);
            return McpOutcome.Send(McpReplyPlanEnum.Json);
        }

        private async Task<McpOutcome> BackupByIdAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            string? id = RestPayload.GetString(args, "backupId");
            if (String.IsNullOrEmpty(id)) return ToolError(message, "BadRequest", Missing(message, "backupId"));
            BackendResult read = await _Surface.Node.SendAsync(HttpMethod.Get, "/v1.0/backups/" + Uri.EscapeDataString(id), null, "backup.read", token).ConfigureAwait(false);
            if (read.Outcome == BackendOutcomeEnum.NotFound) return NotFound(message, context, "The backup does not exist.");
            if (read.Outcome == BackendOutcomeEnum.Unavailable) return ToolError(message, "BackendUnavailable", "The node did not answer.");
            if (!read.IsSuccess)
            {
                // A backup the node cannot show the caller is as good as another tenant's: account the attempt.
                if (read.StatusCode >= 400 && read.StatusCode < 500) _Surface.AuditNotFound(context, scope, "The backup could not be read; the node answered " + read.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
                return ToolError(message, null, _Surface.Rewriter.RewriteText(read.Body ?? ("The node answered " + read.StatusCode + "."), state.Containers));
            }

            JsonObject? backup = null;
            try
            {
                backup = String.IsNullOrEmpty(read.Body) ? null : JsonNode.Parse(read.Body) as JsonObject;
            }
            catch (JsonException)
            {
                backup = null;
            }

            if (backup == null) return ToolError(message, "BadGateway", "The node's backup record could not be read.");
            string? backendName = RestPayload.GetString(backup, "ContainerName");
            FrontendContainer? container = String.IsNullOrEmpty(backendName) ? null : await RestSnapshotRoutes.FindBackendAsync(_Surface, context.TenantId!, backendName, token).ConfigureAwait(false);
            if (container == null)
            {
                if (!String.IsNullOrEmpty(backendName) || !context.IsAdmin) return NotFound(message, context, "The backup does not exist.");
                AuthorizationDecision node = await AuthorizeAsync(context, RestCollectionRoutes.NodeBackupScope, null, token).ConfigureAwait(false);
                if (!node.IsPermitted) return NotFound(message, context, "The backup does not exist.");
                return McpOutcome.Send(McpReplyPlanEnum.None);
            }

            AuthorizationDecision decision = await AuthorizeAsync(context, scope, container.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(message, context, scope, decision);
            state.Touch(container);
            if (!String.Equals(message.ToolName, "pepperx_backup_restore", StringComparison.Ordinal)) return McpOutcome.Send(McpReplyPlanEnum.Json);

            string? source = RestPayload.GetString(args, "sourceContainer");
            if (!String.IsNullOrEmpty(source))
            {
                if (!String.Equals(source, container.Name, StringComparison.Ordinal)) return ToolError(message, "BadRequest", "sourceContainer must name the backup's container.");
                RestPayload.Set(args, "sourceContainer", container.BackendName);
            }

            string? target = RestPayload.GetString(args, "targetContainer");

            // Restoring a deleted container's backup under its old backend name would make a container no tenant owns.
            if (String.IsNullOrEmpty(target) && await _Surface.Namespace.ResolveBackendAsync(context.TenantId!, container.BackendName, token).ConfigureAwait(false) == null)
            {
                return ToolError(message, "BadRequest", "The container was deleted: name a targetContainer to restore into.");
            }

            if (!String.IsNullOrEmpty(target))
            {
                FrontendContainer? into = await _Surface.Namespace.ResolveAsync(context.TenantId!, target, token).ConfigureAwait(false);
                if (into == null)
                {
                    await state.TakeSlotAsync(token).ConfigureAwait(false);
                    ContainerOperationResult created = await _Surface.Provisioning.CreateAsync(context, target, null, null, token).ConfigureAwait(false);
                    if (!created.IsSuccess || created.Container == null) return Failure(message, state, context, created, ContainerProvisioningService.CreateScope);
                    into = created.Container;
                }

                AuthorizationDecision intoDecision = await AuthorizeAsync(context, scope, into.Id, token).ConfigureAwait(false);
                if (!intoDecision.IsPermitted) return Denied(message, context, scope, intoDecision);
                state.Touch(into);
                RestPayload.Set(args, "targetContainer", into.BackendName);
            }

            return McpOutcome.Send(McpReplyPlanEnum.Json);
        }

        private async Task<McpOutcome> ContainerToolAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            string? name = RestPayload.GetString(args, "container");
            if (String.IsNullOrEmpty(name)) return ToolError(message, "BadRequest", Missing(message, "container"));
            string tenantId = context.TenantId!;
            if (scope.ResourceType == ResourceTypeEnum.ObjectVersion)
            {
                JsonNode? versionId = RestPayload.Get(args, "versionId");
                VersionDeleteAudit.Add(context, versionId == null ? null : (RestPayload.GetString(args, "versionId") ?? versionId.ToJsonString()));
            }

            List<OperationScope> scopes = new List<OperationScope>();
            if (scope.IsPayloadDependent)
            {
                if (String.Equals(scope.RequestType, "Command", StringComparison.Ordinal)) scopes.Add(RestPayload.ClassifyCommand(args));
                else scopes.AddRange(RestPayload.ClassifyTransaction(args));
                foreach (OperationScope s in scopes)
                {
                    if (!s.IsMapped)
                    {
                        AuthorizationDecision unmapped = await AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
                        return Denied(message, context, OperationScopeMap.Unmapped, unmapped);
                    }
                }
            }
            else
            {
                scopes.Add(scope);
            }

            FrontendContainer? container = await _Surface.Namespace.ResolveAsync(tenantId, name, token).ConfigureAwait(false);
            if (container == null)
            {
                if (scope.IsPayloadDependent && Writes(scopes) && ContainerNameRules.IsValidName(name))
                {
                    // The command tools create their container on the first write, as PepperX and RESP do (W7.2).
                    await state.TakeSlotAsync(token).ConfigureAwait(false);
                    ContainerOperationResult created = await _Surface.Provisioning.CreateAsync(context, name, null, null, token).ConfigureAwait(false);
                    container = created.IsSuccess ? created.Container : null;
                    if (container == null && created.Outcome == ContainerOperationResultEnum.Conflict) container = await _Surface.Namespace.ResolveAsync(tenantId, name, token).ConfigureAwait(false);
                    if (container == null) return Failure(message, state, context, created, ContainerProvisioningService.CreateScope);
                }
                else
                {
                    AuthorizationDecision missing = await AuthorizeAsync(context, scopes[0], null, token).ConfigureAwait(false);
                    if (!missing.IsPermitted) return Denied(message, context, scopes[0], missing);
                    return NotFound(message, context, "The container does not exist.");
                }
            }

            int? respIndex = scope.ResourceType == ResourceTypeEnum.Container ? await _Surface.RespIndexes.GetIndexAsync(tenantId, container.Id, token).ConfigureAwait(false) : null;
            state.Touch(container, respIndex);
            HashSet<string> checkedScopes = new HashSet<string>(StringComparer.Ordinal);
            foreach (OperationScope s in scopes)
            {
                if (!checkedScopes.Add(s.ResourceType + ":" + s.OperationType)) continue;
                AuthorizationDecision decision = await AuthorizeAsync(context, s, container.Id, token).ConfigureAwait(false);
                if (!decision.IsPermitted) return Denied(message, context, s, decision);
            }

            if (scope.ResourceType == ResourceTypeEnum.ObjectVersion)
            {
                // The tool's answer may arrive in a batch or an event stream; the permanent delete is audited when it is
                // forwarded, without the node's status.
                await state.TakeSlotAsync(token).ConfigureAwait(false);
                state.VersionDeleteContext = context;
                _Surface.AuditAccepted(state, null);
            }

            RestPayload.Set(args, "container", container.BackendName);
            bool tenantData = scope.IsPayloadDependent || String.Equals(message.ToolName, "pepperx_object_read", StringComparison.Ordinal);
            return McpOutcome.Send(tenantData ? McpReplyPlanEnum.ErrorsOnly : McpReplyPlanEnum.Json);
        }

        private async Task<McpOutcome> SnapshotToolAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            string? name = RestPayload.GetString(args, "container");
            if (String.IsNullOrEmpty(name)) return ToolError(message, "BadRequest", Missing(message, "container"));
            string tenantId = context.TenantId!;

            // A snapshot outlives its container: the tools that read, delete, or restore snapshots also take the name of one
            // the tenant deleted, as their REST routes do.
            FrontendContainer? container = await RestSnapshotRoutes.FindAsync(_Surface, tenantId, name, scope.RequestType, RestPayload.GetString(args, "snapshot"), token).ConfigureAwait(false);
            AuthorizationDecision decision = await AuthorizeAsync(context, scope, container?.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(message, context, scope, decision);
            if (container == null) return NotFound(message, context, "The container does not exist.");
            if (message.ToolName == "pepperx_snapshot_list")
            {
                // The name may have had containers before this one: their snapshots are listed with its own.
                List<FrontendContainer> named = await _Snapshots.SelectAsync(context, decision.Bypass, name, null, token).ConfigureAwait(false);
                if (named.Count > 1 && named.Count <= _MaxNames) return await SnapshotListOfAsync(message, args, state, named, token).ConfigureAwait(false);
            }

            state.Touch(container);
            RestPayload.Set(args, "container", container.BackendName);
            CapMax(args);
            string? audited = null;
            switch (message.ToolName)
            {
                case "pepperx_snapshot_create":
                    audited = "SnapshotCreate";
                    break;

                case "pepperx_snapshot_delete":
                    string? ambiguous = await RestSnapshotRoutes.AmbiguousDeleteAsync(_Surface, tenantId, name, scope.RequestType, RestPayload.GetString(args, "snapshot"), token).ConfigureAwait(false);
                    if (ambiguous != null) return ToolError(message, "Conflict", ambiguous);
                    audited = "SnapshotDelete";
                    break;

                case "pepperx_snapshot_restore":
                    McpOutcome? refusal = await RestoreTargetAsync(message, args, scope, state, context, container, token).ConfigureAwait(false);
                    if (refusal != null) return refusal;
                    audited = "SnapshotRestore";
                    break;

                case "pepperx_clone_read":
                case "pepperx_container_lineage":
                    // Clone and lineage records name other containers: the tenant's own by their frontend names, any other is
                    // hidden by the rewriter.
                    List<FrontendContainer> all = await _Surface.TenantContainersAsync(tenantId, token).ConfigureAwait(false);
                    foreach (FrontendContainer c in all) state.Touch(c);
                    foreach (FrontendContainer c in await RestSnapshotRoutes.RetiredAsync(_Surface, tenantId, all, token).ConfigureAwait(false)) state.Touch(c);
                    break;
            }

            if (audited != null)
            {
                // The tool's answer may arrive in a batch or an event stream; the change is audited when it is forwarded.
                string? snapshot = audited == "SnapshotCreate" ? RestPayload.GetString(args, "name") : RestPayload.GetString(args, "snapshot");
                await state.TakeSlotAsync(token).ConfigureAwait(false);
                state.AcceptedAudit = RestSnapshotRoutes.AuditOf(context, audited, container, snapshot);
                _Surface.AuditAccepted(state, null);
            }

            bool tenantData = String.Equals(message.ToolName, "pepperx_snapshot_object_read", StringComparison.Ordinal);
            return McpOutcome.Send(tenantData ? McpReplyPlanEnum.ErrorsOnly : McpReplyPlanEnum.Json);
        }

        private async Task<McpOutcome?> RestoreTargetAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, FrontendContainer container, CancellationToken token)
        {
            string? target = RestPayload.GetString(args, "targetContainer");

            // Restoring into a deleted container under its old backend name would make a container no tenant owns.
            if (String.IsNullOrEmpty(target))
            {
                if (await _Surface.Namespace.ResolveBackendAsync(context.TenantId!, container.BackendName, token).ConfigureAwait(false) == null)
                {
                    return ToolError(message, "BadRequest", "The container was deleted: name a targetContainer to restore into.");
                }

                return null;
            }

            FrontendContainer? into = await _Surface.Namespace.ResolveAsync(context.TenantId!, target, token).ConfigureAwait(false);
            if (into == null)
            {
                (int status, string error, string reason)? refused = await _Snapshots.RestoreRefusalAsync(container, RestPayload.GetString(args, "snapshot"), args, token).ConfigureAwait(false);
                if (refused != null) return ToolError(message, refused.Value.error, refused.Value.reason);
                await state.TakeSlotAsync(token).ConfigureAwait(false);
                ContainerOperationResult created = await _Surface.Provisioning.CreateAsync(context, target, null, null, token).ConfigureAwait(false);
                if (!created.IsSuccess || created.Container == null) return Failure(message, state, context, created, ContainerProvisioningService.CreateScope);
                into = created.Container;
            }

            AuthorizationDecision intoDecision = await AuthorizeAsync(context, scope, into.Id, token).ConfigureAwait(false);
            if (!intoDecision.IsPermitted) return Denied(message, context, scope, intoDecision);
            state.Touch(into);
            RestPayload.Set(args, "targetContainer", into.BackendName);
            return null;
        }

        private async Task<McpOutcome> CloneToolAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            string? name = RestPayload.GetString(args, "container");
            if (String.IsNullOrEmpty(name)) return ToolError(message, "BadRequest", Missing(message, "container"));
            string? cloneName = RestPayload.GetString(args, "name");
            if (String.IsNullOrEmpty(cloneName)) return ToolError(message, "BadRequest", Missing(message, "name"));

            // With a snapshot it is a clone of that snapshot, without one of the container now; Warden provisions the new
            // container in the tenant's namespace and answers itself, as for the REST clone routes.
            string? snapshot = RestPayload.GetString(args, "snapshot");
            if (String.IsNullOrEmpty(snapshot)) snapshot = null;
            if (snapshot != null)
            {
                scope = OperationScopeMap.CloneFromSnapshot;
                context.RequestType = scope.RequestType;
            }

            FrontendContainer? container = await RestSnapshotRoutes.FindAsync(_Surface, context.TenantId!, name, scope.RequestType, snapshot, token).ConfigureAwait(false);
            AuthorizationDecision decision = await AuthorizeAsync(context, scope, container?.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(message, context, scope, decision);
            if (container == null) return NotFound(message, context, "The container does not exist.");
            state.Touch(container);

            JsonObject body = new JsonObject();
            body["Name"] = cloneName;
            JsonValue? keep = RestPayload.Get(args, "keepSnapshot") as JsonValue;
            if (keep != null && keep.GetValueKind() == JsonValueKind.True) body["KeepSnapshot"] = true;
            JsonValue? wait = RestPayload.Get(args, "wait") as JsonValue;
            if (wait != null && wait.GetValueKind() == JsonValueKind.True) body["Wait"] = true;

            await state.TakeSlotAsync(token).ConfigureAwait(false);
            (ContainerOperationResult result, string? answer, int _) = await _Snapshots.ProvisionCloneAsync(context, container, snapshot, body, token).ConfigureAwait(false);
            if (!result.IsSuccess || result.Container == null) return Failure(message, state, context, result, ContainerProvisioningService.CreateScope);
            state.Touch(result.Container);
            string text = _Surface.Rewriter.RewriteJson(answer, state.Containers, false);
            JsonNode? record = null;
            try
            {
                record = String.IsNullOrEmpty(text) ? null : JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                record = null;
            }

            if (record == null) return ToolError(message, "BadGateway", "The clone was created, but the controller's clone record could not be read; read it with pepperx_clone_read.");
            return ToolResult(message, record);
        }

        private async Task<McpOutcome> SnapshotListAllAsync(McpMessage message, JsonObject args, OperationScope scope, McpRequestState state, RequestContext context, CancellationToken token)
        {
            // The node's tool lists every container's snapshots with no filter, so Warden answers from the node's REST list
            // filtered to the containers whose snapshots the caller may read.
            AuthorizationDecision decision = await AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return Denied(message, context, scope, decision);
            List<FrontendContainer> selected = await _Snapshots.SelectAsync(context, decision.Bypass, null, null, token).ConfigureAwait(false);
            if (selected.Count > _MaxNames) return ToolError(message, "TooManyContainers", "The list would span more than 1000 containers; name one in container.");
            return await SnapshotListOfAsync(message, args, state, selected, token).ConfigureAwait(false);
        }

        private async Task<McpOutcome> SnapshotListOfAsync(McpMessage message, JsonObject args, McpRequestState state, List<FrontendContainer> selected, CancellationToken token)
        {
            CapMax(args);
            foreach (FrontendContainer container in selected) state.Touch(container);
            string query = SnapshotListQuery(selected, RestPayload.GetInt(args, "maxResults"), RestPayload.GetString(args, "continuationToken"), RestPayload.GetString(args, "kind"));
            BackendResult read = await _Surface.Node.SendAsync(HttpMethod.Get, "/v1.0/snapshots?" + query, null, "snapshot.list", token).ConfigureAwait(false);
            if (read.Outcome == BackendOutcomeEnum.Unavailable) return ToolError(message, "BackendUnavailable", "The node did not answer.");
            string text = _Surface.Rewriter.RewriteJson(read.Body, state.Containers, read.IsSuccess);
            if (!read.IsSuccess) return ToolError(message, null, text);
            JsonNode? page = null;
            try
            {
                page = String.IsNullOrEmpty(text) ? null : JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                page = null;
            }

            if (page == null) return ToolError(message, "BadGateway", "The node's snapshot list could not be read.");
            return ToolResult(message, page);
        }

        /// <summary>
        /// The query of the node's <c>GET /v1.0/snapshots</c> for a list Warden answers itself.
        /// </summary>
        /// <param name="selected">Containers to list (backend names are sent); none sends a name that matches nothing.</param>
        /// <param name="maxResults">Page size, or null.</param>
        /// <param name="continuationToken">Continuation token, or null.</param>
        /// <param name="kind">Snapshot kind, or null.</param>
        /// <returns>The query, without <c>?</c>. Never null.</returns>
        internal static string SnapshotListQuery(List<FrontendContainer> selected, int? maxResults, string? continuationToken, string? kind)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("containers=").Append(Uri.EscapeDataString(selected.Count == 0 ? ContainerSelection.NoMatchBackendName : ContainerSelection.JoinBackendNames(selected)));
            if (maxResults != null) sb.Append("&maxResults=").Append(maxResults.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!String.IsNullOrEmpty(continuationToken)) sb.Append("&continuationToken=").Append(Uri.EscapeDataString(continuationToken));
            if (!String.IsNullOrEmpty(kind)) sb.Append("&kind=").Append(Uri.EscapeDataString(kind));
            return sb.ToString();
        }

        private static JsonArray Backends(McpRequestState state, List<FrontendContainer> containers)
        {
            JsonArray backends = new JsonArray();
            foreach (FrontendContainer container in containers)
            {
                state.Touch(container);
                backends.Add(container.BackendName);
            }

            return backends;
        }

        private void CapMax(JsonObject args)
        {
            int? max = RestPayload.GetInt(args, "maxResults");
            if (max != null && max.Value > _Surface.Options.MaxListResults) RestPayload.Set(args, "maxResults", _Surface.Options.MaxListResults);
        }

        private static bool Writes(List<OperationScope> scopes)
        {
            foreach (OperationScope s in scopes)
            {
                if (s.OperationType != OperationTypeEnum.Read) return true;
            }

            return false;
        }
    }
}
