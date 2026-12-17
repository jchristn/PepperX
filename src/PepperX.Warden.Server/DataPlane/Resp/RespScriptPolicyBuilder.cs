namespace PepperX.Warden.Server.DataPlane.Resp
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Settings;

    /// <summary>
    /// Builds the rules the node applies to the commands inside a principal's scripts. For every container the principal
    /// can select, each command a script can call is put to the same evaluator that decides the command when a client
    /// sends it directly, so a command is allowed inside a script exactly when it is allowed outside one. The decisions
    /// are not audited: nothing has been asked for yet. Thread-safe.
    /// </summary>
    public sealed class RespScriptPolicyBuilder
    {
        private readonly AuthorizationEvaluator _Quiet;
        private readonly IRespContainerResolver _Containers;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="authorization">The evaluator used for direct commands; only its permission resolver is used.</param>
        /// <param name="containers">Container resolver.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public RespScriptPolicyBuilder(AuthorizationEvaluator authorization, IRespContainerResolver containers)
        {
            ArgumentNullException.ThrowIfNull(authorization);
            _Quiet = new AuthorizationEvaluator(authorization.Resolver);
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
        }

        /// <summary>
        /// Build a policy from the principal's permissions now.
        /// </summary>
        /// <param name="context">The authenticated connection. Read only.</param>
        /// <param name="selected">The connection's container, or null when none is selected. Listed by name when no
        /// database index selects it.</param>
        /// <param name="settings">Scripting settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The policy. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> or <paramref name="settings"/> is null.</exception>
        /// <exception cref="InvalidOperationException">The connection has no tenant and is not a system administrator's.</exception>
        public async Task<RespScriptPolicy> BuildAsync(RequestContext context, RespContainerTarget? selected, ScriptingSettings settings, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(settings);
            string? tenantId = context.TenantId;
            if (String.IsNullOrEmpty(tenantId))
            {
                if (!context.IsAdmin) throw new InvalidOperationException("The connection has no tenant.");
                return await BuildForNodeAsync(context, settings, token).ConfigureAwait(false);
            }

            SortedDictionary<int, RespContainerTarget> indexes = await _Containers.ListIndexesAsync(context, token).ConfigureAwait(false);
            List<string> considered = new List<string>();
            List<string> sets = new List<string>();
            List<List<string>> commandSets = new List<List<string>>();
            bool refuses = false;
            using (MemoryStream stream = new MemoryStream())
            {
                using (Utf8JsonWriter json = new Utf8JsonWriter(stream))
                {
                    json.WriteStartObject();
                    json.WriteString("Scope", ScriptScopeCleaner.ScopeOf(tenantId));
                    json.WriteString("ChannelPrefix", Encoding.UTF8.GetString(new RespChannelPrefix(tenantId).Channel));
                    json.WriteStartArray("Containers");
                    foreach (KeyValuePair<int, RespContainerTarget> entry in indexes)
                    {
                        considered.Add(entry.Value.BackendName);
                        if (await WriteContainerAsync(json, context, entry.Value, entry.Key, sets, commandSets, token).ConfigureAwait(false)) refuses = true;
                    }

                    if (selected != null && !considered.Contains(selected.BackendName))
                    {
                        considered.Add(selected.BackendName);
                        if (await WriteContainerAsync(json, context, selected, null, sets, commandSets, token).ConfigureAwait(false)) refuses = true;
                    }

                    json.WriteEndArray();
                    WriteSets(json, commandSets);
                    json.WriteBoolean("AllowCrossDatabase", false);
                    json.WriteBoolean("AllowLog", settings.AllowLog);
                    json.WriteNumber("MaxDurationMs", settings.MaxDurationMs);
                    json.WriteNumber("MaxConcurrent", settings.MaxConcurrentPerTenant);
                    json.WriteEndObject();
                }

                return new RespScriptPolicy(Encoding.UTF8.GetString(stream.ToArray()), refuses, considered);
            }
        }

        private async Task<RespScriptPolicy> BuildForNodeAsync(RequestContext context, ScriptingSettings settings, CancellationToken token)
        {
            List<string> allowed = await AllowedAsync(context, null, false, token).ConfigureAwait(false);
            using (MemoryStream stream = new MemoryStream())
            {
                using (Utf8JsonWriter json = new Utf8JsonWriter(stream))
                {
                    json.WriteStartObject();
                    json.WriteString("Scope", String.Empty);
                    json.WriteNumber("AnyDatabase", 0);
                    WriteSets(json, new List<List<string>> { allowed });
                    json.WriteBoolean("AllowCrossDatabase", true);
                    json.WriteBoolean("AllowLog", settings.AllowLog);
                    json.WriteEndObject();
                }

                return new RespScriptPolicy(Encoding.UTF8.GetString(stream.ToArray()), allowed.Count < RespScriptCommand.All.Count, null);
            }
        }

        private async Task<bool> WriteContainerAsync(Utf8JsonWriter json, RequestContext context, RespContainerTarget target, int? index, List<string> sets, List<List<string>> commandSets, CancellationToken token)
        {
            // A principal that may not read a container cannot select it, so its scripts must not reach it either.
            AuthorizationDecision readable = await DecideAsync(context, OperationScopeMap.ScriptContainer, target.ResourceId, token).ConfigureAwait(false);
            if (!readable.IsPermitted) return true;
            List<string> allowed = await AllowedAsync(context, target.ResourceId, true, token).ConfigureAwait(false);
            string key = String.Join(' ', allowed);
            int set = sets.IndexOf(key);
            if (set < 0)
            {
                set = sets.Count;
                sets.Add(key);
                commandSets.Add(allowed);
            }

            json.WriteStartObject();
            json.WriteString("Name", target.BackendName);
            if (index != null) json.WriteNumber("Database", index.Value);
            json.WriteNumber("Commands", set);
            json.WriteEndObject();
            return allowed.Count < RespScriptCommand.All.Count;
        }

        private async Task<List<string>> AllowedAsync(RequestContext context, string? resourceId, bool tenant, CancellationToken token)
        {
            Dictionary<int, bool> decided = new Dictionary<int, bool>();
            List<string> allowed = new List<string>();
            foreach (RespScriptCommand command in RespScriptCommand.All)
            {
                OperationScope scope = command.Scope;
                if (!scope.IsMapped || (tenant && command.NeverForTenants)) continue;

                // The same target as for a direct command: the container, or the tenant for tenant-wide types.
                string? target = scope.ResourceParameter != null ? resourceId : null;
                int key = ((int)scope.ResourceType << 16) | ((int)scope.OperationType << 8) | ((int)scope.Gate << 4) | (scope.IsAdminClass ? 2 : 0) | (scope.ResourceParameter != null ? 1 : 0);
                bool permitted;
                if (!decided.TryGetValue(key, out permitted))
                {
                    AuthorizationDecision decision = await DecideAsync(context, scope, target, token).ConfigureAwait(false);
                    permitted = decision.IsPermitted;
                    decided[key] = permitted;
                }

                if (permitted) allowed.Add(command.Name);
            }

            return allowed;
        }

        private Task<AuthorizationDecision> DecideAsync(RequestContext context, OperationScope scope, string? resourceId, CancellationToken token)
        {
            // The evaluator writes its decision into the context, and this one belongs to the connection.
            RequestContext copy = new RequestContext();
            copy.Protocol = ProtocolEnum.Resp;
            copy.TenantId = context.TenantId;
            copy.Authentication = context.Authentication;
            return _Quiet.AuthorizeAsync(copy, scope, resourceId, token);
        }

        private static void WriteSets(Utf8JsonWriter json, List<List<string>> commandSets)
        {
            json.WriteStartArray("CommandSets");
            foreach (List<string> set in commandSets)
            {
                json.WriteStartArray();
                foreach (string name in set) json.WriteStringValue(name);
                json.WriteEndArray();
            }

            json.WriteEndArray();
        }
    }
}
