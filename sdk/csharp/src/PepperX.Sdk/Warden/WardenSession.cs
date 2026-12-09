namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// An authentication session (a token's server-side record).
    /// </summary>
    public class WardenSession
    {
        #region Public-Members

        /// <summary>
        /// Record ID.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Account ID.
        /// </summary>
        public string? AccountId { get; set; } = null;

        /// <summary>
        /// Administrator ID.
        /// </summary>
        public string? AdministratorId { get; set; } = null;

        /// <summary>
        /// User ID.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Credential ID.
        /// </summary>
        public string? CredentialId { get; set; } = null;

        /// <summary>
        /// Principal type.
        /// </summary>
        public WardenPrincipalTypeEnum? PrincipalType { get; set; } = null;

        /// <summary>
        /// Authentication scheme.
        /// </summary>
        public WardenAuthSchemeEnum? AuthScheme { get; set; } = null;

        /// <summary>
        /// Source address.
        /// </summary>
        public string? SourceIp { get; set; } = null;

        /// <summary>
        /// User agent.
        /// </summary>
        public string? UserAgent { get; set; } = null;

        /// <summary>
        /// Expiry, UTC, or null for none.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Last use, UTC.
        /// </summary>
        public DateTime? LastUsedUtc { get; set; } = null;

        /// <summary>
        /// Revocation time, UTC.
        /// </summary>
        public DateTime? RevokedUtc { get; set; } = null;

        /// <summary>
        /// Revocation reason.
        /// </summary>
        public string? RevocationReason { get; set; } = null;

        /// <summary>
        /// Whether the record is protected (cannot be changed or deleted).
        /// </summary>
        public bool IsProtected { get; set; } = false;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool Active { get; set; } = false;

        /// <summary>
        /// Creation time, UTC.
        /// </summary>
        public DateTime? CreatedUtc { get; set; } = null;

        /// <summary>
        /// Last update time, UTC.
        /// </summary>
        public DateTime? LastUpdateUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenSession()
        {
        }

        #endregion
    }
}
