namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The MCP over HTTP paths PepperX serves (Voltaic's Streamable HTTP endpoint and its legacy JSON-RPC and event
    /// endpoints) and the routes whose request bodies the decision hook buffers (W10.1): every JSON-RPC POST, because
    /// every message is classified and rewritten. Stateless.
    /// </summary>
    public static class McpBodyRoutes
    {
        /// <summary>
        /// The Streamable HTTP endpoint: POST JSON-RPC, GET a server-sent event stream, DELETE a session.
        /// </summary>
        public const string McpPath = "/mcp";

        /// <summary>
        /// The JSON-RPC endpoint (POST).
        /// </summary>
        public const string RpcPath = "/rpc";

        /// <summary>
        /// The legacy server-sent event endpoint (GET).
        /// </summary>
        public const string EventsPath = "/events";

        /// <summary>
        /// The session header, as the node sends it. Header names compare without regard to case.
        /// </summary>
        public const string SessionHeader = "MCP-Session-Id";

        /// <summary>
        /// Build the buffered routes, keyed by HTTP method, in Switchboard's endpoint route syntax.
        /// </summary>
        /// <returns>A new dictionary. Never null.</returns>
        public static Dictionary<string, List<string>> Build()
        {
            Dictionary<string, List<string>> routes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            routes["POST"] = new List<string> { McpPath, RpcPath };
            return routes;
        }
    }
}
