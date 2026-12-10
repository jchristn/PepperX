namespace PepperX.Warden.Server.DataPlane
{
    using System;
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

        /// <summary>
        /// The identifier of one listed node's origin for a surface (<c>Backend.Nodes</c>): the surface's origin
        /// identifier, <c>@</c>, and the node's name, for example <c>node-rest@node-1</c>. The same shape as an
        /// instance Switchboard expands from DNS (<c>node-rest@10.0.0.7</c>), so the part after <c>@</c> names the
        /// node either way.
        /// </summary>
        /// <param name="surfaceOrigin">The surface's origin identifier, such as <see cref="RestOrigin"/>.</param>
        /// <param name="nodeName">The node's name.</param>
        /// <returns>The origin identifier.</returns>
        public static string NodeOrigin(string surfaceOrigin, string nodeName)
        {
            return surfaceOrigin + "@" + nodeName;
        }

        /// <summary>
        /// The surface origin a configured origin belongs to: the identifier itself for a surface origin
        /// (<see cref="RestOrigin"/> and the others), the part before <c>@</c> for a listed node's origin
        /// (<see cref="NodeOrigin"/>), or null for anything else.
        /// </summary>
        /// <param name="identifier">Origin identifier, or null.</param>
        /// <returns>The surface origin identifier, or null.</returns>
        public static string? SurfaceOriginOf(string? identifier)
        {
            if (String.IsNullOrEmpty(identifier)) return null;
            int at = identifier.IndexOf('@');
            string surface = at < 0 ? identifier : identifier.Substring(0, at);
            switch (surface)
            {
                case RestOrigin:
                case S3Origin:
                case WebsocketOrigin:
                case McpHttpOrigin:
                case McpTcpOrigin:
                case RespOrigin:
                    return surface;
                default:
                    return null;
            }
        }
    }
}
