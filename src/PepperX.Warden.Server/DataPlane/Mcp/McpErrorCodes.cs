namespace PepperX.Warden.Server.DataPlane.Mcp
{
    /// <summary>
    /// JSON-RPC error codes the MCP over HTTP data plane answers with (W10). The standard codes keep their JSON-RPC
    /// meaning; Warden's own refusals use -32040 to -32049, inside the range JSON-RPC reserves for server errors and
    /// clear of the codes PepperX's MCP server (Voltaic) uses.
    /// </summary>
    public static class McpErrorCodes
    {
        /// <summary>The body is not JSON.</summary>
        public const int ParseError = -32700;

        /// <summary>The message is not a valid JSON-RPC request.</summary>
        public const int InvalidRequest = -32600;

        /// <summary>The method is not one Warden serves (fails closed).</summary>
        public const int MethodNotFound = -32601;

        /// <summary>Invalid parameters, including an unknown tool (fails closed).</summary>
        public const int InvalidParams = -32602;

        /// <summary>Warden could not process the request.</summary>
        public const int InternalError = -32603;

        /// <summary>The session is unknown, expired, or belongs to another principal (sent with HTTP 404).</summary>
        public const int SessionNotFound = -32001;

        /// <summary>Authentication is missing or failed (sent with HTTP 401, or the status authentication chose).</summary>
        public const int AuthenticationFailed = -32040;

        /// <summary>The principal may not perform the operation; <c>data</c> carries Warden's authorization failure body.</summary>
        public const int Forbidden = -32041;

        /// <summary>A system administrator without a tenant must name one (<c>x-tenant-guid</c>).</summary>
        public const int TenantRequired = -32042;

        /// <summary>The body could not be inspected: too large (413) or sent without a length (411).</summary>
        public const int BodyRejected = -32043;
    }
}
