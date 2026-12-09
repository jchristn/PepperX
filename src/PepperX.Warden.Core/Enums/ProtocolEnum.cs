namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// The surface a request arrived on.
    /// </summary>
    public enum ProtocolEnum
    {
        /// <summary>
        /// The management REST API.
        /// </summary>
        Management,

        /// <summary>
        /// The REST data port.
        /// </summary>
        Rest,

        /// <summary>
        /// The S3 data port.
        /// </summary>
        S3,

        /// <summary>
        /// The WebSocket data port.
        /// </summary>
        WebSocket,

        /// <summary>
        /// MCP over HTTP.
        /// </summary>
        McpHttp,

        /// <summary>
        /// MCP over TCP.
        /// </summary>
        McpTcp,

        /// <summary>
        /// The RESP (Redis protocol) data port.
        /// </summary>
        Resp
    }
}
