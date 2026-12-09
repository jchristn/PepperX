namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A permission: resource types and operations that are permitted or denied.
    /// </summary>
    public class WardenPermission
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
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Permit or deny.
        /// </summary>
        public WardenPermissionTypeEnum? PermissionType { get; set; } = null;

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

        #endregion

        #region Private-Members

        private List<WardenResourceTypeEnum> _ResourceTypes = new List<WardenResourceTypeEnum>();
        private List<WardenOperationTypeEnum> _OperationTypes = new List<WardenOperationTypeEnum>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenPermission()
        {
        }

        #endregion
    }
}
