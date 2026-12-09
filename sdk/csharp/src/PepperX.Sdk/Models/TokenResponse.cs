namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A session token issued or refreshed by PepperX.Warden (<c>POST /v1.0/token</c>, <c>POST /v1.0/token/refresh</c>).
    /// </summary>
    public class TokenResponse
    {
        #region Public-Members

        /// <summary>The session token.</summary>
        public string Token { get; set; } = String.Empty;

        /// <summary>UTC time the token expires.</summary>
        public DateTime ExpiresUtc { get; set; } = DateTime.UtcNow;

        /// <summary>Session identifier.</summary>
        public string SessionId { get; set; } = String.Empty;

        /// <summary>Principal type: <c>Administrator</c>, <c>User</c>, or <c>Credential</c>.</summary>
        public string PrincipalType { get; set; } = String.Empty;

        /// <summary>Tenant GUID, or null for an administrator.</summary>
        public string? TenantId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty token response.
        /// </summary>
        public TokenResponse()
        {
        }

        #endregion
    }
}
