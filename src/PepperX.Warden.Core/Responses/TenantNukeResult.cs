namespace PepperX.Warden.Core.Responses
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What a tenant nuke removed, or what still remains when it stopped partway. Every count is the number of records
    /// this call removed; a retry reports only what it removed itself.
    /// </summary>
    public class TenantNukeResult
    {
        /// <summary>
        /// Tenant ID. Never null.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Tenant name, as it was. Never null.
        /// </summary>
        public string TenantName { get; set; } = String.Empty;

        /// <summary>
        /// True when everything was removed, the tenant record included. False when a backend container could not be
        /// deleted: the tenant stays, disabled, and <see cref="RemainingContainers"/> says what is left.
        /// </summary>
        public bool Completed { get; set; } = false;

        /// <summary>
        /// Backend containers deleted from PepperX (with their data), together with their frontend records.
        /// </summary>
        public long ContainersDeleted { get; set; } = 0;

        /// <summary>
        /// Containers that could not be deleted yet. Never null; empty when <see cref="Completed"/>.
        /// </summary>
        public List<NukeRemainingContainer> RemainingContainers
        {
            get
            {
                return _RemainingContainers;
            }
            set
            {
                _RemainingContainers = value ?? new List<NukeRemainingContainer>();
            }
        }

        /// <summary>
        /// Nodes on which the tenant's Lua scripts and function libraries could not be removed, one sentence each. While
        /// scripting is enabled the nuke stays incomplete until this is empty. Never null.
        /// </summary>
        public List<string> ScriptFailures
        {
            get
            {
                return _ScriptFailures;
            }
            set
            {
                _ScriptFailures = value ?? new List<string>();
            }
        }

        /// <summary>
        /// RESP index mappings removed.
        /// </summary>
        public long RespIndexesDeleted { get; set; } = 0;

        /// <summary>
        /// Users removed.
        /// </summary>
        public long UsersDeleted { get; set; } = 0;

        /// <summary>
        /// Credentials removed.
        /// </summary>
        public long CredentialsDeleted { get; set; } = 0;

        /// <summary>
        /// Sessions removed.
        /// </summary>
        public long SessionsDeleted { get; set; } = 0;

        /// <summary>
        /// Tenant roles removed.
        /// </summary>
        public long RolesDeleted { get; set; } = 0;

        /// <summary>
        /// Tenant permissions removed.
        /// </summary>
        public long PermissionsDeleted { get; set; } = 0;

        /// <summary>
        /// Role permission maps removed.
        /// </summary>
        public long RolePermissionMapsDeleted { get; set; } = 0;

        /// <summary>
        /// User role assignments removed.
        /// </summary>
        public long UserRoleAssignmentsDeleted { get; set; } = 0;

        /// <summary>
        /// Legacy user role maps removed.
        /// </summary>
        public long UserRoleMapsDeleted { get; set; } = 0;

        /// <summary>
        /// Credential scope assignments removed.
        /// </summary>
        public long CredentialScopeAssignmentsDeleted { get; set; } = 0;

        /// <summary>
        /// Request history entries removed.
        /// </summary>
        public long RequestHistoryDeleted { get; set; } = 0;

        /// <summary>
        /// The tenant's audit records removed.
        /// </summary>
        public long AuditRecordsDeleted { get; set; } = 0;

        /// <summary>
        /// The system-level audit record of this call (it outlives the tenant), or null when it could not be stored.
        /// </summary>
        public string? AuditRecordId { get; set; } = null;

        private List<NukeRemainingContainer> _RemainingContainers = new List<NukeRemainingContainer>();
        private List<string> _ScriptFailures = new List<string>();
    }
}
