namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using PepperX.Sdk.Warden;

    /// <summary>
    /// One effective grant in a <c>GET /v1.0/whoami</c> answer.
    /// </summary>
    public class TokenPermission
    {
        #region Public-Members

        /// <summary>Permission name.</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>Permission type (<c>permit</c> or <c>deny</c> on the wire, read in any case), or null when absent or unknown.</summary>
        public WardenPermissionTypeEnum? Type { get; set; } = null;

        /// <summary>Resource types the grant covers. Never null.</summary>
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

        /// <summary>Operation types the grant covers. Never null.</summary>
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

        /// <summary>Resource scope (<c>tenant</c> or <c>resource</c> on the wire, read in any case), or null when absent or unknown.</summary>
        public WardenResourceScopeEnum? Scope { get; set; } = null;

        /// <summary>Resource identifier for a scoped grant, or null.</summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>Role the grant came from, or null for a direct grant.</summary>
        public string? Role { get; set; } = null;

        #endregion

        #region Private-Members

        private List<WardenResourceTypeEnum> _ResourceTypes = new List<WardenResourceTypeEnum>();
        private List<WardenOperationTypeEnum> _OperationTypes = new List<WardenOperationTypeEnum>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty permission.
        /// </summary>
        public TokenPermission()
        {
        }

        #endregion
    }
}
