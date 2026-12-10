namespace PepperX.Warden.Server.DataPlane.Websockets
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane.Rest;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using SyslogLogging;

    /// <summary>
    /// The WebSocket data plane (W11). Its decision handler authenticates the HTTP upgrade (W11.1): the W4 headers
    /// (bearer or <c>x-token</c>, access key and secret, or a signed request), or for browsers a session or bearer token
    /// in the <c>access_token</c> query parameter, which is removed before the node and redacted in audit and history.
    /// The tenant is resolved as on REST; a system administrator must name one unless
    /// <c>Security.RequireTenantHeaderForAdmins</c> is off, in which case the connection runs unrewritten. Credentials
    /// are removed from the upgrade, and the authenticated context travels to the connection's interceptor in
    /// Switchboard's <c>State</c>; every message is then handled by <see cref="WebsocketInterceptor"/>. Thread-safe.
    /// </summary>
    public sealed class WebsocketSurface : IDisposable
    {
        /// <summary>
        /// The query parameter browsers send their token in.
        /// </summary>
        public const string QueryTokenParameter = "access_token";

        /// <summary>
        /// Operation handling.
        /// </summary>
        public WebsocketOperations Operations { get; }

        /// <summary>
        /// The interceptor factory, which also tracks the open connections.
        /// </summary>
        public WebsocketInterceptorFactory Interceptors { get; }

        /// <summary>
        /// Options.
        /// </summary>
        public WebsocketProtocolSettings Options { get; }

        private const string _Header = "[WebsocketSurface] ";
        private static readonly HashSet<AuthSchemeEnum> _Schemes = new HashSet<AuthSchemeEnum>
        {
            AuthSchemeEnum.BearerToken, AuthSchemeEnum.XToken, AuthSchemeEnum.AccessKeySecret, AuthSchemeEnum.AccessKeySignature
        };

        private static readonly OperationScope _Connect = OperationScopeMap.ClassifyWebSocket("Health");
        private readonly RestSurface _Rest;
        private readonly LoggingModule? _Logging;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="surface">The REST data plane's shared services.</param>
        /// <param name="options">WebSocket options.</param>
        /// <param name="monitor">Authorization version monitor, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="surface"/> or <paramref name="options"/> is null.</exception>
        public WebsocketSurface(RestSurface surface, WebsocketProtocolSettings options, AuthzVersionMonitor? monitor, LoggingModule? logging)
        {
            _Rest = surface ?? throw new ArgumentNullException(nameof(surface));
            Options = options ?? throw new ArgumentNullException(nameof(options));
            _Logging = logging;
            Operations = new WebsocketOperations(surface);
            Interceptors = new WebsocketInterceptorFactory(Operations, surface.Authentication, options, monitor, logging);
        }

        /// <summary>
        /// Register the upgrade decision handler and the interceptor factory under
        /// <see cref="DataPlaneIds.WebsocketHandler"/>.
        /// </summary>
        /// <param name="host">The embedded Switchboard.</param>
        /// <exception cref="ArgumentNullException"><paramref name="host"/> is null.</exception>
        public void Register(SwitchboardHost host)
        {
            ArgumentNullException.ThrowIfNull(host);
            host.Gate.Register(DataPlaneIds.WebsocketHandler, DecideAsync);
            host.RegisterInterceptor(DataPlaneIds.WebsocketHandler, Interceptors);
        }

        /// <summary>
        /// Decide one request on the WebSocket listener: only an authenticated upgrade continues.
        /// </summary>
        /// <param name="gateway">Decision context.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The decision. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="gateway"/> is null.</exception>
        public async Task<GatewayDecision> DecideAsync(GatewayDecisionContext gateway, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(gateway);
            RequestContext context = GatewayRequestBuilder.Context(gateway, ProtocolEnum.WebSocket);
            context.RawUrl = Redacted(gateway.Path, gateway.QueryString);
            RestRequestState state = new RestRequestState();
            state.FrontendPath = gateway.Path;
            state.RequestType = "WebsocketConnect";
            try
            {
                return await DecideCoreAsync(gateway, context, state, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                _Logging?.Warn(_Header + "upgrade " + context.RequestId + " failed: " + e.GetType().Name + ": " + e.Message);
                return _Rest.Error(state, context, 500, "InternalError", "The request could not be processed.");
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Interceptors.Dispose();
        }

        private async Task<GatewayDecision> DecideCoreAsync(GatewayDecisionContext gateway, RequestContext context, RestRequestState state, CancellationToken token)
        {
            if (!gateway.IsWebSocketUpgrade) return _Rest.Error(state, context, 426, "UpgradeRequired", "This port accepts WebSocket upgrades only.");

            AuthenticationRequest request = GatewayRequestBuilder.Authentication(gateway, ProtocolEnum.WebSocket);
            string? queryToken = null;
            bool hasQueryToken = false;
            foreach (KeyValuePair<string, string> pair in QueryPairs(gateway.QueryString))
            {
                if (!String.Equals(pair.Key, QueryTokenParameter, StringComparison.Ordinal)) continue;
                if (hasQueryToken) return _Rest.Error(state, context, 400, "BadRequest", "Send access_token once.");
                hasQueryToken = true;
                queryToken = pair.Value;
            }

            if (hasQueryToken)
            {
                if (!Options.AllowQueryToken) return _Rest.Error(state, context, 400, "BadRequest", "The access_token query parameter is not accepted; send the token in the Authorization header.");
                foreach (string header in RestSurface.CredentialHeaders)
                {
                    if (header == "x-tenant-guid") continue;
                    if (request.Header(header) != null) return _Rest.Error(state, context, 400, "BadRequest", "Send credentials either in headers or as access_token, not both.");
                }

                if (String.IsNullOrEmpty(queryToken)) return _Rest.Error(state, context, 400, "BadRequest", "access_token is empty.");
                request.Headers["Authorization"] = "Bearer " + queryToken;
                request.Query.Remove(QueryTokenParameter);
            }

            AuthenticationOutcome outcome = await _Rest.Authentication.AuthenticateAsync(request, context, token).ConfigureAwait(false);
            if (!outcome.Continue)
            {
                return _Rest.Error(state, context, outcome.StatusCode, outcome.ErrorCode ?? (outcome.StatusCode == 401 ? AuthorizationFailure.NotAuthenticatedCode : outcome.StatusCode == 429 ? "TooManyRequests" : "BadRequest"), outcome.Message ?? "Authentication failed.", outcome.RetryAfterSeconds);
            }

            if (!context.IsAuthenticated)
            {
                AuthorizationDecision anonymous = await _Rest.AuthorizeAsync(context, _Connect, null, token).ConfigureAwait(false);
                return _Rest.Denied(state, context, _Connect, anonymous);
            }

            if (context.Authentication.Scheme == null || !_Schemes.Contains(context.Authentication.Scheme.Value))
            {
                return _Rest.Error(state, context, 400, "BadRequest", "Authenticate the upgrade with a token, an access key and secret, or a signed request.");
            }

            bool raw = false;
            if (String.IsNullOrEmpty(context.TenantId))
            {
                if (!context.IsAdmin || _Rest.RequireTenantHeaderForAdmins) return _Rest.Error(state, context, 400, "TenantRequired", "Name the tenant with the x-tenant-guid header.");
                raw = true;
            }

            WebsocketConnectionState connection = new WebsocketConnectionState(context, request, raw, gateway.Path);
            GatewayDecision decision = GatewayDecision.Continue();
            foreach (string header in RestSurface.CredentialHeaders) decision.RemoveHeader(header);
            if (hasQueryToken) decision.RewriteQuery = Without(gateway.QueryString, QueryTokenParameter);
            decision.Identity = (context.TenantId ?? String.Empty) + "/" + (context.Authentication.PrincipalId ?? String.Empty);
            decision.State = connection;
            decision.CaptureBodies = false;
            decision.ResponseMode = GatewayResponseModeEnum.None;
            decision.AddHistoryTag("ws.connect", raw ? "raw" : "tenant");
            return decision;
        }

        /// <summary>
        /// The upgrade's URL for audit and history: the path, and the query with any <c>access_token</c> value
        /// replaced by <c>REDACTED</c>.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="query">Raw query string, with or without its <c>?</c>.</param>
        /// <returns>The URL. Never null.</returns>
        public static string Redacted(string path, string? query)
        {
            string raw = (query ?? String.Empty).TrimStart('?');
            if (raw.Length == 0) return path;
            StringBuilder sb = new StringBuilder();
            foreach (string part in raw.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                if (sb.Length > 0) sb.Append('&');
                int equals = part.IndexOf('=');
                string key = Decode(equals < 0 ? part : part.Substring(0, equals));
                if (String.Equals(key, QueryTokenParameter, StringComparison.OrdinalIgnoreCase)) sb.Append(QueryTokenParameter).Append("=REDACTED");
                else sb.Append(part);
            }

            return path + "?" + sb.ToString();
        }

        private static string Without(string? query, string parameter)
        {
            string raw = (query ?? String.Empty).TrimStart('?');
            StringBuilder sb = new StringBuilder();
            foreach (string part in raw.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = part.IndexOf('=');
                string key = Decode(equals < 0 ? part : part.Substring(0, equals));
                if (String.Equals(key, parameter, StringComparison.Ordinal)) continue;
                if (sb.Length > 0) sb.Append('&');
                sb.Append(part);
            }

            return sb.ToString();
        }

        private static List<KeyValuePair<string, string>> QueryPairs(string? query)
        {
            List<KeyValuePair<string, string>> pairs = new List<KeyValuePair<string, string>>();
            string raw = (query ?? String.Empty).TrimStart('?');
            foreach (string part in raw.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = part.IndexOf('=');
                string key = Decode(equals < 0 ? part : part.Substring(0, equals));
                string value = equals < 0 ? String.Empty : Decode(part.Substring(equals + 1));
                pairs.Add(new KeyValuePair<string, string>(key, value));
            }

            return pairs;
        }

        private static string Decode(string text)
        {
            try
            {
                return Uri.UnescapeDataString(text.Replace('+', ' '));
            }
            catch (UriFormatException)
            {
                return text;
            }
        }
    }
}
