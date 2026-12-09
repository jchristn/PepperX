namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Grants a credential a role, optionally narrowed by resource types and operations. A credential never exceeds its owner's rights.
    /// </summary>
    public class WardenCredentialScopeAssignment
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

        /// <summary>
        /// Operation types. Never null.
        /// </summary>
        public List<WardenOperationTypeEnum> OperationTypes
        {
            get
            {
                return _OperationTypes;
            }
            set
            {
                _OperationTypes = value ?? new List<WardenOperationTypeEnum>();
            }
        }

        /// <summary>
        /// Resource types. Never null.
        /// </summary>
        public List<WardenResourceTypeEnum> ResourceTypes
        {
            get
            {
                return _ResourceTypes;
            }
            set
            {
                _ResourceTypes = value ?? new List<WardenResourceTypeEnum>();
            }
        }

        #endregion

        #region Private-Members

        private List<WardenOperationTypeEnum> _OperationTypes = new List<WardenOperationTypeEnum>();
        private List<WardenResourceTypeEnum> _ResourceTypes = new List<WardenResourceTypeEnum>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenCredentialScopeAssignment()
        {
        }

        #endregion
    }
}
