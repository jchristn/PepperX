namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// A tenant user. <see cref="IsAdmin"/> marks a system administrator and <see cref="IsTenantAdmin"/> a tenant administrator.
    /// </summary>
    public class WardenUser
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
        /// First name.
        /// </summary>
        public string? FirstName { get; set; } = null;

        /// <summary>
        /// Last name.
        /// </summary>
        public string? LastName { get; set; } = null;

        /// <summary>
        /// Email address.
        /// </summary>
        public string? Email { get; set; } = null;

        /// <summary>
        /// System administrator flag. Only system administrators may set it.
        /// </summary>
        public bool IsAdmin { get; set; } = false;

        /// <summary>
        /// Tenant administrator flag. System administrators and the tenant's administrators may set it.
        /// </summary>
        public bool IsTenantAdmin { get; set; } = false;

        /// <summary>
        /// Whether the record is protected (cannot be changed or deleted).
        /// </summary>
        public bool IsProtected { get; set; } = false;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool Active { get; set; } = false;

        /// <summary>
        /// POSIX uid NFS clients see as the owner of what this user creates, or null until allocated.
        /// </summary>
        public long? PosixUid { get; set; } = null;

        /// <summary>
        /// POSIX gid (the user's own group, equal to its uid, unless an administrator set another), or null until allocated.
        /// </summary>
        public long? PosixGid { get; set; } = null;

        /// <summary>
        /// When the user's SMB password was last set, UTC, or null when it has none. The password is never returned.
        /// </summary>
        public DateTime? SmbPasswordSetUtc { get; set; } = null;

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
        public WardenUser()
        {
        }

        #endregion
    }
}
