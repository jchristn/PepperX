namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// One effective permission.
    /// </summary>
    public class WardenPermissionSummary
    {
        #region Public-Members

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Permit or deny (camelCase on the wire, read in any case), or null when absent or unknown.
        /// </summary>
        public WardenPermissionTypeEnum? Type { get; set; } = null;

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
        /// Tenant or resource scope (camelCase on the wire, read in any case), or null when absent or unknown.
        /// </summary>
        public WardenResourceScopeEnum? Scope { get; set; } = null;

        /// <summary>
        /// Resource ID for a resource-scoped grant.
        /// </summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>
        /// The role granting the permission.
        /// </summary>
        public string? Role { get; set; } = null;

        #endregion

        #region Private-Members

        private List<WardenResourceTypeEnum> _ResourceTypes = new List<WardenResourceTypeEnum>();
        private List<WardenOperationTypeEnum> _OperationTypes = new List<WardenOperationTypeEnum>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenPermissionSummary()
        {
        }

        #endregion
    }
}
