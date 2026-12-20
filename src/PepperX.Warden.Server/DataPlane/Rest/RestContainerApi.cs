namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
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
    /// The REST container routes Warden answers itself (W8, W7): create and delete go through the namespace's flows,
    /// the RESP index changes only the tenant's mapping, and container lists come from Warden's <c>containers</c> table
    /// (W8.5), filtered to the containers the caller may read and enriched with one P2 call per page for counts and
    /// sizes. Every answer has PepperX's shape with frontend names, Warden container IDs, and the tenant's RESP indexes.
    /// Thread-safe.
    /// </summary>
    public sealed class RestContainerApi
    {
        private const int _MaxNames = 1000;
        private const string _TokenPrefix = "wo:";
        private readonly RestSurface _Surface;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">Shared services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="surface"/> is null.</exception>
        public RestContainerApi(RestSurface surface)
        {
            _Surface = surface ?? throw new ArgumentNullException(nameof(surface));
        }

        /// <summary>
        /// <c>PUT /v1.0/containers</c>: the create flow (W7.2) with the client's body; a <c>RespDatabaseIndex</c> in the
        /// body claims the tenant's index.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request, authenticated, with its tenant.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer. Never null.</returns>
        public async Task<GatewayDecision> CreateAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            JsonObject? body;
            GatewayDecision? refusal = _Surface.ReadJson(gateway, state, context, out body);
            if (refusal != null) return refusal;
            string? name = RestPayload.GetString(body!, "Name");
            if (String.IsNullOrEmpty(name)) return _Surface.Error(state, context, 400, "BadRequest", "Name is required.");

            int? index = null;
            JsonNode? rawIndex = RestPayload.Get(body!, "RespDatabaseIndex");
            if (rawIndex != null)
            {
                index = RestPayload.GetInt(body!, "RespDatabaseIndex");
                if (index == null) return _Surface.Error(state, context, 400, "BadRequest", "RespDatabaseIndex must be an integer.");
                int max = _Surface.Namespace.Options.RespDatabasesPerTenant;
                if (index.Value < 0 || index.Value >= max) return _Surface.Error(state, context, 400, "IndexOutOfRange", "The index must be between 0 and " + (max - 1).ToString(CultureInfo.InvariantCulture) + ".");
                if (await _Surface.Namespace.Database.ContainerRespIndexes.ReadAsync(context.TenantId!, index.Value, token).ConfigureAwait(false) != null)
                {
                    return _Surface.Error(state, context, 409, "IndexInUse", "Another container in the tenant holds that index.");
                }
            }

            RestPayload.Remove(body!, "Name");
            RestPayload.Remove(body!, "RespDatabaseIndex");
            ContainerOperationResult created = await _Surface.Provisioning.CreateAsync(context, name, RestPayload.ToText(body!), scope, token).ConfigureAwait(false);
            if (!created.IsSuccess || created.Container == null) return Failure(state, context, created, scope);

            int? tenantIndex = null;
            if (index != null)
            {
                ContainerOperationResult mapped = await _Surface.RespIndexes.SetIndexAsync(context, name, index, null, token).ConfigureAwait(false);
                if (!mapped.IsSuccess) return Failure(state, context, mapped, RespIndexService.SetIndexScope);
                tenantIndex = mapped.RespIndex;
            }

            state.Touch(created.Container, tenantIndex);
            string json = ContainerJson(created.Backend?.Body, created.Container, tenantIndex, state);
            return _Surface.Answer(state, context, 201, json, null);
        }

        /// <summary>
        /// <c>DELETE /v1.0/containers/{container}</c>: the delete flow (W7.3); <c>?force=true</c> deletes the objects
        /// too.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer. Never null.</returns>
        public async Task<GatewayDecision> DeleteAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, OperationScope scope, string name, CancellationToken token)
        {
            bool force = String.Equals(RestSurface.Query(gateway).Get("force"), "true", StringComparison.OrdinalIgnoreCase);
            FrontendContainer? existing = await _Surface.Namespace.ResolveAsync(context.TenantId!, name, token).ConfigureAwait(false);
            if (existing != null) state.Touch(existing);
            ContainerOperationResult deleted = await _Surface.Provisioning.DeleteAsync(context, name, force, scope, token).ConfigureAwait(false);
            if (!deleted.IsSuccess) return Failure(state, context, deleted, scope);
            return _Surface.Answer(state, context, 204, null, null);
        }

        /// <summary>
        /// <c>PUT /v1.0/containers/{container}/resp-index</c>: changes only the tenant's mapping (W7.5), never forwarded.
        /// The answer is the container as PepperX shows it, with the tenant's index.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer. Never null.</returns>
        public async Task<GatewayDecision> SetRespIndexAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, OperationScope scope, string name, CancellationToken token)
        {
            JsonObject? body;
            GatewayDecision? refusal = _Surface.ReadJson(gateway, state, context, out body);
            if (refusal != null) return refusal;
            int? index = null;
            if (RestPayload.Get(body!, "Index") != null)
            {
                index = RestPayload.GetInt(body!, "Index");
                if (index == null) return _Surface.Error(state, context, 400, "BadRequest", "Index must be an integer or null.");
            }

            ContainerOperationResult result = await _Surface.RespIndexes.SetIndexAsync(context, name, index, scope, token).ConfigureAwait(false);
            if (!result.IsSuccess || result.Container == null) return Failure(state, context, result, scope);
            int? tenantIndex = index == null ? null : result.RespIndex;
            state.Touch(result.Container, tenantIndex);
            BackendResult read = await _Surface.Node.SendAsync(HttpMethod.Get, "/v1.0/containers/" + Uri.EscapeDataString(result.Container.BackendName), null, "container.read", token).ConfigureAwait(false);
            string json = ContainerJson(read.IsSuccess ? read.Body : null, result.Container, tenantIndex, state);
            return _Surface.Answer(state, context, 200, json, null);
        }

        /// <summary>
        /// <c>GET /v1.0/containers</c> and <c>POST /v1.0/containers/enumerate</c>, answered from the namespace (W8.5).
        /// Name filters (<c>Names</c>, <c>Prefix</c>, <c>Suffix</c>, <c>CaseInsensitive</c>) and creation dates apply to
        /// the frontend records; <c>Tags</c> are checked on the node. Ordering by key orders frontend names.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">The route's classification.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The answer. Never null.</returns>
        public async Task<GatewayDecision> ListAsync(GatewayDecisionContext gateway, RestRequestState state, RequestContext context, OperationScope scope, CancellationToken token)
        {
            AuthorizationDecision decision = await _Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            if (!decision.IsPermitted) return _Surface.Denied(state, context, scope, decision);

            ContainerListQuery query = new ContainerListQuery();
            string? problem;
            if (String.Equals(gateway.Method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                JsonObject? body;
                GatewayDecision? refusal = _Surface.ReadJson(gateway, state, context, out body);
                if (refusal != null) return refusal;
                problem = query.FromBody(body!, _Surface.Options.MaxListResults);
            }
            else
            {
                problem = query.FromQuery(RestSurface.Query(gateway), _Surface.Options.MaxListResults);
            }

            if (problem != null) return _Surface.Error(state, context, 400, "BadRequest", problem);
            ContainerListPage page = await ListPageAsync(state, context, decision, query, token).ConfigureAwait(false);
            if (page.Page == null) return _Surface.Error(state, context, page.StatusCode, page.Error ?? "Error", page.Message ?? "The list could not be built.");
            return _Surface.Answer(state, context, 200, RestPayload.ToText(page.Page), null);
        }

        /// <summary>
        /// One page of the caller's containers from the namespace (W8.5): the tenant's active containers the caller may
        /// read, filtered and sorted by <paramref name="query"/>, enriched with one P2 call per page, with frontend names,
        /// Warden container IDs, and the tenant's RESP indexes. Every container on the page is recorded in
        /// <paramref name="state"/>. Shared by the REST and MCP surfaces.
        /// </summary>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request, authenticated, with its tenant.</param>
        /// <param name="decision">The permitted list decision (its bypass applies).</param>
        /// <param name="query">The list query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page or the problem. Never null.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public async Task<ContainerListPage> ListPageAsync(RestRequestState state, RequestContext context, AuthorizationDecision decision, ContainerListQuery query, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(state);
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(query);
            DateTime start = DateTime.UtcNow;
            string tenantId = context.TenantId!;
            List<FrontendContainer> all = await _Surface.TenantContainersAsync(tenantId, token).ConfigureAwait(false);
            List<FrontendContainer> readable = await _Surface.PermittedAsync(context, decision.Bypass, all, ResourceTypeEnum.Container, OperationTypeEnum.Read, false, token).ConfigureAwait(false);
            List<FrontendContainer> matched = new List<FrontendContainer>();
            foreach (FrontendContainer container in readable)
            {
                if (query.Matches(container)) matched.Add(container);
            }

            Dictionary<string, JsonObject>? tagged = null;
            if (query.Tags != null && query.Tags.Count > 0 && matched.Count > 0)
            {
                tagged = await EnrichAsync(matched, query.Tags, query.CaseInsensitive, token).ConfigureAwait(false);
                if (tagged == null) return ContainerListPage.Fail(503, "BackendUnavailable", "The node did not answer.");
                List<FrontendContainer> kept = new List<FrontendContainer>();
                foreach (FrontendContainer container in matched)
                {
                    if (tagged.ContainsKey(container.BackendName)) kept.Add(container);
                }

                matched = kept;
            }

            query.Sort(matched);
            int offset = query.Skip;
            if (!String.IsNullOrEmpty(query.ContinuationToken))
            {
                int? decoded = DecodeToken(query.ContinuationToken);
                if (decoded == null) return ContainerListPage.Fail(400, "BadRequest", "The continuation token is not valid.");
                offset = decoded.Value;
            }

            List<FrontendContainer> page = new List<FrontendContainer>();
            for (int i = offset; i < matched.Count && page.Count < query.MaxResults; i++) page.Add(matched[i]);

            Dictionary<string, JsonObject>? enriched = tagged;
            if (enriched == null && page.Count > 0)
            {
                enriched = await EnrichAsync(page, null, false, token).ConfigureAwait(false);
                if (enriched == null) return ContainerListPage.Fail(503, "BackendUnavailable", "The node did not answer.");
            }

            Dictionary<string, int> indexes = new Dictionary<string, int>(StringComparer.Ordinal);
            if (page.Count > 0)
            {
                foreach (ContainerRespIndex mapping in await _Surface.Namespace.Database.ContainerRespIndexes.ListAsync(tenantId, token).ConfigureAwait(false))
                {
                    indexes[mapping.ContainerId] = mapping.RespIndex;
                }
            }

            JsonArray objects = new JsonArray();
            foreach (FrontendContainer container in page)
            {
                int found;
                int? index = indexes.TryGetValue(container.Id, out found) ? found : null;
                state.Touch(container, index);
                JsonObject? source = null;
                if (enriched != null) enriched.TryGetValue(container.BackendName, out source);
                objects.Add(ContainerNode(source, container, index));
            }

            long remaining = Math.Max(0, matched.Count - (long)offset - page.Count);
            JsonObject result = new JsonObject();
            result["Success"] = true;
            result["StartUtc"] = start;
            result["EndUtc"] = DateTime.UtcNow;
            result["MaxResults"] = query.MaxResults;
            result["ContinuationToken"] = remaining > 0 ? EncodeToken(offset + page.Count) : null;
            result["EndOfResults"] = remaining <= 0;
            result["TotalRecords"] = matched.Count;
            result["RecordsRemaining"] = remaining;
            result["Objects"] = objects;
            ContainerListPage answer = new ContainerListPage();
            answer.Page = result;
            return answer;
        }

        /// <summary>
        /// Turn a failed container flow into an answer: an authorization denial is the standard failure body; a node's
        /// refusal keeps the node's body, rewritten; anything else is a Warden error.
        /// </summary>
        /// <param name="state">Request state.</param>
        /// <param name="context">Request.</param>
        /// <param name="result">The failed result.</param>
        /// <param name="scope">The scope that was authorized.</param>
        /// <returns>The answer. Never null.</returns>
        public GatewayDecision Failure(RestRequestState state, RequestContext context, ContainerOperationResult result, OperationScope scope)
        {
            ArgumentNullException.ThrowIfNull(result);
            if (result.Outcome == ContainerOperationResultEnum.Denied && result.Decision != null) return _Surface.Denied(state, context, scope, result.Decision);
            if (result.Error == ContainerProvisioningService.ProtectionNotAllowed) _Surface.RecordDenial(context, scope, result.Message);
            if (result.Container != null) state.Touch(result.Container, result.RespIndex);
            string? nodeBody = result.Backend?.Body;
            if (result.Outcome == ContainerOperationResultEnum.BackendRejected && !String.IsNullOrEmpty(nodeBody))
            {
                return _Surface.Answer(state, context, result.StatusCode, _Surface.Rewriter.RewriteJson(nodeBody, state.Containers, false), null);
            }

            int status = result.StatusCode >= 400 && result.StatusCode <= 599 ? result.StatusCode : 500;
            return _Surface.Error(state, context, status, result.Error ?? "Error", result.Message);
        }

        private async Task<Dictionary<string, JsonObject>?> EnrichAsync(List<FrontendContainer> containers, Dictionary<string, string>? tags, bool caseInsensitive, CancellationToken token)
        {
            Dictionary<string, JsonObject> found = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            for (int start = 0; start < containers.Count; start += _MaxNames)
            {
                JsonArray names = new JsonArray();
                for (int i = start; i < containers.Count && i < start + _MaxNames; i++) names.Add(containers[i].BackendName);
                JsonObject query = new JsonObject();
                query["Names"] = names;
                query["MaxResults"] = _MaxNames;
                query["Ordering"] = "KeyAscending";
                if (tags != null)
                {
                    JsonObject tagObject = new JsonObject();
                    foreach (KeyValuePair<string, string> tag in tags) tagObject[tag.Key] = tag.Value;
                    query["Tags"] = tagObject;
                    query["CaseInsensitive"] = caseInsensitive;
                }

                BackendResult result = await _Surface.Node.SendAsync(HttpMethod.Post, "/v1.0/containers/enumerate", RestPayload.ToText(query), "container.enrich", token).ConfigureAwait(false);
                if (!result.IsSuccess || String.IsNullOrEmpty(result.Body)) return null;
                JsonObject? page;
                try
                {
                    page = JsonNode.Parse(result.Body) as JsonObject;
                }
                catch (JsonException)
                {
                    return null;
                }

                JsonArray? objects = page == null ? null : RestPayload.Get(page, "Objects") as JsonArray;
                if (objects == null) continue;
                foreach (JsonNode? item in objects)
                {
                    JsonObject? obj = item as JsonObject;
                    string? name = obj == null ? null : RestPayload.GetString(obj, "Name");
                    if (obj != null && name != null) found[name] = obj;
                }
            }

            return found;
        }

        /// <summary>
        /// A container as PepperX shows it, from the node's body when there is one, with the frontend name, Warden's
        /// container ID, and the tenant's RESP index, rewritten for <paramref name="state"/>.
        /// </summary>
        /// <param name="nodeBody">The node's container JSON, or null.</param>
        /// <param name="container">Frontend container.</param>
        /// <param name="index">The tenant's RESP index, or null.</param>
        /// <param name="state">Request state; the containers the answer may name.</param>
        /// <returns>The JSON text. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="container"/> or <paramref name="state"/> is null.</exception>
        public string ContainerJson(string? nodeBody, FrontendContainer container, int? index, RestRequestState state)
        {
            ArgumentNullException.ThrowIfNull(container);
            ArgumentNullException.ThrowIfNull(state);
            JsonObject? source = null;
            if (!String.IsNullOrEmpty(nodeBody))
            {
                try
                {
                    source = JsonNode.Parse(nodeBody) as JsonObject;
                }
                catch (JsonException)
                {
                    source = null;
                }
            }

            JsonObject node = ContainerNode(source, container, index);
            return _Surface.Rewriter.RewriteJson(RestPayload.ToText(node), state.Containers, false);
        }

        private static JsonObject ContainerNode(JsonObject? source, FrontendContainer container, int? index)
        {
            JsonObject node;
            if (source != null)
            {
                node = (JsonObject)source.DeepClone();
            }
            else
            {
                node = new JsonObject();
                node["Tags"] = new JsonObject();
                node["ObjectCount"] = 0;
                node["TotalBytes"] = 0;
                node["CreatedUtc"] = container.CreatedUtc;
                node["LastUpdateUtc"] = container.LastUpdateUtc;
            }

            RestPayload.Set(node, "Id", container.Id);
            RestPayload.Set(node, "Name", container.Name);
            RestPayload.Set(node, "RespDatabaseIndex", index == null ? null : JsonValue.Create(index.Value));
            return node;
        }

        private static string EncodeToken(int offset)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(_TokenPrefix + offset.ToString(CultureInfo.InvariantCulture))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static int? DecodeToken(string token)
        {
            try
            {
                string padded = token.Replace('-', '+').Replace('_', '/');
                padded = padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '=');
                string text = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
                if (!text.StartsWith(_TokenPrefix, StringComparison.Ordinal)) return null;
                int offset;
                if (!Int32.TryParse(text.Substring(_TokenPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out offset)) return null;
                return offset;
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
