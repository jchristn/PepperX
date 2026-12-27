namespace PepperX.Warden.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Helpers;

    /// <summary>
    /// A tenant user (<c>users</c>).
    /// </summary>
    public class User
    {
        /// <summary>
        /// Identifier, a 24-character PrettyId. Generated on construction.
        /// </summary>
        public string Id { get; set; } = IdGenerator.UserId();

        /// <summary>
        /// Owning tenant.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// First name.
        /// </summary>
        public string FirstName { get; set; } = String.Empty;

        /// <summary>
        /// Last name.
        /// </summary>
        public string LastName { get; set; } = String.Empty;

        /// <summary>
        /// Email address, stored lowercase; unique within the tenant.
        /// </summary>
        public string Email { get; set; } = String.Empty;

        /// <summary>
        /// Password hash (PBKDF2-SHA256, Q2). Never serialized.
        /// </summary>
        [JsonIgnore]
        public string PasswordHash { get; set; } = String.Empty;

        /// <summary>
        /// Password salt. Never serialized.
        /// </summary>
        [JsonIgnore]
        public string PasswordSalt { get; set; } = String.Empty;

        /// <summary>
        /// Password algorithm and parameters. Never serialized.
        /// </summary>
        [JsonIgnore]
        public string PasswordAlgorithm { get; set; } = String.Empty;

        /// <summary>
        /// System-wide administrator privileges (bypasses tenant and permission checks).
        /// </summary>
        public bool IsAdmin { get; set; } = false;

        /// <summary>
        /// Full access within the user's own tenant (bypasses RBAC there).
        /// </summary>
        public bool IsTenantAdmin { get; set; } = false;

        /// <summary>
        /// Protected records cannot be deleted or renamed.
        /// </summary>
        public bool IsProtected { get; set; } = false;

        /// <summary>
        /// Whether the record is in effect.
        /// </summary>
        public bool Active { get; set; } = true;

        /// <summary>
        /// POSIX uid NFS clients see as the owner of what this user creates (archive/FILE_PROTOCOLS_PLAN.md FP9.3), allocated from
        /// the tenant's range on first use or set by an administrator; unique within the tenant. Null until allocated.
        /// </summary>
        public long? PosixUid { get; set; } = null;

        /// <summary>
        /// POSIX gid: the user's own group (equal to its uid) unless an administrator set another. Null until allocated.
        /// </summary>
        public long? PosixGid { get; set; } = null;

        /// <summary>
        /// The NT hash of the user's SMB password, encrypted with <c>Auth.SecretEncryptionKey</c> (archive/FILE_PROTOCOLS_PLAN.md
        /// FP10.2a), or null when none is set. The hash is as good as the password over SMB. Never serialized.
        /// </summary>
        [JsonIgnore]
        public string? SmbPasswordEncrypted { get; set; } = null;

        /// <summary>
        /// When the user's SMB password was set, UTC. Null when the user has none and cannot sign in over SMB with one.
        /// </summary>
        public DateTime? SmbPasswordSetUtc { get; set; } = null;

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
