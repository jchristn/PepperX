namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A protocol PepperX records analytics for.
    /// </summary>
    public enum AnalyticsProtocolEnum
    {
        /// <summary>The native REST API.</summary>
        Rest,

        /// <summary>The S3-compatible API.</summary>
        S3,

        /// <summary>The Redis protocol (RESP).</summary>
        Resp,

        /// <summary>The WebSocket API.</summary>
        Websocket,

        /// <summary>MCP over HTTP.</summary>
        McpHttp,

        /// <summary>MCP over TCP.</summary>
        McpTcp,

        /// <summary>NFS. Operations are READ, WRITE, LOOKUP, OPEN, LOCK, ....</summary>
        Nfs,

        /// <summary>SMB. Operations are CREATE, READ, WRITE, CLOSE, QUERY_INFO, ....</summary>
        Smb
    }
}
