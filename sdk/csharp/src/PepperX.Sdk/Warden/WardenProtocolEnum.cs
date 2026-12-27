namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// The surface a request arrived on. Values travel as camelCase strings.
    /// </summary>
    public enum WardenProtocolEnum
    {
        /// <summary>
        /// Management.
        /// </summary>
        Management,

        /// <summary>
        /// Rest.
        /// </summary>
        Rest,

        /// <summary>
        /// S3.
        /// </summary>
        S3,

        /// <summary>
        /// Web socket.
        /// </summary>
        WebSocket,

        /// <summary>
        /// Mcp http.
        /// </summary>
        McpHttp,

        /// <summary>
        /// Mcp tcp.
        /// </summary>
        McpTcp,

        /// <summary>
        /// Resp.
        /// </summary>
        Resp,

        /// <summary>
        /// NFS (v3, v4.0, v4.1, v4.2) terminated by Warden.
        /// </summary>
        Nfs,

        /// <summary>
        /// SMB data plane (FP10).
        /// </summary>
        Smb
    }
}
