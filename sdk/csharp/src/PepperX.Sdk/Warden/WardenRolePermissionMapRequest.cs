namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Create or update a role-permission map. Properties left null are not sent.
    /// </summary>
    public class WardenRolePermissionMapRequest
    {
        #region Public-Members

        /// <summary>
        /// Role ID.
        /// </summary>
        public string? RoleId { get; set; } = null;

        /// <summary>
        /// Permission ID.
        /// </summary>
        public string? PermissionId { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenRolePermissionMapRequest()
        {
        }

        #endregion
    }
}
