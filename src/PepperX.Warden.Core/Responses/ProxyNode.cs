namespace PepperX.Warden.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One PepperX node as this Warden replica's embedded Switchboard sees it (W14.5): the node's address and its
    /// instance of every node origin (one per data-plane surface), with health, drain state, and work in flight.
    /// Returned by <c>GET /v1.0/proxy/nodes</c> and the drain routes.
    /// </summary>
    public class ProxyNode
    {
        /// <summary>
        /// Node ID: its address as the node hostname resolves (for example <c>172.18.0.5</c>). The drain routes take it.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// The node's address (the same as <see cref="Id"/>).
        /// </summary>
        public string Hostname { get; set; } = String.Empty;

        /// <summary>
        /// The node's REST port.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// True while the address is in the node hostname's DNS answer. False for a node that is drained in the
        /// database but no longer resolves (for example after a restart that changed its address); undrain it to remove
        /// the record.
        /// </summary>
        public bool Present { get; set; } = false;

        /// <summary>
        /// Whether the node's REST health check passes. Every other surface follows it.
        /// </summary>
        public bool Healthy { get; set; } = false;

        /// <summary>
        /// Whether the node takes no new requests or connections on this replica: drained through Warden, or leaving
        /// the DNS answer.
        /// </summary>
        public bool Draining { get; set; } = false;

        /// <summary>
        /// Whether a drain is recorded for the node in Warden's database, so every replica applies it.
        /// </summary>
        public bool DrainRequested { get; set; } = false;

        /// <summary>
        /// When the drain started (UTC), or null.
        /// </summary>
        public DateTime? DrainStartedUtc { get; set; } = null;

        /// <summary>
        /// When intercepted WebSocket connections to the node are closed (UTC): the drain start plus
        /// <c>Shutdown.DrainTimeoutMs</c>. Null when no drain is recorded.
        /// </summary>
        public DateTime? DrainDeadlineUtc { get; set; } = null;

        /// <summary>
        /// The last health check (UTC), or null.
        /// </summary>
        public DateTime? LastCheckUtc { get; set; } = null;

        /// <summary>
        /// The last health check error, or null.
        /// </summary>
        public string? LastError { get; set; } = null;

        /// <summary>
        /// HTTP requests in flight to the node on this replica, every surface.
        /// </summary>
        public long InFlightRequests { get; set; } = 0;

        /// <summary>
        /// Open TCP sessions (RESP, MCP over TCP) relayed to the node by this replica.
        /// </summary>
        public long TcpConnections { get; set; } = 0;

        /// <summary>
        /// Open intercepted WebSocket connections to the node on this replica.
        /// </summary>
        public long WebSocketConnections { get; set; } = 0;

        /// <summary>
        /// True when nothing is in flight to the node on this replica (no requests, TCP sessions, or WebSockets).
        /// </summary>
        public bool Idle { get; set; } = true;

        /// <summary>
        /// The node's instance of each surface's origin.
        /// </summary>
        public List<ProxyNodeSurface> Surfaces { get; set; } = new List<ProxyNodeSurface>();

        /// <summary>
        /// The replica that answered (its instance ID), since the counts are per replica.
        /// </summary>
        public string? ReportedBy { get; set; } = null;
    }
}
