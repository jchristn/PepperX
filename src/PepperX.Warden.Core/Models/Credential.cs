namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A credential (API key), a non-interactive principal owned by a user (<c>credentials</c>).
    /// </summary>
    public class Credential
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.CredentialId();

        /// <summary>
        /// Owning tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Owning user.
        /// </summary>
        public string UserId { get; set; } = String.Empty;

        /// <summary>
        /// Display name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Public access key (<c>access_</c> plus 32 alphanumerics); unique.
        /// </summary>
        public string AccessKey { get; set; } = String.Empty;

        /// <summary>
        /// The secret key, AES-256-GCM encrypted (D10). Never serialized.
        /// </summary>
        [JsonIgnore]
        public string SecretKeyEncrypted { get; set; } = String.Empty;

        /// <summary>
        /// The secret key's last 4 characters, the only part shown after creation.
        /// </summary>
        public string SecretKeyLast4 { get; set; } = String.Empty;

        /// <summary>
        /// How the credential authenticates.
        /// </summary>
        public AuthModeEnum AuthMode { get; set; } = AuthModeEnum.Hybrid;

        /// <summary>
        /// Last use (UTC), or null.
        /// </summary>
        public DateTime? LastUsedUtc { get; set; } = null;

        /// <summary>
        /// Expiry (UTC), or null for none.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Protected records cannot be deleted or renamed.
        /// </summary>
        public bool IsProtected { get; set; } = false;

        /// <summary>
        /// Whether the record is in effect.
        /// </summary>
        public bool Active { get; set; } = true;

        /// <summary>
        /// POSIX uid NFS clients see as the owner of what this credential creates (archive/FILE_PROTOCOLS_PLAN.md FP9.3), allocated from
        /// the tenant's range on first use or set by an administrator; unique within the tenant. Null until allocated.
        /// </summary>
        public long? PosixUid { get; set; } = null;

        /// <summary>
        /// POSIX gid: the owning user's gid unless an administrator set another, so a user's credentials share the user's group. Null until allocated.
        /// </summary>
        public long? PosixGid { get; set; } = null;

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
