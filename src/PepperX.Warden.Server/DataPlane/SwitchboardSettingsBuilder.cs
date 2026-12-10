namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography.X509Certificates;
    using PepperX.Warden.Server.DataPlane.Mcp;
    using PepperX.Warden.Server.DataPlane.Rest;
    using PepperX.Warden.Server.Security;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using Switchboard.Core.Policies;
    using Switchboard.Core.Settings;

    /// <summary>
    /// Builds the embedded Switchboard's settings and configuration from Warden's settings (W14.1). Listeners come
    /// from <c>DataPlane</c>; origins, endpoints, and TCP endpoints from <c>Backend</c>. Disabled listeners get no
    /// listener, endpoint, or origin. Stateless.
    /// </summary>
    public static class SwitchboardSettingsBuilder
    {
        private static readonly string[] _Methods = new string[] { "GET", "HEAD", "POST", "PUT", "DELETE", "PATCH", "OPTIONS" };

        /// <summary>
        /// Build the settings: listeners, an in-memory store, and everything Warden does itself switched off
        /// (management API, request and TCP history, management history, analytics).
        /// </summary>
        /// <param name="warden">Warden settings.</param>
        /// <param name="certificates">Listener certificates; an HTTP listener with <c>Ssl</c> serves its certificate from
        /// here. Null leaves the certificates unset (settings inspection in tests).</param>
        /// <returns>Switchboard settings.</returns>
        public static SwitchboardSettings Settings(WardenSettings warden, ListenerCertificates? certificates = null)
        {
            ArgumentNullException.ThrowIfNull(warden);
            SwitchboardSettings settings = new SwitchboardSettings();
            settings.Origins = new List<OriginServer>();
            settings.Endpoints = new List<ApiEndpoint>();
            settings.TcpEndpoints = new List<TcpEndpoint>();

            List<string> trusted = new List<string>();
            AddHttp(settings, trusted, DataPlaneIds.RestListener, warden.DataPlane.Rest, certificates);
            AddHttp(settings, trusted, DataPlaneIds.S3Listener, warden.DataPlane.S3, certificates);
            AddHttp(settings, trusted, DataPlaneIds.WebsocketListener, warden.DataPlane.Websockets, certificates);
            AddHttp(settings, trusted, DataPlaneIds.McpHttpListener, warden.DataPlane.McpHttp, certificates);
            AddTcp(settings, DataPlaneIds.McpTcpListener, warden.DataPlane.McpTcp);
            AddTcp(settings, DataPlaneIds.RespListener, warden.DataPlane.Resp);
            settings.Forwarding.TrustedProxies = trusted;

            settings.Database.Filename = ":memory:";
            settings.Management.Enable = false;
            settings.RequestHistory.Enable = false;
            settings.TcpSessionHistory.Enable = false;
            settings.ManagementHistory.Enable = false;
            settings.Analytics.Enable = false;
            settings.Logging.ConsoleLogging = warden.Logging.ConsoleLogging;
            settings.Logging.MinimumSeverity = 4;
            settings.Logging.LogDirectory = "";
            settings.Logging.LogFilename = "";
            settings.Shutdown.ReadinessGraceMs = 0;

            // SB-7: one drain deadline. On shutdown, work in flight gets Shutdown.DrainTimeoutMs, and WebSockets still open
            // then are closed (intercepted ones with 1001) instead of outliving the stop.
            settings.Shutdown.DrainTimeoutMs = warden.Shutdown.DrainTimeoutMs;
            settings.Shutdown.CloseWebSocketsAtDrainTimeout = true;
            settings.HookBuffers.MaxTotalBytes = warden.DataPlane.HookBufferBudgetBytes;
            return settings;
        }

        /// <summary>
        /// Build the configuration: per enabled surface, a node origin (addresses expanded from DNS, health from the
        /// REST origin) and an endpoint whose every route goes to Warden's handler for that surface.
        /// </summary>
        /// <param name="warden">Warden settings.</param>
        /// <returns>The configuration.</returns>
        public static SwitchboardConfiguration Configuration(WardenSettings warden)
        {
            ArgumentNullException.ThrowIfNull(warden);
            SwitchboardConfiguration config = new SwitchboardConfiguration();
            config.Origins = new List<OriginServer>();
            config.Endpoints = new List<ApiEndpoint>();
            config.TcpEndpoints = new List<TcpEndpoint>();
            BackendSettings backend = warden.Backend;

            config.Origins.Add(Origin(DataPlaneIds.RestOrigin, OriginTypeEnum.Http, backend.RestPort, null, backend));
            if (warden.DataPlane.Rest.Enabled)
            {
                ApiEndpoint rest = Http(DataPlaneIds.RestEndpoint, DataPlaneIds.RestListener, DataPlaneIds.RestOrigin, DataPlaneIds.RestHandler, false, backend);
                rest.Hooks.DecisionBodyLimitBytes = warden.DataPlane.RestProtocol.DecisionBodyLimitBytes;
                rest.Hooks.DecisionBodyRoutes = RestBodyRoutes.Build();
                config.Endpoints.Add(rest);
            }

            if (warden.DataPlane.S3.Enabled)
            {
                config.Origins.Add(Origin(DataPlaneIds.S3Origin, OriginTypeEnum.Http, backend.S3Port, DataPlaneIds.RestOrigin, backend));
                config.Endpoints.Add(Http(DataPlaneIds.S3Endpoint, DataPlaneIds.S3Listener, DataPlaneIds.S3Origin, DataPlaneIds.S3Handler, false, backend));
            }

            if (warden.DataPlane.Websockets.Enabled)
            {
                config.Origins.Add(Origin(DataPlaneIds.WebsocketOrigin, OriginTypeEnum.Http, backend.WebsocketsPort, DataPlaneIds.RestOrigin, backend));
                ApiEndpoint websocket = Http(DataPlaneIds.WebsocketEndpoint, DataPlaneIds.WebsocketListener, DataPlaneIds.WebsocketOrigin, DataPlaneIds.WebsocketHandler, true, backend);
                websocket.Hooks.WebSocketMaxMessageBytes = warden.DataPlane.WebsocketProtocol.MaxMessageBytes;
                config.Endpoints.Add(websocket);
            }

            if (warden.DataPlane.McpHttp.Enabled)
            {
                config.Origins.Add(Origin(DataPlaneIds.McpHttpOrigin, OriginTypeEnum.Http, backend.McpHttpPort, DataPlaneIds.RestOrigin, backend));
                ApiEndpoint mcp = Http(DataPlaneIds.McpHttpEndpoint, DataPlaneIds.McpHttpListener, DataPlaneIds.McpHttpOrigin, DataPlaneIds.McpHttpHandler, false, backend);
                mcp.Hooks.DecisionBodyLimitBytes = warden.DataPlane.McpProtocol.DecisionBodyLimitBytes;
                mcp.Hooks.DecisionBodyRoutes = McpBodyRoutes.Build();
                mcp.Affinity.LearnFromResponseHeader = McpBodyRoutes.SessionHeader;
                mcp.Affinity.LearnedTtlSeconds = warden.DataPlane.McpProtocol.AffinityTtlSeconds;

                // W10.5: the route lives in the shared store (SwitchboardHost.AffinityStore). Affinity is routing, not
                // access control (bindings are checked by McpSessionBinder), so a store outage fails open: a replica
                // keeps routing the sessions it served itself and balances the rest. A replica that briefly sees the
                // node unhealthy balances the request but keeps the route for the others. The route's lifetime is
                // restarted at most every quarter of it, not on every request.
                mcp.Affinity.LearnedOnStoreFailure = LearnedStoreFailureEnum.LocalFallback;
                mcp.Affinity.LearnedOnOriginUnavailable = LearnedUnavailableEnum.Keep;
                mcp.Affinity.LearnedRefreshIntervalSeconds = AffinityRefreshIntervalSeconds(warden.DataPlane.McpProtocol.AffinityTtlSeconds);
                config.Endpoints.Add(mcp);
            }

            if (warden.DataPlane.McpTcp.Enabled)
            {
                config.Origins.Add(Origin(DataPlaneIds.McpTcpOrigin, OriginTypeEnum.Tcp, backend.McpTcpPort, DataPlaneIds.RestOrigin, backend));
                config.TcpEndpoints.Add(Tcp(DataPlaneIds.McpTcpEndpoint, DataPlaneIds.McpTcpListener, DataPlaneIds.McpTcpOrigin, DataPlaneIds.McpTcpHandler, backend));
            }

            if (warden.DataPlane.Resp.Enabled)
            {
                config.Origins.Add(Origin(DataPlaneIds.RespOrigin, OriginTypeEnum.Tcp, backend.RespPort, DataPlaneIds.RestOrigin, backend));
                config.TcpEndpoints.Add(Tcp(DataPlaneIds.RespEndpoint, DataPlaneIds.RespListener, DataPlaneIds.RespOrigin, DataPlaneIds.RespHandler, backend));
            }

            return config;
        }

        /// <summary>
        /// How often a replica restarts a learned route's lifetime in the shared store: a quarter of the lifetime, so
        /// Switchboard's rule (under half of it) holds, or 0 (every request) for lifetimes under 4 seconds.
        /// </summary>
        /// <param name="ttlSeconds">The learned route's lifetime.</param>
        /// <returns>Seconds.</returns>
        public static int AffinityRefreshIntervalSeconds(int ttlSeconds)
        {
            return ttlSeconds < 4 ? 0 : ttlSeconds / 4;
        }

        /// <summary>
        /// Whether any data-plane listener is enabled.
        /// </summary>
        /// <param name="warden">Warden settings.</param>
        /// <returns>True when the embedded Switchboard has work to do.</returns>
        public static bool AnyEnabled(WardenSettings warden)
        {
            ArgumentNullException.ThrowIfNull(warden);
            DataPlaneSettings d = warden.DataPlane;
            return d.Rest.Enabled || d.S3.Enabled || d.Websockets.Enabled || d.McpHttp.Enabled || d.McpTcp.Enabled || d.Resp.Enabled;
        }

        private static void AddHttp(SwitchboardSettings settings, List<string> trusted, string id, ListenerSettings listener, ListenerCertificates? certificates)
        {
            if (!listener.Enabled) return;
            HttpListenerSettings http = new HttpListenerSettings(id, listener.Hostname, listener.Port, listener.Ssl);
            X509Certificate2? certificate = certificates?.Listener(id);
            if (listener.Ssl && certificate != null) http.Ssl.SslCertificate = certificate;
            settings.Listeners.Http.Add(http);
            foreach (string proxy in listener.TrustedProxies)
            {
                if (!trusted.Contains(proxy)) trusted.Add(proxy);
            }
        }

        private static void AddTcp(SwitchboardSettings settings, string id, ListenerSettings listener)
        {
            if (!listener.Enabled) return;
            TcpListenerSettings tcp = new TcpListenerSettings();
            tcp.Id = id;
            tcp.IpAddress = listener.Hostname;
            tcp.Port = listener.Port;
            tcp.AcceptProxyProtocol = listener.AcceptProxyProtocol ? TcpAcceptProxyProtocolEnum.V2 : TcpAcceptProxyProtocolEnum.None;
            tcp.TrustedProxies = new List<string>(listener.TrustedProxies);
            settings.Listeners.Tcp.Add(tcp);
        }

        private static OriginServer Origin(string id, OriginTypeEnum type, int port, string? healthFrom, BackendSettings backend)
        {
            OriginServer origin = new OriginServer();
            origin.Identifier = id;
            origin.Name = id;
            origin.Type = type;
            origin.Hostname = backend.NodeHostname;
            origin.Port = port;
            origin.HealthFrom = healthFrom;
            origin.Connection.ExpandAddresses = true;
            origin.Connection.DnsRefreshSeconds = backend.DnsRefreshSeconds;
            if (healthFrom == null)
            {
                origin.HealthCheckUrl = PepperX.Warden.Core.Constants.NodeHealthPath;
                origin.HealthCheckIntervalMs = backend.HealthCheckIntervalMs;

                // A probe timeout longer than the interval draws Switchboard's HealthCheckTimeoutExceedsInterval
                // warning (checks of one target never overlap, so a slow probe would only delay the next one).
                origin.HealthCheckRules.TimeoutMs = Math.Min(origin.HealthCheckRules.TimeoutMs, backend.HealthCheckIntervalMs);
            }

            if (type == OriginTypeEnum.Http) origin.MaxParallelRequests = backend.MaxParallelRequests;
            return origin;
        }

        private static ApiEndpoint Http(string id, string listener, string origin, string handler, bool websocket, BackendSettings backend)
        {
            ApiEndpoint endpoint = new ApiEndpoint();
            endpoint.Identifier = id;
            endpoint.Name = id;
            endpoint.Listeners = new List<string> { listener };
            endpoint.OriginServers = new List<string> { origin };
            endpoint.TimeoutMs = backend.RequestTimeoutMs;
            endpoint.MaxRetries = backend.Retries;
            Dictionary<string, List<string>> routes = new Dictionary<string, List<string>>();
            foreach (string method in _Methods) routes[method] = new List<string> { "/{*path}" };
            endpoint.Unauthenticated = new ApiEndpointGroup { ParameterizedUrls = routes };
            endpoint.Hooks.DecisionHandler = handler;
            if (websocket) endpoint.Hooks.WebSocketInterceptor = handler;
            return endpoint;
        }

        private static TcpEndpoint Tcp(string id, string listener, string origin, string handler, BackendSettings backend)
        {
            TcpEndpoint endpoint = new TcpEndpoint();
            endpoint.Identifier = id;
            endpoint.Name = id;
            endpoint.Listener = listener;
            endpoint.OriginServers = new List<string> { origin };
            endpoint.Handler = handler;
            endpoint.ProxyProtocol = backend.ProxyProtocol ? TcpProxyProtocolEnum.V2 : TcpProxyProtocolEnum.None;
            return endpoint;
        }
    }
}
