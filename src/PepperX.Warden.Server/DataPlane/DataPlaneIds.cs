namespace PepperX.Warden.Server.DataPlane
{
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Identifiers of the embedded Switchboard's listeners, origins, endpoints, and handler keys (W14.1). Stable:
    /// replicas sharing nothing still name everything the same way, and logs and drain calls use these.
    /// </summary>
    public static class DataPlaneIds
    {
        /// <summary>REST listener.</summary>
        public const string RestListener = "warden-rest";

        /// <summary>S3 listener.</summary>
        public const string S3Listener = "warden-s3";

        /// <summary>WebSocket listener.</summary>
        public const string WebsocketListener = "warden-ws";

        /// <summary>MCP over HTTP listener.</summary>
        public const string McpHttpListener = "warden-mcp-http";

        /// <summary>MCP over TCP listener.</summary>
        public const string McpTcpListener = "warden-mcp-tcp";

        /// <summary>RESP listener.</summary>
        public const string RespListener = "warden-resp";

        /// <summary>The node's REST origin; every other node origin takes its health from it.</summary>
        public const string RestOrigin = "node-rest";

        /// <summary>The node's S3 origin.</summary>
        public const string S3Origin = "node-s3";

        /// <summary>The node's WebSocket origin.</summary>
        public const string WebsocketOrigin = "node-ws";

        /// <summary>The node's MCP over HTTP origin.</summary>
        public const string McpHttpOrigin = "node-mcp-http";

        /// <summary>The node's MCP over TCP origin.</summary>
        public const string McpTcpOrigin = "node-mcp-tcp";

        /// <summary>The node's RESP origin.</summary>
        public const string RespOrigin = "node-resp";

        /// <summary>REST endpoint.</summary>
        public const string RestEndpoint = "rest";

        /// <summary>S3 endpoint.</summary>
        public const string S3Endpoint = "s3";

        /// <summary>WebSocket endpoint.</summary>
        public const string WebsocketEndpoint = "ws";

        /// <summary>MCP over HTTP endpoint.</summary>
        public const string McpHttpEndpoint = "mcp-http";

        /// <summary>MCP over TCP endpoint.</summary>
        public const string McpTcpEndpoint = "mcp-tcp";

        /// <summary>RESP endpoint.</summary>
        public const string RespEndpoint = "resp";

        /// <summary>Decision handler key for REST.</summary>
        public const string RestHandler = "warden.rest";

        /// <summary>Decision handler key for S3.</summary>
        public const string S3Handler = "warden.s3";

        /// <summary>Decision handler key for WebSocket upgrades, and the interceptor key for their messages.</summary>
        public const string WebsocketHandler = "warden.ws";

        /// <summary>Decision handler key for MCP over HTTP.</summary>
        public const string McpHttpHandler = "warden.mcp-http";

        /// <summary>TCP session handler key for MCP over TCP.</summary>
        public const string McpTcpHandler = "warden.mcp-tcp";

        /// <summary>TCP session handler key for RESP.</summary>
        public const string RespHandler = "warden.resp";

        /// <summary>
        /// The surface a listener serves.
        /// </summary>
        /// <param name="listenerId">Listener ID, or null.</param>
        /// <returns>The protocol; <see cref="ProtocolEnum.Rest"/> for an unknown listener.</returns>
        public static ProtocolEnum ProtocolOf(string? listenerId)
        {
            switch (listenerId)
            {
                case S3Listener:
                    return ProtocolEnum.S3;
                case WebsocketListener:
                    return ProtocolEnum.WebSocket;
                case McpHttpListener:
                    return ProtocolEnum.McpHttp;
                case McpTcpListener:
                    return ProtocolEnum.McpTcp;
                case RespListener:
                    return ProtocolEnum.Resp;
                default:
                    return ProtocolEnum.Rest;
            }
        }
    }
}
