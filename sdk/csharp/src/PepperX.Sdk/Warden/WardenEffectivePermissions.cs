namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// The permissions a user or credential effectively holds.
    /// </summary>
    public class WardenEffectivePermissions
    {
        #region Public-Members

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Principal type (<c>user</c> or <c>credential</c> on the wire, read in any case), or null when absent or unknown.
        /// </summary>
        public WardenPrincipalTypeEnum? PrincipalType { get; set; } = null;

        /// <summary>
        /// Principal ID.
        /// </summary>
        public string? PrincipalId { get; set; } = null;

        /// <summary>
        /// Whether the principal has full access (a bypass).
        /// </summary>
        public bool FullAccess { get; set; } = false;

        /// <summary>
        /// The bypass that grants full access, if any.
        /// </summary>
        public string? Bypass { get; set; } = null;

        /// <summary>
        /// Role names. Never null.
        /// </summary>
        public List<string> Roles
        {
            get
            {
                return _Roles;
            }
            set
            {
                _Roles = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Effective permissions. Never null.
        /// </summary>
        public List<WardenPermissionSummary> Permissions
        {
            get
            {
                return _Permissions;
            }
            set
            {
                _Permissions = value ?? new List<WardenPermissionSummary>();
            }
        }

        #endregion

        #region Private-Members

        private List<string> _Roles = new List<string>();
        private List<WardenPermissionSummary> _Permissions = new List<WardenPermissionSummary>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenEffectivePermissions()
        {
        }

        #endregion
    }
}
