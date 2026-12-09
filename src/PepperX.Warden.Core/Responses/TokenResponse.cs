namespace PepperX.Warden.Core.Responses
{
    using System;

    /// <summary>
    /// A session token returned by <c>POST /v1.0/token</c> and <c>POST /v1.0/token/refresh</c>.
    /// </summary>
    public class TokenResponse
    {
        /// <summary>
        /// The token; send it as <c>Authorization: Bearer</c> or <c>x-token</c>.
        /// </summary>
        public string Token { get; set; } = String.Empty;

        /// <summary>
        /// Expiry (UTC).
        /// </summary>
        public DateTime ExpiresUtc { get; set; }

        /// <summary>
        /// Session ID.
        /// </summary>
        public string SessionId { get; set; } = String.Empty;

        /// <summary>
        /// Principal type.
        /// </summary>
        public string PrincipalType { get; set; } = String.Empty;

        /// <summary>
        /// Tenant ID, or null for administrators.
        /// </summary>
        public string? TenantId { get; set; } = null;
    }
}
