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
        Resp,

        /// <summary>
        /// NFS (v3 with MOUNT and NLM, v4.0, v4.1, v4.2) terminated by Warden (archive/FILE_PROTOCOLS_PLAN.md FP9).
        /// </summary>
        Nfs,

        /// <summary>
        /// SMB file shares (archive/FILE_PROTOCOLS_PLAN.md FP10).
        /// </summary>
        Smb
    }
}
