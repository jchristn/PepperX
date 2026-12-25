namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Backend;

    /// <summary>
    /// The PepperX nodes behind Warden: either one hostname resolved to every address it has (one per compose replica,
    /// the default), or a static list of nodes (<see cref="Nodes"/>), each with its own host and ports.
    /// </summary>
    public class BackendSettings
    {
        /// <summary>
        /// Most nodes in <see cref="Nodes"/>: 64.
        /// </summary>
        public const int MaxNodes = 64;

        /// <summary>
        /// A static list of nodes. Empty (the default) means discovery by <see cref="NodeHostname"/>: one node per address
        /// it resolves to, refreshed every <see cref="DnsRefreshSeconds"/>, all on the ports below. When the list has
        /// nodes, it replaces the hostname: each node is one origin per surface (<c>node-rest@{name}</c>, ...), named
        /// in the proxy API by its <see cref="BackendNode.Name"/>, on its own host and ports (a port left at 0 takes the
        /// port below). <see cref="NodeHostname"/> and <see cref="DnsRefreshSeconds"/> are then unused. Use it when the
        /// nodes have no shared DNS name, or when several nodes share one host on different ports. At most
        /// <see cref="MaxNodes"/> nodes, with unique names. Never null; null is stored as empty.
        /// </summary>
        /// <exception cref="ArgumentException">A node is null, has no name or hostname, or repeats a name or an endpoint;
        /// or the list has more than <see cref="MaxNodes"/> nodes.</exception>
        public List<BackendNode> Nodes
        {
            get
            {
                return _Nodes;
            }
            set
            {
                List<BackendNode> nodes = value ?? new List<BackendNode>();
                CheckNodes(nodes, null);
                _Nodes = nodes;
            }
        }

        /// <summary>
        /// The smallest <see cref="HealthCheckIntervalMs"/>: 250 milliseconds, the embedded Switchboard's own minimum for
        /// an origin's health check interval (<c>OriginServer.MinHealthCheckIntervalMs</c>, 1000 before Switchboard
        /// 7.2.0).
        /// </summary>
        public const int MinHealthCheckIntervalMs = Switchboard.Core.OriginServer.MinHealthCheckIntervalMs;

        /// <summary>
        /// Node hostname or address, resolved to every address it has. Default <c>node</c> (the compose service). Unused
        /// when <see cref="Nodes"/> has nodes. Never null or empty.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value is null or empty.</exception>
        public string NodeHostname
        {
            get
            {
                return _NodeHostname;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(NodeHostname));
                _NodeHostname = value.Trim();
            }
        }

        /// <summary>
        /// Node REST port. Default 8000, minimum 1, maximum 65535.
        /// </summary>
        public int RestPort { get { return _RestPort; } set { _RestPort = CheckPort(value, nameof(RestPort)); } }

        /// <summary>
        /// Node S3 port. Default 8001, minimum 1, maximum 65535.
        /// </summary>
        public int S3Port { get { return _S3Port; } set { _S3Port = CheckPort(value, nameof(S3Port)); } }

        /// <summary>
        /// Node WebSockets port. Default 8002, minimum 1, maximum 65535.
        /// </summary>
        public int WebsocketsPort { get { return _WebsocketsPort; } set { _WebsocketsPort = CheckPort(value, nameof(WebsocketsPort)); } }

        /// <summary>
        /// Node MCP over HTTP port. Default 8003, minimum 1, maximum 65535.
        /// </summary>
        public int McpHttpPort { get { return _McpHttpPort; } set { _McpHttpPort = CheckPort(value, nameof(McpHttpPort)); } }

        /// <summary>
        /// Node MCP over TCP port. Default 8004, minimum 1, maximum 65535.
        /// </summary>
        public int McpTcpPort { get { return _McpTcpPort; } set { _McpTcpPort = CheckPort(value, nameof(McpTcpPort)); } }

        /// <summary>
        /// Node RESP port. Default 6379, minimum 1, maximum 65535.
        /// </summary>
        public int RespPort { get { return _RespPort; } set { _RespPort = CheckPort(value, nameof(RespPort)); } }

        /// <summary>
        /// How often the node hostname is re-resolved, in seconds. Default 10, minimum 1, maximum 3600.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 3600.</exception>
        public int DnsRefreshSeconds
        {
            get
            {
                return _DnsRefreshSeconds;
            }
            set
            {
                if (value < 1 || value > 3600) throw new ArgumentOutOfRangeException(nameof(DnsRefreshSeconds), "DnsRefreshSeconds must be between 1 and 3600.");
                _DnsRefreshSeconds = value;
            }
        }

        /// <summary>
        /// Interval between node health checks, in milliseconds. Default 2000, minimum 250
        /// (<see cref="MinHealthCheckIntervalMs"/>, the embedded Switchboard's own minimum), maximum 60000. The
        /// embedded Switchboard's probe timeout is capped at this interval, so checks of one node never overlap.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 250 to 60000.</exception>
        public int HealthCheckIntervalMs
        {
            get
            {
                return _HealthCheckIntervalMs;
            }
            set
            {
                if (value < MinHealthCheckIntervalMs || value > 60000) throw new ArgumentOutOfRangeException(nameof(HealthCheckIntervalMs), "HealthCheckIntervalMs must be between " + MinHealthCheckIntervalMs + " and 60000.");
                _HealthCheckIntervalMs = value;
            }
        }

        /// <summary>
        /// Timeout of one node health probe, in milliseconds. Default 1500, minimum 100, maximum 60000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 100 to 60000.</exception>
        public int HealthCheckTimeoutMs
        {
            get
            {
                return _HealthCheckTimeoutMs;
            }
            set
            {
                if (value < 100 || value > 60000) throw new ArgumentOutOfRangeException(nameof(HealthCheckTimeoutMs), "HealthCheckTimeoutMs must be between 100 and 60000.");
                _HealthCheckTimeoutMs = value;
            }
        }

        /// <summary>
        /// Whether Warden sends a PROXY protocol v2 header to the nodes' TCP surfaces (RESP, MCP over TCP), so they
        /// record the real client address. Default true.
        /// </summary>
        public bool ProxyProtocol { get; set; } = true;

        /// <summary>
        /// Most requests Warden sends to one node at once. Default 256, minimum 1, maximum 65536.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 65536.</exception>
        public int MaxParallelRequests
        {
            get
            {
                return _MaxParallelRequests;
            }
            set
            {
                if (value < 1 || value > 65536) throw new ArgumentOutOfRangeException(nameof(MaxParallelRequests), "MaxParallelRequests must be between 1 and 65536.");
                _MaxParallelRequests = value;
            }
        }

        /// <summary>
        /// Requests one tenant may have under way at once over REST, S3, and MCP over HTTP, on all nodes together for each
        /// replica: a fraction below 1 of <see cref="MaxParallelRequests"/> (at least one request), a number of requests from
        /// 1 up (a whole number), or 0 for no limit, for a deployment with one tenant. Default 0.5, half of
        /// <see cref="MaxParallelRequests"/>.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative, above 65536, not a number, or a fraction
        /// above 1.</exception>
        public double TenantShare
        {
            get
            {
                return _TenantShare;
            }
            set
            {
                if (Double.IsNaN(value) || value < 0.0 || value > 65536.0 || (value > 1.0 && value != Math.Floor(value)))
                {
                    throw new ArgumentOutOfRangeException(nameof(TenantShare), "TenantShare must be 0 (no limit), a fraction below 1, or a whole number of requests from 1 to 65536.");
                }

                _TenantShare = value;
            }
        }

        /// <summary>
        /// Most connections Warden holds open to one node on each TCP surface (RESP, MCP over TCP). Every client
        /// connection holds one, so this caps the client connections a replica can serve per node. Default 10000,
        /// minimum 1, maximum 1000000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 1000000.</exception>
        public int MaxTcpConnections
        {
            get
            {
                return _MaxTcpConnections;
            }
            set
            {
                if (value < 1 || value > 1000000) throw new ArgumentOutOfRangeException(nameof(MaxTcpConnections), "MaxTcpConnections must be between 1 and 1000000.");
                _MaxTcpConnections = value;
            }
        }

        /// <summary>
        /// Timeout of one proxied HTTP request, in milliseconds. Default 300000 (large object transfers), minimum
        /// 1000, maximum 3600000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1000 to 3600000.</exception>
        public int RequestTimeoutMs
        {
            get
            {
                return _RequestTimeoutMs;
            }
            set
            {
                if (value < 1000 || value > 3600000) throw new ArgumentOutOfRangeException(nameof(RequestTimeoutMs), "RequestTimeoutMs must be between 1000 and 3600000.");
                _RequestTimeoutMs = value;
            }
        }

        /// <summary>
        /// Timeout of one connection attempt to a node, in milliseconds, for HTTP and TCP surfaces. A node that stops
        /// without closing its connections leaves an address nothing answers on; until the health checks take it out
        /// of rotation, a request sent there waits this long, then is retried on another node (any method: nothing
        /// was sent). Default 2000, minimum 100, maximum 60000.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 100 to 60000.</exception>
        public int ConnectTimeoutMs
        {
            get
            {
                return _ConnectTimeoutMs;
            }
            set
            {
                if (value < 100 || value > 60000) throw new ArgumentOutOfRangeException(nameof(ConnectTimeoutMs), "ConnectTimeoutMs must be between 100 and 60000.");
                _ConnectTimeoutMs = value;
            }
        }

        /// <summary>
        /// Retries of an idempotent request on another node after a connection failure. Default 1, minimum 0,
        /// maximum 5.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 5.</exception>
        public int Retries
        {
            get
            {
                return _Retries;
            }
            set
            {
                if (value < 0 || value > 5) throw new ArgumentOutOfRangeException(nameof(Retries), "Retries must be between 0 and 5.");
                _Retries = value;
            }
        }

        private string _NodeHostname = "node";
        private int _RestPort = 8000;
        private int _S3Port = 8001;
        private int _WebsocketsPort = 8002;
        private int _McpHttpPort = 8003;
        private int _McpTcpPort = 8004;
        private int _RespPort = 6379;
        private int _DnsRefreshSeconds = 10;
        private int _HealthCheckIntervalMs = 2000;
        private double _TenantShare = 0.5;
        private int _HealthCheckTimeoutMs = 1500;
        private int _MaxParallelRequests = 256;
        private int _MaxTcpConnections = 10000;
        private int _RequestTimeoutMs = 300000;
        private int _ConnectTimeoutMs = 2000;
        private int _Retries = 1;
        private List<BackendNode> _Nodes = new List<BackendNode>();

        /// <summary>
        /// Whether the nodes come from the static list (<see cref="Nodes"/> has nodes) rather than from
        /// <see cref="NodeHostname"/>.
        /// </summary>
        /// <returns>True with a static node list.</returns>
        public bool HasNodeList()
        {
            return _Nodes.Count > 0;
        }

        /// <summary>
        /// The static node list with every port filled in (<see cref="BackendNode.Resolve"/>), checked again: unique
        /// names, and no two nodes on the same REST endpoint.
        /// </summary>
        /// <returns>New nodes, in configured order. Empty without a static list.</returns>
        /// <exception cref="WardenConfigurationException">The list is invalid.</exception>
        public List<BackendNode> ResolvedNodes()
        {
            List<BackendNode> resolved = new List<BackendNode>();
            try
            {
                CheckNodes(_Nodes, null);
                foreach (BackendNode node in _Nodes) resolved.Add(node.Resolve(this));
                CheckNodes(resolved, this);
            }
            catch (ArgumentException e)
            {
                throw new WardenConfigurationException("Backend.Nodes is invalid: " + e.Message);
            }

            return resolved;
        }

        /// <summary>
        /// The REST endpoints Warden calls directly (container provisioning, node reads, the <c>nodes</c> readiness
        /// check): every listed node's, or <see cref="NodeHostname"/> on <see cref="RestPort"/>.
        /// </summary>
        /// <returns>The endpoints. Never null or empty.</returns>
        /// <exception cref="WardenConfigurationException">The node list is invalid.</exception>
        public NodeEndpointList RestEndpoints()
        {
            if (!HasNodeList()) return NodeEndpointList.Single(NodeHostname, RestPort);
            List<NodeEndpoint> endpoints = new List<NodeEndpoint>();
            foreach (BackendNode node in ResolvedNodes()) endpoints.Add(new NodeEndpoint(node.Hostname, node.RestPort));
            return new NodeEndpointList(endpoints);
        }

        /// <summary>
        /// The WebSocket endpoints Warden connects to directly (the nodes' object events): every listed node's, or
        /// <see cref="NodeHostname"/> on <see cref="WebsocketsPort"/>.
        /// </summary>
        /// <returns>The endpoints. Never null or empty.</returns>
        /// <exception cref="WardenConfigurationException">The node list is invalid.</exception>
        public NodeEndpointList WebsocketEndpoints()
        {
            if (!HasNodeList()) return NodeEndpointList.Single(NodeHostname, WebsocketsPort);
            List<NodeEndpoint> endpoints = new List<NodeEndpoint>();
            foreach (BackendNode node in ResolvedNodes()) endpoints.Add(new NodeEndpoint(node.Hostname, node.WebsocketsPort));
            return new NodeEndpointList(endpoints);
        }

        /// <summary>
        /// The RESP endpoints Warden calls directly (the shared state store): every listed node's, or
        /// <see cref="NodeHostname"/> on <see cref="RespPort"/>.
        /// </summary>
        /// <returns>The endpoints. Never null or empty.</returns>
        /// <exception cref="WardenConfigurationException">The node list is invalid.</exception>
        public NodeEndpointList RespEndpoints()
        {
            if (!HasNodeList()) return NodeEndpointList.Single(NodeHostname, RespPort);
            List<NodeEndpoint> endpoints = new List<NodeEndpoint>();
            foreach (BackendNode node in ResolvedNodes()) endpoints.Add(new NodeEndpoint(node.Hostname, node.RespPort));
            return new NodeEndpointList(endpoints);
        }

        private static void CheckNodes(List<BackendNode> nodes, BackendSettings? resolvedFrom)
        {
            if (nodes.Count > MaxNodes) throw new ArgumentException("Nodes may hold at most " + MaxNodes + " nodes.", nameof(Nodes));
            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> endpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (BackendNode node in nodes)
            {
                if (node == null) throw new ArgumentException("Nodes holds a null node.", nameof(Nodes));
                if (String.IsNullOrEmpty(node.Name)) throw new ArgumentException("Every node in Nodes needs a name.", nameof(Nodes));
                if (String.IsNullOrEmpty(node.Hostname)) throw new ArgumentException("Node " + node.Name + " needs a hostname.", nameof(Nodes));
                if (!names.Add(node.Name)) throw new ArgumentException("Node name " + node.Name + " appears more than once in Nodes.", nameof(Nodes));

                // Before ports are resolved, a 0 stands for the default, so two nodes on one host both left at 0 collide.
                string endpoint = node.Hostname + ":" + (node.RestPort == 0 && resolvedFrom == null ? "default" : node.RestPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (!endpoints.Add(endpoint)) throw new ArgumentException("Node " + node.Name + " has the same REST endpoint (" + endpoint + ") as another node in Nodes.", nameof(Nodes));
            }
        }

        private static int CheckPort(int value, string name)
        {
            if (value < 1 || value > 65535) throw new ArgumentOutOfRangeException(name, name + " must be between 1 and 65535.");
            return value;
        }
    }
}
