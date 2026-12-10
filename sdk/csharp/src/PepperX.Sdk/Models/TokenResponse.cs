namespace PepperX.Sdk.Models
{
    using System;
    using PepperX.Sdk.Warden;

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

        /// <summary>Principal type (<c>administrator</c>, <c>user</c>, or <c>credential</c> on the wire, read in any case), or null when absent or unknown.</summary>
        public WardenPrincipalTypeEnum? PrincipalType { get; set; } = null;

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
