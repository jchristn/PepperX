namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Create or update a user role map. Properties left null are not sent.
    /// </summary>
    public class WardenUserRoleMapRequest
    {
        #region Public-Members

        /// <summary>
        /// User ID.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// Role ID.
        /// </summary>
        public string? RoleId { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenUserRoleMapRequest()
        {
        }

        #endregion
    }
}
