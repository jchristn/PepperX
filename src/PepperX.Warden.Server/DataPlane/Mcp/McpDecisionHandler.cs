namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.DataPlane.Rest;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;

    /// <summary>
    /// The MCP over HTTP surface's decision handler and response and event transforms (W10). Every request is
    /// authenticated (bearer token or access key headers, W4); a presented <c>MCP-Session-Id</c> must be bound to the
    /// caller (W10.1); every JSON-RPC message of a body (or batch) is classified with the operation scope map, and
    /// anything unmapped is refused with a JSON-RPC error and audited (D6); tool calls are authorized and their container
    /// arguments rewritten to backend names (W10.2); replies and server-sent events are rewritten back and filtered
    /// (W10.3, W10.4). Thread-safe.
    /// </summary>
    public sealed class McpDecisionHandler
    {
        /// <summary>
        /// Shared services.
        /// </summary>
        public RestSurface Surface { get; }

        /// <summary>
        /// Session bindings.
        /// </summary>
        public McpSessionBinder Sessions { get; }

        private const string _Header = "[McpDecisionHandler] ";
        private static readonly OperationScope _SessionScope = new OperationScope("McpSession", ResourceTypeEnum.Session, OperationTypeEnum.Read, OperationGateEnum.Authenticated, false, false, null, true);
        private readonly McpProtocolSettings _Options;
        private readonly McpToolRouter _Router;
        private readonly McpToolCatalog _Catalog;
        private readonly McpResponseRewriter _Replies;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">Shared data plane services.</param>
        /// <param name="sessions">Session bindings.</param>
        /// <param name="options">MCP protocol limits.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public McpDecisionHandler(RestSurface surface, McpSessionBinder sessions, McpProtocolSettings options)
        {
            Surface = surface ?? throw new ArgumentNullException(nameof(surface));
            Sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            _Options = options ?? throw new ArgumentNullException(nameof(options));
            _Router = new McpToolRouter(surface);
            _Catalog = new McpToolCatalog(surface);
            _Replies = new McpResponseRewriter(surface.Rewriter);
        }

        /// <summary>
        /// Register the decision handler, the response transform, and the event transform under
        /// <see cref="DataPlaneIds.McpHttpHandler"/>.
        /// </summary>
        /// <param name="gate">Gate.</param>
        /// <exception cref="ArgumentNullException"><paramref name="gate"/> is null.</exception>
        public void Register(DataPlaneGate gate)
        {
            ArgumentNullException.ThrowIfNull(gate);
            gate.Register(DataPlaneIds.McpHttpHandler, DecideAsync);
            gate.RegisterTransform(DataPlaneIds.McpHttpHandler, TransformAsync);
            gate.RegisterEventTransform(DataPlaneIds.McpHttpHandler, TransformEventAsync);
        }

        /// <summary>
        /// Decide one MCP over HTTP request.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="gateway"/> is null.</exception>
        public async Task<GatewayDecision> DecideAsync(GatewayDecisionContext gateway, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(gateway);
            RequestContext context = GatewayRequestBuilder.Context(gateway, ProtocolEnum.McpHttp);
            McpRequestState state = new McpRequestState();
            state.FrontendPath = gateway.Path;
            try
            {
                return await DecideCoreAsync(gateway, context, state, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Surface.Logging?.Warn(_Header + "request " + context.RequestId + " failed: " + ex.GetType().Name + ": " + ex.Message);
                return Reply(state, context, 500, McpJsonRpc.Error(null, McpErrorCodes.InternalError, "The request could not be processed."), null);
            }
        }

        /// <summary>
        /// Transform one forwarded response: bind or end the session, rewrite header values, and rewrite the JSON-RPC
        /// replies by plan, merging Warden's own replies to the rest of a batch.
        /// </summary>
        /// <param name="response">Response context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="response"/> is null.</exception>
        public async Task TransformAsync(GatewayResponseContext response, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(response);
            McpRequestState? state = response.State as McpRequestState;
            if (state == null) return;
            Stopwatch watch = Stopwatch.StartNew();
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.RewriteOut))
            {
                try
                {
                    await SessionAsync(response, state, token).ConfigureAwait(false);
                    Transform(response, state);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    WardenTelemetry.RecordRewriteError(ProtocolEnum.McpHttp);
                    throw;
                }
            }

            WardenTelemetry.RecordStage(ProtocolEnum.McpHttp, RequestStageEnum.Rewrite, watch.Elapsed.TotalSeconds);
        }

        /// <summary>
        /// Transform one server-sent event of a session stream: an event that names a container the caller cannot read
        /// is dropped, and the rest have backend names rewritten to frontend names.
        /// </summary>
        /// <param name="context">Event context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public Task TransformEventAsync(GatewayEventStreamContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            McpRequestState? state = context.State as McpRequestState;
            if (state == null)
            {
                context.Drop();
                return Task.CompletedTask;
            }

            string? data = context.Event.Data;
            if (String.IsNullOrEmpty(data)) return Task.CompletedTask;
            string? rewritten = _Replies.RewriteEvent(data, state);
            if (rewritten == null) context.Drop();
            else if (!ReferenceEquals(rewritten, data)) context.Event.Data = rewritten;
            return Task.CompletedTask;
        }

        private async Task<GatewayDecision> DecideCoreAsync(GatewayDecisionContext gateway, RequestContext context, McpRequestState state, CancellationToken token)
        {
            string method = gateway.Method.ToUpperInvariant();
            if (method == "OPTIONS") return Preflight(gateway, state, context);
            string path = gateway.Path.Length > 1 ? gateway.Path.TrimEnd('/') : gateway.Path;
            bool post = method == "POST" && (path == McpBodyRoutes.McpPath || path == McpBodyRoutes.RpcPath);
            bool stream = method == "GET" && (path == McpBodyRoutes.McpPath || path == McpBodyRoutes.EventsPath);
            bool end = method == "DELETE" && path == McpBodyRoutes.McpPath;

            AuthenticationOutcome outcome;
            Stopwatch authWatch = Stopwatch.StartNew();
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.Authenticate))
            {
                outcome = await Surface.Authentication.AuthenticateAsync(GatewayRequestBuilder.Authentication(gateway, ProtocolEnum.McpHttp), context, token).ConfigureAwait(false);
            }

            WardenTelemetry.RecordStage(ProtocolEnum.McpHttp, RequestStageEnum.Authenticate, authWatch.Elapsed.TotalSeconds);
            if (!outcome.Continue)
            {
                NameValueCollection headers = new NameValueCollection();
                if (outcome.StatusCode == 401) headers.Add("WWW-Authenticate", "Bearer");
                if (outcome.RetryAfterSeconds != null) headers.Add("Retry-After", outcome.RetryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture));
                return Reply(state, context, outcome.StatusCode, McpJsonRpc.Error(null, McpErrorCodes.AuthenticationFailed, outcome.Message ?? "Authentication failed."), headers);
            }

            if (!context.IsAuthenticated)
            {
                NameValueCollection headers = new NameValueCollection();
                headers.Add("WWW-Authenticate", "Bearer");
                return Reply(state, context, 401, McpJsonRpc.Error(null, McpErrorCodes.AuthenticationFailed, "Authentication is required: send a bearer token or an access key."), headers);
            }

            state.PrincipalType = context.Authentication.PrincipalType;
            state.PrincipalId = McpSessionBinder.PrincipalKey(context);
            state.AuthSessionId = context.Authentication.SessionId;
            state.Raw = String.IsNullOrEmpty(context.TenantId) && context.IsAdmin && !Surface.RequireTenantHeaderForAdmins;

            if (!post && !stream && !end)
            {
                AuthorizationDecision unmapped = await AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
                return Reply(state, context, 403, _Router.Denied(McpMessage.From(null), context, OperationScopeMap.Unmapped, unmapped).Reply!, null);
            }

            string? session = gateway.Headers.Get(McpBodyRoutes.SessionHeader);
            if (String.IsNullOrEmpty(session) && stream)
            {
                NameValueCollection query = RestSurface.Query(gateway);
                session = query.Get("session") ?? query.Get("sessionId");
            }

            if (!String.IsNullOrEmpty(session))
            {
                McpSessionCheckEnum check = await Sessions.CheckAsync(context, session, token).ConfigureAwait(false);
                if (check != McpSessionCheckEnum.Valid)
                {
                    Surface.RecordDenial(context, _SessionScope, "the MCP session is " + check.ToString().ToLowerInvariant() + " for this principal");
                    return Reply(state, context, 404, McpJsonRpc.Error(null, McpErrorCodes.SessionNotFound, "Session not found."), null);
                }
            }

            if (end)
            {
                if (String.IsNullOrEmpty(session)) return Reply(state, context, 400, McpJsonRpc.Error(null, McpErrorCodes.InvalidRequest, "MCP-Session-Id is required."), null);
                state.EndSession = session;
                state.RequestType = "McpSessionEnd";
                return Forward(state, context, GatewayResponseModeEnum.HeadersOnly);
            }

            if (stream) return await StreamAsync(state, context, token).ConfigureAwait(false);
            return await PostAsync(gateway, state, context, token).ConfigureAwait(false);
        }

        private async Task<GatewayDecision> StreamAsync(McpRequestState state, RequestContext context, CancellationToken token)
        {
            state.RequestType = "McpEventStream";
            if (state.Raw) return Forward(state, context, GatewayResponseModeEnum.None);
            if (String.IsNullOrEmpty(context.TenantId))
            {
                return Reply(state, context, 400, McpJsonRpc.Error(null, McpErrorCodes.TenantRequired, "Name the tenant with the x-tenant-guid header."), null);
            }

            // The stream may carry replies and notifications about any container the caller can read; the rest are
            // dropped event by event.
            List<FrontendContainer> all = await Surface.TenantContainersAsync(context.TenantId, token).ConfigureAwait(false);
            List<FrontendContainer> readable = await Surface.PermittedAsync(context, RestSurface.BypassOf(context), all, ResourceTypeEnum.Object, OperationTypeEnum.Read, false, token).ConfigureAwait(false);
            foreach (FrontendContainer container in readable) state.Touch(container);
            return Forward(state, context, GatewayResponseModeEnum.EventStream);
        }

        private async Task<GatewayDecision> PostAsync(GatewayDecisionContext gateway, McpRequestState state, RequestContext context, CancellationToken token)
        {
            switch (gateway.BodyState)
            {
                case GatewayBodyStateEnum.TooLarge:
                    return Reply(state, context, 413, McpJsonRpc.Error(null, McpErrorCodes.BodyRejected, "The body is larger than DataPlane.McpProtocol.DecisionBodyLimitBytes (" + _Options.DecisionBodyLimitBytes.ToString(CultureInfo.InvariantCulture) + " bytes)."), null);
                case GatewayBodyStateEnum.Streamed:
                    return Reply(state, context, 411, McpJsonRpc.Error(null, McpErrorCodes.BodyRejected, "Send the body with Content-Length so Warden can inspect it."), null);
            }

            McpEnvelope envelope;
            Stopwatch classify = Stopwatch.StartNew();
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.Classify))
            {
                envelope = McpEnvelope.Parse(gateway.BodyState == GatewayBodyStateEnum.Buffered ? gateway.Body : ReadOnlyMemory<byte>.Empty);
            }

            WardenTelemetry.RecordStage(ProtocolEnum.McpHttp, RequestStageEnum.Classify, classify.Elapsed.TotalSeconds);
            if (envelope.ParseError) return Reply(state, context, 400, McpJsonRpc.Error(null, McpErrorCodes.ParseError, "Parse error: the body is not JSON."), null);
            if (envelope.Messages.Count == 0) return Reply(state, context, 400, McpJsonRpc.Error(null, McpErrorCodes.InvalidRequest, "Invalid request: the batch is empty."), null);
            state.IsBatch = envelope.IsBatch;

            string? routing = RoutingMismatch(gateway, envelope);
            if (routing != null) return Reply(state, context, 400, McpJsonRpc.Error(envelope.IsBatch ? null : envelope.Messages[0].Id, McpErrorCodes.InvalidRequest, routing), null);

            JsonArray forwarded = new JsonArray();
            List<string> types = new List<string>();
            foreach (McpMessage message in envelope.Messages)
            {
                McpOutcome outcome = await MessageAsync(message, state, context, token).ConfigureAwait(false);
                if (message.Method != null && types.Count < 4) types.Add(message.ToolName ?? message.Method);
                if (outcome.Forward)
                {
                    forwarded.Add(message.Node!.DeepClone());
                    if (message.IdKey != null) state.Plans[message.IdKey] = outcome.Plan;
                }
                else if (outcome.Reply != null && message.Kind != McpMessageKindEnum.Notification)
                {
                    // A notification gets no reply, even when refused; the refusal is audited.
                    state.Replies.Add(outcome.Reply);
                }
            }

            state.RequestType = types.Count == 0 ? "McpMessage" : String.Join(",", types);
            if (forwarded.Count == 0)
            {
                if (state.Replies.Count == 0) return Answer(state, context, 202, null, null);
                JsonNode body = envelope.IsBatch ? ToArray(state.Replies) : state.Replies[0];
                return Answer(state, context, 200, body.ToJsonString(), null);
            }

            GatewayResponseModeEnum mode = GatewayResponseModeEnum.Buffered;
            if (state.Plans.Count == 0)
            {
                if (state.Replies.Count == 0)
                {
                    // Only notifications: the node answers 202 without a body, so only its headers are seen.
                    mode = GatewayResponseModeEnum.HeadersOnly;
                }
                else
                {
                    // Notifications and Warden's replies: a ping makes the node answer with a body to join them to.
                    string synthetic = "warden-" + Guid.NewGuid().ToString("N");
                    JsonObject ping = new JsonObject();
                    ping["jsonrpc"] = "2.0";
                    ping["id"] = synthetic;
                    ping["method"] = "ping";
                    forwarded.Add(ping);
                    state.SyntheticIdKey = McpMessage.KeyOf(JsonValue.Create(synthetic));
                    state.Plans[state.SyntheticIdKey] = McpReplyPlanEnum.None;
                }
            }

            JsonNode send = envelope.IsBatch ? forwarded : forwarded[0]!.DeepClone();
            byte[] bytes = Encoding.UTF8.GetBytes(send.ToJsonString());
            GatewayDecision decision = Forward(state, context, mode);
            decision.ReplaceBody(bytes, PepperX.Warden.Core.Constants.JsonContentType);
            return decision;
        }

        private async Task<McpOutcome> MessageAsync(McpMessage message, McpRequestState state, RequestContext context, CancellationToken token)
        {
            switch (message.Kind)
            {
                case McpMessageKindEnum.Invalid:
                    return McpOutcome.Answer(McpJsonRpc.Error(message.Id, McpErrorCodes.InvalidRequest, "Invalid request."));
                case McpMessageKindEnum.Response:
                    // PepperX sends no server requests, so a client response has nowhere to go.
                    return McpOutcome.Drop();
            }

            bool call = String.Equals(message.Method, "tools/call", StringComparison.Ordinal);
            OperationScope scope = OperationScopeMap.ClassifyMcp(message.Method, message.ToolName);
            if (call && (message.ToolName == null || message.Arguments == null))
            {
                return McpOutcome.Answer(McpJsonRpc.Error(message.Id, McpErrorCodes.InvalidParams, "Invalid params: tools/call needs a name and an arguments object."));
            }

            if (!scope.IsMapped || scope.Gate == OperationGateEnum.Anonymous)
            {
                await AuthorizeAsync(context, OperationScopeMap.Unmapped, null, token).ConfigureAwait(false);
                if (call) return McpOutcome.Answer(McpJsonRpc.Error(message.Id, McpErrorCodes.InvalidParams, "Unknown tool: " + message.ToolName));
                return McpOutcome.Answer(McpJsonRpc.Error(message.Id, McpErrorCodes.MethodNotFound, "Method not found: " + message.Method));
            }

            if (!call)
            {
                if (String.Equals(message.Method, "initialize", StringComparison.Ordinal)) state.BindSession = true;
                if (String.Equals(message.Method, "tools/list", StringComparison.Ordinal))
                {
                    state.AllowedTools = await _Catalog.AllowedAsync(context, token).ConfigureAwait(false);
                    return McpOutcome.Send(McpReplyPlanEnum.ToolsList);
                }

                return McpOutcome.Send(McpReplyPlanEnum.None);
            }

            if (String.Equals(message.ToolName, "pepperx_analytics", StringComparison.Ordinal))
            {
                OperationScope view = OperationScopeMap.ClassifyAnalyticsView(RestPayload.GetString(message.Arguments!, "view"));
                if (view.IsMapped && view.Gate == OperationGateEnum.SystemOnly) scope = view;
            }

            if (scope.Gate == OperationGateEnum.SystemOnly)
            {
                AuthorizationDecision system = await AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
                if (!system.IsPermitted) return _Router.Denied(message, context, scope, system);
                return McpOutcome.Send(McpReplyPlanEnum.None);
            }

            if (String.IsNullOrEmpty(context.TenantId))
            {
                if (state.Raw)
                {
                    AuthorizationDecision raw = await AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
                    if (!raw.IsPermitted) return _Router.Denied(message, context, scope, raw);
                    return McpOutcome.Send(McpReplyPlanEnum.None);
                }

                return McpOutcome.Answer(McpJsonRpc.Error(message.Id, McpErrorCodes.TenantRequired, "Name the tenant with the x-tenant-guid header."));
            }

            Stopwatch rewrite = Stopwatch.StartNew();
            McpOutcome routed;
            using (Activity? span = WardenTelemetry.StartStage(StageSpanEnum.RewriteIn))
            {
                routed = await _Router.RouteAsync(message, scope, state, context, token).ConfigureAwait(false);
            }

            WardenTelemetry.RecordStage(ProtocolEnum.McpHttp, RequestStageEnum.Rewrite, rewrite.Elapsed.TotalSeconds);
            return routed;
        }

        private static string? RoutingMismatch(GatewayDecisionContext gateway, McpEnvelope envelope)
        {
            string? headerMethod = gateway.Headers.Get("Mcp-Method");
            string? headerName = gateway.Headers.Get("Mcp-Name");
            if (headerMethod == null && headerName == null) return null;
            if (envelope.IsBatch) return "Invalid request: routing headers cannot accompany a batch.";
            McpMessage message = envelope.Messages[0];
            if (headerMethod != null && !String.Equals(headerMethod, message.Method, StringComparison.Ordinal)) return "Invalid request: Mcp-Method does not match the body.";
            if (headerName != null && message.ToolName != null && !String.Equals(headerName, message.ToolName, StringComparison.Ordinal)) return "Invalid request: Mcp-Name does not match the body.";
            return null;
        }

        private async Task SessionAsync(GatewayResponseContext response, McpRequestState state, CancellationToken token)
        {
            bool success = response.StatusCode >= 200 && response.StatusCode < 300;
            if (state.EndSession != null && (success || response.StatusCode == 404))
            {
                await Sessions.EndAsync(state.EndSession, token).ConfigureAwait(false);
            }

            if (!state.BindSession || !success) return;
            string? issued = response.Headers.Get(McpBodyRoutes.SessionHeader);
            if (String.IsNullOrEmpty(issued) || state.PrincipalType == null || String.IsNullOrEmpty(state.PrincipalId)) return;
            bool bound = await Sessions.BindAsync(issued, state.TenantId, state.PrincipalType.Value, state.PrincipalId, state.AuthSessionId, token).ConfigureAwait(false);

            // A session Warden could not bind would be refused on its first use; withhold it so the client never holds
            // one.
            if (!bound) response.Headers.Remove(McpBodyRoutes.SessionHeader);
        }

        private void Transform(GatewayResponseContext response, McpRequestState state)
        {
            if (!state.Raw)
            {
                foreach (string? key in response.Headers.AllKeys)
                {
                    if (key == null) continue;
                    string? value = response.Headers.Get(key);
                    if (String.IsNullOrEmpty(value)) continue;
                    string replaced = Surface.Rewriter.RewriteText(value, state.Containers);
                    if (!ReferenceEquals(replaced, value)) response.Headers.Set(key, replaced);
                }
            }

            if (response.Mode != GatewayResponseModeEnum.Buffered) return;
            string? text = response.Body != null && response.Body.Length > 0 ? response.GetBodyText() : null;
            string? body = _Replies.Rewrite(text, state);
            if (body == null) return;
            if (body.Length > 0 && response.StatusCode == 202) response.StatusCode = 200;
            response.ReplaceBodyText(body, PepperX.Warden.Core.Constants.JsonContentType);
        }

        private GatewayDecision Forward(McpRequestState state, RequestContext context, GatewayResponseModeEnum mode)
        {
            RestSurface.Fill(state, context);
            GatewayDecision decision = GatewayDecision.Continue();
            foreach (string header in RestSurface.CredentialHeaders) decision.RemoveHeader(header);
            decision.Identity = (context.TenantId ?? String.Empty) + "/" + (context.Authentication.PrincipalId ?? String.Empty);
            decision.State = state;
            decision.CaptureBodies = false;
            string type = String.IsNullOrEmpty(state.RequestType) ? "McpMessage" : state.RequestType;
            decision.AddHistoryTag("mcp.request_type", type.Length > 128 ? type.Substring(0, 128) : type);
            decision.ResponseMode = mode;
            if (mode == GatewayResponseModeEnum.Buffered || mode == GatewayResponseModeEnum.EventStream)
            {
                decision.ResponseBufferLimitBytes = _Options.ResponseBufferLimitBytes;
                decision.OnUnbufferableResponse = UnbufferableResponseEnum.Fail502;
            }

            return decision;
        }

        private GatewayDecision Reply(McpRequestState state, RequestContext context, int status, JsonObject reply, NameValueCollection? headers)
        {
            return Answer(state, context, status, reply.ToJsonString(), headers);
        }

        private GatewayDecision Answer(McpRequestState state, RequestContext context, int status, string? json, NameValueCollection? headers)
        {
            RestSurface.Fill(state, context);
            WardenTelemetry.RecordRequest(ProtocolEnum.McpHttp, WardenTelemetry.OutcomeOf(status));
            byte[] body = String.IsNullOrEmpty(json) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(json);
            NameValueCollection all = headers ?? new NameValueCollection();
            all.Add("Access-Control-Allow-Origin", "*");
            GatewayDecision decision = GatewayDecision.Respond(status, PepperX.Warden.Core.Constants.JsonContentType, body, all);
            decision.State = state;
            return decision;
        }

        private GatewayDecision Preflight(GatewayDecisionContext gateway, McpRequestState state, RequestContext context)
        {
            NameValueCollection headers = new NameValueCollection();
            headers.Add("Access-Control-Allow-Methods", "GET, POST, DELETE, OPTIONS");
            string? requested = gateway.Headers.Get("Access-Control-Request-Headers");
            headers.Add("Access-Control-Allow-Headers", String.IsNullOrWhiteSpace(requested) ? "Authorization, Content-Type, Accept, MCP-Session-Id, MCP-Protocol-Version, Mcp-Method, Mcp-Name, Last-Event-ID, x-token, x-access-key, x-secret-key, x-tenant-guid" : requested);
            headers.Add("Access-Control-Expose-Headers", "MCP-Session-Id, WWW-Authenticate");
            headers.Add("Access-Control-Max-Age", "600");
            return Answer(state, context, 204, null, headers);
        }

        private Task<AuthorizationDecision> AuthorizeAsync(RequestContext context, OperationScope scope, string? resourceId, CancellationToken token)
        {
            return Surface.AuthorizeAsync(context, scope, resourceId, ProtocolEnum.McpHttp, token);
        }

        private static JsonArray ToArray(List<JsonObject> replies)
        {
            JsonArray array = new JsonArray();
            foreach (JsonObject reply in replies) array.Add(reply);
            return array;
        }
    }
}
