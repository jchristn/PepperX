namespace Test.Shared.Suites.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// Everything a running PepperX node exposes that Warden must classify (W21.1): REST operations from
    /// <c>/openapi.json</c>, WebSocket operations from <c>WsOperationEnum</c>, MCP tools from <c>tools/list</c>, and
    /// RESP commands from the P3 catalog and the node's <c>COMMAND LIST</c>, and the OpenNFS methods Warden's NFS file
    /// system implements. Mutable; built by
    /// <see cref="WardenCoverageSuite"/>.
    /// </summary>
    public sealed class PepperXSurface
    {
        /// <summary>
        /// REST operations as <c>METHOD /path/{parameter}</c>, method upper case. Never null.
        /// </summary>
        public List<string> RestOperations { get; } = new List<string>();

        /// <summary>
        /// WebSocket operation names. Never null.
        /// </summary>
        public List<string> WebSocketOperations { get; } = new List<string>();

        /// <summary>
        /// MCP tool names. Never null.
        /// </summary>
        public List<string> McpTools { get; } = new List<string>();

        /// <summary>
        /// RESP commands and subcommands, lower case, subcommands as <c>parent|subcommand</c>. Never null.
        /// </summary>
        public List<string> RespCommands { get; } = new List<string>();

        /// <summary>
        /// The OpenNFS interface methods Warden's NFS file system implements (FP9.4), by method name. Never null.
        /// </summary>
        public List<string> NfsMethods { get; } = new List<string>();

        /// <summary>
        /// Methods of the OpenCIFS interfaces Warden's SMB frontend implements. Never null.
        /// </summary>
        public List<string> SmbMethods { get; } = new List<string>();
    }
}
