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
