namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography.X509Certificates;
    using PepperX.Warden.Server.DataPlane.Mcp;
    using PepperX.Warden.Server.DataPlane.Rest;
    using PepperX.Warden.Server.DataPlane.S3;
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

        private const int _MinRequestsThreshold = 1024;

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
        /// Build the configuration: per enabled surface, the node origins and an endpoint whose every route goes to
        /// Warden's handler for that surface. With <c>Backend.NodeHostname</c> (the default), a surface has one origin
        /// whose addresses Switchboard expands from DNS, with health from the REST origin (paired by address). With
        /// <c>Backend.Nodes</c>, a surface has one origin per node (<c>node-rest@{name}</c>, ...), each on the node's
        /// own host and port, with health from that node's REST origin.
        /// </summary>
        /// <param name="warden">Warden settings.</param>
        /// <returns>The configuration.</returns>
        /// <exception cref="WardenConfigurationException"><c>Backend.Nodes</c> is invalid.</exception>
        public static SwitchboardConfiguration Configuration(WardenSettings warden)
        {
            ArgumentNullException.ThrowIfNull(warden);
            SwitchboardConfiguration config = new SwitchboardConfiguration();
            config.Origins = new List<OriginServer>();
            config.Endpoints = new List<ApiEndpoint>();
            config.TcpEndpoints = new List<TcpEndpoint>();
            BackendSettings backend = warden.Backend;
            List<BackendNode> nodes = backend.ResolvedNodes();

            config.Origins.AddRange(Origins(DataPlaneIds.RestOrigin, OriginTypeEnum.Http, backend.RestPort, n => n.RestPort, false, backend, nodes));
            if (warden.DataPlane.Rest.Enabled)
            {
                ApiEndpoint rest = Http(DataPlaneIds.RestEndpoint, DataPlaneIds.RestListener, OriginIds(DataPlaneIds.RestOrigin, nodes), DataPlaneIds.RestHandler, false, backend);
                rest.Hooks.DecisionBodyLimitBytes = warden.DataPlane.RestProtocol.DecisionBodyLimitBytes;
                rest.Hooks.DecisionBodyRoutes = RestBodyRoutes.Build();

                // Object bodies stream to the node, which enforces its own Storage.MaxObjectBytes (5 GiB by default);
                // Switchboard's default of 512 MiB refused larger objects with 413 before they reached it.
                rest.MaxRequestBodySize = 0;
                config.Endpoints.Add(rest);
            }

            if (warden.DataPlane.S3.Enabled)
            {
                config.Origins.AddRange(Origins(DataPlaneIds.S3Origin, OriginTypeEnum.Http, backend.S3Port, n => n.S3Port, true, backend, nodes));
                ApiEndpoint s3 = Http(DataPlaneIds.S3Endpoint, DataPlaneIds.S3Listener, OriginIds(DataPlaneIds.S3Origin, nodes), DataPlaneIds.S3Handler, false, backend);
                s3.MaxRequestBodySize = 0;

                // DeleteObjects bodies are read before deciding, to see whether an entry names a version ID (V13.2); a
                // chunked one too, since SDKs may send it without a Content-Length.
                s3.Hooks.DecisionBodyLimitBytes = warden.DataPlane.S3Protocol.DeleteObjectsBodyLimitBytes;
                s3.Hooks.DecisionBodyBufferUnknownLength = true;
                s3.Hooks.DecisionBodyRoutes = S3BodyRoutes.Build();

                // S19.3: signed streaming uploads have their chunk signatures checked as they are forwarded
                // (S3ChunkSignatureFilter). Always allowed on the endpoint, on every route, so
                // DataPlane.S3Protocol.VerifyChunkSignatures applies live: the decision asks for the filter per request.
                s3.Hooks.RequestBodyFilter = true;
                config.Endpoints.Add(s3);
            }

            if (warden.DataPlane.Websockets.Enabled)
            {
                config.Origins.AddRange(Origins(DataPlaneIds.WebsocketOrigin, OriginTypeEnum.Http, backend.WebsocketsPort, n => n.WebsocketsPort, true, backend, nodes));
                ApiEndpoint websocket = Http(DataPlaneIds.WebsocketEndpoint, DataPlaneIds.WebsocketListener, OriginIds(DataPlaneIds.WebsocketOrigin, nodes), DataPlaneIds.WebsocketHandler, true, backend);
                websocket.Hooks.WebSocketMaxMessageBytes = warden.DataPlane.WebsocketProtocol.MaxMessageBytes;
                config.Endpoints.Add(websocket);
            }

            if (warden.DataPlane.McpHttp.Enabled)
            {
                config.Origins.AddRange(Origins(DataPlaneIds.McpHttpOrigin, OriginTypeEnum.Http, backend.McpHttpPort, n => n.McpHttpPort, true, backend, nodes));
                ApiEndpoint mcp = Http(DataPlaneIds.McpHttpEndpoint, DataPlaneIds.McpHttpListener, OriginIds(DataPlaneIds.McpHttpOrigin, nodes), DataPlaneIds.McpHttpHandler, false, backend);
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
                config.Origins.AddRange(Origins(DataPlaneIds.McpTcpOrigin, OriginTypeEnum.Tcp, backend.McpTcpPort, n => n.McpTcpPort, true, backend, nodes));
                config.TcpEndpoints.Add(Tcp(DataPlaneIds.McpTcpEndpoint, DataPlaneIds.McpTcpListener, OriginIds(DataPlaneIds.McpTcpOrigin, nodes), DataPlaneIds.McpTcpHandler, backend));
            }

            if (warden.DataPlane.Resp.Enabled)
            {
                config.Origins.AddRange(Origins(DataPlaneIds.RespOrigin, OriginTypeEnum.Tcp, backend.RespPort, n => n.RespPort, true, backend, nodes));
                config.TcpEndpoints.Add(Tcp(DataPlaneIds.RespEndpoint, DataPlaneIds.RespListener, OriginIds(DataPlaneIds.RespOrigin, nodes), DataPlaneIds.RespHandler, backend));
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

        private static List<OriginServer> Origins(string surface, OriginTypeEnum type, int port, Func<BackendNode, int> nodePort, bool followsRest, BackendSettings backend, List<BackendNode> nodes)
        {
            List<OriginServer> origins = new List<OriginServer>();
            if (nodes.Count == 0)
            {
                origins.Add(Origin(surface, type, backend.NodeHostname, port, true, followsRest ? DataPlaneIds.RestOrigin : null, backend));
                return origins;
            }

            foreach (BackendNode node in nodes)
            {
                string? healthFrom = followsRest ? DataPlaneIds.NodeOrigin(DataPlaneIds.RestOrigin, node.Name) : null;
                origins.Add(Origin(DataPlaneIds.NodeOrigin(surface, node.Name), type, node.Hostname, nodePort(node), false, healthFrom, backend));
            }

            return origins;
        }

        private static List<string> OriginIds(string surface, List<BackendNode> nodes)
        {
            List<string> ids = new List<string>();
            if (nodes.Count == 0) ids.Add(surface);
            foreach (BackendNode node in nodes) ids.Add(DataPlaneIds.NodeOrigin(surface, node.Name));
            return ids;
        }

        private static OriginServer Origin(string id, OriginTypeEnum type, string hostname, int port, bool expand, string? healthFrom, BackendSettings backend)
        {
            OriginServer origin = new OriginServer();
            origin.Identifier = id;
            origin.Name = id;
            origin.Type = type;
            origin.Hostname = hostname;
            origin.Port = port;
            origin.HealthFrom = healthFrom;
            if (expand)
            {
                origin.Connection.ExpandAddresses = true;
                origin.Connection.DnsRefreshSeconds = backend.DnsRefreshSeconds;
            }

            if (healthFrom == null)
            {
                origin.HealthCheckUrl = PepperX.Warden.Core.Constants.NodeHealthPath;
                origin.HealthCheckIntervalMs = backend.HealthCheckIntervalMs;

                // A probe timeout longer than the interval draws Switchboard's HealthCheckTimeoutExceedsInterval
                // warning (checks of one target never overlap, so a slow probe would only delay the next one).
                origin.HealthCheckRules.TimeoutMs = Math.Min(origin.HealthCheckRules.TimeoutMs, backend.HealthCheckIntervalMs);
            }

            // Only the health checks take a node out of rotation. Switchboard would also do so after 5 failed requests in a row,
            // for 30 seconds to 5 minutes, and a tenant can cause those: an upload whose client leaves can count as a failure
            // of the node, and so does a 5xx answer. Every surface follows the REST origin, so all tenants lost the node.
            origin.MaxFailures = 0;

            // For a TCP origin the limit counts open connections (Switchboard's default is 10 per node).
            origin.MaxParallelRequests = type == OriginTypeEnum.Http ? backend.MaxParallelRequests : backend.MaxTcpConnections;

            // Requests beyond the limit wait; only beyond this many, running and waiting together, are they refused with 429.
            // Switchboard's default is 30, less than MaxParallelRequests, so that nothing ever waited.
            origin.RateLimitRequestsThreshold = (int)Math.Min(Int32.MaxValue, Math.Max(_MinRequestsThreshold, origin.MaxParallelRequests * 4L));
            return origin;
        }

        private static ApiEndpoint Http(string id, string listener, List<string> origins, string handler, bool websocket, BackendSettings backend)
        {
            ApiEndpoint endpoint = new ApiEndpoint();
            endpoint.Identifier = id;
            endpoint.Name = id;
            endpoint.Listeners = new List<string> { listener };
            endpoint.OriginServers = origins;
            endpoint.TimeoutMs = backend.RequestTimeoutMs;
            endpoint.Timeouts.ConnectTimeoutMs = backend.ConnectTimeoutMs;
            endpoint.MaxRetries = backend.Retries;
            Dictionary<string, List<string>> routes = new Dictionary<string, List<string>>();
            foreach (string method in _Methods) routes[method] = new List<string> { "/{*path}" };
            endpoint.Unauthenticated = new ApiEndpointGroup { ParameterizedUrls = routes };
            endpoint.Hooks.DecisionHandler = handler;
            if (websocket) endpoint.Hooks.WebSocketInterceptor = handler;
            return endpoint;
        }

        private static TcpEndpoint Tcp(string id, string listener, List<string> origins, string handler, BackendSettings backend)
        {
            TcpEndpoint endpoint = new TcpEndpoint();
            endpoint.Identifier = id;
            endpoint.Name = id;
            endpoint.Listener = listener;
            endpoint.OriginServers = origins;
            endpoint.Handler = handler;

            // A session keeps its node until it closes, so a new one goes to the node with the fewest open. Switchboard's default,
            // round robin, counts sessions as they start and leaves the nodes uneven once some have ended or a node has returned.
            endpoint.LoadBalancing = LoadBalancingMode.LeastConnections;
            endpoint.ConnectTimeoutMs = backend.ConnectTimeoutMs;
            endpoint.ProxyProtocol = backend.ProxyProtocol ? TcpProxyProtocolEnum.V2 : TcpProxyProtocolEnum.None;
            return endpoint;
        }
    }
}
