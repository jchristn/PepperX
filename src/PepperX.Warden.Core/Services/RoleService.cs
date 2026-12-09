namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// Tenant roles, permissions, and role-permission maps. Tenant operations see and change only the tenant's own
    /// records; built-in records (null tenant) are read through their own methods and cannot be changed here (W5.3
    /// clones them). Protected records cannot be deleted or renamed. Thread-safe.
    /// </summary>
    public class RoleService
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public RoleService(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <summary>
        /// Create a tenant role.
        /// </summary>
        /// <param name="tenantId">Tenant, from the request context.</param>
        /// <param name="name">Name, unique in the tenant.</param>
        /// <param name="description">Description, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The role.</returns>
        /// <exception cref="IdentityRuleException">The tenant does not exist, the name is invalid, or it is taken.</exception>
        public async Task<UserRole> CreateRoleAsync(string tenantId, string name, string? description, CancellationToken token = default)
        {
            IdentityRules.Found(await _Database.Tenants.ReadAsync(tenantId, token).ConfigureAwait(false), "Tenant");
            UserRole role = new UserRole();
            role.TenantId = tenantId;
            role.Name = IdentityRules.RequireName(name, "role");
            role.Description = description;
            await RequireRoleNameFreeAsync(tenantId, role.Name, null, token).ConfigureAwait(false);
            return await _Database.Roles.CreateAsync(role, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a tenant role.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The role.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant.</exception>
        public async Task<UserRole> ReadRoleAsync(string tenantId, string id, CancellationToken token = default)
        {
            return IdentityRules.Found(await _Database.Roles.ReadAsync(tenantId, id, token).ConfigureAwait(false), "Role");
        }

        /// <summary>
        /// Enumerate a tenant's roles (built-in roles are listed by <see cref="EnumerateBuiltInRolesAsync"/>).
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<UserRole>> EnumerateRolesAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.Roles.EnumerateAsync(tenantId, query, token);
        }

        /// <summary>
        /// Enumerate built-in roles.
        /// </summary>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<UserRole>> EnumerateBuiltInRolesAsync(EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.Roles.EnumerateBuiltInAsync(query, token);
        }

        /// <summary>
        /// Update a tenant role's name, description, and active flag.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="role">Role with the new values.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The role.</returns>
        /// <exception cref="IdentityRuleException">It is built in, does not exist in the tenant, the name is invalid or
        /// taken, or a protected role would be renamed.</exception>
        public async Task<UserRole> UpdateRoleAsync(string tenantId, UserRole role, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(role);
            await RefuseBuiltInRoleAsync(role.Id, token).ConfigureAwait(false);
            UserRole existing = await ReadRoleAsync(tenantId, role.Id, token).ConfigureAwait(false);
            string name = IdentityRules.RequireName(role.Name, "role");
            if (existing.IsProtected && !String.Equals(existing.Name, name, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected role cannot be renamed.");
            await RequireRoleNameFreeAsync(tenantId, name, existing.Id, token).ConfigureAwait(false);
            existing.Name = name;
            existing.Description = role.Description;
            existing.Active = role.Active;
            return IdentityRules.Found(await _Database.Roles.UpdateAsync(existing, token).ConfigureAwait(false), "Role");
        }

        /// <summary>
        /// Delete a tenant role with its maps and the assignments that name it by ID.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">It is built in, does not exist in the tenant, or is protected.</exception>
        public async Task DeleteRoleAsync(string tenantId, string id, CancellationToken token = default)
        {
            await RefuseBuiltInRoleAsync(id, token).ConfigureAwait(false);
            UserRole existing = await ReadRoleAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected role cannot be deleted.");
            await _Database.Roles.DeleteAsync(tenantId, id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a tenant permission.
        /// </summary>
        /// <param name="tenantId">Tenant, from the request context.</param>
        /// <param name="name">Name.</param>
        /// <param name="permissionType">Permit or deny.</param>
        /// <param name="resourceTypes">Resource types; at least one.</param>
        /// <param name="operationTypes">Operations; at least one.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The permission.</returns>
        /// <exception cref="IdentityRuleException">The tenant does not exist or a value is invalid.</exception>
        public async Task<Permission> CreatePermissionAsync(string tenantId, string name, PermissionTypeEnum permissionType, IEnumerable<ResourceTypeEnum> resourceTypes, IEnumerable<OperationTypeEnum> operationTypes, CancellationToken token = default)
        {
            IdentityRules.Found(await _Database.Tenants.ReadAsync(tenantId, token).ConfigureAwait(false), "Tenant");
            Permission permission = new Permission();
            permission.TenantId = tenantId;
            permission.Name = IdentityRules.RequireName(name, "permission");
            permission.PermissionType = permissionType;
            permission.ResourceTypes = Distinct(resourceTypes, "resource type");
            permission.OperationTypes = Distinct(operationTypes, "operation");
            return await _Database.Permissions.CreateAsync(permission, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a tenant permission.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The permission.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant.</exception>
        public async Task<Permission> ReadPermissionAsync(string tenantId, string id, CancellationToken token = default)
        {
            return IdentityRules.Found(await _Database.Permissions.ReadAsync(tenantId, id, token).ConfigureAwait(false), "Permission");
        }

        /// <summary>
        /// Enumerate a tenant's permissions.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<Permission>> EnumeratePermissionsAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.Permissions.EnumerateAsync(tenantId, query, token);
        }

        /// <summary>
        /// Update a tenant permission's name, type, resource types, operations, and active flag.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="permission">Permission with the new values.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The permission.</returns>
        /// <exception cref="IdentityRuleException">It is built in, does not exist in the tenant, a value is invalid, or
        /// a protected permission would be renamed.</exception>
        public async Task<Permission> UpdatePermissionAsync(string tenantId, Permission permission, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(permission);
            if (await _Database.Permissions.ReadBuiltInAsync(permission.Id, token).ConfigureAwait(false) != null) throw new IdentityRuleException(IdentityRuleEnum.BuiltIn, "Built-in permissions cannot be changed.");
            Permission existing = await ReadPermissionAsync(tenantId, permission.Id, token).ConfigureAwait(false);
            string name = IdentityRules.RequireName(permission.Name, "permission");
            if (existing.IsProtected && !String.Equals(existing.Name, name, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected permission cannot be renamed.");
            existing.Name = name;
            existing.PermissionType = permission.PermissionType;
            existing.ResourceTypes = Distinct(permission.ResourceTypes, "resource type");
            existing.OperationTypes = Distinct(permission.OperationTypes, "operation");
            existing.Active = permission.Active;
            return IdentityRules.Found(await _Database.Permissions.UpdateAsync(existing, token).ConfigureAwait(false), "Permission");
        }

        /// <summary>
        /// Delete a tenant permission and its maps.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">It is built in, does not exist in the tenant, or is protected.</exception>
        public async Task DeletePermissionAsync(string tenantId, string id, CancellationToken token = default)
        {
            if (await _Database.Permissions.ReadBuiltInAsync(id, token).ConfigureAwait(false) != null) throw new IdentityRuleException(IdentityRuleEnum.BuiltIn, "Built-in permissions cannot be deleted.");
            Permission existing = await ReadPermissionAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected permission cannot be deleted.");
            await _Database.Permissions.DeleteAsync(tenantId, id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Map a permission (tenant or built-in) to a tenant role.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="roleId">Tenant role.</param>
        /// <param name="permissionId">Tenant or built-in permission.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The map.</returns>
        /// <exception cref="IdentityRuleException">The role is built in, or either record does not exist for the tenant.</exception>
        public async Task<RolePermissionMap> MapAsync(string tenantId, string roleId, string permissionId, CancellationToken token = default)
        {
            await RefuseBuiltInRoleAsync(roleId, token).ConfigureAwait(false);
            await ReadRoleAsync(tenantId, roleId, token).ConfigureAwait(false);
            Permission? permission = await _Database.Permissions.ReadAsync(tenantId, permissionId, token).ConfigureAwait(false);
            if (permission == null) permission = await _Database.Permissions.ReadBuiltInAsync(permissionId, token).ConfigureAwait(false);
            IdentityRules.Found(permission, "Permission");
            RolePermissionMap map = new RolePermissionMap();
            map.TenantId = tenantId;
            map.RoleId = roleId;
            map.PermissionId = permissionId;
            return await _Database.RolePermissionMaps.CreateAsync(map, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Enumerate a tenant role's maps.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="roleId">Role.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<RolePermissionMap>> EnumerateMapsAsync(string tenantId, string roleId, EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.RolePermissionMaps.EnumerateByRoleAsync(tenantId, roleId, query, token);
        }

        /// <summary>
        /// Delete a role-permission map.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">Map ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant or is protected.</exception>
        public async Task UnmapAsync(string tenantId, string id, CancellationToken token = default)
        {
            RolePermissionMap existing = IdentityRules.Found(await _Database.RolePermissionMaps.ReadAsync(tenantId, id, token).ConfigureAwait(false), "Role permission map");
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected map cannot be deleted.");
            await _Database.RolePermissionMaps.DeleteAsync(tenantId, id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Clone a role into a new tenant role (W5.3): the way to customize a built-in role, whose definition cannot be
        /// changed. Each of the source's active permissions is copied into a new tenant permission (so the copy can be
        /// edited) and mapped to the new role. The writes are not one transaction: on failure, the partial clone can be
        /// deleted like any tenant role.
        /// </summary>
        /// <param name="tenantId">Tenant, from the request context.</param>
        /// <param name="sourceRoleId">The source: a built-in role ID, a role of this tenant, or a built-in role's name.</param>
        /// <param name="name">Name of the new role, unique in the tenant.</param>
        /// <param name="description">Description, or null to reuse the source's.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new role.</returns>
        /// <exception cref="IdentityRuleException">The tenant or source does not exist, or the name is invalid or taken.</exception>
        public async Task<UserRole> CloneRoleAsync(string tenantId, string sourceRoleId, string name, string? description, CancellationToken token = default)
        {
            IdentityRules.Found(await _Database.Tenants.ReadAsync(tenantId, token).ConfigureAwait(false), "Tenant");
            if (String.IsNullOrWhiteSpace(sourceRoleId)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A source role is required.");
            UserRole? source = await _Database.Roles.ReadBuiltInAsync(sourceRoleId, token).ConfigureAwait(false);
            if (source == null) source = await _Database.Roles.ReadAsync(tenantId, sourceRoleId, token).ConfigureAwait(false);
            if (source == null) source = await _Database.Roles.ReadBuiltInByNameAsync(sourceRoleId, token).ConfigureAwait(false);
            IdentityRules.Found(source, "Role");

            List<Permission> permissions = new List<Permission>();
            bool builtIn = source!.TenantId == null;
            EnumerationQuery query = new EnumerationQuery { MaxResults = 1000 };
            while (true)
            {
                EnumerationResult<RolePermissionMap> page = builtIn
                    ? await _Database.RolePermissionMaps.EnumerateBuiltInByRoleAsync(source.Id, query, token).ConfigureAwait(false)
                    : await _Database.RolePermissionMaps.EnumerateByRoleAsync(tenantId, source.Id, query, token).ConfigureAwait(false);
                foreach (RolePermissionMap map in page.Objects)
                {
                    if (!map.Active) continue;
                    Permission? p = builtIn ? null : await _Database.Permissions.ReadAsync(tenantId, map.PermissionId, token).ConfigureAwait(false);
                    if (p == null) p = await _Database.Permissions.ReadBuiltInAsync(map.PermissionId, token).ConfigureAwait(false);
                    if (p != null && p.Active) permissions.Add(p);
                }

                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) break;
                query = new EnumerationQuery { MaxResults = 1000, ContinuationToken = page.ContinuationToken };
            }

            UserRole clone = await CreateRoleAsync(tenantId, name, description ?? source.Description, token).ConfigureAwait(false);
            foreach (Permission p in permissions)
            {
                Permission copy = await CreatePermissionAsync(tenantId, p.Name, p.PermissionType, p.ResourceTypes, p.OperationTypes, token).ConfigureAwait(false);
                await MapAsync(tenantId, clone.Id, copy.Id, token).ConfigureAwait(false);
            }

            return clone;
        }

        private async Task RefuseBuiltInRoleAsync(string id, CancellationToken token)
        {
            if (await _Database.Roles.ReadBuiltInAsync(id, token).ConfigureAwait(false) != null) throw new IdentityRuleException(IdentityRuleEnum.BuiltIn, "Built-in roles cannot be changed; clone one into a tenant role instead.");
        }

        private async Task RequireRoleNameFreeAsync(string tenantId, string name, string? self, CancellationToken token)
        {
            UserRole? other = await _Database.Roles.ReadByNameAsync(tenantId, name, token).ConfigureAwait(false);
            if (other != null && !String.Equals(other.Id, self, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Conflict, "A role with that name already exists in this tenant.");
        }

        private static List<T> Distinct<T>(IEnumerable<T>? values, string what) where T : struct, Enum
        {
            List<T> list = new List<T>();
            if (values != null)
            {
                foreach (T v in values)
                {
                    if (!Enum.IsDefined(v)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "Unknown " + what + ": " + v + ".");
                    if (!list.Contains(v)) list.Add(v);
                }
            }

            if (list.Count == 0) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "At least one " + what + " is required.");
            return list;
        }
    }
}
