namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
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
    /// nothing reaches a node unauthenticated (fails closed). Thread-safe; handlers can be registered at any time.
    /// </summary>
    public sealed class DataPlaneGate
    {
        private readonly ConcurrentDictionary<string, Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>> _Handlers = new ConcurrentDictionary<string, Func<GatewayDecisionContext, CancellationToken, Task<GatewayDecision>>>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, Func<GatewayResponseContext, CancellationToken, Task>> _Transforms = new ConcurrentDictionary<string, Func<GatewayResponseContext, CancellationToken, Task>>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, Func<GatewayEventStreamContext, CancellationToken, Task>> _EventTransforms = new ConcurrentDictionary<string, Func<GatewayEventStreamContext, CancellationToken, Task>>(StringComparer.Ordinal);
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
        /// <c>ResponseMode</c>.
        /// </summary>
        /// <param name="key">Handler key from <see cref="DataPlaneIds"/>.</param>
        /// <param name="transform">Transform.</param>
        public void RegisterTransform(string key, Func<GatewayResponseContext, CancellationToken, Task> transform)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(transform);
            _Transforms[key] = transform;
        }

        /// <summary>
        /// Register or replace a surface's server-sent event transform (SB-E5 <c>EventStream</c>), run for each event of
        /// a stream whose decision asked for <c>EventStream</c>.
        /// </summary>
        /// <param name="key">Handler key from <see cref="DataPlaneIds"/>.</param>
        /// <param name="transform">Transform.</param>
        public void RegisterEventTransform(string key, Func<GatewayEventStreamContext, CancellationToken, Task> transform)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentNullException.ThrowIfNull(transform);
            _EventTransforms[key] = transform;
        }

        /// <summary>
        /// The <c>TransformEvent</c> callback: dispatches by handler key to the surface's event transform. An event of a
        /// surface without one is dropped (fails closed): only a surface that asked for <c>EventStream</c> gets here.
        /// </summary>
        /// <param name="context">Event context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public Task TransformEventAsync(GatewayEventStreamContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            Func<GatewayEventStreamContext, CancellationToken, Task>? transform;
            if (_EventTransforms.TryGetValue(context.HandlerKey ?? String.Empty, out transform)) return transform(context, token);
            context.Drop();
            return Task.CompletedTask;
        }

        /// <summary>
        /// The <c>TransformResponse</c> callback: dispatches by handler key to the surface's transform. A response
        /// without a registered transform passes unchanged.
        /// </summary>
        /// <param name="context">Response context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public Task TransformAsync(GatewayResponseContext context, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(context);
            Func<GatewayResponseContext, CancellationToken, Task>? transform;
            if (_Transforms.TryGetValue(context.HandlerKey ?? String.Empty, out transform)) return transform(context, token);
            return Task.CompletedTask;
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
            if (_Handlers.TryGetValue(key, out handler)) return await handler(context, token).ConfigureAwait(false);
            ErrorResponse error = new ErrorResponse("SurfaceUnavailable", "This surface is not available yet.", context.RequestId);
            return GatewayDecision.Respond(503, PepperX.Warden.Core.Constants.JsonContentType, _Serializer.SerializeJson(error));
        }

        private NameValueCollection? Cors(GatewayDecisionContext context, NameValueCollection? headers)
        {
            if (CorsOrigins == null) return headers;
            NameValueCollection cors = headers ?? new NameValueCollection();
            return CorsPolicy.Apply(cors, CorsOrigins(), context.Headers.Get("Origin")) ? cors : headers;
        }
    }
}
