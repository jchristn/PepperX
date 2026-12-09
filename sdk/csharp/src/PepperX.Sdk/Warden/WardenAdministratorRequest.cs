namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Create or update an administrator. Properties left null are not sent, so an update keeps their values.
    /// </summary>
    public class WardenAdministratorRequest
    {
        #region Public-Members

        /// <summary>
        /// Account ID.
        /// </summary>
        public string? AccountId { get; set; } = null;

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
        /// Telephone number.
        /// </summary>
        public string? Telephone { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenAdministratorRequest()
        {
        }

        #endregion
    }
}
