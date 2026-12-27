namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// The built-in roles (W5.2; <c>AUTHENTICATION.md</c>, Built-In Roles and Default Permissions By Role), mapped to
    /// Warden's resource types. Seeded with a null tenant, protected, and stable IDs by the built-in role seeder, and
    /// used directly by role resolution when a record is missing. Thread-safe.
    /// </summary>
    public static class BuiltInRoles
    {
        /// <summary>
        /// <c>TenantAdmin</c>: everything in the tenant (<c>All:All</c>, which covers <c>ObjectVersion:Delete</c>).
        /// </summary>
        public const string TenantAdmin = "TenantAdmin";

        /// <summary>
        /// <c>SecurityAdmin</c>: administers identity and audit.
        /// </summary>
        public const string SecurityAdmin = "SecurityAdmin";

        /// <summary>
        /// <c>Auditor</c>: reads identity, audit, and request history.
        /// </summary>
        public const string Auditor = "Auditor";

        /// <summary>
        /// <c>ContainerAdmin</c>: the resource admin template, everything on one container, including
        /// <c>ObjectVersion</c> (permanent deletion of object versions).
        /// </summary>
        public const string ContainerAdmin = "ContainerAdmin";

        /// <summary>
        /// <c>Editor</c>: reads and writes container contents, and sees which snapshots there are (<c>Snapshot:Read</c>).
        /// </summary>
        public const string Editor = "Editor";

        /// <summary>
        /// <c>Viewer</c>: reads container contents, and sees which snapshots there are (<c>Snapshot:Read</c>).
        /// </summary>
        public const string Viewer = "Viewer";

        /// <summary>
        /// <c>TenantMember</c>: minimal tenant presence.
        /// </summary>
        public const string TenantMember = "TenantMember";

        /// <summary>
        /// <c>Custom</c>: template marker with no permissions.
        /// </summary>
        public const string Custom = "Custom";

        /// <summary>
        /// Every built-in role, in seeding order. Never null.
        /// </summary>
        public static IReadOnlyList<BuiltInRoleDefinition> All => _All.Value;

        private static readonly Lazy<List<BuiltInRoleDefinition>> _All = new Lazy<List<BuiltInRoleDefinition>>(Build);

        /// <summary>
        /// Find a built-in role by name (ordinal, case-sensitive, as role names are).
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>The definition, or null.</returns>
        public static BuiltInRoleDefinition? Find(string? name)
        {
            if (String.IsNullOrEmpty(name)) return null;
            foreach (BuiltInRoleDefinition d in _All.Value)
            {
                if (String.Equals(d.Name, name, StringComparison.Ordinal)) return d;
            }

            return null;
        }

        /// <summary>
        /// Find a built-in role by its stable ID.
        /// </summary>
        /// <param name="roleId">ID.</param>
        /// <returns>The definition, or null.</returns>
        public static BuiltInRoleDefinition? FindById(string? roleId)
        {
            if (String.IsNullOrEmpty(roleId)) return null;
            foreach (BuiltInRoleDefinition d in _All.Value)
            {
                if (String.Equals(d.RoleId, roleId, StringComparison.Ordinal)) return d;
            }

            return null;
        }

        private static BuiltInPermissionDefinition Permit(string name, ResourceTypeEnum[] resources, OperationTypeEnum[] operations)
        {
            return new BuiltInPermissionDefinition(name, PermissionTypeEnum.Permit, resources, operations);
        }

        private static List<BuiltInRoleDefinition> Build()
        {
            ResourceTypeEnum[] identity = new ResourceTypeEnum[]
            {
                ResourceTypeEnum.User, ResourceTypeEnum.Credential, ResourceTypeEnum.Session, ResourceTypeEnum.Role,
                ResourceTypeEnum.Permission, ResourceTypeEnum.Assignment, ResourceTypeEnum.Audit, ResourceTypeEnum.Tenant
            };
            ResourceTypeEnum[] identityAndHistory = new ResourceTypeEnum[]
            {
                ResourceTypeEnum.User, ResourceTypeEnum.Credential, ResourceTypeEnum.Session, ResourceTypeEnum.Role,
                ResourceTypeEnum.Permission, ResourceTypeEnum.Assignment, ResourceTypeEnum.Audit, ResourceTypeEnum.Tenant,
                ResourceTypeEnum.RequestHistory
            };
            ResourceTypeEnum[] contents = new ResourceTypeEnum[] { ResourceTypeEnum.Object, ResourceTypeEnum.SearchIndex, ResourceTypeEnum.Channel, ResourceTypeEnum.Script };
            ResourceTypeEnum[] containerTree = new ResourceTypeEnum[]
            {
                ResourceTypeEnum.Container, ResourceTypeEnum.Object, ResourceTypeEnum.ObjectVersion, ResourceTypeEnum.SearchIndex,
                ResourceTypeEnum.Backup, ResourceTypeEnum.Analytics, ResourceTypeEnum.Snapshot, ResourceTypeEnum.SnapshotContent
            };
            OperationTypeEnum[] read = new OperationTypeEnum[] { OperationTypeEnum.Read };

            return new List<BuiltInRoleDefinition>
            {
                new BuiltInRoleDefinition(TenantAdmin, "Every operation on every resource in the tenant.", ResourceScopeEnum.Tenant, new List<BuiltInPermissionDefinition>
                {
                    Permit("Tenant administration: all resources, all operations", new ResourceTypeEnum[] { ResourceTypeEnum.All }, new OperationTypeEnum[] { OperationTypeEnum.All })
                }),
                new BuiltInRoleDefinition(SecurityAdmin, "Administers users, credentials, sessions, roles, permissions, assignments, audit, and tenant metadata.", ResourceScopeEnum.Tenant, new List<BuiltInPermissionDefinition>
                {
                    Permit("Security administration", identity, new OperationTypeEnum[] { OperationTypeEnum.Admin }),
                    Permit("Security administration: read identity, audit, and request history", identityAndHistory, read)
                }),
                new BuiltInRoleDefinition(Auditor, "Reads users, credentials, sessions, roles, permissions, assignments, audit, tenant metadata, and request history.", ResourceScopeEnum.Tenant, new List<BuiltInPermissionDefinition>
                {
                    Permit("Audit: read identity, audit, and request history", identityAndHistory, read)
                }),
                new BuiltInRoleDefinition(ContainerAdmin, "Every operation on the assigned container and its contents (including permanently deleting object versions), backups, snapshots, and analytics.", ResourceScopeEnum.Resource, new List<BuiltInPermissionDefinition>
                {
                    Permit("Container administration", containerTree, new OperationTypeEnum[] { OperationTypeEnum.All })
                }),
                new BuiltInRoleDefinition(Editor, "Reads the assigned container; reads, writes, and deletes its objects, search indexes, and channels, and, when assigned for the whole tenant, its scripts and functions. Sees which snapshots and clones there are, but cannot open or change them.", ResourceScopeEnum.Resource, new List<BuiltInPermissionDefinition>
                {
                    Permit("Edit container contents", contents, new OperationTypeEnum[] { OperationTypeEnum.Read, OperationTypeEnum.Write, OperationTypeEnum.Delete }),
                    Permit("Edit container contents: read the container", new ResourceTypeEnum[] { ResourceTypeEnum.Container }, read),
                    Permit("Edit container contents: see snapshots", new ResourceTypeEnum[] { ResourceTypeEnum.Snapshot }, read)
                }),
                new BuiltInRoleDefinition(Viewer, "Reads the assigned container and its objects, search indexes, and channels, and, when assigned for the whole tenant, runs scripts and functions that only read. Sees which snapshots and clones there are, but cannot open or change them.", ResourceScopeEnum.Resource, new List<BuiltInPermissionDefinition>
                {
                    Permit("View container contents", new ResourceTypeEnum[] { ResourceTypeEnum.Container, ResourceTypeEnum.Object, ResourceTypeEnum.SearchIndex, ResourceTypeEnum.Channel, ResourceTypeEnum.Script }, read),
                    Permit("View container contents: see snapshots", new ResourceTypeEnum[] { ResourceTypeEnum.Snapshot }, read)
                }),
                new BuiltInRoleDefinition(TenantMember, "Minimal tenant presence: reads tenant metadata.", ResourceScopeEnum.Tenant, new List<BuiltInPermissionDefinition>
                {
                    Permit("Tenant member: read tenant metadata", new ResourceTypeEnum[] { ResourceTypeEnum.Tenant }, read)
                }),
                new BuiltInRoleDefinition(Custom, "Template marker for tenant-defined roles; no permissions.", ResourceScopeEnum.Tenant, new List<BuiltInPermissionDefinition>())
            };
        }
    }
}
