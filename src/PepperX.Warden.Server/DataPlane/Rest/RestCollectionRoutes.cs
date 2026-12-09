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
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using Switchboard.Core;

    /// <summary>
    /// The REST routes that name several containers at once (W8.3, W8.6, W8.7): cross-container search, analytics,
    /// and backups. Each fills an empty container list with the containers the caller may use, intersects a given list
    /// with them, and sends backend names to the node (P5's container filters), so the node returns rows for the
    /// tenant's containers only; the response transform maps the names back. Backup ownership follows the backup's
    /// container: a backup belongs to the tenant whose namespace maps its <c>ContainerName</c>. Thread-safe.
    /// </summary>
    public sealed class RestCollectionRoutes
    {
        /// <summary>
        /// Node-wide backups (no container): system administrators only (W8.6).
        /// </summary>
        public static OperationScope NodeBackupScope { get; } = new OperationScope("NodeBackup", ResourceTypeEnum.Node, OperationTypeEnum.Admin, OperationGateEnum.SystemOnly, true, false, null, true);

        private const int _MaxNames = 1000;
        private readonly RestSurface _Surface;
        private readonly RestContainerApi _Containers;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">Shared services.</param>
        /// <param name="containers">Container routes (for failures of the create flow).</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public RestCollectionRoutes(RestSurface surface, RestContainerApi containers)
        {
            _Surface = surface ?? throw new ArgumentNullException(nameof(surface));
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
        }

        /// <summary>
        /// <c>POST /v1.0/objects/enumerate</c> (W8.3): <c>Containers</c> filled with every container the caller can
        /// read when empty, otherwise intersected with them; refused when none remain.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        public async Task<GatewayDecision> SearchAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            AuthorizationDecision decision = await _Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return _Surface.Denied(state, context, scope, decision);
            JsonObject? body;
            GatewayDecision? refusal = _Surface.ReadJson(gateway, state, context, out body);
            if (refusal != null) return refusal;
            bool valid;
            List<string>? names = RestPayload.GetStrings(body!, "Containers", out valid);
            if (!valid) return _Surface.Error(state, context, 400, "BadRequest", "Containers must be an array of strings.");

            List<FrontendContainer> all = await _Surface.TenantContainersAsync(context.TenantId!, token).ConfigureAwait(false);
            List<FrontendContainer> readable = await _Surface.PermittedAsync(context, decision.Bypass, all, ResourceTypeEnum.Object, OperationTypeEnum.Read, false, token).ConfigureAwait(false);
            List<FrontendContainer> selected = Select(readable, names);
            if (selected.Count == 0) return _Surface.DeniedNone(state, context, scope, "the caller can read none of the named containers");

            JsonArray backends = new JsonArray();
            foreach (FrontendContainer container in selected)
            {
                state.Touch(container);
                backends.Add(container.BackendName);
            }

            RestPayload.Set(body!, "Containers", backends);
            RestPayload.Remove(body!, "Names");
            CapMax(body!);
            state.Mode = RestRewriteModeEnum.Json;
            GatewayDecision forward = _Surface.Forward(state, context, "/v1.0/objects/enumerate", null, true);
            forward.ReplaceBody(RestPayload.ToBytes(body!), PepperX.Warden.Core.Constants.JsonContentType);
            return forward;
        }

        /// <summary>
        /// Per-container analytics views (W8.7): <c>container</c> must be one the caller may read analytics for, and
        /// <c>containers</c> is filled or intersected like a search; both are sent as backend names.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="path">Path to forward.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        public async Task<GatewayDecision> AnalyticsAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, OperationScope scope, string path, CancellationToken token)
        {
            NameValueCollection query = RestSurface.Query(gateway);
            List<FrontendContainer> all = await _Surface.TenantContainersAsync(context.TenantId!, token).ConfigureAwait(false);
            List<FrontendContainer> readable = await _Surface.PermittedAsync(context, RestSurface.BypassOf(context), all, scope.ResourceType, scope.OperationType, scope.IsAdminClass, token).ConfigureAwait(false);

            FrontendContainer? single = null;
            string? singleName = query.Get("container");
            if (!String.IsNullOrEmpty(singleName))
            {
                RestResolution resolved = await RequireAsync(state, context, scope, all, singleName, token).ConfigureAwait(false);
                if (resolved.Container == null) return resolved.Refusal!;
                single = resolved.Container;
            }

            List<FrontendContainer> selected;
            string? many = query.Get("containers");
            if (!String.IsNullOrEmpty(many))
            {
                selected = Select(readable, new List<string>(many.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
            }
            else if (single != null)
            {
                selected = new List<FrontendContainer> { single };
            }
            else
            {
                selected = readable;
            }

            if (selected.Count == 0) return _Surface.DeniedNone(state, context, scope, "the caller can read analytics for none of the named containers");
            if (selected.Count > _MaxNames) return _Surface.Error(state, context, 400, "TooManyContainers", "Name at most 1000 containers in containers.");
            if (single == null)
            {
                AuthorizationDecision first = await _Surface.AuthorizeAsync(context, scope, selected[0].Id, token).ConfigureAwait(false);
                if (!first.IsPermitted) return _Surface.Denied(state, context, scope, first);
            }

            foreach (FrontendContainer container in selected) state.Touch(container);
            if (single != null) state.Touch(single);
            Dictionary<string, string> replace = new Dictionary<string, string>(StringComparer.Ordinal);
            replace["containers"] = Join(selected);
            if (single != null) replace["container"] = single.BackendName;
            state.Mode = RestRewriteModeEnum.Json;
            return _Surface.Forward(state, context, path, RebuildQuery(query, replace), true);
        }

        /// <summary>
        /// <c>GET /v1.0/backups</c> and <c>POST /v1.0/backups/enumerate</c> (W8.6): filtered through P5 to the
        /// containers whose backups the caller may read. A caller who can read none gets an empty page.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        public async Task<GatewayDecision> BackupListAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            AuthorizationDecision decision = await _Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return _Surface.Denied(state, context, scope, decision);
            bool post = String.Equals(gateway.Method, "POST", StringComparison.OrdinalIgnoreCase);
            JsonObject? body = null;
            string? singleName;
            List<string>? names;
            if (post)
            {
                GatewayDecision? refusal = _Surface.ReadJson(gateway, state, context, out body);
                if (refusal != null) return refusal;
                singleName = RestPayload.GetString(body!, "Container");
                bool valid;
                names = RestPayload.GetStrings(body!, "Containers", out valid);
                if (!valid) return _Surface.Error(state, context, 400, "BadRequest", "Containers must be an array of strings.");
            }
            else
            {
                singleName = RestSurface.Query(gateway).Get("container");
                string? many = RestSurface.Query(gateway).Get("containers");
                names = String.IsNullOrEmpty(many) ? null : new List<string>(many.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }

            if (names != null && names.Count > _MaxNames) return _Surface.Error(state, context, 400, "BadRequest", "Containers accepts at most 1000 names.");
            List<FrontendContainer> all = await _Surface.TenantContainersAsync(context.TenantId!, token).ConfigureAwait(false);
            List<FrontendContainer> readable = await _Surface.PermittedAsync(context, decision.Bypass, all, ResourceTypeEnum.Backup, OperationTypeEnum.Read, true, token).ConfigureAwait(false);
            List<FrontendContainer> selected = Select(readable, names);
            FrontendContainer? single = null;
            if (!String.IsNullOrEmpty(singleName))
            {
                single = Find(readable, singleName);
                List<FrontendContainer> narrowed = new List<FrontendContainer>();
                if (single != null && selected.Contains(single)) narrowed.Add(single);
                selected = narrowed;
            }

            if (selected.Count == 0) return _Surface.Answer(state, context, 200, EmptyPage(post ? RestPayload.GetInt(body!, "MaxResults") : null), null);
            if (selected.Count > _MaxNames) return _Surface.Error(state, context, 400, "TooManyContainers", "Name at most 1000 containers.");
            foreach (FrontendContainer container in selected) state.Touch(container);
            state.Mode = RestRewriteModeEnum.Json;
            if (post)
            {
                JsonArray backends = new JsonArray();
                foreach (FrontendContainer container in selected) backends.Add(container.BackendName);
                RestPayload.Set(body!, "Containers", backends);
                RestPayload.Remove(body!, "Container");
                CapMax(body!);
                GatewayDecision forward = _Surface.Forward(state, context, "/v1.0/backups/enumerate", null, true);
                forward.ReplaceBody(RestPayload.ToBytes(body!), PepperX.Warden.Core.Constants.JsonContentType);
                return forward;
            }

            Dictionary<string, string> replace = new Dictionary<string, string>(StringComparer.Ordinal);
            replace["containers"] = Join(selected);
            replace["container"] = String.Empty;
            return _Surface.Forward(state, context, "/v1.0/backups", RebuildQuery(RestSurface.Query(gateway), replace), true);
        }

        /// <summary>
        /// <c>POST /v1.0/backups</c> (W8.6): a container backup needs the backup permission on the container; a node
        /// backup (no <c>Container</c>) is for system administrators only.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        public async Task<GatewayDecision> BackupCreateAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            JsonObject? body;
            GatewayDecision? refusal = _Surface.ReadJson(gateway, state, context, out body);
            if (refusal != null) return refusal;
            string? name = RestPayload.GetString(body!, "Container");
            if (String.IsNullOrEmpty(name))
            {
                AuthorizationDecision node = await _Surface.AuthorizeAsync(context, NodeBackupScope, null, token).ConfigureAwait(false);
                if (!node.IsPermitted) return _Surface.Denied(state, context, NodeBackupScope, node);
                state.Mode = RestRewriteModeEnum.None;
                return _Surface.Forward(state, context, "/v1.0/backups", null, false);
            }

            List<FrontendContainer> all = await _Surface.TenantContainersAsync(context.TenantId!, token).ConfigureAwait(false);
            RestResolution resolved = await RequireAsync(state, context, scope, all, name, token).ConfigureAwait(false);
            if (resolved.Container == null) return resolved.Refusal!;
            FrontendContainer container = resolved.Container;
            state.Touch(container);
            RestPayload.Set(body!, "Container", container.BackendName);
            state.Mode = RestRewriteModeEnum.Json;
            GatewayDecision forward = _Surface.Forward(state, context, "/v1.0/backups", null, false);
            forward.ReplaceBody(RestPayload.ToBytes(body!), PepperX.Warden.Core.Constants.JsonContentType);
            return forward;
        }

        /// <summary>
        /// <c>GET</c> and <c>DELETE /v1.0/backups/{id}</c> and <c>POST /v1.0/backups/{id}/restore</c> (W8.6): the backup
        /// is read from the node first; it must belong to one of the tenant's containers (otherwise 404), and the
        /// operation is authorized on that container. A restore's <c>TargetContainer</c> must be the tenant's (created
        /// through the namespace when missing) and is authorized too; <c>SourceContainer</c> must be the backup's.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="id">Backup ID.</param>
        /// <param name="path">Path to forward.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        public async Task<GatewayDecision> BackupByIdAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, OperationScope scope, string id, string path, CancellationToken token)
        {
            JsonObject? body = null;
            if (scope.RequestType == "BackupRestore")
            {
                GatewayDecision? refusal = _Surface.ReadJson(gateway, state, context, out body);
                if (refusal != null) return refusal;
            }

            BackendResult read = await _Surface.Node.SendAsync(HttpMethod.Get, "/v1.0/backups/" + Uri.EscapeDataString(id), null, "backup.read", token).ConfigureAwait(false);
            if (read.Outcome == BackendOutcomeEnum.NotFound) return NotFound(state, context, "The backup does not exist.");
            if (read.Outcome == BackendOutcomeEnum.Unavailable) return _Surface.Error(state, context, 503, "BackendUnavailable", "The node did not answer.");
            if (!read.IsSuccess) return _Surface.Answer(state, context, read.StatusCode, _Surface.Rewriter.RewriteJson(read.Body, state.Containers, false), null);

            JsonObject? backup = null;
            try
            {
                backup = String.IsNullOrEmpty(read.Body) ? null : JsonNode.Parse(read.Body) as JsonObject;
            }
            catch (JsonException)
            {
                backup = null;
            }

            if (backup == null) return _Surface.Error(state, context, 502, "BadGateway", "The node's backup record could not be read.");
            string? backendName = RestPayload.GetString(backup, "ContainerName");
            FrontendContainer? container = String.IsNullOrEmpty(backendName) ? null : await _Surface.Namespace.ResolveBackendAsync(context.TenantId!, backendName, token).ConfigureAwait(false);
            if (container == null)
            {
                if (!String.IsNullOrEmpty(backendName) || !context.IsAdmin) return NotFound(state, context, "The backup does not exist.");
                AuthorizationDecision node = await _Surface.AuthorizeAsync(context, NodeBackupScope, null, token).ConfigureAwait(false);
                if (!node.IsPermitted) return NotFound(state, context, "The backup does not exist.");
                state.Mode = RestRewriteModeEnum.None;
                return _Surface.Forward(state, context, path, null, false);
            }

            AuthorizationDecision decision = await _Surface.AuthorizeAsync(context, scope, container.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return _Surface.Denied(state, context, scope, decision);
            state.Touch(container);
            state.Mode = RestRewriteModeEnum.Json;

            if (body == null) return _Surface.Forward(state, context, path, null, false);
            string? source = RestPayload.GetString(body, "SourceContainer");
            if (!String.IsNullOrEmpty(source))
            {
                if (!String.Equals(source, container.Name, StringComparison.Ordinal)) return _Surface.Error(state, context, 400, "BadRequest", "SourceContainer must name the backup's container.");
                RestPayload.Set(body, "SourceContainer", container.BackendName);
            }

            string? target = RestPayload.GetString(body, "TargetContainer");
            if (!String.IsNullOrEmpty(target))
            {
                FrontendContainer? into = await _Surface.Namespace.ResolveAsync(context.TenantId!, target, token).ConfigureAwait(false);
                if (into == null)
                {
                    ContainerOperationResult created = await _Surface.Provisioning.CreateAsync(context, target, null, null, token).ConfigureAwait(false);
                    if (!created.IsSuccess || created.Container == null) return _Containers.Failure(state, context, created, ContainerProvisioningService.CreateScope);
                    into = created.Container;
                }

                AuthorizationDecision intoDecision = await _Surface.AuthorizeAsync(context, scope, into.Id, token).ConfigureAwait(false);
                if (!intoDecision.IsPermitted) return _Surface.Denied(state, context, scope, intoDecision);
                state.Touch(into);
                RestPayload.Set(body, "TargetContainer", into.BackendName);
            }

            GatewayDecision forward = _Surface.Forward(state, context, path, null, false);
            forward.ReplaceBody(RestPayload.ToBytes(body), PepperX.Warden.Core.Constants.JsonContentType);
            return forward;
        }

        private async Task<RestResolution> RequireAsync(RestRequestState state, RequestContext context, OperationScope scope, List<FrontendContainer> all, string name, CancellationToken token)
        {
            RestResolution resolution = new RestResolution();
            FrontendContainer? container = Find(all, name);
            AuthorizationDecision decision = await _Surface.AuthorizeAsync(context, scope, container?.Id, token).ConfigureAwait(false);
            if (!decision.IsPermitted) resolution.Refusal = _Surface.Denied(state, context, scope, decision);
            else if (container == null) resolution.Refusal = NotFound(state, context, "The container does not exist.");
            else resolution.Container = container;
            return resolution;
        }

        private GatewayDecision NotFound(RestRequestState state, RequestContext context, string message)
        {
            return _Surface.Error(state, context, 404, "NotFound", message);
        }

        private void CapMax(JsonObject body)
        {
            int? max = RestPayload.GetInt(body, "MaxResults");
            if (max != null && max.Value > _Surface.Options.MaxListResults) RestPayload.Set(body, "MaxResults", _Surface.Options.MaxListResults);
        }

        private static List<FrontendContainer> Select(List<FrontendContainer> permitted, List<string>? names)
        {
            if (names == null || names.Count == 0) return permitted;
            Dictionary<string, FrontendContainer> byName = new Dictionary<string, FrontendContainer>(StringComparer.Ordinal);
            foreach (FrontendContainer container in permitted) byName[container.Name] = container;
            List<FrontendContainer> selected = new List<FrontendContainer>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                FrontendContainer? container;
                if (seen.Add(name) && byName.TryGetValue(name, out container)) selected.Add(container);
            }

            return selected;
        }

        private static FrontendContainer? Find(List<FrontendContainer> containers, string name)
        {
            foreach (FrontendContainer container in containers)
            {
                if (String.Equals(container.Name, name, StringComparison.Ordinal)) return container;
            }

            return null;
        }

        private static string Join(List<FrontendContainer> containers)
        {
            StringBuilder sb = new StringBuilder();
            foreach (FrontendContainer container in containers)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(container.BackendName);
            }

            return sb.ToString();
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

        private string EmptyPage(int? maxResults)
        {
            JsonObject page = new JsonObject();
            page["Success"] = true;
            page["StartUtc"] = DateTime.UtcNow;
            page["EndUtc"] = DateTime.UtcNow;
            page["MaxResults"] = Math.Clamp(maxResults ?? 100, 1, _Surface.Options.MaxListResults);
            page["ContinuationToken"] = null;
            page["EndOfResults"] = true;
            page["TotalRecords"] = 0;
            page["RecordsRemaining"] = 0;
            page["Objects"] = new JsonArray();
            return RestPayload.ToText(page);
        }
    }
}
