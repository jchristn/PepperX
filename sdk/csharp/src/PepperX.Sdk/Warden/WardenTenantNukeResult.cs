namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// What a tenant nuke deleted.
    /// </summary>
    public class WardenTenantNukeResult
    {
        #region Public-Members

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Tenant name.
        /// </summary>
        public string? TenantName { get; set; } = null;

        /// <summary>
        /// Whether every backend container was deleted.
        /// </summary>
        public bool Completed { get; set; } = false;

        /// <summary>
        /// Number of containers deleted.
        /// </summary>
        public long ContainersDeleted { get; set; } = 0;

        /// <summary>
        /// Backend containers that could not be deleted yet. Never null.
        /// </summary>
        public List<WardenNukeRemainingContainer> RemainingContainers
        {
            get
            {
                return _RemainingContainers;
            }
            set
            {
                _RemainingContainers = value ?? new List<WardenNukeRemainingContainer>();
            }
        }

        /// <summary>
        /// Number of resp indexes deleted.
        /// </summary>
        public long RespIndexesDeleted { get; set; } = 0;

        /// <summary>
        /// Number of users deleted.
        /// </summary>
        public long UsersDeleted { get; set; } = 0;

        /// <summary>
        /// Number of credentials deleted.
        /// </summary>
        public long CredentialsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of sessions deleted.
        /// </summary>
        public long SessionsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of roles deleted.
        /// </summary>
        public long RolesDeleted { get; set; } = 0;

        /// <summary>
        /// Number of permissions deleted.
        /// </summary>
        public long PermissionsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of role permission maps deleted.
        /// </summary>
        public long RolePermissionMapsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of user role assignments deleted.
        /// </summary>
        public long UserRoleAssignmentsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of user role maps deleted.
        /// </summary>
        public long UserRoleMapsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of credential scope assignments deleted.
        /// </summary>
        public long CredentialScopeAssignmentsDeleted { get; set; } = 0;

        /// <summary>
        /// Number of request history deleted.
        /// </summary>
        public long RequestHistoryDeleted { get; set; } = 0;

        /// <summary>
        /// Number of audit records deleted.
        /// </summary>
        public long AuditRecordsDeleted { get; set; } = 0;

        /// <summary>
        /// The surviving audit record.
        /// </summary>
        public string? AuditRecordId { get; set; } = null;

        #endregion

        #region Private-Members

        private List<WardenNukeRemainingContainer> _RemainingContainers = new List<WardenNukeRemainingContainer>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenTenantNukeResult()
        {
        }

        #endregion
    }
}
