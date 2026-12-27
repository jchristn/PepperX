namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Create or update a user. Properties left null are not sent, so an update keeps their values. Only system administrators may set <see cref="IsAdmin"/>; system administrators and the tenant's administrators may set <see cref="IsTenantAdmin"/>.
    /// </summary>
    public class WardenUserRequest
    {
        #region Public-Members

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
        /// Password (write only; never returned).
        /// </summary>
        public string? Password { get; set; } = null;

        /// <summary>
        /// System administrator flag. Only system administrators may set it.
        /// </summary>
        public bool? IsAdmin { get; set; } = null;

        /// <summary>
        /// Tenant administrator flag. System administrators and the tenant's administrators may set it.
        /// </summary>
        public bool? IsTenantAdmin { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool? Active { get; set; } = null;

        /// <summary>
        /// POSIX uid NFS clients see as the owner of what this user creates: 1000 to 2147483646, not 65534, and unique in
        /// the tenant (409 on a clash). Null keeps it (allocated by Warden on create).
        /// </summary>
        public long? PosixUid { get; set; } = null;

        /// <summary>
        /// POSIX gid, 1000 to 2147483646 and not 65534. Null keeps it (its own uid on create).
        /// </summary>
        public long? PosixGid { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenUserRequest()
        {
        }

        #endregion
    }
}
