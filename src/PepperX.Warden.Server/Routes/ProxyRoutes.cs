namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// Proxy status and node drain (W14.5, W15.2), system administrators only. <c>GET /v1.0/proxy/nodes</c> lists the
    /// PepperX nodes this replica's embedded Switchboard sees, with health, drain state, requests in flight, TCP
    /// sessions, and WebSocket connections (counts are this replica's own); <c>GET /v1.0/proxy/instances</c> lists the
    /// Warden replicas from their heartbeat leases. Drain and undrain apply on every replica through the database (see
    /// <see cref="ProxyControl"/>) and are audited. Without a running data plane the node list is empty and drain and
    /// undrain answer 503. Thread-safe.
    /// </summary>
    public sealed class ProxyRoutes
    {
        private const string _Tag = "Proxy";
        private readonly ManagementApi _Api;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared route services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public ProxyRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            OpenApiSchemaMetadata error = OpenApiSchemaMetadata.CreateRef(ManagementOpenApi.ErrorSchema);
            _Api.Get(server, "/v1.0/proxy/nodes", r => _Api.HandleAsync(r, c => NodesAsync(r)), o => ManagementOpenApi.List(o, _Tag, "System administrators only. The PepperX nodes (one per address of Backend.NodeHostname, or one per entry of Backend.Nodes, named by its name) as this replica's embedded Switchboard sees them: health, drain state, requests in flight, TCP sessions, and WebSocket connections on this replica, and each surface's instance. Nodes drained in the database that no longer resolve are listed with present false.", nameof(ProxyNode)));
            _Api.Get(server, "/v1.0/proxy/instances", r => _Api.HandleAsync(r, c => InstancesAsync(r)), o => ManagementOpenApi.List(o, _Tag, "System administrators only. The Warden replicas sharing this database, from the heartbeat each renews every 10 seconds for 30 seconds: alive, draining (shutting down), version, started, last heartbeat, and the singleton leases each holds. self marks the replica that answered this request; behind a load balancer, mark the replica named by a node's reportedBy instead when showing both lists. A replica that stops without shutting down is listed as not alive 30 seconds after its last heartbeat and is removed 60 seconds after that.", nameof(WardenInstance)));
            _Api.Post(server, "/v1.0/proxy/nodes/{nodeId}/drain", r => _Api.HandleAsync(r, c => DrainAsync(c, r, true)), o => ManagementOpenApi.Read(o, _Tag, "System administrators only. Drain a node on every replica: no new requests or connections; requests in flight finish; TCP sessions and intercepted WebSockets are closed after Shutdown.DrainTimeoutMs. The node ID is its address or an instance identifier (node-rest@address). Applies here at once and on other replicas within 10 seconds (at once with the shared store). Poll GET /v1.0/proxy/nodes until idle before stopping the node.", "nodeId", nameof(ProxyNode))
                .WithResponse(503, OpenApiResponseMetadata.Json("Data plane not running", error)));
            _Api.Post(server, "/v1.0/proxy/nodes/{nodeId}/undrain", r => _Api.HandleAsync(r, c => DrainAsync(c, r, false)), o => ManagementOpenApi.Read(o, _Tag, "System administrators only. End a node's drain on every replica. A drained node that no longer resolves has its record removed.", "nodeId", nameof(ProxyNode))
                .WithResponse(503, OpenApiResponseMetadata.Json("Data plane not running", error)));
        }

        private async Task<object> NodesAsync(ApiRequest request)
        {
            ProxyControl proxy = Proxy();
            List<ProxyNode> nodes = await proxy.ListNodesAsync(request.CancellationToken).ConfigureAwait(false);
            return Page(request, nodes);
        }

        private async Task<object> InstancesAsync(ApiRequest request)
        {
            ProxyControl proxy = Proxy();
            List<WardenInstance> instances = await proxy.ListInstancesAsync(request.CancellationToken).ConfigureAwait(false);
            return Page(request, instances);
        }

        private async Task<object> DrainAsync(RequestContext context, ApiRequest request, bool drain)
        {
            ProxyControl proxy = Proxy();
            string nodeId = ManagementApi.Parameter(request, "nodeId");
            ProxyNode? node;
            try
            {
                node = drain
                    ? await proxy.DrainAsync(nodeId, request.CancellationToken).ConfigureAwait(false)
                    : await proxy.UndrainAsync(nodeId, request.CancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException ex)
            {
                throw new ManagementException(503, "DataPlaneUnavailable", ex.Message);
            }

            if (node == null) throw new ManagementException(404, "NotFound", "No node " + nodeId + " is known to this replica.");
            await _Api.AuditAsync(drain ? AuditEventTypeEnum.NodeDrained : AuditEventTypeEnum.NodeUndrained, context, null, ResourceTypeEnum.Proxy, node.Id, drain ? "node drained" : "node drain ended", 200, request.CancellationToken).ConfigureAwait(false);
            return node;
        }

        private ProxyControl Proxy()
        {
            return _Api.Proxy ?? throw new ManagementException(503, "DataPlaneUnavailable", "Proxy status is not available on this replica.");
        }

        private static EnumerationResult<T> Page<T>(ApiRequest request, List<T> all)
        {
            EnumerationQuery query = QueryParameters.Enumeration(request);
            int skip = Math.Max(0, query.Skip);
            List<T> page = new List<T>();
            for (int i = skip; i < all.Count && page.Count < query.MaxResults; i++) page.Add(all[i]);
            long remaining = Math.Max(0, all.Count - skip - page.Count);
            return EnumerationResult<T>.Build(query, all.Count, remaining, page, null);
        }
    }
}
