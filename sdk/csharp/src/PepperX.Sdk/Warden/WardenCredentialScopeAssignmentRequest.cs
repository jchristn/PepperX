namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// Create or update a credential scope assignment. Name the role by <see cref="RoleId"/> or, for a built-in role, by <see cref="RoleName"/>. Properties left null are not sent.
    /// </summary>
    public class WardenCredentialScopeAssignmentRequest
    {
        #region Public-Members

        /// <summary>
        /// Credential ID.
        /// </summary>
        public string? CredentialId { get; set; } = null;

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
        /// Resource types.
        /// </summary>
        public List<WardenResourceTypeEnum>? ResourceTypes { get; set; } = null;

        /// <summary>
        /// Operation types.
        /// </summary>
        public List<WardenOperationTypeEnum>? OperationTypes { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenCredentialScopeAssignmentRequest()
        {
        }

        #endregion
    }
}
