namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// The collections of one tenant (<c>/v1.0/tenants/{tenantGuid}/...</c>). Obtain one from
    /// <see cref="WardenManagementClient.Tenant(string)"/>. Creating a scope sends no request. Thread-safe.
    /// </summary>
    public sealed class WardenTenantScope
    {
        #region Public-Members

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string TenantId { get; }

        /// <summary>
        /// Users, with nuke, session revocation, and effective permissions.
        /// </summary>
        public WardenUserCollection Users { get; }

        /// <summary>
        /// Credentials, with rotation and effective permissions.
        /// </summary>
        public WardenCredentialCollection Credentials { get; }

        /// <summary>
        /// Sessions.
        /// </summary>
        public WardenSessionCollection Sessions { get; }

        /// <summary>
        /// Roles, with the built-in roles and cloning.
        /// </summary>
        public WardenRoleCollection Roles { get; }

        /// <summary>
        /// Permissions.
        /// </summary>
        public WardenCollection<WardenPermission, WardenPermissionRequest> Permissions { get; }

        /// <summary>
        /// Role-permission maps.
        /// </summary>
        public WardenCollection<WardenRolePermissionMap, WardenRolePermissionMapRequest> RolePermissionMaps { get; }

        /// <summary>
        /// User role assignments.
        /// </summary>
        public WardenCollection<WardenUserRoleAssignment, WardenUserRoleAssignmentRequest> UserRoleAssignments { get; }

        /// <summary>
        /// User role maps.
        /// </summary>
        public WardenCollection<WardenUserRoleMap, WardenUserRoleMapRequest> UserRoleMaps { get; }

        /// <summary>
        /// Credential scope assignments.
        /// </summary>
        public WardenCollection<WardenCredentialScopeAssignment, WardenCredentialScopeAssignmentRequest> CredentialScopeAssignments { get; }

        /// <summary>
        /// The tenant's audit records.
        /// </summary>
        public WardenAuditCollection Audit { get; }

        /// <summary>
        /// The tenant's frontend containers.
        /// </summary>
        public WardenContainerCollection Containers { get; }

        /// <summary>
        /// The protection policies the tenant may choose for its containers.
        /// </summary>
        public WardenProtectionPolicyCollection ProtectionPolicies { get; }

        /// <summary>
        /// The tenant's file-protocol settings (whether it offers NFS, and how NFS clients authenticate).
        /// </summary>
        public WardenFileProtocolsClient FileProtocols { get; }

        /// <summary>
        /// The tenant's Kerberos realms, their service keytabs, and their principal mappings.
        /// </summary>
        public WardenKerberosRealmCollection KerberosRealms { get; }

        #endregion

        #region Constructors-and-Factories

        internal WardenTenantScope(WardenTransport transport, string tenantId)
        {
            if (String.IsNullOrEmpty(tenantId)) throw new ArgumentNullException(nameof(tenantId));
            TenantId = tenantId;
            string path = "/v1.0/tenants/" + WardenTransport.Escape(tenantId);
            Users = new WardenUserCollection(transport, path);
            Credentials = new WardenCredentialCollection(transport, path);
            Sessions = new WardenSessionCollection(transport, path);
            Roles = new WardenRoleCollection(transport, path);
            Permissions = new WardenCollection<WardenPermission, WardenPermissionRequest>(transport, path + "/permissions");
            RolePermissionMaps = new WardenCollection<WardenRolePermissionMap, WardenRolePermissionMapRequest>(transport, path + "/rolepermissionmaps");
            UserRoleAssignments = new WardenCollection<WardenUserRoleAssignment, WardenUserRoleAssignmentRequest>(transport, path + "/userroleassignments");
            UserRoleMaps = new WardenCollection<WardenUserRoleMap, WardenUserRoleMapRequest>(transport, path + "/userrolemaps");
            CredentialScopeAssignments = new WardenCollection<WardenCredentialScopeAssignment, WardenCredentialScopeAssignmentRequest>(transport, path + "/credentialscopeassignments");
            Audit = new WardenAuditCollection(transport, path + "/audit");
            Containers = new WardenContainerCollection(transport, path);
            ProtectionPolicies = new WardenProtectionPolicyCollection(transport, path);
            FileProtocols = new WardenFileProtocolsClient(transport, path);
            KerberosRealms = new WardenKerberosRealmCollection(transport, path);
        }

        #endregion
    }
}
