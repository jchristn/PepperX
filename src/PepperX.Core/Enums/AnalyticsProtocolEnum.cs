namespace PepperX.Core.Enums
{
    /// <summary>
    /// The protocol an analytics record belongs to. Values are stored in the <c>protocol</c> column of the
    /// analytics rollup tables, so they never change once assigned.
    /// </summary>
    public enum AnalyticsProtocolEnum
    {
        /// <summary>
        /// Every protocol. Used only for the all-protocol cube rows and for queries; never recorded directly.
        /// </summary>
        All = 0,

        /// <summary>
        /// The native REST API.
        /// </summary>
        Rest = 1,

        /// <summary>
        /// The S3-compatible API.
        /// </summary>
        S3 = 2,

        /// <summary>
        /// The RESP (Redis) protocol, one record per command.
        /// </summary>
        Resp = 3,

        /// <summary>
        /// The WebSocket API.
        /// </summary>
        Websocket = 4,

        /// <summary>
        /// MCP over HTTP.
        /// </summary>
        McpHttp = 5,

        /// <summary>
        /// MCP over TCP.
        /// </summary>
        McpTcp = 6,

        /// <summary>
        /// NFS (NFSv3, MOUNT, NLM, and NFSv4.x), one operation per NFS procedure (FP7.5).
        /// </summary>
        Nfs = 7,

        /// <summary>
        /// SMB file operations (archive/FILE_PROTOCOLS_PLAN.md FP8), named by SMB command: CREATE, READ, WRITE, FLUSH, CLOSE,
        /// QUERY_INFO, SET_INFO, QUERY_DIRECTORY, DELETE, IOCTL.
        /// </summary>
        Smb = 8
    }
}
