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
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Computes a principal's effective permissions in a tenant (W5.4; <c>AUTHENTICATION.md</c>, Effective Permissions
    /// Resolution steps 1 to 7): loads the user's active role assignments and legacy maps (or the credential's active
    /// grants), resolves each role by ID, then by name, then by the built-in definition, expands roles into grants at
    /// the assignment's scope, merges a credential's direct grants, and attaches the owning user's set as the owner
    /// ceiling. Every lookup is constrained by tenant. With an <see cref="AuthzVersionMonitor"/> and an
    /// <see cref="AuthorizationCache"/>, sets are cached per principal and tenant until the tenant's or the global
    /// authorization version moves (W5.8). Thread-safe.
    /// </summary>
    public class EffectivePermissionResolver
    {
        /// <summary>
        /// The permission ID of the unassigned-credential fallback grant.
        /// </summary>
        public const string FallbackPermissionId = "fallback";

        /// <summary>
        /// Options. Never null.
        /// </summary>
        public AuthorizationOptions Options { get; }

        /// <summary>
        /// The version monitor, or null when caching is off.
        /// </summary>
        public AuthzVersionMonitor? Monitor { get; }

        /// <summary>
        /// The cache, or null when caching is off.
        /// </summary>
        public AuthorizationCache? Cache { get; }

        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="options">Options, or null for defaults.</param>
        /// <param name="monitor">Version monitor, or null to disable caching.</param>
        /// <param name="cache">Cache, or null to disable caching. Used only with a monitor.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public EffectivePermissionResolver(DatabaseDriverBase database, AuthorizationOptions? options = null, AuthzVersionMonitor? monitor = null, AuthorizationCache? cache = null)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
            Options = options ?? new AuthorizationOptions();
            Monitor = monitor;
            Cache = monitor != null ? cache : null;
        }

        /// <summary>
        /// The effective permissions of a user or credential in a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="principalType">User or credential.</param>
        /// <param name="principalId">User or credential ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The set; inactive when the principal or tenant is missing or disabled. Never null.</returns>
        /// <exception cref="ArgumentException">An ID is null or empty, or the principal is an administrator (who
        /// bypasses RBAC and has no tenant set).</exception>
        public async Task<EffectivePermissionSet> ResolveAsync(string tenantId, PrincipalTypeEnum principalType, string principalId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(principalId);
            if (principalType == PrincipalTypeEnum.Administrator) throw new ArgumentException("Administrators bypass RBAC and have no effective permission set.", nameof(principalType));

            long tenantVersion = 0;
            long globalVersion = 0;
            string key = AuthorizationCache.Key(tenantId, principalType, principalId);
            if (Monitor != null)
            {
                tenantVersion = await Monitor.GetAsync(tenantId, token).ConfigureAwait(false);
                globalVersion = await Monitor.GetAsync(AuthzScopes.Global, token).ConfigureAwait(false);
                if (Cache != null && Cache.TryGet(key, tenantVersion, globalVersion, out EffectivePermissionSet? cached) && cached != null) return cached;
            }

            EffectivePermissionSet set = principalType == PrincipalTypeEnum.User
                ? await BuildUserAsync(tenantId, principalId, tenantVersion, globalVersion, token).ConfigureAwait(false)
                : await BuildCredentialAsync(tenantId, principalId, tenantVersion, globalVersion, token).ConfigureAwait(false);
            if (Cache != null) Cache.Set(key, set);
            return set;
        }

        private async Task<EffectivePermissionSet> BuildUserAsync(string tenantId, string userId, long tv, long gv, CancellationToken token)
        {
            string? inactive = await TenantProblemAsync(tenantId, token).ConfigureAwait(false);
            User? user = inactive == null ? await _Database.Users.ReadAsync(tenantId, userId, token).ConfigureAwait(false) : null;
            if (inactive == null && user == null) inactive = "the user does not exist in this tenant";
            if (inactive == null && !user!.Active) inactive = "the user is disabled";
            if (inactive != null) return Inactive(tenantId, PrincipalTypeEnum.User, userId, inactive, tv, gv);

            RoleResolution roles = new RoleResolution(_Database, tenantId);
            List<EffectiveGrant> grants = new List<EffectiveGrant>();
            List<UserRoleAssignment> assignments = await AllAsync<UserRoleAssignment>((q, t) => _Database.UserRoleAssignments.EnumerateByUserAsync(tenantId, userId, q, t), token).ConfigureAwait(false);
            List<UserRoleMap> maps = await AllAsync<UserRoleMap>((q, t) => _Database.UserRoleMaps.EnumerateByUserAsync(tenantId, userId, q, t), token).ConfigureAwait(false);

            foreach (UserRoleAssignment a in assignments)
            {
                if (!a.Active) continue;
                await AddRoleGrantsAsync(roles, a.RoleId, a.RoleName, a.ResourceScope, a.ResourceId, a.InheritsToChildren, GrantSourceEnum.UserRoleAssignment, a.Id, grants, token).ConfigureAwait(false);
            }

            foreach (UserRoleMap m in maps)
            {
                if (!m.Active) continue;
                await AddRoleGrantsAsync(roles, m.RoleId, null, ResourceScopeEnum.Tenant, null, true, GrantSourceEnum.UserRoleMap, m.Id, grants, token).ConfigureAwait(false);
            }

            List<EffectiveGrant> fallback = new List<EffectiveGrant>();
            if (Options.UnassignedFallback && assignments.Count == 0 && maps.Count == 0)
            {
                await AddRoleGrantsAsync(roles, null, Options.FallbackRoleName, ResourceScopeEnum.Tenant, null, true, GrantSourceEnum.Fallback, null, fallback, token).ConfigureAwait(false);
            }

            bool fullAccess = user!.IsAdmin || user.IsTenantAdmin;
            return new EffectivePermissionSet(tenantId, PrincipalTypeEnum.User, userId, true, null, fullAccess, grants, fallback, null, null, tv, gv);
        }

        private async Task<EffectivePermissionSet> BuildCredentialAsync(string tenantId, string credentialId, long tv, long gv, CancellationToken token)
        {
            string? inactive = await TenantProblemAsync(tenantId, token).ConfigureAwait(false);
            Credential? credential = inactive == null ? await _Database.Credentials.ReadAsync(tenantId, credentialId, token).ConfigureAwait(false) : null;
            if (inactive == null && credential == null) inactive = "the credential does not exist in this tenant";
            if (inactive == null && !credential!.Active) inactive = "the credential is disabled";
            if (inactive == null && credential!.ExpiresUtc != null && credential.ExpiresUtc.Value <= DateTime.UtcNow) inactive = "the credential has expired";
            string? ownerId = credential != null && !String.IsNullOrEmpty(credential.UserId) ? credential.UserId : null;
            if (inactive == null && Options.OwnerCeiling && ownerId == null) inactive = "owner ceiling: the credential has no owner";
            if (inactive != null) return Inactive(tenantId, PrincipalTypeEnum.Credential, credentialId, inactive, tv, gv);

            RoleResolution roles = new RoleResolution(_Database, tenantId);
            List<EffectiveGrant> grants = new List<EffectiveGrant>();
            List<CredentialScopeAssignment> scopes = await AllAsync<CredentialScopeAssignment>((q, t) => _Database.CredentialScopeAssignments.EnumerateByCredentialAsync(tenantId, credentialId, q, t), token).ConfigureAwait(false);
            foreach (CredentialScopeAssignment s in scopes)
            {
                if (!s.Active) continue;
                if (s.RoleId != null || !String.IsNullOrWhiteSpace(s.RoleName))
                {
                    await AddRoleGrantsAsync(roles, s.RoleId, s.RoleName, s.ResourceScope, s.ResourceId, true, GrantSourceEnum.CredentialRole, s.Id, grants, token).ConfigureAwait(false);
                }
                else if (s.ResourceTypes.Count > 0 && s.OperationTypes.Count > 0)
                {
                    grants.Add(new EffectiveGrant(s.Id, "Direct credential grant", PermissionTypeEnum.Permit, s.ResourceTypes, s.OperationTypes, s.ResourceScope, s.ResourceId, true, GrantSourceEnum.CredentialDirect, null, null, s.Id));
                }
            }

            List<EffectiveGrant> fallback = new List<EffectiveGrant>();
            if (Options.UnassignedFallback && scopes.Count == 0)
            {
                fallback.Add(new EffectiveGrant(FallbackPermissionId, "Unassigned credential fallback", PermissionTypeEnum.Permit, new ResourceTypeEnum[] { ResourceTypeEnum.All }, new OperationTypeEnum[] { OperationTypeEnum.All }, ResourceScopeEnum.Tenant, null, true, GrantSourceEnum.Fallback, null, null, null));
            }

            EffectivePermissionSet? owner = null;
            if (Options.OwnerCeiling) owner = await ResolveAsync(tenantId, PrincipalTypeEnum.User, ownerId!, token).ConfigureAwait(false);
            return new EffectivePermissionSet(tenantId, PrincipalTypeEnum.Credential, credentialId, true, null, false, grants, fallback, owner, ownerId, tv, gv);
        }

        private async Task<string?> TenantProblemAsync(string tenantId, CancellationToken token)
        {
            Tenant? tenant = await _Database.Tenants.ReadAsync(tenantId, token).ConfigureAwait(false);
            if (tenant == null) return "the tenant does not exist";
            if (!tenant.Active) return "the tenant is disabled";
            return null;
        }

        private static async Task AddRoleGrantsAsync(RoleResolution roles, string? roleId, string? roleName, ResourceScopeEnum scope, string? resourceId, bool inherits, GrantSourceEnum source, string? assignmentId, List<EffectiveGrant> into, CancellationToken token)
        {
            UserRole? role = await roles.ResolveAsync(roleId, roleName, token).ConfigureAwait(false);
            if (role == null) return;
            if (scope == ResourceScopeEnum.Resource && String.IsNullOrEmpty(resourceId)) return;
            foreach (Permission p in await roles.PermissionsAsync(role, token).ConfigureAwait(false))
            {
                into.Add(new EffectiveGrant(p.Id, p.Name, p.PermissionType, p.ResourceTypes, p.OperationTypes, scope, resourceId, inherits, source, role.Id, role.Name, assignmentId));
            }
        }

        private static EffectivePermissionSet Inactive(string tenantId, PrincipalTypeEnum type, string id, string reason, long tv, long gv)
        {
            return new EffectivePermissionSet(tenantId, type, id, false, reason, false, null, null, null, null, tv, gv);
        }

        private static async Task<List<T>> AllAsync<T>(Func<EnumerationQuery, CancellationToken, Task<EnumerationResult<T>>> page, CancellationToken token)
        {
            List<T> all = new List<T>();
            EnumerationQuery query = new EnumerationQuery { MaxResults = 1000 };
            while (true)
            {
                EnumerationResult<T> result = await page(query, token).ConfigureAwait(false);
                all.AddRange(result.Objects);
                if (result.EndOfResults || String.IsNullOrEmpty(result.ContinuationToken)) return all;
                query = new EnumerationQuery { MaxResults = 1000, ContinuationToken = result.ContinuationToken };
            }
        }
    }
}
