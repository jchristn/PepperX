namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// A credential (access key). The secret key is never returned after creation or rotation; only its last 4 characters.
    /// </summary>
    public class WardenCredential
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
        /// User ID.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Access key.
        /// </summary>
        public string? AccessKey { get; set; } = null;

        /// <summary>
        /// Last 4 characters of the secret key.
        /// </summary>
        public string? SecretKeyLast4 { get; set; } = null;

        /// <summary>
        /// How the credential may authenticate.
        /// </summary>
        public WardenCredentialAuthModeEnum? AuthMode { get; set; } = null;

        /// <summary>
        /// Last use, UTC.
        /// </summary>
        public DateTime? LastUsedUtc { get; set; } = null;

        /// <summary>
        /// Expiry, UTC, or null for none.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Whether the record is protected (cannot be changed or deleted).
        /// </summary>
        public bool IsProtected { get; set; } = false;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool Active { get; set; } = false;

        /// <summary>
        /// POSIX uid NFS clients see as the owner of what this credential creates, or null until allocated.
        /// </summary>
        public long? PosixUid { get; set; } = null;

        /// <summary>
        /// POSIX gid (the owning user's gid unless an administrator set another), or null until allocated.
        /// </summary>
        public long? PosixGid { get; set; } = null;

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
        public WardenCredential()
        {
        }

        #endregion
    }
}
