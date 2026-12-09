namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One effective grant in a <c>GET /v1.0/whoami</c> answer.
    /// </summary>
    public class TokenPermission
    {
        #region Public-Members

        /// <summary>Permission name.</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>Permission type, for example <c>Allow</c> or <c>Deny</c>.</summary>
        public string Type { get; set; } = String.Empty;

        /// <summary>Resource types the grant covers. Never null.</summary>
        public List<string> ResourceTypes
        {
            get
            {
                return _ResourceTypes;
            }
            set
            {
                _ResourceTypes = value ?? new List<string>();
            }
        }

        /// <summary>Operation types the grant covers. Never null.</summary>
        public List<string> OperationTypes
        {
            get
            {
                return _OperationTypes;
            }
            set
            {
                _OperationTypes = value ?? new List<string>();
            }
        }

        /// <summary>Resource scope.</summary>
        public string Scope { get; set; } = String.Empty;

        /// <summary>Resource identifier for a scoped grant, or null.</summary>
        public string? ResourceId { get; set; } = null;

        /// <summary>Role the grant came from, or null for a direct grant.</summary>
        public string? Role { get; set; } = null;

        #endregion

        #region Private-Members

        private List<string> _ResourceTypes = new List<string>();
        private List<string> _OperationTypes = new List<string>();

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
