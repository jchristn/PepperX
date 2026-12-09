namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Data.Common;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using SyslogLogging;

    /// <summary>
    /// Seeds and refreshes the built-in roles, their permissions, and their maps (W5.2; <c>AUTHENTICATION.md</c>,
    /// Immutable And Protected Seeded Roles) with a null tenant, protected, and stable IDs. Runs at every start, right
    /// after the database opens. Idempotent: records that already match are not written, so a restart does not move
    /// the global authorization version. Safe when several replicas start at once: an insert that loses a race to
    /// another replica is read back instead. A built-in role found by name under another ID keeps that ID, so
    /// historical assignments keep resolving. Thread-safe.
    /// </summary>
    public class BuiltInRoleSeeder
    {
        private const string _Header = "[BuiltInRoleSeeder] ";
        private const string _PermissionPrefix = "prm_builtin_";

        private readonly DatabaseDriverBase _Database;
        private readonly LoggingModule? _Logging;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public BuiltInRoleSeeder(DatabaseDriverBase database, LoggingModule? logging = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            _Logging = logging;
        }

        /// <summary>
        /// Create missing built-in records, refresh changed ones, and remove built-in maps and permissions that the
        /// definitions no longer contain.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of records created, updated, or deleted; 0 when everything already matched.</returns>
        /// <exception cref="DbException">The database failed for a reason other than a lost insert race.</exception>
        public async Task<int> SeedAsync(CancellationToken token = default)
        {
            int changes = 0;
            HashSet<string> wantedPermissions = new HashSet<string>(StringComparer.Ordinal);
            foreach (BuiltInRoleDefinition def in BuiltInRoles.All)
            {
                token.ThrowIfCancellationRequested();
                int[] roleChanges = new int[1];
                UserRole role = await EnsureRoleAsync(def, roleChanges, token).ConfigureAwait(false);
                changes += roleChanges[0];
                HashSet<string> wantedMaps = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < def.Permissions.Count; i++)
                {
                    wantedPermissions.Add(def.PermissionId(i));
                    wantedMaps.Add(def.MapId(i));
                    changes += await EnsurePermissionAsync(def.ToPermission(i), token).ConfigureAwait(false);
                    changes += await EnsureMapAsync(def.ToMap(role.Id, i), token).ConfigureAwait(false);
                }

                foreach (RolePermissionMap map in await AllMapsAsync(role.Id, token).ConfigureAwait(false))
                {
                    if (wantedMaps.Contains(map.Id)) continue;
                    if (await _Database.RolePermissionMaps.DeleteBuiltInAsync(map.Id, token).ConfigureAwait(false)) changes++;
                }
            }

            foreach (Permission permission in await AllPermissionsAsync(token).ConfigureAwait(false))
            {
                if (!permission.Id.StartsWith(_PermissionPrefix, StringComparison.Ordinal) || wantedPermissions.Contains(permission.Id)) continue;
                if (await _Database.Permissions.DeleteBuiltInAsync(permission.Id, token).ConfigureAwait(false)) changes++;
            }

            if (changes > 0) _Logging?.Info(_Header + "built-in roles refreshed: " + changes + " record(s) written");
            else _Logging?.Debug(_Header + "built-in roles up to date");
            return changes;
        }

        private async Task<UserRole> EnsureRoleAsync(BuiltInRoleDefinition def, int[] changes, CancellationToken token)
        {
            UserRole wanted = def.ToRole();
            UserRole? existing = await FindRoleAsync(def, token).ConfigureAwait(false);
            if (existing == null)
            {
                try
                {
                    UserRole created = await _Database.Roles.CreateAsync(wanted, token).ConfigureAwait(false);
                    changes[0]++;
                    return created;
                }
                catch (DbException)
                {
                    existing = await FindRoleAsync(def, token).ConfigureAwait(false);
                    if (existing == null) throw;
                }
            }

            if (String.Equals(existing.Name, wanted.Name, StringComparison.Ordinal)
                && String.Equals(existing.Description, wanted.Description, StringComparison.Ordinal)
                && existing.IsBuiltIn && existing.IsProtected && existing.Active)
            {
                return existing;
            }

            existing.Name = wanted.Name;
            existing.Description = wanted.Description;
            existing.IsBuiltIn = true;
            existing.IsProtected = true;
            existing.Active = true;
            await _Database.Roles.UpdateAsync(existing, token).ConfigureAwait(false);
            changes[0]++;
            return existing;
        }

        private async Task<UserRole?> FindRoleAsync(BuiltInRoleDefinition def, CancellationToken token)
        {
            UserRole? role = await _Database.Roles.ReadBuiltInAsync(def.RoleId, token).ConfigureAwait(false);
            if (role == null) role = await _Database.Roles.ReadBuiltInByNameAsync(def.Name, token).ConfigureAwait(false);
            return role;
        }

        private async Task<int> EnsurePermissionAsync(Permission wanted, CancellationToken token)
        {
            Permission? existing = await _Database.Permissions.ReadBuiltInAsync(wanted.Id, token).ConfigureAwait(false);
            if (existing == null)
            {
                try
                {
                    await _Database.Permissions.CreateAsync(wanted, token).ConfigureAwait(false);
                    return 1;
                }
                catch (DbException)
                {
                    existing = await _Database.Permissions.ReadBuiltInAsync(wanted.Id, token).ConfigureAwait(false);
                    if (existing == null) throw;
                }
            }

            if (String.Equals(existing.Name, wanted.Name, StringComparison.Ordinal)
                && existing.PermissionType == wanted.PermissionType
                && SameSet(existing.ResourceTypes, wanted.ResourceTypes)
                && SameSet(existing.OperationTypes, wanted.OperationTypes)
                && existing.IsProtected && existing.Active)
            {
                return 0;
            }

            existing.Name = wanted.Name;
            existing.PermissionType = wanted.PermissionType;
            existing.ResourceTypes = wanted.ResourceTypes;
            existing.OperationTypes = wanted.OperationTypes;
            existing.IsProtected = true;
            existing.Active = true;
            await _Database.Permissions.UpdateAsync(existing, token).ConfigureAwait(false);
            return 1;
        }

        private async Task<int> EnsureMapAsync(RolePermissionMap wanted, CancellationToken token)
        {
            RolePermissionMap? existing = await _Database.RolePermissionMaps.ReadBuiltInAsync(wanted.Id, token).ConfigureAwait(false);
            if (existing == null)
            {
                try
                {
                    await _Database.RolePermissionMaps.CreateAsync(wanted, token).ConfigureAwait(false);
                    return 1;
                }
                catch (DbException)
                {
                    existing = await _Database.RolePermissionMaps.ReadBuiltInAsync(wanted.Id, token).ConfigureAwait(false);
                    if (existing == null) throw;
                }
            }

            if (String.Equals(existing.RoleId, wanted.RoleId, StringComparison.Ordinal)
                && String.Equals(existing.PermissionId, wanted.PermissionId, StringComparison.Ordinal)
                && existing.IsProtected && existing.Active)
            {
                return 0;
            }

            existing.RoleId = wanted.RoleId;
            existing.PermissionId = wanted.PermissionId;
            existing.IsProtected = true;
            existing.Active = true;
            await _Database.RolePermissionMaps.UpdateAsync(existing, token).ConfigureAwait(false);
            return 1;
        }

        private async Task<List<RolePermissionMap>> AllMapsAsync(string roleId, CancellationToken token)
        {
            List<RolePermissionMap> all = new List<RolePermissionMap>();
            EnumerationQuery query = new EnumerationQuery { MaxResults = 1000 };
            while (true)
            {
                EnumerationResult<RolePermissionMap> page = await _Database.RolePermissionMaps.EnumerateBuiltInByRoleAsync(roleId, query, token).ConfigureAwait(false);
                all.AddRange(page.Objects);
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) return all;
                query = new EnumerationQuery { MaxResults = 1000, ContinuationToken = page.ContinuationToken };
            }
        }

        private async Task<List<Permission>> AllPermissionsAsync(CancellationToken token)
        {
            List<Permission> all = new List<Permission>();
            EnumerationQuery query = new EnumerationQuery { MaxResults = 1000 };
            while (true)
            {
                EnumerationResult<Permission> page = await _Database.Permissions.EnumerateBuiltInAsync(query, token).ConfigureAwait(false);
                all.AddRange(page.Objects);
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) return all;
                query = new EnumerationQuery { MaxResults = 1000, ContinuationToken = page.ContinuationToken };
            }
        }

        private static bool SameSet<T>(IReadOnlyCollection<T> a, IReadOnlyCollection<T> b) where T : struct, Enum
        {
            HashSet<T> left = new HashSet<T>(a);
            HashSet<T> right = new HashSet<T>(b);
            return left.SetEquals(right);
        }
    }
}
