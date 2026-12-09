namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// A built-in role as code defines it (W5.2): the source the seeder writes to the database and the last fallback
    /// of role resolution (<c>AUTHENTICATION.md</c>, Role Reference By GUID or Name). Immutable and thread-safe.
    /// </summary>
    public sealed class BuiltInRoleDefinition
    {
        /// <summary>
        /// Name, unique among built-in roles. Never null.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Description. Never null.
        /// </summary>
        public string Description { get; }

        /// <summary>
        /// The scope the role is meant to be assigned at (informational; any assignment carries its own scope).
        /// </summary>
        public ResourceScopeEnum IntendedScope { get; }

        /// <summary>
        /// Permissions, in a fixed order (their position is part of their stable IDs). Never null; empty for
        /// <c>Custom</c>.
        /// </summary>
        public IReadOnlyList<BuiltInPermissionDefinition> Permissions { get; }

        /// <summary>
        /// Stable role ID.
        /// </summary>
        public string RoleId { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="description">Description.</param>
        /// <param name="intendedScope">Intended scope.</param>
        /// <param name="permissions">Permissions.</param>
        /// <exception cref="ArgumentException">The name is null or empty.</exception>
        public BuiltInRoleDefinition(string name, string description, ResourceScopeEnum intendedScope, IReadOnlyList<BuiltInPermissionDefinition> permissions)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            Name = name;
            Description = description ?? String.Empty;
            IntendedScope = intendedScope;
            Permissions = permissions != null ? new List<BuiltInPermissionDefinition>(permissions) : new List<BuiltInPermissionDefinition>();
            RoleId = "rol_builtin_" + name.ToLowerInvariant();
        }

        /// <summary>
        /// Stable ID of the permission at a position.
        /// </summary>
        /// <param name="index">Position in <see cref="Permissions"/>.</param>
        /// <returns>The ID.</returns>
        public string PermissionId(int index)
        {
            return "prm_builtin_" + Name.ToLowerInvariant() + "_" + index;
        }

        /// <summary>
        /// Stable ID of the role-permission map of the permission at a position.
        /// </summary>
        /// <param name="index">Position in <see cref="Permissions"/>.</param>
        /// <returns>The ID.</returns>
        public string MapId(int index)
        {
            return "rpm_builtin_" + Name.ToLowerInvariant() + "_" + index;
        }

        /// <summary>
        /// The role record (null tenant, built in, protected).
        /// </summary>
        /// <returns>A new record.</returns>
        public UserRole ToRole()
        {
            UserRole role = new UserRole();
            role.Id = RoleId;
            role.TenantId = null;
            role.Name = Name;
            role.Description = Description;
            role.IsBuiltIn = true;
            role.IsProtected = true;
            role.Active = true;
            return role;
        }

        /// <summary>
        /// The permission record at a position (null tenant, protected).
        /// </summary>
        /// <param name="index">Position in <see cref="Permissions"/>.</param>
        /// <returns>A new record.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
        public Permission ToPermission(int index)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Permissions.Count);
            BuiltInPermissionDefinition d = Permissions[index];
            Permission p = new Permission();
            p.Id = PermissionId(index);
            p.TenantId = null;
            p.Name = d.Name;
            p.PermissionType = d.PermissionType;
            p.ResourceTypes = new List<ResourceTypeEnum>(d.ResourceTypes);
            p.OperationTypes = new List<OperationTypeEnum>(d.OperationTypes);
            p.IsProtected = true;
            p.Active = true;
            return p;
        }

        /// <summary>
        /// The role-permission map record at a position (null tenant, protected).
        /// </summary>
        /// <param name="roleId">The role's ID in the database (normally <see cref="RoleId"/>).</param>
        /// <param name="index">Position in <see cref="Permissions"/>.</param>
        /// <returns>A new record.</returns>
        public RolePermissionMap ToMap(string roleId, int index)
        {
            RolePermissionMap m = new RolePermissionMap();
            m.Id = MapId(index);
            m.TenantId = null;
            m.RoleId = roleId;
            m.PermissionId = PermissionId(index);
            m.IsProtected = true;
            m.Active = true;
            return m;
        }
    }
}
