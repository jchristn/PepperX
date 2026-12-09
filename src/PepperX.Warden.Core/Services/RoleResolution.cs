namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Role lookups for one resolution in one tenant, memoized (<c>AUTHENTICATION.md</c>, Role Reference By GUID or
    /// Name): by ID (tenant, then built in), then by name (tenant, then built in), then the built-in definition in
    /// code. A role found but disabled resolves to nothing. Not thread-safe; one instance per resolution.
    /// </summary>
    internal sealed class RoleResolution
    {
        private readonly DatabaseDriverBase _Database;
        private readonly string _TenantId;
        private readonly Dictionary<string, UserRole?> _Roles = new Dictionary<string, UserRole?>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<Permission>> _Permissions = new Dictionary<string, List<Permission>>(StringComparer.Ordinal);
        private readonly HashSet<string> _FromDefinition = new HashSet<string>(StringComparer.Ordinal);

        internal RoleResolution(DatabaseDriverBase database, string tenantId)
        {
            _Database = database;
            _TenantId = tenantId;
        }

        internal async Task<UserRole?> ResolveAsync(string? roleId, string? roleName, CancellationToken token)
        {
            string key = (roleId ?? "") + "\n" + (roleName ?? "");
            if (_Roles.TryGetValue(key, out UserRole? memo)) return memo;

            UserRole? role = null;
            if (!String.IsNullOrEmpty(roleId))
            {
                role = await _Database.Roles.ReadAsync(_TenantId, roleId, token).ConfigureAwait(false);
                if (role == null) role = await _Database.Roles.ReadBuiltInAsync(roleId, token).ConfigureAwait(false);
            }

            if (role == null && !String.IsNullOrWhiteSpace(roleName))
            {
                role = await _Database.Roles.ReadByNameAsync(_TenantId, roleName, token).ConfigureAwait(false);
                if (role == null) role = await _Database.Roles.ReadBuiltInByNameAsync(roleName, token).ConfigureAwait(false);
            }

            if (role == null)
            {
                BuiltInRoleDefinition? def = BuiltInRoles.Find(roleName) ?? BuiltInRoles.FindById(roleId);
                if (def != null)
                {
                    role = def.ToRole();
                    _FromDefinition.Add(role.Id);
                }
            }

            if (role != null && !role.Active) role = null;
            _Roles[key] = role;
            return role;
        }

        internal async Task<List<Permission>> PermissionsAsync(UserRole role, CancellationToken token)
        {
            if (_Permissions.TryGetValue(role.Id, out List<Permission>? memo)) return memo;
            List<Permission> list = new List<Permission>();
            if (_FromDefinition.Contains(role.Id))
            {
                BuiltInRoleDefinition? def = BuiltInRoles.FindById(role.Id);
                if (def != null)
                {
                    for (int i = 0; i < def.Permissions.Count; i++) list.Add(def.ToPermission(i));
                }
            }
            else
            {
                bool builtIn = role.TenantId == null;
                EnumerationQuery query = new EnumerationQuery { MaxResults = 1000 };
                while (true)
                {
                    EnumerationResult<RolePermissionMap> page = builtIn
                        ? await _Database.RolePermissionMaps.EnumerateBuiltInByRoleAsync(role.Id, query, token).ConfigureAwait(false)
                        : await _Database.RolePermissionMaps.EnumerateByRoleAsync(_TenantId, role.Id, query, token).ConfigureAwait(false);
                    foreach (RolePermissionMap map in page.Objects)
                    {
                        if (!map.Active) continue;
                        Permission? p = builtIn ? null : await _Database.Permissions.ReadAsync(_TenantId, map.PermissionId, token).ConfigureAwait(false);
                        if (p == null) p = await _Database.Permissions.ReadBuiltInAsync(map.PermissionId, token).ConfigureAwait(false);
                        if (p != null && p.Active) list.Add(p);
                    }

                    if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) break;
                    query = new EnumerationQuery { MaxResults = 1000, ContinuationToken = page.ContinuationToken };
                }
            }

            _Permissions[role.Id] = list;
            return list;
        }
    }
}
