namespace PepperX.Warden.Core.Models
{
    using System;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// An MCP over HTTP session bound to the principal that opened it (<c>mcpsessions</c>, W10.1). The data plane records
    /// it when a node answers <c>initialize</c> with an <c>MCP-Session-Id</c>, and refuses the session ID to anyone else.
    /// Not thread-safe.
    /// </summary>
    public class McpSession
    {
        /// <summary>
        /// Record ID (<c>mcs_</c>). Never null.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// The session ID the node issued (<c>MCP-Session-Id</c>), at most 128 characters. Never null.
        /// </summary>
        public string McpSessionId { get; set; } = String.Empty;

        /// <summary>
        /// Tenant of the principal. Never null.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Principal type.
        /// </summary>
        public PrincipalTypeEnum PrincipalType { get; set; } = PrincipalTypeEnum.User;

        /// <summary>
        /// Principal ID (a user, credential, or administrator ID). Never null.
        /// </summary>
        public string PrincipalId { get; set; } = String.Empty;

        /// <summary>
        /// Warden authentication session ID when the principal used a token, or null.
        /// </summary>
        public string? SessionId { get; set; } = null;

        /// <summary>
        /// When the binding lapses (UTC). The data plane extends it while the session is used.
        /// </summary>
        public DateTime ExpiresUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Creation time (UTC).
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last update time (UTC).
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;
    }
}
