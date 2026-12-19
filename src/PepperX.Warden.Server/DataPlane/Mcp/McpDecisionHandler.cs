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
    using PepperX.Warden.Server.Security;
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
        private const string _PreflightMethods = "GET, POST, DELETE, OPTIONS";
        private const string _PreflightHeaders = "Authorization, Content-Type, Accept, MCP-Session-Id, MCP-Protocol-Version, Mcp-Method, Mcp-Name, Last-Event-ID, x-token, x-access-key, x-secret-key, x-tenant-guid";
        private const string _ExposedHeaders = CorsPolicy.ExposedHeaders + ", MCP-Session-Id, WWW-Authenticate";
        private static readonly OperationScope _SessionScope = new OperationScope("McpSession", ResourceTypeEnum.Session, OperationTypeEnum.Read, OperationGateEnum.Authenticated, false, false, null, true);
        private readonly McpProtocolSettings _Options;
        private readonly McpMessageClassifier _Classifier;
        private readonly McpResponseRewriter _Replies;
        private DataPlaneGate? _Gate = null;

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
            _Classifier = new McpMessageClassifier(surface, "Name the tenant with the x-tenant-guid header.");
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
            _Gate = gate;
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
            state.Origin = gateway.Headers.Get("Origin");
            if (_Gate != null) state.Slot = cancel => _Gate.TakeSlotAsync(gateway, context.TenantId ?? String.Empty, cancel);
            try
            {
                return await DecideCoreAsync(gateway, context, state, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not TenantShareException)
            {
                Surface.Logging?.Warn(_Header + "request " + context.RequestId + " failed: " + ex.GetType().Name + ": " + ex.Message);
                return Reply(state, context, 500, McpJsonRpc.Error(null, McpErrorCodes.InternalError, "The request could not be processed."), null);
            }
        }

        /// <summary>
        /// Transform one forwarded response: bind or end the session, replace the node's CORS headers with Warden's
        /// policy, rewrite header values, and rewrite the JSON-RPC replies by plan, merging Warden's own replies to the
        /// rest of a batch.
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
        /// Transform one server-sent event. On a session stream (<c>GET</c>), an event that names a container the caller
        /// cannot read is dropped and the rest have backend names rewritten to frontend names. On a <c>POST</c> whose
        /// reply the node streamed (SB-2, a long tool call or a progress notification), each reply event is rewritten by
        /// its request's plan as a buffered reply is, and at the end of the stream Warden's own replies to the rest of
        /// the batch are sent as events.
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

            if (context.IsEndOfStream)
            {
                if (state.IsPost)
                {
                    foreach (JsonObject reply in state.Replies)
                    {
                        GatewayServerSentEvent ev = new GatewayServerSentEvent();
                        ev.EventType = "message";
                        ev.Data = McpResponseRewriter.EventData(reply);
                        context.EmitBefore(ev);
                    }
                }

                return Task.CompletedTask;
            }

            string? data = context.Event.Data;
            if (String.IsNullOrEmpty(data)) return Task.CompletedTask;
            string? rewritten = state.IsPost ? _Replies.RewriteReplyEvent(data, state) : _Replies.RewriteEvent(data, state);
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
                return Reply(state, context, 403, _Classifier.Router.Denied(McpMessage.From(null), context, OperationScopeMap.Unmapped, unmapped).Reply!, null);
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

            if (stream)
            {
                // The node also reads a session ID from the query, and matches its name more loosely than Warden (it
                // ignores control and zero-width characters), so it is sent only the session checked above.
                GatewayDecision opened = await StreamAsync(state, context, token).ConfigureAwait(false);
                if (opened.Kind == GatewayDecisionKindEnum.Continue) opened.RewriteQuery = String.IsNullOrEmpty(session) ? String.Empty : "session=" + Uri.EscapeDataString(session);
                return opened;
            }

            return await PostAsync(gateway, state, context, token).ConfigureAwait(false);
        }

        private async Task<GatewayDecision> StreamAsync(McpRequestState state, RequestContext context, CancellationToken token)
        {
            state.RequestType = "McpEventStream";
            // Unrewritten for a system administrator without a tenant; the head is still transformed for CORS.
            if (state.Raw) return Forward(state, context, GatewayResponseModeEnum.HeadersOnly);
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
                case GatewayBodyStateEnum.OverBudget:
                    NameValueCollection busy = new NameValueCollection();
                    busy.Add("Retry-After", "1");
                    return Reply(state, context, 503, McpJsonRpc.Error(null, McpErrorCodes.BodyRejected, "Warden is inspecting too many large bodies at once (DataPlane.HookBufferBudgetBytes); retry shortly."), busy);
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
            if (envelope.Repeated != null) return Reply(state, context, 400, McpJsonRpc.Error(envelope.RepeatedId, McpErrorCodes.InvalidRequest, "Invalid request: " + StrictJson.RepeatedMessage(envelope.Repeated)), null);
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

            // SB-2: the node answers a POST with JSON, or with a server-sent event stream when it must send something
            // first (a progress notification, or a keep-alive once a tool call outlasts its keep-alive interval), so the
            // mode is chosen from the reply's Content-Type.
            GatewayResponseModeEnum mode = GatewayResponseModeEnum.ByContentType;
            state.IsPost = true;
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

        private Task<McpOutcome> MessageAsync(McpMessage message, McpRequestState state, RequestContext context, CancellationToken token)
        {
            return _Classifier.ClassifyAsync(message, state, context, token);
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
            CorsPolicy.ReplaceForwarded(response.Headers, Surface.CorsOrigins(), state.Origin, _ExposedHeaders);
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
            if (mode == GatewayResponseModeEnum.EventStream || mode == GatewayResponseModeEnum.ByContentType)
            {
                // A JSON reply larger than the limit (or one sent without a length that outgrows it) is still 502:
                // relaying it unrewritten could leak backend names. The limit also bounds one event.
                decision.ResponseBufferLimitBytes = _Options.ResponseBufferLimitBytes;
                decision.OnUnbufferableResponse = UnbufferableResponseEnum.Fail502;
            }

            if (mode == GatewayResponseModeEnum.ByContentType)
            {
                decision.ResponseModeRules = new List<GatewayResponseModeRule>
                {
                    new GatewayResponseModeRule("text/event-stream", GatewayResponseModeEnum.EventStream),
                    new GatewayResponseModeRule("*/*", GatewayResponseModeEnum.Buffered)
                };
                decision.BufferUnknownLength = true;
                decision.NotifyStreamEnd = true;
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
            NameValueCollection cors = headers ?? new NameValueCollection();
            if (CorsPolicy.Apply(cors, Surface.CorsOrigins(), state.Origin, _ExposedHeaders)) headers = cors;
            GatewayDecision decision = GatewayDecision.Respond(status, PepperX.Warden.Core.Constants.JsonContentType, body, headers);
            decision.State = state;
            return decision;
        }

        private GatewayDecision Preflight(GatewayDecisionContext gateway, McpRequestState state, RequestContext context)
        {
            NameValueCollection? headers = CorsPolicy.PreflightHeaders(Surface.CorsOrigins(), state.Origin, gateway.Headers.Get("Access-Control-Request-Headers"), _PreflightMethods, _PreflightHeaders, _ExposedHeaders);
            if (headers == null) return Answer(state, context, 403, null, null);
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
