namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.Sdk.Warden;

    /// <summary>
    /// The caller as PepperX.Warden sees it (<c>GET /v1.0/token/details</c> and <c>GET /v1.0/whoami</c>).
    /// </summary>
    public class TokenDetails
    {
        #region Public-Members

        /// <summary>Principal type (<c>administrator</c>, <c>user</c>, or <c>credential</c> on the wire, read in any case), or null when absent or unknown.</summary>
        public WardenPrincipalTypeEnum? PrincipalType { get; set; } = null;

        /// <summary>Principal identifier.</summary>
        public string? PrincipalId { get; set; } = null;

        /// <summary>Authentication scheme the request used (for example <c>adminApiKey</c> on the wire, read in any case), or null when absent or unknown.</summary>
        public WardenAuthSchemeEnum? Scheme { get; set; } = null;

        /// <summary>Session identifier, or null for a scheme without a session.</summary>
        public string? SessionId { get; set; } = null;

        /// <summary>User identifier, or null.</summary>
        public string? UserId { get; set; } = null;

        /// <summary>Email of the user or administrator, or null.</summary>
        public string? Email { get; set; } = null;

        /// <summary>Tenant GUID, or null.</summary>
        public string? TenantId { get; set; } = null;

        /// <summary>Tenant name, or null.</summary>
        public string? TenantName { get; set; } = null;

        /// <summary>Account identifier, or null.</summary>
        public string? AccountId { get; set; } = null;

        /// <summary>Whether the caller is a system administrator.</summary>
        public bool IsAdmin { get; set; } = false;

        /// <summary>Whether the caller administers its tenant.</summary>
        public bool IsTenantAdmin { get; set; } = false;

        /// <summary>UTC time the session expires, or null.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>UTC time the session was issued, or null.</summary>
        public DateTime? IssuedUtc { get; set; } = null;

        /// <summary>Whether the caller has full access (<c>whoami</c> only).</summary>
        public bool FullAccess { get; set; } = false;

        /// <summary>Role names (<c>whoami</c> only). Never null.</summary>
        public List<string> Roles
        {
            get
            {
                return _Roles;
            }
            set
            {
                _Roles = value ?? new List<string>();
            }
        }

        /// <summary>Effective grants (<c>whoami</c> only). Never null.</summary>
        public List<TokenPermission> Permissions
        {
            get
            {
                return _Permissions;
            }
            set
            {
                _Permissions = value ?? new List<TokenPermission>();
            }
        }

        #endregion

        #region Private-Members

        private List<string> _Roles = new List<string>();
        private List<TokenPermission> _Permissions = new List<TokenPermission>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty details.
        /// </summary>
        public TokenDetails()
        {
        }

        #endregion
    }
}
