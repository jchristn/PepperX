namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Create or update a user role assignment. Name the role by <see cref="RoleId"/> or, for a built-in role, by <see cref="RoleName"/>. Properties left null are not sent.
    /// </summary>
    public class WardenUserRoleAssignmentRequest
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
        /// Role name.
        /// </summary>
        public string? RoleName { get; set; } = null;

        /// <summary>
        /// Tenant-wide or one resource.
        /// </summary>
        public WardenResourceScopeEnum? ResourceScope { get; set; } = null;

        /// <summary>
        /// Resource ID for a resource-scoped grant.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// Whether the grant inherits to child resources.
        /// </summary>
        public bool? InheritsToChildren { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenUserRoleAssignmentRequest()
        {
        }

        #endregion
    }
}
