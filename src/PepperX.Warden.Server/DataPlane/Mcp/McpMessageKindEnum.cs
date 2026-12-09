namespace PepperX.Warden.Server.DataPlane.Mcp
{
    /// <summary>
    /// What one JSON-RPC message in an MCP request body is.
    /// </summary>
    public enum McpMessageKindEnum
    {
        /// <summary>
        /// A request: a method and an ID; it gets a reply.
        /// </summary>
        Request,

        /// <summary>
        /// A notification: a method and no ID; it gets no reply.
        /// </summary>
        Notification,

        /// <summary>
        /// A response from the client to a server request: a result or an error and no method.
        /// </summary>
        Response,

        /// <summary>
        /// Not a valid JSON-RPC message; answered with an invalid request error.
        /// </summary>
        Invalid
    }
}
