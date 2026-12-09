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
    /// User role assignments, legacy user role maps, and credential scope assignments. Every record a grant names
    /// (user, credential, role) must exist in the caller's tenant, or be a built-in role; a role may also be named
    /// (the fallback for built-ins). Resource-scoped grants require a resource ID. Thread-safe.
    /// </summary>
    public class AssignmentService
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public AssignmentService(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <summary>
        /// Assign a role to a user at a scope.
        /// </summary>
        /// <param name="tenantId">Tenant, from the request context.</param>
        /// <param name="assignment">Assignment (its tenant is replaced).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The assignment.</returns>
        /// <exception cref="IdentityRuleException">The user or role does not exist for the tenant, or the scope is
        /// invalid.</exception>
        public async Task<UserRoleAssignment> AssignAsync(string tenantId, UserRoleAssignment assignment, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            IdentityRules.Found(await _Database.Users.ReadAsync(tenantId, assignment.UserId, token).ConfigureAwait(false), "User");
            await RequireRoleAsync(tenantId, assignment.RoleId, assignment.RoleName, token).ConfigureAwait(false);
            assignment.ResourceId = RequireScope(assignment.ResourceScope, assignment.ResourceId);
            assignment.TenantId = tenantId;
            return await _Database.UserRoleAssignments.CreateAsync(assignment, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Enumerate one user's assignments.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">User.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<UserRoleAssignment>> EnumerateByUserAsync(string tenantId, string userId, EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.UserRoleAssignments.EnumerateByUserAsync(tenantId, userId, query, token);
        }

        /// <summary>
        /// Delete a user role assignment.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant or is protected.</exception>
        public async Task UnassignAsync(string tenantId, string id, CancellationToken token = default)
        {
            UserRoleAssignment existing = IdentityRules.Found(await _Database.UserRoleAssignments.ReadAsync(tenantId, id, token).ConfigureAwait(false), "Assignment");
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected assignment cannot be deleted.");
            await _Database.UserRoleAssignments.DeleteAsync(tenantId, id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Add a legacy tenant-wide user role map.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">User.</param>
        /// <param name="roleId">Tenant or built-in role.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The map.</returns>
        /// <exception cref="IdentityRuleException">The user or role does not exist for the tenant.</exception>
        public async Task<UserRoleMap> MapAsync(string tenantId, string userId, string roleId, CancellationToken token = default)
        {
            IdentityRules.Found(await _Database.Users.ReadAsync(tenantId, userId, token).ConfigureAwait(false), "User");
            await RequireRoleAsync(tenantId, roleId, null, token).ConfigureAwait(false);
            UserRoleMap map = new UserRoleMap();
            map.TenantId = tenantId;
            map.UserId = userId;
            map.RoleId = roleId;
            return await _Database.UserRoleMaps.CreateAsync(map, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Grant a credential a scope: a role, or direct resource types and operations.
        /// </summary>
        /// <param name="tenantId">Tenant, from the request context.</param>
        /// <param name="grant">Grant (its tenant is replaced).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The grant.</returns>
        /// <exception cref="IdentityRuleException">The credential or role does not exist for the tenant, the grant names
        /// neither a role nor both direct lists, or the scope is invalid.</exception>
        public async Task<CredentialScopeAssignment> GrantAsync(string tenantId, CredentialScopeAssignment grant, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(grant);
            IdentityRules.Found(await _Database.Credentials.ReadAsync(tenantId, grant.CredentialId, token).ConfigureAwait(false), "Credential");
            bool direct = grant.ResourceTypes.Count > 0 || grant.OperationTypes.Count > 0;
            if (grant.RoleId == null && String.IsNullOrWhiteSpace(grant.RoleName))
            {
                if (grant.ResourceTypes.Count == 0 || grant.OperationTypes.Count == 0) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A grant names a role, or both resource types and operations.");
            }
            else
            {
                if (direct) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A grant names a role or direct resource types and operations, not both.");
                await RequireRoleAsync(tenantId, grant.RoleId, grant.RoleName, token).ConfigureAwait(false);
            }

            grant.ResourceId = RequireScope(grant.ResourceScope, grant.ResourceId);
            grant.ResourceTypes = new List<ResourceTypeEnum>(new HashSet<ResourceTypeEnum>(grant.ResourceTypes));
            grant.OperationTypes = new List<OperationTypeEnum>(new HashSet<OperationTypeEnum>(grant.OperationTypes));
            grant.TenantId = tenantId;
            return await _Database.CredentialScopeAssignments.CreateAsync(grant, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Enumerate one credential's grants.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="credentialId">Credential.</param>
        /// <param name="query">Query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One page.</returns>
        public Task<EnumerationResult<CredentialScopeAssignment>> EnumerateByCredentialAsync(string tenantId, string credentialId, EnumerationQuery query, CancellationToken token = default)
        {
            return _Database.CredentialScopeAssignments.EnumerateByCredentialAsync(tenantId, credentialId, query, token);
        }

        /// <summary>
        /// Delete a credential grant.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="id">ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="IdentityRuleException">It does not exist in the tenant or is protected.</exception>
        public async Task RevokeGrantAsync(string tenantId, string id, CancellationToken token = default)
        {
            CredentialScopeAssignment existing = IdentityRules.Found(await _Database.CredentialScopeAssignments.ReadAsync(tenantId, id, token).ConfigureAwait(false), "Grant");
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected grant cannot be deleted.");
            await _Database.CredentialScopeAssignments.DeleteAsync(tenantId, id, token).ConfigureAwait(false);
        }

        private async Task RequireRoleAsync(string tenantId, string? roleId, string? roleName, CancellationToken token)
        {
            if (roleId != null)
            {
                UserRole? role = await _Database.Roles.ReadAsync(tenantId, roleId, token).ConfigureAwait(false);
                if (role == null) role = await _Database.Roles.ReadBuiltInAsync(roleId, token).ConfigureAwait(false);
                IdentityRules.Found(role, "Role");
                return;
            }

            if (String.IsNullOrWhiteSpace(roleName)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A role ID or role name is required.");
            UserRole? named = await _Database.Roles.ReadByNameAsync(tenantId, roleName, token).ConfigureAwait(false);
            if (named == null) named = await _Database.Roles.ReadBuiltInByNameAsync(roleName, token).ConfigureAwait(false);
            IdentityRules.Found(named, "Role");
        }

        private static string? RequireScope(ResourceScopeEnum scope, string? resourceId)
        {
            if (scope == ResourceScopeEnum.Resource)
            {
                if (String.IsNullOrWhiteSpace(resourceId)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A resource-scoped grant needs a resource ID.");
                return resourceId.Trim();
            }

            return null;
        }
    }
}
