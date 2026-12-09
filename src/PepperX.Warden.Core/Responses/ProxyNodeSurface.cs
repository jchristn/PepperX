namespace PepperX.Warden.Core.Responses
{
    using System;

    /// <summary>
    /// A node's instance of one surface's origin (W14.5), such as <c>node-resp@172.18.0.5</c>.
    /// </summary>
    public class ProxyNodeSurface
    {
        /// <summary>
        /// The origin, such as <c>node-rest</c>.
        /// </summary>
        public string Origin { get; set; } = String.Empty;

        /// <summary>
        /// The instance identifier, such as <c>node-rest@172.18.0.5</c>.
        /// </summary>
        public string Instance { get; set; } = String.Empty;

        /// <summary>
        /// The port on the node.
        /// </summary>
        public int Port { get; set; } = 0;

        /// <summary>
        /// Whether the instance is healthy.
        /// </summary>
        public bool Healthy { get; set; } = false;

        /// <summary>
        /// Whether the instance is draining.
        /// </summary>
        public bool Draining { get; set; } = false;

        /// <summary>
        /// HTTP requests in flight to the instance.
        /// </summary>
        public long InFlightRequests { get; set; } = 0;

        /// <summary>
        /// Open TCP sessions relayed to the instance.
        /// </summary>
        public long TcpConnections { get; set; } = 0;
    }
}
