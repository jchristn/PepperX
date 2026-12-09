namespace PepperX.Warden.Server.DataPlane.McpTcp
{
    /// <summary>
    /// How JSON-RPC messages are delimited on an MCP over TCP connection (W13.1). PepperX's MCP TCP server accepts both
    /// and answers in the one the client used; so does Warden.
    /// </summary>
    public enum McpTcpFramingEnum
    {
        /// <summary>
        /// Not known yet: no message has been read.
        /// </summary>
        Unknown,

        /// <summary>
        /// LSP framing: <c>Content-Length: N\r\n\r\n</c> then N bytes of UTF-8 JSON. <c>Content-Type</c> is the only
        /// other header allowed.
        /// </summary>
        ContentLength,

        /// <summary>
        /// Newline-delimited JSON (the MCP stdio framing): one message per line.
        /// </summary>
        Newline
    }
}
