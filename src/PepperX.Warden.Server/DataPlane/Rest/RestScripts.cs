namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane.Resp;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;

    /// <summary>
    /// Scripts and functions in <c>/command</c> and <c>/transaction</c> bodies, on REST and WebSockets. Warden puts the
    /// caller's permissions for the request's container into the body (<see cref="RulesProperty"/>) and
    /// <see cref="Marker"/> before the name of each script command. A node that does not know them answers that the
    /// command is unknown, so no script can run without its rules. The node then reports the commands it refused inside
    /// the script, which go to the audit. Thread-safe.
    /// </summary>
    public sealed class RestScripts
    {
        /// <summary>
        /// Word before a script command that comes with rules. Clients may not send it.
        /// </summary>
        public const string Marker = "PEPPERX.SCRIPTCONTEXT";

        /// <summary>
        /// Body property with the rules. Clients may not send it.
        /// </summary>
        public const string RulesProperty = "ScriptContext";

        /// <summary>
        /// REST response header with the commands the node refused inside the scripts. Never sent to clients.
        /// </summary>
        public const string DenialsHeader = "x-pepperx-script-denials";

        /// <summary>
        /// The same as a property of a WebSocket response. Never sent to clients.
        /// </summary>
        public const string DenialsProperty = "ScriptDenials";

        /// <summary>
        /// What a caller is told when the rules could not be built, or the node did not take them.
        /// </summary>
        public const string UnavailableMessage = "Scripts are not available: Warden could not give the node the caller's permissions.";

        /// <summary>
        /// Why an administrator without a tenant runs no script.
        /// </summary>
        public const string TenantNeeded = "scripts need a tenant: name one in the x-tenant-guid header";

        /// <summary>
        /// Audit service for the refusals, or null to record none.
        /// </summary>
        public AuditService? Audit { get; set; } = null;

        private const string _Header = "[RestScripts] ";
        private const string _NotConfirmed = "the node did not confirm the rules for commands inside scripts";
        private const string _Missed = "the connection ended before the node reported which commands it refused inside scripts";
        private readonly RespScriptPolicyBuilder _Builder;
        private readonly Func<ScriptingSettings> _Settings;
        private readonly LoggingModule? _Logging;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="authorization">The evaluator used for direct commands.</param>
        /// <param name="settings">Returns the scripting settings in force.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="authorization"/> or <paramref name="settings"/> is null.</exception>
        public RestScripts(AuthorizationEvaluator authorization, Func<ScriptingSettings> settings, LoggingModule? logging)
        {
            ArgumentNullException.ThrowIfNull(authorization);

            // Without database numbers, the rules name the container of the request and no other.
            _Builder = new RespScriptPolicyBuilder(authorization, new UnavailableRespContainerResolver());
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
        }

        /// <summary>
        /// The settings for one request.
        /// </summary>
        /// <returns>The settings, or null when scripting is off.</returns>
        public ScriptingSettings? Current()
        {
            ScriptingSettings settings = _Settings();
            return settings.Enabled ? settings : null;
        }

        /// <summary>
        /// The first script scope of a classified payload.
        /// </summary>
        /// <param name="scopes">Scopes of the payload.</param>
        /// <returns>The scope, or null when the payload calls no script.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="scopes"/> is null.</exception>
        public static OperationScope? ScopeOf(List<OperationScope> scopes)
        {
            ArgumentNullException.ThrowIfNull(scopes);
            return scopes.Find(scope => scope.ResourceType == ResourceTypeEnum.Script);
        }

        /// <summary>
        /// Put the caller's permissions into an authorized payload.
        /// </summary>
        /// <param name="body">A body that calls a script. Changed in place.</param>
        /// <param name="transaction">Whether it is a <c>/transaction</c> body; otherwise a <c>/command</c> body.</param>
        /// <param name="context">The authenticated request.</param>
        /// <param name="container">Container of the request.</param>
        /// <param name="scope">Scope of the script command.</param>
        /// <param name="settings">Scripting settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What to keep until the node answers, or null when the permissions could not be built: nothing may be
        /// forwarded then.</returns>
        public async Task<RestScriptCall?> ApplyAsync(JsonObject body, bool transaction, RequestContext context, FrontendContainer container, OperationScope scope, ScriptingSettings settings, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(body);
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(container);
            RespScriptPolicy policy;
            try
            {
                policy = await _Builder.BuildAsync(context, new RespContainerTarget(container.Name, container.BackendName, container.Id), settings, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                _Logging?.Warn(_Header + "request " + context.RequestId + " script permissions could not be built: " + e.GetType().Name + ": " + e.Message);
                return null;
            }

            // Each route reads only its own property, and so does the node.
            bool marked = false;
            if (!transaction)
            {
                marked = Mark(body);
            }
            else if (RestPayload.Get(body, "Commands") is JsonArray commands)
            {
                foreach (JsonNode? command in commands)
                {
                    if (command is JsonObject entry && Mark(entry)) marked = true;
                }
            }

            if (!marked) return null;
            RestPayload.Set(body, RulesProperty, policy.Json);
            return new RestScriptCall(Copy(context), scope, policy.Refuses);
        }

        /// <summary>
        /// Audit the denial of a script for which no rules could be built.
        /// </summary>
        /// <param name="surface">Surface that records it.</param>
        /// <param name="context">Request.</param>
        /// <param name="scope">Scope of the script command.</param>
        public static void NotConfirmed(RestSurface surface, RequestContext context, OperationScope scope)
        {
            ArgumentNullException.ThrowIfNull(surface);
            surface.RecordDenial(context, scope, _NotConfirmed);
        }

        /// <summary>
        /// Audit what the node answered.
        /// </summary>
        /// <param name="call">The call.</param>
        /// <param name="denials">The node's list of refused commands as JSON text, or null when it sent none.</param>
        /// <param name="status">The node's status.</param>
        /// <param name="error">The node's error text, or null.</param>
        /// <returns>True when the node did not take the rules. Nothing ran, and the caller gets
        /// <see cref="UnavailableMessage"/> in place of the node's error.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="call"/> is null.</exception>
        public bool Report(RestScriptCall call, string? denials, int status, string? error)
        {
            ArgumentNullException.ThrowIfNull(call);
            JsonArray? list = denials == null ? null : Parse(denials);
            if (list != null)
            {
                foreach (JsonNode? item in list)
                {
                    if (item is JsonObject denial) Refused(call, denial);
                }

                return false;
            }

            if (status >= 400 && status < 500)
            {
                // The node accepts the rules first, so without a list nothing ran. Its error names the marker or the
                // property when they are the problem; any other error is about the request.
                if (error == null || !(error.Contains("ScriptContext", StringComparison.OrdinalIgnoreCase) || error.Contains("script context", StringComparison.OrdinalIgnoreCase))) return false;
                RequestContext context = Copy(call.Context);
                context.RequestType = call.Scope.RequestType;
                Record(context, call.Scope, _NotConfirmed);
                return true;
            }

            Missed(call);
            return false;
        }

        /// <summary>
        /// Audit that the node's list did not arrive, so that a client cannot keep a refused command out of the audit by
        /// hanging up.
        /// </summary>
        /// <param name="call">The call.</param>
        /// <exception cref="ArgumentNullException"><paramref name="call"/> is null.</exception>
        public void Missed(RestScriptCall call)
        {
            ArgumentNullException.ThrowIfNull(call);
            if (!call.Refuses) return;
            RequestContext context = Copy(call.Context);
            context.RequestType = call.Scope.RequestType;
            Record(context, call.Scope, _Missed);
        }

        private void Refused(RestScriptCall call, JsonObject denial)
        {
            string name = RestPayload.GetString(denial, "Command") ?? "unknown";
            string script = RestPayload.GetString(denial, "Script") ?? "unknown";
            long count = RestPayload.Get(denial, "Count") is JsonValue value && value.TryGetValue<long>(out long times) ? times : 1;
            int bar = name.IndexOf('|', StringComparison.Ordinal);
            OperationScope scope = bar < 0 ? OperationScopeMap.ClassifyResp(name, null) : OperationScopeMap.ClassifyResp(name.Substring(0, bar), name.Substring(bar + 1));
            RequestContext context = Copy(call.Context);
            context.RequestType = scope.IsMapped ? scope.RequestType : "Resp:" + name.ToUpperInvariant();
            Record(context, scope, "refused inside script " + script + ", " + count + (count == 1 ? " time" : " times"));
        }

        private void Record(RequestContext context, OperationScope scope, string reason)
        {
            AuditService? audit = Audit;
            if (audit == null) return;
            context.Authorization.ResourceType = scope.ResourceType;
            context.Authorization.OperationType = scope.OperationType;
            context.Authorization.Result = AuthorizationResultEnum.DeniedImplicit;
            _ = Task.Run(() => audit.RecordDenialAsync(context, reason, 403));
        }

        private static bool Mark(JsonObject command)
        {
            string? text = RestPayload.GetString(command, "Command");
            if (text == null) return false;
            string[] words = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || !OperationScopeMap.ClassifyScript(words[0], null).IsMapped) return false;
            words[0] = words[0].ToUpperInvariant();
            RestPayload.Set(command, "Command", Marker + " " + String.Join(' ', words));
            return true;
        }

        private static JsonArray? Parse(string json)
        {
            try
            {
                return JsonNode.Parse(json) as JsonArray;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static RequestContext Copy(RequestContext from)
        {
            RequestContext context = new RequestContext();
            context.Protocol = from.Protocol;
            context.Method = from.Method;
            context.RawUrl = from.RawUrl;
            context.RequestType = from.RequestType;
            context.CorrelationId = from.CorrelationId;
            context.TraceId = from.TraceId;
            context.SourceIp = from.SourceIp;
            context.UserAgent = from.UserAgent;
            context.TenantId = from.TenantId;
            context.Authentication = from.Authentication;
            return context;
        }
    }
}
