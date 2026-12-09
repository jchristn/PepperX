namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System.Text.Json.Nodes;

    /// <summary>
    /// One page of a tenant's container list answered from the namespace (W8.5), in PepperX's
    /// <c>EnumerationResult</c> shape, or the problem that stopped it. Exactly one of <see cref="Page"/> and
    /// <see cref="Error"/> is set. Protocol-neutral: REST answers it as a body, MCP as a tool result.
    /// </summary>
    public sealed class ContainerListPage
    {
        /// <summary>
        /// The page, or null when refused.
        /// </summary>
        public JsonObject? Page { get; set; } = null;

        /// <summary>
        /// HTTP status of the problem (400 for a bad continuation token, 503 when the node did not answer), or 200.
        /// </summary>
        public int StatusCode { get; set; } = 200;

        /// <summary>
        /// Stable error code (<c>BadRequest</c>, <c>BackendUnavailable</c>), or null.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// Message of the problem, or null.
        /// </summary>
        public string? Message { get; set; } = null;

        /// <summary>
        /// A refused page.
        /// </summary>
        /// <param name="statusCode">HTTP status.</param>
        /// <param name="error">Stable error code.</param>
        /// <param name="message">Message.</param>
        /// <returns>The result. Never null.</returns>
        public static ContainerListPage Fail(int statusCode, string error, string message)
        {
            ContainerListPage page = new ContainerListPage();
            page.StatusCode = statusCode;
            page.Error = error;
            page.Message = message;
            return page;
        }
    }
}
