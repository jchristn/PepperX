namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A revocable authentication session (<c>authsessions</c>).
    /// </summary>
    public class AuthSession
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.SessionId();

        /// <summary>
        /// Owning tenant, or null for an administrator session.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Account, or null.
        /// </summary>
        public string? AccountId { get; set; } = null;

        /// <summary>
        /// Administrator principal, or null.
        /// </summary>
        public string? AdministratorId { get; set; } = null;

        /// <summary>
        /// User principal, or null.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Credential principal, or null.
        /// </summary>
        public string? CredentialId { get; set; } = null;

        /// <summary>
        /// Principal type.
        /// </summary>
        public PrincipalTypeEnum PrincipalType { get; set; } = PrincipalTypeEnum.User;

        /// <summary>
        /// How the session was created.
        /// </summary>
        public AuthSchemeEnum AuthScheme { get; set; } = AuthSchemeEnum.PasswordHeaders;

        /// <summary>
        /// Random token nonce bound into the token; unique. Never serialized.
        /// </summary>
        [JsonIgnore]
        public string TokenId { get; set; } = String.Empty;

        /// <summary>
        /// Client address at creation, or null.
        /// </summary>
        public string? SourceIp { get; set; } = null;

        /// <summary>
        /// User agent at creation, or null.
        /// </summary>
        public string? UserAgent { get; set; } = null;

        /// <summary>
        /// Expiry (UTC).
        /// </summary>
        public DateTime ExpiresUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last use (UTC), or null.
        /// </summary>
        public DateTime? LastUsedUtc { get; set; } = null;

        /// <summary>
        /// Revocation time (UTC), or null.
        /// </summary>
        public DateTime? RevokedUtc { get; set; } = null;

        /// <summary>
        /// Why the session was revoked, or null.
        /// </summary>
        public string? RevocationReason { get; set; } = null;

        /// <summary>
        /// Protected records cannot be deleted or renamed.
        /// </summary>
        public bool IsProtected { get; set; } = false;

        /// <summary>
        /// Whether the record is in effect.
        /// </summary>
        public bool Active { get; set; } = true;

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
