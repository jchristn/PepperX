namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Create, update, or clone a role. Properties left null are not sent, so an update keeps their values.
    /// </summary>
    public class WardenRoleRequest
    {
        #region Public-Members

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Description.
        /// </summary>
        public string? Description { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenRoleRequest()
        {
        }

        #endregion
    }
}
