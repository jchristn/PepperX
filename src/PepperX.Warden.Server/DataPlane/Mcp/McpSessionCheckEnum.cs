namespace PepperX.Warden.Server.DataPlane.Mcp
{
    /// <summary>
    /// The result of checking a presented <c>MCP-Session-Id</c> against its binding (W10.1).
    /// </summary>
    public enum McpSessionCheckEnum
    {
        /// <summary>
        /// The session belongs to the caller.
        /// </summary>
        Valid,

        /// <summary>
        /// No binding: never issued through Warden, ended, or pruned.
        /// </summary>
        Unknown,

        /// <summary>
        /// The binding lapsed.
        /// </summary>
        Expired,

        /// <summary>
        /// The session belongs to another principal or tenant.
        /// </summary>
        Foreign
    }
}
