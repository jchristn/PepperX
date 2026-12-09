namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// What a session token carries (D9, W4.3). Encrypted and authenticated by <see cref="TokenCodec"/>; the session
    /// row stays the authority, so a token is only as good as its session.
    /// </summary>
    public class TokenPayload
    {
        /// <summary>
        /// Session ID.
        /// </summary>
        [JsonPropertyName("sid")]
        public string SessionId { get; set; } = String.Empty;

        /// <summary>
        /// Principal type.
        /// </summary>
        [JsonPropertyName("pt")]
        public PrincipalTypeEnum PrincipalType { get; set; } = PrincipalTypeEnum.User;

        /// <summary>
        /// Administrator ID, or null.
        /// </summary>
        [JsonPropertyName("adm")]
        public string? AdministratorId { get; set; } = null;

        /// <summary>
        /// User ID (for a credential, its owner), or null.
        /// </summary>
        [JsonPropertyName("usr")]
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Credential ID, or null.
        /// </summary>
        [JsonPropertyName("crd")]
        public string? CredentialId { get; set; } = null;

        /// <summary>
        /// Account ID, or null.
        /// </summary>
        [JsonPropertyName("acc")]
        public string? AccountId { get; set; } = null;

        /// <summary>
        /// Tenant ID, or null for administrators.
        /// </summary>
        [JsonPropertyName("ten")]
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Issue time (UTC).
        /// </summary>
        [JsonPropertyName("iat")]
        public DateTime IssuedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Expiry (UTC).
        /// </summary>
        [JsonPropertyName("exp")]
        public DateTime ExpiresUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Random nonce, equal to the session's token ID; a refresh replaces it, so earlier tokens stop working.
        /// </summary>
        [JsonPropertyName("n")]
        public string Nonce { get; set; } = String.Empty;

        /// <summary>
        /// How the session was created.
        /// </summary>
        [JsonPropertyName("sch")]
        public AuthSchemeEnum Scheme { get; set; } = AuthSchemeEnum.PasswordHeaders;
    }
}
