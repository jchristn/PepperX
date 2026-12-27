namespace Test.Performance
{
    using System;

    /// <summary>
    /// One server the workloads run against: a PepperX node (in-process or external) or the reference Redis.
    /// </summary>
    public sealed class BenchTarget
    {
        #region Public-Members

        /// <summary>Display name: <c>PepperX</c> or <c>Redis</c>.</summary>
        public string Name { get; set; } = "PepperX";

        /// <summary>RESP host.</summary>
        public string Host { get; set; } = "127.0.0.1";

        /// <summary>RESP port.</summary>
        public int Port { get; set; } = 6379;

        /// <summary>REST base URL, or null when the target has no REST API.</summary>
        public string? RestBaseUrl { get; set; } = null;

        /// <summary>S3 base URL, or null when the target has no S3 endpoint that the harness may use.</summary>
        public string? S3BaseUrl { get; set; } = null;

        /// <summary>WebSocket URL, or null when no arm named one.</summary>
        public string? WebSocketUrl { get; set; } = null;

        /// <summary>MCP over HTTP URL, or null when no arm named one.</summary>
        public string? McpUrl { get; set; } = null;

        /// <summary>True for a PepperX node.</summary>
        public bool IsPepperX { get; set; } = true;

        /// <summary>True when the node runs in this process, so allocation and GC figures describe it.</summary>
        public bool InProcess { get; set; } = false;

        /// <summary>Server mode: <c>memory</c>, <c>durable</c>, or <c>redis</c>.</summary>
        public string Mode { get; set; } = "memory";

        /// <summary>True when the harness may run FLUSHALL on this target between workloads.</summary>
        public bool MayFlush { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a target.
        /// </summary>
        public BenchTarget()
        {
        }

        /// <summary>
        /// Parse host:port.
        /// </summary>
        /// <param name="endpoint">Endpoint text.</param>
        /// <param name="host">Host.</param>
        /// <param name="port">Port.</param>
        /// <exception cref="ArgumentException">The endpoint is not host:port.</exception>
        public static void ParseEndpoint(string endpoint, out string host, out int port)
        {
            int colon = endpoint.LastIndexOf(':');
            if (colon <= 0 || !Int32.TryParse(endpoint.Substring(colon + 1), out port)) throw new ArgumentException("Expected host:port, got " + endpoint);
            host = endpoint.Substring(0, colon);
        }

        #endregion
    }
}
