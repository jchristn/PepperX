namespace PepperX.Warden.Server.DataPlane.Websockets
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.WebSockets;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Telemetry;
    using PepperX.Warden.Server.DataPlane.Rest;
    using Switchboard.Core;

    /// <summary>
    /// One WebSocket connection through Warden (W11.2 to W11.4). Client messages are parsed, classified, authorized, and
    /// sent to the node as canonical envelopes with backend container names and Warden's own request IDs; refusals are
    /// answered here with an error envelope carrying the client's request ID. Node messages are matched to their request,
    /// rewritten back to frontend names, and given the client's request ID back; notifications are delivered only for
    /// the containers their subscription was granted and the caller may still read; anything else from the node is
    /// dropped. The connection's credentials are rechecked when an authorization version moves and on a timer, and the
    /// connection is closed with 4401 when they no longer authenticate, and with 4403 after
    /// <c>DataPlane.WebsocketProtocol.CloseAfterDenials</c> denials. Created per connection by
    /// <see cref="WebsocketInterceptorFactory"/>; the two directions may run at once, so shared state is concurrent.
    /// </summary>
    public sealed class WebsocketInterceptor : IWebSocketInterceptor, IDisposable
    {
        /// <summary>
        /// Close code for a connection whose session or credential no longer authenticates.
        /// </summary>
        public const int SessionClosedCode = 4401;

        /// <summary>
        /// Close code for a connection closed after too many denials.
        /// </summary>
        public const int DeniedClosedCode = 4403;

        /// <summary>
        /// The connection's tenant, or null for a system administrator naming none.
        /// </summary>
        public string? TenantId
        {
            get
            {
                return _State.TenantId;
            }
        }

        /// <summary>
        /// The connection's identifier (the upgrade's request ID). Never null.
        /// </summary>
        public string ConnectionId { get; }

        /// <summary>
        /// Requests sent to the node whose response has not arrived.
        /// </summary>
        public int PendingRequests
        {
            get
            {
                return _Pending.Count;
            }
        }

        /// <summary>
        /// Event subscriptions open on the connection.
        /// </summary>
        public int Subscriptions
        {
            get
            {
                return _Subscriptions.Count;
            }
        }

        /// <summary>
        /// True once the connection has been closed for its credentials or for denials.
        /// </summary>
        public bool IsClosed
        {
            get
            {
                return _Closed;
            }
        }

        private const string _Header = "[WebsocketInterceptor] ";
        private const string _Unreadable = "The message must be one JSON object with no repeated property.";
        private const string _SessionClosedReason = "Session expired or revoked.";
        private readonly WebsocketInterceptorFactory _Owner;
        private readonly WebsocketConnectionState _State;
        private readonly IWebSocketConnectionHandle? _Handle;
        private readonly ConcurrentDictionary<string, WebsocketPending> _Pending = new ConcurrentDictionary<string, WebsocketPending>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, WebsocketSubscription> _Subscriptions = new ConcurrentDictionary<string, WebsocketSubscription>(StringComparer.Ordinal);
        private volatile RequestContext _Context;
        private volatile bool _Closed = false;
        private long _Sequence = 0;
        private int _Denials = 0;
        private int _Rechecking = 0;
        private volatile bool _RecheckAgain = false;
        private int _Disposed = 0;

        internal WebsocketInterceptor(WebsocketInterceptorFactory owner, WebSocketInterceptorContext connection, WebsocketConnectionState state)
        {
            _Owner = owner;
            _State = state;
            _Context = state.Context;
            _Handle = connection.Connection;
            ConnectionId = String.IsNullOrEmpty(connection.RequestId) ? Guid.NewGuid().ToString("N") : connection.RequestId;
            WardenTelemetry.ConnectionOpened(ProtocolEnum.WebSocket);
        }

        /// <inheritdoc />
        public async Task<WebSocketVerdict> OnClientMessageAsync(WebSocketMessage message, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(message);
            if (_Closed) return WebSocketVerdict.Close(SessionClosedCode, _SessionClosedReason);
            JsonObject? obj = WebsocketEnvelope.ParseObject(message.Payload.Span);
            if (_State.IsRaw) return await RawClientAsync(obj, message.Payload, token).ConfigureAwait(false);
            if (obj == null)
            {
                _State.CountCommand(false);
                return Reply(WebsocketOperations.BadRequest(_Unreadable).Reply!, WebsocketEnvelope.LooseRequestId(message.Payload.Span));
            }

            string? problem;
            WebsocketRequest request = WebsocketEnvelope.ReadRequest(obj, out problem);
            if (problem != null)
            {
                _State.CountCommand(false);
                return Reply(WebsocketOperations.BadRequest(problem).Reply!, request.ClientRequestId);
            }

            if (_Pending.Count >= _Owner.Options.MaxPendingRequests)
            {
                _State.CountCommand(false);
                return Reply(WebsocketEnvelope.Fail(429, "TooManyRequests", "Too many requests are in flight on this connection."), request.ClientRequestId);
            }

            RequestContext context = NewContext(request.Operation);
            WebsocketDispatch dispatch;
            try
            {
                dispatch = await _Owner.Operations.DecideAsync(request, context, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                _Owner.Logging?.Warn(_Header + ConnectionId + " request " + request.Operation + " failed: " + e.GetType().Name + ": " + e.Message);
                dispatch = WebsocketDispatch.Answer(WebsocketEnvelope.Fail(500, "InternalError", "The request could not be processed."), 500);
            }

            bool denied = dispatch.Reply != null && dispatch.Status == 403;
            _State.CountCommand(denied);
            if (denied)
            {
                WardenTelemetry.RecordRequest(ProtocolEnum.WebSocket, RequestOutcomeEnum.Denied);
                int limit = _Owner.Options.CloseAfterDenials;
                if (limit > 0 && Interlocked.Increment(ref _Denials) >= limit)
                {
                    _Closed = true;
                    return WebSocketVerdict.Close(DeniedClosedCode, "Too many denied requests.");
                }
            }

            if (dispatch.Reply != null) return Reply(dispatch.Reply, request.ClientRequestId);
            string id = "wd" + Interlocked.Increment(ref _Sequence).ToString(CultureInfo.InvariantCulture);
            _Pending[id] = dispatch.Pending!;
            return WebSocketVerdict.Forward(WebsocketEnvelope.ToBytes(dispatch.Forward!, id), WebSocketMessageType.Text);
        }

        /// <inheritdoc />
        public Task<WebSocketVerdict> OnOriginMessageAsync(WebSocketMessage message, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(message);
            if (_State.IsRaw) return Task.FromResult(WebSocketVerdict.Forward());
            try
            {
                return Task.FromResult(Outbound(message));
            }
            catch (Exception e)
            {
                // Never relay what could not be rewritten.
                WardenTelemetry.RecordRewriteError(ProtocolEnum.WebSocket);
                _Owner.Logging?.Warn(_Header + ConnectionId + " node message dropped: " + e.GetType().Name + ": " + e.Message);
                return Task.FromResult(WebSocketVerdict.Drop());
            }
        }

        /// <summary>
        /// An authorization version this connection depends on moved, or the recheck timer fired: recheck the
        /// connection's credentials in the background (coalesced), closing it with 4401 when they no longer
        /// authenticate, and narrow its subscriptions to the containers it may still read.
        /// </summary>
        public void ScheduleRecheck()
        {
            if (_Closed || Volatile.Read(ref _Disposed) == 1) return;
            if (Interlocked.Exchange(ref _Rechecking, 1) == 1)
            {
                _RecheckAgain = true;
                return;
            }

            _ = Task.Run(RecheckLoopAsync);
        }

        /// <summary>
        /// Recheck the connection now (see <see cref="ScheduleRecheck"/>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the connection is still valid; false when it was closed.</returns>
        public async Task<bool> RecheckAsync(CancellationToken token = default)
        {
            if (_Closed) return false;
            bool valid;
            try
            {
                valid = await StillValidAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                // A failing check (the database is down) keeps the connection; the next one decides.
                _Owner.Logging?.Warn(_Header + ConnectionId + " recheck failed: " + e.Message);
                return true;
            }

            if (!valid)
            {
                await CloseAsync(SessionClosedCode, _SessionClosedReason).ConfigureAwait(false);
                return false;
            }

            if (!_State.IsRaw && !_Subscriptions.IsEmpty)
            {
                RequestContext context = NewContext("Subscribe");
                foreach (KeyValuePair<string, WebsocketSubscription> pair in _Subscriptions)
                {
                    List<FrontendContainer> all = new List<FrontendContainer>(pair.Value.Containers);
                    List<FrontendContainer> readable = await _Owner.Operations.Surface.PermittedAsync(context, RestSurface.BypassOf(context), all, ResourceTypeEnum.Object, OperationTypeEnum.Read, false, token).ConfigureAwait(false);
                    pair.Value.Restrict(readable);
                }
            }

            return true;
        }

        /// <summary>
        /// Close the connection on both sides.
        /// </summary>
        /// <param name="code">Close code.</param>
        /// <param name="reason">Reason.</param>
        /// <returns>A task.</returns>
        public async Task CloseAsync(int code, string reason)
        {
            _Closed = true;
            IWebSocketConnectionHandle? handle = _Handle;
            if (handle == null || !handle.IsOpen) return;
            try
            {
                using (CancellationTokenSource wait = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                {
                    await handle.CloseAsync(code, reason, wait.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                _Owner.Logging?.Debug(_Header + ConnectionId + " close failed: " + e.Message);
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) == 1) return;
            _Owner.Untrack(this);
            foreach (KeyValuePair<string, WebsocketPending> pair in _Pending)
            {
                RestScriptCall? script = pair.Value.State.TakeScript();
                if (script != null) _Owner.Operations.Surface.Scripts?.Missed(script);
            }

            _Pending.Clear();
            _Subscriptions.Clear();
            WardenTelemetry.ConnectionClosed(ProtocolEnum.WebSocket);
        }

        private async Task<WebSocketVerdict> RawClientAsync(JsonObject? obj, ReadOnlyMemory<byte> payload, CancellationToken token)
        {
            // A system administrator without a tenant: classified and authorized, forwarded unchanged (Q9). What Warden
            // cannot read it cannot classify, and the node's reader is more lenient, so that is refused, not forwarded.
            if (obj == null)
            {
                _State.CountCommand(false);
                return Reply(WebsocketOperations.BadRequest(_Unreadable).Reply!, WebsocketEnvelope.LooseRequestId(payload.Span));
            }

            string? problem;
            WebsocketRequest request = WebsocketEnvelope.ReadRequest(obj, out problem);
            if (problem != null)
            {
                _State.CountCommand(false);
                return Reply(WebsocketOperations.BadRequest(problem).Reply!, request.ClientRequestId);
            }

            RequestContext context = NewContext(request.Operation);
            OperationScope scope = request.Scope.IsMapped ? request.Scope : OperationScopeMap.Unmapped;
            AuthorizationDecision decision = await _Owner.Operations.Surface.AuthorizeAsync(context, scope, null, token).ConfigureAwait(false);
            bool denied = !request.Scope.IsMapped || !decision.IsPermitted;
            if (!denied && request.Scope.IsPayloadDependent && request.Body is JsonObject body && RestPayload.ConcernsScripts(body))
            {
                // The rules for a script belong to a tenant, so there are none to send.
                denied = true;
                scope = OperationScopeMap.Unmapped;
                decision = _Owner.Operations.Surface.RecordDenial(context, scope, RestScripts.TenantNeeded);
            }

            _State.CountCommand(denied);
            if (!denied) return WebSocketVerdict.Forward();
            RestRequestState state = new RestRequestState();
            GatewayDecision answer = _Owner.Operations.Surface.Denied(state, context, scope, decision.IsPermitted ? AuthorizationDecision.Deny(PepperX.Warden.Core.Enums.AuthorizationResultEnum.DeniedImplicit, "operation not mapped") : decision);
            return Reply(WebsocketEnvelope.FromAnswer(answer, null), request.ClientRequestId);
        }

        private WebSocketVerdict Outbound(WebSocketMessage message)
        {
            JsonObject? obj = WebsocketEnvelope.ParseAnswer(message.Payload.Span);
            if (obj == null) return Unreadable(message.Payload.Span);
            string type = WebsocketEnvelope.StringOf(RestPayload.Get(obj, "Type")) ?? "Response";
            switch (type)
            {
                case "Response":
                    return Response(obj);
                case "Notification":
                    return WebsocketEnvelope.ParseObject(message.Payload.Span) == null ? WebSocketVerdict.Drop() : Notification(obj);
                case "Overflow":
                    return Overflow(obj);
                default:
                    return WebSocketVerdict.Drop();
            }
        }

        private WebSocketVerdict Unreadable(ReadOnlySpan<byte> payload)
        {
            // What the node refused inside a script may be in it, so the audit says at least that it is not known.
            string? id = WebsocketEnvelope.LooseRequestId(payload);
            WebsocketPending? pending;
            if (id == null || !_Pending.TryRemove(id, out pending)) return WebSocketVerdict.Drop();
            RestScriptCall? script = pending.State.TakeScript();
            if (script != null) _Owner.Operations.Surface.Scripts?.Missed(script);
            WardenTelemetry.RecordRequest(ProtocolEnum.WebSocket, WardenTelemetry.OutcomeOf(502));
            return WebSocketVerdict.Forward(WebsocketEnvelope.ToBytes(WebsocketEnvelope.Fail(502, "BadGateway", "The node's answer could not be read."), pending.ClientRequestId), WebSocketMessageType.Text);
        }

        private WebSocketVerdict Response(JsonObject obj)
        {
            string? id = WebsocketEnvelope.StringOf(RestPayload.Get(obj, "RequestId"));
            WebsocketPending? pending = null;
            if (id == null || !_Pending.TryRemove(id, out pending) || pending == null)
            {
                // Not one of Warden's requests: every backend-shaped name is hidden and the ID is not echoed.
                RestPayload.Remove(obj, RestScripts.DenialsProperty);
                Dictionary<string, RestContainerRef> none = new Dictionary<string, RestContainerRef>(StringComparer.Ordinal);
                obj["Result"] = _Owner.Operations.Rewrite(WebsocketEnvelope.Take(obj, "Result"), none, true);
                obj["Error"] = _Owner.Operations.Rewrite(WebsocketEnvelope.Take(obj, "Error"), none, false);
                return WebSocketVerdict.Forward(WebsocketEnvelope.ToBytes(obj, null), WebSocketMessageType.Text);
            }

            JsonNode? denials = WebsocketEnvelope.Take(obj, RestScripts.DenialsProperty);
            JsonValue? successValue = RestPayload.Get(obj, "Success") as JsonValue;
            bool success = successValue != null && successValue.TryGetValue<bool>(out bool ok) && ok;
            JsonValue? statusValue = RestPayload.Get(obj, "StatusCode") as JsonValue;
            int status = statusValue != null && statusValue.TryGetValue<int>(out int code) ? code : (success ? 200 : 500);
            WardenTelemetry.RecordRequest(ProtocolEnum.WebSocket, WardenTelemetry.OutcomeOf(status));

            if (success && pending.Subscription != null)
            {
                JsonObject? result = RestPayload.Get(obj, "Result") as JsonObject;
                string? subscriptionId = result == null ? null : RestPayload.GetString(result, "SubscriptionId");
                if (!String.IsNullOrEmpty(subscriptionId)) _Subscriptions[subscriptionId] = pending.Subscription;
            }

            if (success && pending.Operation == "Unsubscribe")
            {
                if (pending.UnsubscribeId == null) _Subscriptions.Clear();
                else _Subscriptions.TryRemove(pending.UnsubscribeId, out _);
            }

            RestRequestState state = pending.State;
            RestScriptCall? script = state.TakeScript();
            if (script != null)
            {
                string? text = RestPayload.Get(obj, "Error") is JsonObject error ? RestPayload.GetString(error, "Message") : null;
                if (_Owner.Operations.Surface.Scripts!.Report(script, denials?.ToJsonString(), status, text))
                {
                    // A reply would go back to the node.
                    return WebSocketVerdict.Forward(WebsocketEnvelope.ToBytes(WebsocketEnvelope.Fail(403, AuthorizationFailure.DeniedCode, RestScripts.UnavailableMessage), pending.ClientRequestId), WebSocketMessageType.Text);
                }
            }

            if (success) _Owner.Operations.Surface.AuditAccepted(state, status);
            if (success && state.AcceptedOwnership != null)
            {
                // Best effort and never throws; the reply does not wait for the database.
                JsonNode? answer = RestPayload.Get(obj, "Result")?.DeepClone();
                _ = _Owner.Operations.Surface.SettleOwnershipAsync(state, status, answer);
            }

            if (state.Mode == RestRewriteModeEnum.Json || (state.Mode == RestRewriteModeEnum.ErrorsOnly && !success))
            {
                obj["Result"] = _Owner.Operations.Rewrite(WebsocketEnvelope.Take(obj, "Result"), state.Containers, state.DropUnmapped);
            }

            if (success && state.VisiblePolicies != null) StorageChanges.HidePolicy(RestPayload.Get(obj, "Result") as JsonObject, state.VisiblePolicies);
            if (state.HidesCluster) StorageChanges.HideCluster(RestPayload.Get(obj, "Error") as JsonObject);
            if (state.Mode != RestRewriteModeEnum.None)
            {
                obj["Error"] = _Owner.Operations.Rewrite(WebsocketEnvelope.Take(obj, "Error"), state.Containers, false);
            }

            return WebSocketVerdict.Forward(WebsocketEnvelope.ToBytes(obj, pending.ClientRequestId), WebSocketMessageType.Text);
        }

        private WebSocketVerdict Notification(JsonObject obj)
        {
            string? subscriptionId = WebsocketEnvelope.StringOf(RestPayload.Get(obj, "SubscriptionId"));
            WebsocketSubscription? subscription;
            if (subscriptionId == null || !_Subscriptions.TryGetValue(subscriptionId, out subscription) || subscription == null) return WebSocketVerdict.Drop();
            JsonObject? evt = RestPayload.Get(obj, "Event") as JsonObject;
            if (evt == null) return WebSocketVerdict.Drop();
            string? container = RestPayload.GetString(evt, "ContainerName");
            IReadOnlyDictionary<string, RestContainerRef> allowed = subscription.Allowed;
            if (String.IsNullOrEmpty(container) || !allowed.ContainsKey(container)) return WebSocketVerdict.Drop();

            JsonObject output = new JsonObject();
            output["Type"] = "Notification";
            output["SubscriptionId"] = subscriptionId;
            output["Event"] = _Owner.Operations.Rewrite(WebsocketEnvelope.Take(obj, "Event"), allowed, false);
            return WebSocketVerdict.Forward(RestPayload.ToBytes(output), WebSocketMessageType.Text);
        }

        private WebSocketVerdict Overflow(JsonObject obj)
        {
            string? subscriptionId = WebsocketEnvelope.StringOf(RestPayload.Get(obj, "SubscriptionId"));
            if (subscriptionId == null || !_Subscriptions.ContainsKey(subscriptionId)) return WebSocketVerdict.Drop();
            JsonObject output = new JsonObject();
            output["Type"] = "Overflow";
            output["SubscriptionId"] = subscriptionId;
            JsonValue? dropped = RestPayload.Get(obj, "DroppedEvents") as JsonValue;
            output["DroppedEvents"] = dropped != null && dropped.TryGetValue<long>(out long count) ? count : 0;
            return WebSocketVerdict.Forward(RestPayload.ToBytes(output), WebSocketMessageType.Text);
        }

        private static WebSocketVerdict Reply(JsonObject envelope, string? requestId)
        {
            return WebSocketVerdict.Reply(WebsocketEnvelope.ToBytes(envelope, requestId), WebSocketMessageType.Text);
        }

        private RequestContext NewContext(string operation)
        {
            RequestContext current = _Context;
            RequestContext context = new RequestContext();
            context.Protocol = ProtocolEnum.WebSocket;
            context.Method = "WS";
            context.RawUrl = _State.FrontendPath ?? "/";
            context.RequestType = operation;
            context.CorrelationId = ConnectionId;
            context.TraceId = current.TraceId;
            context.SourceIp = current.SourceIp;
            context.UserAgent = current.UserAgent;
            context.TenantId = current.TenantId;
            context.Authentication = current.Authentication;
            return context;
        }

        private async Task RecheckLoopAsync()
        {
            try
            {
                do
                {
                    _RecheckAgain = false;
                    if (!await RecheckAsync(CancellationToken.None).ConfigureAwait(false)) return;
                }
                while (_RecheckAgain);
            }
            catch (Exception e)
            {
                _Owner.Logging?.Warn(_Header + ConnectionId + " recheck failed: " + e.Message);
            }
            finally
            {
                Volatile.Write(ref _Rechecking, 0);
            }
        }

        private async Task<bool> StillValidAsync(CancellationToken token)
        {
            RequestContext current = _Context;
            if (current.Authentication.Scheme == AuthSchemeEnum.AccessKeySignature)
            {
                // A signature cannot be replayed (its nonce is spent), so the credential is checked directly.
                return await CredentialValidAsync(current, token).ConfigureAwait(false);
            }

            RequestContext fresh = new RequestContext();
            fresh.Protocol = ProtocolEnum.WebSocket;
            fresh.Method = "WS";
            fresh.RawUrl = _State.FrontendPath ?? "/";
            fresh.CorrelationId = ConnectionId;
            fresh.SourceIp = current.SourceIp;
            fresh.UserAgent = current.UserAgent;
            AuthenticationOutcome outcome = await _Owner.Authentication.RecheckAsync(_State.Authentication, fresh, token).ConfigureAwait(false);
            if (!outcome.Continue || !fresh.IsAuthenticated) return false;
            if (!String.Equals(fresh.TenantId, current.TenantId, StringComparison.Ordinal)) return false;
            if (!String.Equals(fresh.Authentication.PrincipalId, current.Authentication.PrincipalId, StringComparison.Ordinal)) return false;
            _Context = fresh;
            return true;
        }

        private async Task<bool> CredentialValidAsync(RequestContext current, CancellationToken token)
        {
            Credential? credential = current.Authentication.Credential;
            if (credential == null) return false;
            DatabaseDriverBase database = _Owner.Operations.Surface.Namespace.Database;
            Credential? fresh = await database.Credentials.ReadAsync(credential.TenantId, credential.Id, token).ConfigureAwait(false);
            if (fresh == null || !fresh.Active) return false;
            if (fresh.ExpiresUtc != null && fresh.ExpiresUtc.Value <= DateTime.UtcNow) return false;
            if (fresh.AuthMode != AuthModeEnum.SignedRequest && fresh.AuthMode != AuthModeEnum.Hybrid) return false;
            User? owner = await database.Users.ReadAsync(fresh.TenantId, fresh.UserId, token).ConfigureAwait(false);
            if (owner == null || !owner.Active) return false;
            Tenant? tenant = await database.Tenants.ReadAsync(fresh.TenantId, token).ConfigureAwait(false);
            if (tenant == null || !tenant.Active) return false;
            return true;
        }
    }
}
