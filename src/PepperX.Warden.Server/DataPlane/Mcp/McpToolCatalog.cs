namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane.Rest;

    /// <summary>
    /// The MCP tools a principal could ever call (W10.4), for filtering <c>tools/list</c>: system-only tools for system
    /// administrators; every other tool for administrators and tenant administrators; otherwise a tool whose operation
    /// some grant permits on at least one container (or tenant-wide). The command tools need only read access, since a
    /// read command is allowed with it. A tool absent from the operation scope map is never listed. Thread-safe.
    /// </summary>
    public sealed class McpToolCatalog
    {
        private readonly RestSurface _Surface;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">Shared data plane services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="surface"/> is null.</exception>
        public McpToolCatalog(RestSurface surface)
        {
            _Surface = surface ?? throw new ArgumentNullException(nameof(surface));
        }

        /// <summary>
        /// The tools the caller could call.
        /// </summary>
        /// <param name="context">The authenticated request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Tool names. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public async Task<HashSet<string>> AllowedAsync(RequestContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            HashSet<string> allowed = new HashSet<string>(StringComparer.Ordinal);
            bool system = context.IsAdmin || context.Authentication.PrincipalType == PrincipalTypeEnum.Administrator;
            string? bypass = RestSurface.BypassOf(context);
            EffectivePermissionSet? set = null;
            if (bypass == null && !String.IsNullOrEmpty(context.TenantId)) set = await _Surface.PermissionsAsync(context, token).ConfigureAwait(false);

            foreach (KeyValuePair<string, OperationScope> tool in OperationScopeMap.McpTools)
            {
                OperationScope scope = tool.Value;
                if (scope.Gate == OperationGateEnum.SystemOnly)
                {
                    if (system) allowed.Add(tool.Key);
                    continue;
                }

                if (bypass != null)
                {
                    allowed.Add(tool.Key);
                    continue;
                }

                if (set == null) continue;
                if (set.FullAccess || Could(set, scope)) allowed.Add(tool.Key);
            }

            return allowed;
        }

        /// <summary>
        /// Remove the tools a caller may not see from a <c>tools/list</c> result.
        /// </summary>
        /// <param name="result">The result object (with a <c>tools</c> array), or null.</param>
        /// <param name="allowed">Tools the caller may see.</param>
        /// <returns>The number of tools removed.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="allowed"/> is null.</exception>
        public static int Filter(JsonNode? result, HashSet<string> allowed)
        {
            ArgumentNullException.ThrowIfNull(allowed);
            JsonObject? obj = result as JsonObject;
            JsonArray? tools = obj == null ? null : obj["tools"] as JsonArray;
            if (tools == null) return 0;
            int removed = 0;
            for (int i = tools.Count - 1; i >= 0; i--)
            {
                JsonObject? tool = tools[i] as JsonObject;
                JsonValue? name = tool == null ? null : tool["name"] as JsonValue;
                string? text = name != null && name.GetValueKind() == JsonValueKind.String ? name.GetValue<string>() : null;
                if (text == null || !allowed.Contains(text))
                {
                    tools.RemoveAt(i);
                    removed++;
                }
            }

            return removed;
        }

        private static bool Could(EffectivePermissionSet set, OperationScope scope)
        {
            ResourceTypeEnum resource = scope.ResourceType;
            OperationTypeEnum operation = scope.OperationType;
            if (scope.IsPayloadDependent) operation = OperationTypeEnum.Read;
            bool collection = OperationScopeMap.ResourceScopable.Contains(resource);
            return PermissionEvaluator.Evaluate(set, resource, operation, null, scope.IsAdminClass, collection).IsPermitted;
        }
    }
}
