namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// Assigns a role to a user for the whole tenant or one resource.
    /// </summary>
    public class WardenUserRoleAssignment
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
        public bool InheritsToChildren { get; set; } = false;

        /// <summary>
        /// Whether the record is protected (cannot be changed or deleted).
        /// </summary>
        public bool IsProtected { get; set; } = false;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool Active { get; set; } = false;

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
        public WardenUserRoleAssignment()
        {
        }

        #endregion
    }
}
