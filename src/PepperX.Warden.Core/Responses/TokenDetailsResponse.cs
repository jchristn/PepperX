namespace PepperX.Warden.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What <c>GET /v1.0/token/details</c> and <c>GET /v1.0/whoami</c> report about the caller.
    /// </summary>
    public class TokenDetailsResponse
    {
        /// <summary>
        /// Principal type.
        /// </summary>
        public string? PrincipalType { get; set; } = null;

        /// <summary>
        /// Principal ID (administrator, user, or credential), or null for an administrator API key.
        /// </summary>
        public string? PrincipalId { get; set; } = null;

        /// <summary>
        /// Authentication scheme.
        /// </summary>
        public string? Scheme { get; set; } = null;

        /// <summary>
        /// Session ID, or null without a session.
        /// </summary>
        public string? SessionId { get; set; } = null;

        /// <summary>
        /// User ID (a credential's owner for credentials), or null.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Email of the user or administrator, or null.
        /// </summary>
        public string? Email { get; set; } = null;

        /// <summary>
        /// Tenant ID, or null.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Tenant name, or null.
        /// </summary>
        public string? TenantName { get; set; } = null;

        /// <summary>
        /// Account ID, or null.
        /// </summary>
        public string? AccountId { get; set; } = null;

        /// <summary>
        /// Whether the caller has system-wide administrative access.
        /// </summary>
        public bool IsAdmin { get; set; } = false;

        /// <summary>
        /// Whether the caller administers its own tenant.
        /// </summary>
        public bool IsTenantAdmin { get; set; } = false;

        /// <summary>
        /// Session expiry (UTC), or null without a session.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Session creation (UTC), or null without a session.
        /// </summary>
        public DateTime? IssuedUtc { get; set; } = null;

        /// <summary>
        /// Whether the caller bypasses permission checks (administrators, IsAdmin, or IsTenantAdmin in its tenant).
        /// Reported by <c>GET /v1.0/whoami</c> only.
        /// </summary>
        public bool FullAccess { get; set; } = false;

        /// <summary>
        /// Names of the roles behind the caller's permissions. Reported by <c>GET /v1.0/whoami</c> only. Never null.
        /// </summary>
        public List<string> Roles { get; set; } = new List<string>();

        /// <summary>
        /// The caller's effective grants (for a credential, before the owner ceiling). Reported by
        /// <c>GET /v1.0/whoami</c> only. Never null.
        /// </summary>
        public List<PermissionSummary> Permissions { get; set; } = new List<PermissionSummary>();
    }
}
