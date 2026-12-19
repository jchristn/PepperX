namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.Runtime.CompilerServices;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.Routes;
    using PepperX.Warden.Server.Security;
    using PepperX.Warden.Server.Serialization;
    using Switchboard.Core;

    /// <summary>
    /// The one <c>DecideRequest</c> callback (W14.1): dispatches by handler key to the surface's decision handler. The
    /// REST surface answers the token routes itself. A surface whose handler is not registered yet answers 503, so
    /// nothing reaches a node unauthenticated (fails closed). Response and event transforms are not dispatched here:
    /// they are registered in Switchboard's keyed registries (SB-4). Thread-safe; handlers can be registered at any
    /// time.
    /// </summary>
    public sealed class DataPlaneGate
    {
        private readonly ConditionalWeakTable<GatewayDecisionContext, TenantSlotLease> _Requests = new ConditionalWeakTable<GatewayDecisionContext, TenantSlotLease>();
        private readonly ConcurrentDictionary<string, Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>> _Handlers = new ConcurrentDictionary<string, Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>>(StringComparer.Ordinal);
        private readonly object _AttachLock = new object();
        private SwitchboardCallbacks _Callbacks = new SwitchboardCallbacks();
        private readonly TokenApi? _Tokens;
        private readonly HealthRoutes? _Health;
        private readonly WardenSerializer _Serializer = new WardenSerializer();

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="tokens">Token API served on the REST port, or null.</param>
        /// <param name="health">Health and readiness answers for the REST data port (W1.8), or null.</param>
        public DataPlaneGate(TokenApi? tokens, HealthRoutes? health = null)
        {
            _Tokens = tokens;
            _Health = health;
        }

        /// <summary>
        /// The allowed CORS origins for the token and health answers the REST port builds here (the management port's
        /// <c>Management.CorsOrigins</c>), or null for none.
        /// </summary>
        public Func<IReadOnlyCollection<string>?>? CorsOrigins { get; set; } = null;

        /// <summary>
        /// Each tenant's share of the requests under way to the nodes over REST, S3, and MCP over HTTP. Null for no shares.
        /// </summary>
        internal TenantSlots? Slots { get; set; } = null;

        /// <summary>
        /// How long a request of a tenant that holds its share waits for one of its own to end, before it gets a 429.
        /// </summary>
        internal TimeSpan SlotWait { get; set; } = TimeSpan.FromSeconds(2);

        /// <summary>
        /// How many requests a listener serves now, by its ID, or null when that is not known.
        /// </summary>
        internal Func<string, int>? InFlight { get; set; } = null;

        /// <summary>
        /// How many reports of finished requests Switchboard has dropped, or null when that is not known.
        /// </summary>
        internal Func<long>? DroppedReports { get; set; } = null;

        /// <summary>
        /// Switchboard finished a request: the slot of its tenant is free again.
        /// </summary>
        /// <param name="requestId">Switchboard's request ID.</param>
        public void Completed(string? requestId)
        {
            Slots?.Exit(requestId);
        }

        /// <summary>
        /// Register or replace a surface's decision handler.
        /// </summary>
        /// <param name="key">Handler key from <see cref="DataPlaneIds"/>.</param>
        /// <param name="handler">Handler.</param>
        public void Register(string key, Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>> handler)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(handler);
            _Handlers[key] = handler;
        }

        /// <summary>
        /// Register or replace a surface's response transform (SB-E5), run for responses whose decision set a
        /// <c>ResponseMode</c>. Kept in Switchboard's keyed registry (<c>Callbacks.ResponseTransforms</c>, Switchboard
        /// 7.2 SB-4), which picks the transform by the endpoint's handler key; a decision that needs a transform its key
        /// does not have fails closed with 500.
        /// </summary>
        /// <param name="key">Handler key from <see cref="DataPlaneIds"/>.</param>
        /// <param name="transform">Transform.</param>
        public void RegisterTransform(string key, Func<GatewayResponseContext, CancellationToken, Task> transform)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(transform);
            _Callbacks.ResponseTransforms[key] = transform;
        }

        /// <summary>
        /// Register or replace a surface's server-sent event transform (<c>EventStream</c>), in Switchboard's keyed
        /// registry (<c>Callbacks.EventTransforms</c>).
        /// </summary>
        /// <param name="key">Handler key from <see cref="DataPlaneIds"/>.</param>
        /// <param name="transform">Transform.</param>
        public void RegisterEventTransform(string key, Func<GatewayEventStreamContext, CancellationToken, Task> transform)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(transform);
            _Callbacks.EventTransforms[key] = transform;
        }

        /// <summary>
        /// Register or replace a surface's request body filter (Switchboard SB-12, 7.3.0 and later; S19.3), run over a forwarded body
        /// whose decision set <c>RequestBodyFilterMode</c>, in Switchboard's keyed registry
        /// (<c>Callbacks.RequestBodyFilters</c>). The delegate must be thread-safe and return one stream per request.
        /// </summary>
        /// <param name="key">Handler key from <see cref="DataPlaneIds"/>.</param>
        /// <param name="filter">Filter delegate.</param>
        public void RegisterRequestBodyFilter(string key, Func<GatewayRequestBodyContext, System.IO.Stream, System.IO.Stream> filter)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(filter);
            _Callbacks.RequestBodyFilters[key] = filter;
        }

        /// <summary>
        /// Copy every registered transform into the daemon's callbacks. Called by <see cref="SwitchboardHost"/> when it
        /// builds them; later registrations go straight to the attached callbacks, so they apply to the next request.
        /// </summary>
        /// <param name="callbacks">The daemon's callbacks.</param>
        /// <exception cref="ArgumentNullException"><paramref name="callbacks"/> is null.</exception>
        public void Attach(SwitchboardCallbacks callbacks)
        {
            ArgumentNullException.ThrowIfNull(callbacks);
            lock (_AttachLock)
            {
                foreach (KeyValuePair<string, Func<GatewayResponseContext, CancellationToken, Task>> kv in _Callbacks.ResponseTransforms) callbacks.ResponseTransforms[kv.Key] = kv.Value;
                foreach (KeyValuePair<string, Func<GatewayEventStreamContext, CancellationToken, Task>> kv in _Callbacks.EventTransforms) callbacks.EventTransforms[kv.Key] = kv.Value;
                foreach (KeyValuePair<string, Func<GatewayRequestBodyContext, System.IO.Stream, System.IO.Stream>> kv in _Callbacks.RequestBodyFilters) callbacks.RequestBodyFilters[kv.Key] = kv.Value;
                _Callbacks = callbacks;
            }
        }

        /// <summary>
        /// The <c>DecideRequest</c> callback.
        /// </summary>
        /// <param name="context">Decision context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision.</returns>
        public async Task<GatewayDecision> DecideAsync(GatewayDecisionContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            string key = context.HandlerKey ?? String.Empty;
            if (Slots != null && Shares(key))
            {
                _Requests.AddOrUpdate(context, Slots.Begin(context.RequestId, context.ListenerId ?? String.Empty, IsCounted(context.Method, context.Path)));
                if (InFlight != null && DroppedReports != null) Slots.EndLost(context.RequestId, InFlight, DroppedReports, token);
            }

            if (key == DataPlaneIds.RestHandler && _Health != null)
            {
                HealthAnswer? probe = await _Health.AnswerAsync(context.Method, context.Path, token).ConfigureAwait(false);
                if (probe != null) return GatewayDecision.Respond(probe.StatusCode, PepperX.Warden.Core.Constants.JsonContentType, _Serializer.SerializeJson(probe.Body), Cors(context, null));
            }

            if (key == DataPlaneIds.RestHandler && _Tokens != null && TokenApi.IsTokenRoute(context.Method.ToUpperInvariant(), context.Path))
            {
                RequestContext request = GatewayRequestBuilder.Context(context, ProtocolEnum.Rest);
                AuthenticationRequest auth = GatewayRequestBuilder.Authentication(context, ProtocolEnum.Rest);
                TokenApiResult? result = await _Tokens.HandleAsync(auth, request, token).ConfigureAwait(false);
                if (result != null)
                {
                    NameValueCollection? headers = Cors(context, null);
                    if (result.RetryAfterSeconds != null)
                    {
                        headers ??= new NameValueCollection();
                        headers.Add("Retry-After", result.RetryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture));
                    }

                    string body = result.Body == null ? String.Empty : _Serializer.SerializeJson(result.Body);
                    return GatewayDecision.Respond(result.StatusCode, PepperX.Warden.Core.Constants.JsonContentType, body, headers);
                }
            }

            Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>? handler;
            if (_Handlers.TryGetValue(key, out handler))
            {
                try
                {
                    GatewayDecision decision = await handler(context, token).ConfigureAwait(false);
                    return await ShareAsync(context, decision, token).ConfigureAwait(false);
                }
                catch (TenantShareException e)
                {
                    return OverShare(context, e.State);
                }
            }

            ErrorResponse error = new ErrorResponse("SurfaceUnavailable", "This surface is not available yet.", context.RequestId);
            return GatewayDecision.Respond(503, PepperX.Warden.Core.Constants.JsonContentType, _Serializer.SerializeJson(error));
        }

        /// <summary>
        /// Take a slot of the tenant for a request that will be forwarded. A handler asks before it changes anything for
        /// the request; the gate asks again for every forwarded request, which keeps the slot it has.
        /// </summary>
        /// <param name="context">Decision context.</param>
        /// <param name="tenantId">Tenant, or the empty string for a principal without one.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the tenant has as many requests under way as it may have.</returns>
        internal async Task<bool> TakeSlotAsync(GatewayDecisionContext context, string tenantId, CancellationToken token)
        {
            TenantSlots? slots = Slots;
            if (slots == null || !_Requests.TryGetValue(context, out TenantSlotLease? lease)) return true;
            return await slots.EnterAsync(tenantId, lease, SlotWait, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Whether a Switchboard listener counts a request in <c>InFlightRequests</c>. Switchboard 7.6.1 gives <c>GET /</c>
        /// and <c>HEAD /</c> to the endpoint from a static route of its own, past the counter; every other request that
        /// reaches the decision hook is counted. Taking a counted request for one that is not is harmless, so the path is
        /// compared loosely.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="path">Path as Switchboard passes it to the hook, without the query.</param>
        /// <returns>False when the listener does not count the request.</returns>
        internal static bool IsCounted(string? method, string? path)
        {
            bool reads = method == null || method.Equals("GET", StringComparison.OrdinalIgnoreCase) || method.Equals("HEAD", StringComparison.OrdinalIgnoreCase);
            return !reads || (path != null && path.Trim().Trim('/').Length > 0);
        }

        private static bool Shares(string key)
        {
            // WebSocket tunnels last as long as their connection and are not counted.
            return key == DataPlaneIds.RestHandler || key == DataPlaneIds.S3Handler || key == DataPlaneIds.McpHttpHandler;
        }

        private async Task<GatewayDecision> ShareAsync(GatewayDecisionContext context, GatewayDecision decision, CancellationToken token)
        {
            if (decision.Kind != GatewayDecisionKindEnum.Continue || decision.Identity == null) return decision;
            int slash = decision.Identity.IndexOf('/');
            string tenantId = slash < 0 ? decision.Identity : decision.Identity.Substring(0, slash);
            if (await TakeSlotAsync(context, tenantId, token).ConfigureAwait(false)) return decision;
            return OverShare(context, decision.State);
        }

        private GatewayDecision OverShare(GatewayDecisionContext context, object? state)
        {
            ErrorResponse error = new ErrorResponse("TooManyRequests", "This tenant has as many requests under way as it may have at once; retry.", context.RequestId);
            NameValueCollection headers = new NameValueCollection();
            headers.Add("Retry-After", "1");
            GatewayDecision refused = GatewayDecision.Respond(429, PepperX.Warden.Core.Constants.JsonContentType, _Serializer.SerializeJson(error), Cors(context, headers));
            refused.State = state;
            return refused;
        }

        private NameValueCollection? Cors(GatewayDecisionContext context, NameValueCollection? headers)
        {
            if (CorsOrigins == null) return headers;
            NameValueCollection cors = headers ?? new NameValueCollection();
            return CorsPolicy.Apply(cors, CorsOrigins(), context.Headers.Get("Origin")) ? cors : headers;
        }
    }
}
