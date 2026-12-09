namespace PepperX.Warden.Server.DataPlane.Mcp
{
    /// <summary>
    /// What the MCP response transform does with the node's reply to one forwarded request (W10.3), chosen when the
    /// request was classified.
    /// </summary>
    public enum McpReplyPlanEnum
    {
        /// <summary>
        /// Nothing: relayed as the node sent it (system administrator tools, a system administrator without a tenant,
        /// protocol methods that name no container).
        /// </summary>
        None,

        /// <summary>
        /// Backend names become frontend names and rows naming containers the caller cannot see are dropped, in the
        /// structured content and in the JSON text block.
        /// </summary>
        Json,

        /// <summary>
        /// Only failed results and errors are rewritten: a successful result is tenant data (commands, transactions,
        /// object reads), passed through as stored.
        /// </summary>
        ErrorsOnly,

        /// <summary>
        /// <c>tools/list</c>: tools the caller could never call are removed (W10.4).
        /// </summary>
        ToolsList
    }
}
