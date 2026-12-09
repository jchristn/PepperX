namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// A tenant's RBAC records (W15.2): roles (with the built-in list and clone), permissions, role-permission maps,
    /// user role assignments, legacy user role maps, and credential scope assignments. All admin-class (W5.7). Built-in
    /// roles and permissions are readable through the tenant routes but never changed (409 <c>BuiltIn</c>; clone them).
    /// Every write publishes the authorization version (W5.8) and is audited. Thread-safe.
    /// </summary>
    public sealed class RbacRoutes
    {
        private const string _RoleTag = "Roles";
        private const string _PermissionTag = "Permissions";
        private const string _AssignmentTag = "Assignments";
        private readonly ManagementApi _Api;
        private readonly RoleService _Roles;
        private readonly AssignmentService _Assignments;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="api">Shared route services.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public RbacRoutes(ManagementApi api)
        {
            _Api = api ?? throw new ArgumentNullException(nameof(api));
            _Roles = new RoleService(api.Database);
            _Assignments = new AssignmentService(api.Database);
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Server.</param>
        public void Register(Webserver server)
        {
            const string t = "/v1.0/tenants/{tenantGuid}";
            DatabaseDriverBase db = _Api.Database;

            _Api.Get(server, t + "/roles/builtin", r => _Api.HandleAsync(r, c => BuiltInRolesAsync(r)), o => ManagementOpenApi.ReadArray(ManagementOpenApi.Tenant(o), _RoleTag, "The built-in roles (read-only; clone one to customize it), as an array.", nameof(UserRole)));
            _Api.Post(server, t + "/roles/{roleGuid}/clone", r => _Api.HandleAsync(r, c => CloneAsync(c, r)), o => ManagementOpenApi.Write(ManagementOpenApi.Path(ManagementOpenApi.Tenant(o), "roleGuid"), _RoleTag, "Copy a built-in or tenant role, with its permissions, into a new tenant role.", nameof(RoleRequest), nameof(UserRole), 201));

            _Api.Collection(server, t + "/roles", "roleGuid", _RoleTag, nameof(UserRole), nameof(RoleRequest),
                async (c, r, q) => await _Roles.EnumerateRolesAsync(ManagementApi.Tenant(r), q, r.CancellationToken).ConfigureAwait(false),
                CreateRoleAsync,
                async (c, r, id) => await ReadRoleAsync(ManagementApi.Tenant(r), id, r).ConfigureAwait(false),
                UpdateRoleAsync,
                DeleteRoleAsync);

            _Api.Collection(server, t + "/permissions", "permissionGuid", _PermissionTag, nameof(Permission), nameof(PermissionRequest),
                async (c, r, q) => await _Roles.EnumeratePermissionsAsync(ManagementApi.Tenant(r), q, r.CancellationToken).ConfigureAwait(false),
                CreatePermissionAsync,
                async (c, r, id) => await ReadPermissionAsync(ManagementApi.Tenant(r), id, r).ConfigureAwait(false),
                UpdatePermissionAsync,
                DeletePermissionAsync);

            _Api.Collection(server, t + "/rolepermissionmaps", "mapGuid", _RoleTag, nameof(RolePermissionMap), nameof(RolePermissionMapRequest),
                async (c, r, q) => await ListRolePermissionMapsAsync(r, q).ConfigureAwait(false),
                CreateRolePermissionMapAsync,
                async (c, r, id) => IdentityRules.Found(await db.RolePermissionMaps.ReadAsync(ManagementApi.Tenant(r), id, r.CancellationToken).ConfigureAwait(false), "Role permission map"),
                UpdateRolePermissionMapAsync,
                DeleteRolePermissionMapAsync,
                listFilters: new Dictionary<string, string> { { "roleId", "Only maps of this role" }, { "permissionId", "Only maps of this permission (ignored when roleId is set)" } });

            _Api.Collection(server, t + "/userroleassignments", "assignmentGuid", _AssignmentTag, nameof(UserRoleAssignment), nameof(UserRoleAssignmentRequest),
                async (c, r, q) => await ListUserRoleAssignmentsAsync(r, q).ConfigureAwait(false),
                CreateUserRoleAssignmentAsync,
                async (c, r, id) => IdentityRules.Found(await db.UserRoleAssignments.ReadAsync(ManagementApi.Tenant(r), id, r.CancellationToken).ConfigureAwait(false), "Assignment"),
                UpdateUserRoleAssignmentAsync,
                DeleteUserRoleAssignmentAsync,
                listFilters: new Dictionary<string, string> { { "userId", "Only assignments of this user" } });

            _Api.Collection(server, t + "/userrolemaps", "mapGuid", _AssignmentTag, nameof(UserRoleMap), nameof(UserRoleMapRequest),
                async (c, r, q) => await ListUserRoleMapsAsync(r, q).ConfigureAwait(false),
                CreateUserRoleMapAsync,
                async (c, r, id) => IdentityRules.Found(await db.UserRoleMaps.ReadAsync(ManagementApi.Tenant(r), id, r.CancellationToken).ConfigureAwait(false), "User role map"),
                UpdateUserRoleMapAsync,
                DeleteUserRoleMapAsync,
                listFilters: new Dictionary<string, string> { { "userId", "Only maps of this user" } });

            _Api.Collection(server, t + "/credentialscopeassignments", "assignmentGuid", _AssignmentTag, nameof(CredentialScopeAssignment), nameof(CredentialScopeAssignmentRequest),
                async (c, r, q) => await ListCredentialScopesAsync(r, q).ConfigureAwait(false),
                CreateCredentialScopeAsync,
                async (c, r, id) => IdentityRules.Found(await db.CredentialScopeAssignments.ReadAsync(ManagementApi.Tenant(r), id, r.CancellationToken).ConfigureAwait(false), "Grant"),
                UpdateCredentialScopeAsync,
                DeleteCredentialScopeAsync,
                listFilters: new Dictionary<string, string> { { "credentialId", "Only grants of this credential" } });
        }

        private async Task<object> BuiltInRolesAsync(ApiRequest request)
        {
            List<UserRole> roles = new List<UserRole>();
            EnumerationQuery query = new EnumerationQuery();
            query.MaxResults = 1000;
            while (true)
            {
                EnumerationResult<UserRole> page = await _Roles.EnumerateBuiltInRolesAsync(query, request.CancellationToken).ConfigureAwait(false);
                roles.AddRange(page.Objects);
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) break;
                query.ContinuationToken = page.ContinuationToken;
            }

            return roles;
        }

        private async Task<UserRole> ReadRoleAsync(string tenantId, string id, ApiRequest request)
        {
            UserRole? role = await _Api.Database.Roles.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            if (role == null) role = await _Api.Database.Roles.ReadBuiltInAsync(id, request.CancellationToken).ConfigureAwait(false);
            return IdentityRules.Found(role, "Role");
        }

        private async Task<Permission> ReadPermissionAsync(string tenantId, string id, ApiRequest request)
        {
            Permission? permission = await _Api.Database.Permissions.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            if (permission == null) permission = await _Api.Database.Permissions.ReadBuiltInAsync(id, request.CancellationToken).ConfigureAwait(false);
            return IdentityRules.Found(permission, "Permission");
        }

        private async Task<object> CreateRoleAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            RoleRequest body = ManagementApi.ReadBody<RoleRequest>(request);
            UserRole created = await _Roles.CreateRoleAsync(tenantId, body.Name ?? String.Empty, body.Description, request.CancellationToken).ConfigureAwait(false);
            if (body.Active == false)
            {
                created.Active = false;
                created = await _Roles.UpdateRoleAsync(tenantId, created, request.CancellationToken).ConfigureAwait(false);
            }

            await WroteAsync(context, tenantId, AuditEventTypeEnum.RoleCreated, ResourceTypeEnum.Role, created.Id, "role " + created.Name + " created", 201, request).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdateRoleAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            RoleRequest body = ManagementApi.ReadBody<RoleRequest>(request);
            UserRole existing = await ReadRoleAsync(tenantId, id, request).ConfigureAwait(false);
            if (existing.IsBuiltIn || existing.TenantId == null) throw new IdentityRuleException(IdentityRuleEnum.BuiltIn, "A built-in role cannot be changed; clone it.");
            if (body.Name != null) existing.Name = body.Name;
            if (body.Description != null) existing.Description = body.Description.Length == 0 ? null : body.Description;
            if (body.Active != null) existing.Active = body.Active.Value;
            UserRole updated = await _Roles.UpdateRoleAsync(tenantId, existing, request.CancellationToken).ConfigureAwait(false);
            await WroteAsync(context, tenantId, AuditEventTypeEnum.RoleUpdated, ResourceTypeEnum.Role, id, "role " + updated.Name + " updated", 200, request).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> DeleteRoleAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            await _Roles.DeleteRoleAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await WroteAsync(context, tenantId, AuditEventTypeEnum.RoleDeleted, ResourceTypeEnum.Role, id, "role deleted", 204, request).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> CloneAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            string source = ManagementApi.Parameter(request, "roleGuid");
            RoleRequest body = ManagementApi.ReadBody<RoleRequest>(request);
            UserRole created = await _Roles.CloneRoleAsync(tenantId, source, body.Name ?? String.Empty, body.Description, request.CancellationToken).ConfigureAwait(false);
            await WroteAsync(context, tenantId, AuditEventTypeEnum.RoleCreated, ResourceTypeEnum.Role, created.Id, "role " + created.Name + " cloned from " + source, 201, request).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> CreatePermissionAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            PermissionRequest body = ManagementApi.ReadBody<PermissionRequest>(request);
            Permission created = await _Roles.CreatePermissionAsync(tenantId, body.Name ?? String.Empty, body.PermissionType ?? PermissionTypeEnum.Permit, body.ResourceTypes ?? new List<ResourceTypeEnum>(), body.OperationTypes ?? new List<OperationTypeEnum>(), request.CancellationToken).ConfigureAwait(false);
            if (body.Active == false)
            {
                created.Active = false;
                created = await _Roles.UpdatePermissionAsync(tenantId, created, request.CancellationToken).ConfigureAwait(false);
            }

            await WroteAsync(context, tenantId, AuditEventTypeEnum.PermissionCreated, ResourceTypeEnum.Permission, created.Id, "permission " + created.Name + " created", 201, request).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdatePermissionAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            PermissionRequest body = ManagementApi.ReadBody<PermissionRequest>(request);
            Permission existing = await ReadPermissionAsync(tenantId, id, request).ConfigureAwait(false);
            if (existing.TenantId == null) throw new IdentityRuleException(IdentityRuleEnum.BuiltIn, "A built-in permission cannot be changed.");
            if (body.Name != null) existing.Name = body.Name;
            if (body.PermissionType != null) existing.PermissionType = body.PermissionType.Value;
            if (body.ResourceTypes != null) existing.ResourceTypes = body.ResourceTypes;
            if (body.OperationTypes != null) existing.OperationTypes = body.OperationTypes;
            if (body.Active != null) existing.Active = body.Active.Value;
            Permission updated = await _Roles.UpdatePermissionAsync(tenantId, existing, request.CancellationToken).ConfigureAwait(false);
            await WroteAsync(context, tenantId, AuditEventTypeEnum.PermissionUpdated, ResourceTypeEnum.Permission, id, "permission " + updated.Name + " updated", 200, request).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> DeletePermissionAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            await _Roles.DeletePermissionAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await WroteAsync(context, tenantId, AuditEventTypeEnum.PermissionDeleted, ResourceTypeEnum.Permission, id, "permission deleted", 204, request).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> ListRolePermissionMapsAsync(ApiRequest request, EnumerationQuery query)
        {
            string tenantId = ManagementApi.Tenant(request);
            string? roleId = QueryParameters.Text(request, "roleId");
            string? permissionId = QueryParameters.Text(request, "permissionId");
            if (!String.IsNullOrEmpty(roleId)) return await _Api.Database.RolePermissionMaps.EnumerateByRoleAsync(tenantId, roleId, query, request.CancellationToken).ConfigureAwait(false);
            if (!String.IsNullOrEmpty(permissionId)) return await _Api.Database.RolePermissionMaps.EnumerateByPermissionAsync(tenantId, permissionId, query, request.CancellationToken).ConfigureAwait(false);
            return await _Api.Database.RolePermissionMaps.EnumerateAsync(tenantId, query, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> CreateRolePermissionMapAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            RolePermissionMapRequest body = ManagementApi.ReadBody<RolePermissionMapRequest>(request);
            if (String.IsNullOrEmpty(body.RoleId) || String.IsNullOrEmpty(body.PermissionId)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "roleId and permissionId are required.");
            RolePermissionMap created = await _Roles.MapAsync(tenantId, body.RoleId, body.PermissionId, request.CancellationToken).ConfigureAwait(false);
            if (body.Active == false)
            {
                created.Active = false;
                created = IdentityRules.Found(await _Api.Database.RolePermissionMaps.UpdateAsync(created, request.CancellationToken).ConfigureAwait(false), "Role permission map");
            }

            await WroteAsync(context, tenantId, AuditEventTypeEnum.RolePermissionMapped, ResourceTypeEnum.Role, created.Id, "permission " + created.PermissionId + " mapped to role " + created.RoleId, 201, request).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdateRolePermissionMapAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            RolePermissionMapRequest body = ManagementApi.ReadBody<RolePermissionMapRequest>(request);
            RolePermissionMap existing = IdentityRules.Found(await _Api.Database.RolePermissionMaps.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false), "Role permission map");
            RequirePairUnchanged(body.RoleId, existing.RoleId, body.PermissionId, existing.PermissionId);
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected map cannot be changed.");
            if (body.Active != null) existing.Active = body.Active.Value;
            RolePermissionMap updated = IdentityRules.Found(await _Api.Database.RolePermissionMaps.UpdateAsync(existing, request.CancellationToken).ConfigureAwait(false), "Role permission map");
            await WroteAsync(context, tenantId, updated.Active ? AuditEventTypeEnum.RolePermissionMapped : AuditEventTypeEnum.RolePermissionUnmapped, ResourceTypeEnum.Role, id, "role permission map " + (updated.Active ? "activated" : "deactivated"), 200, request).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> DeleteRolePermissionMapAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            await _Roles.UnmapAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await WroteAsync(context, tenantId, AuditEventTypeEnum.RolePermissionUnmapped, ResourceTypeEnum.Role, id, "role permission map deleted", 204, request).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> ListUserRoleAssignmentsAsync(ApiRequest request, EnumerationQuery query)
        {
            string tenantId = ManagementApi.Tenant(request);
            string? userId = QueryParameters.Text(request, "userId");
            if (!String.IsNullOrEmpty(userId)) return await _Api.Database.UserRoleAssignments.EnumerateByUserAsync(tenantId, userId, query, request.CancellationToken).ConfigureAwait(false);
            return await _Api.Database.UserRoleAssignments.EnumerateAsync(tenantId, query, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> CreateUserRoleAssignmentAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            UserRoleAssignmentRequest body = ManagementApi.ReadBody<UserRoleAssignmentRequest>(request);
            UserRoleAssignment assignment = new UserRoleAssignment();
            assignment.UserId = body.UserId ?? String.Empty;
            assignment.RoleId = String.IsNullOrEmpty(body.RoleId) ? null : body.RoleId;
            assignment.RoleName = String.IsNullOrEmpty(body.RoleName) ? null : body.RoleName;
            assignment.ResourceScope = body.ResourceScope ?? ResourceScopeEnum.Tenant;
            assignment.ResourceId = body.ResourceId;
            assignment.InheritsToChildren = body.InheritsToChildren ?? true;
            assignment.Active = body.Active ?? true;
            UserRoleAssignment created = await _Assignments.AssignAsync(tenantId, assignment, request.CancellationToken).ConfigureAwait(false);
            await WroteAsync(context, tenantId, AuditEventTypeEnum.RoleAssigned, ResourceTypeEnum.Assignment, created.Id, "role " + (created.RoleName ?? created.RoleId) + " assigned to user " + created.UserId, 201, request).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdateUserRoleAssignmentAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            UserRoleAssignmentRequest body = ManagementApi.ReadBody<UserRoleAssignmentRequest>(request);
            UserRoleAssignment existing = IdentityRules.Found(await _Api.Database.UserRoleAssignments.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false), "Assignment");
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected assignment cannot be changed.");
            if (body.UserId != null && !String.Equals(body.UserId, existing.UserId, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "An assignment's user cannot change; create a new assignment.");
            if ((body.RoleId != null && !String.Equals(body.RoleId, existing.RoleId, StringComparison.Ordinal)) || (body.RoleName != null && !String.Equals(body.RoleName, existing.RoleName, StringComparison.Ordinal)))
            {
                throw new IdentityRuleException(IdentityRuleEnum.Invalid, "An assignment's role cannot change; create a new assignment.");
            }

            if (body.ResourceScope != null) existing.ResourceScope = body.ResourceScope.Value;
            if (body.ResourceId != null) existing.ResourceId = body.ResourceId.Length == 0 ? null : body.ResourceId;
            existing.ResourceId = Scope(existing.ResourceScope, existing.ResourceId);
            if (body.InheritsToChildren != null) existing.InheritsToChildren = body.InheritsToChildren.Value;
            if (body.Active != null) existing.Active = body.Active.Value;
            UserRoleAssignment updated = IdentityRules.Found(await _Api.Database.UserRoleAssignments.UpdateAsync(existing, request.CancellationToken).ConfigureAwait(false), "Assignment");
            await WroteAsync(context, tenantId, AuditEventTypeEnum.RoleAssigned, ResourceTypeEnum.Assignment, id, "assignment updated", 200, request).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> DeleteUserRoleAssignmentAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            await _Assignments.UnassignAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await WroteAsync(context, tenantId, AuditEventTypeEnum.RoleUnassigned, ResourceTypeEnum.Assignment, id, "assignment deleted", 204, request).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> ListUserRoleMapsAsync(ApiRequest request, EnumerationQuery query)
        {
            string tenantId = ManagementApi.Tenant(request);
            string? userId = QueryParameters.Text(request, "userId");
            if (!String.IsNullOrEmpty(userId)) return await _Api.Database.UserRoleMaps.EnumerateByUserAsync(tenantId, userId, query, request.CancellationToken).ConfigureAwait(false);
            return await _Api.Database.UserRoleMaps.EnumerateAsync(tenantId, query, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> CreateUserRoleMapAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            UserRoleMapRequest body = ManagementApi.ReadBody<UserRoleMapRequest>(request);
            if (String.IsNullOrEmpty(body.UserId) || String.IsNullOrEmpty(body.RoleId)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "userId and roleId are required.");
            UserRoleMap created = await _Assignments.MapAsync(tenantId, body.UserId, body.RoleId, request.CancellationToken).ConfigureAwait(false);
            if (body.Active == false)
            {
                created.Active = false;
                created = IdentityRules.Found(await _Api.Database.UserRoleMaps.UpdateAsync(created, request.CancellationToken).ConfigureAwait(false), "User role map");
            }

            await WroteAsync(context, tenantId, AuditEventTypeEnum.RoleAssigned, ResourceTypeEnum.Assignment, created.Id, "role " + created.RoleId + " mapped to user " + created.UserId, 201, request).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdateUserRoleMapAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            UserRoleMapRequest body = ManagementApi.ReadBody<UserRoleMapRequest>(request);
            UserRoleMap existing = IdentityRules.Found(await _Api.Database.UserRoleMaps.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false), "User role map");
            RequirePairUnchanged(body.UserId, existing.UserId, body.RoleId, existing.RoleId);
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected map cannot be changed.");
            if (body.Active != null) existing.Active = body.Active.Value;
            UserRoleMap updated = IdentityRules.Found(await _Api.Database.UserRoleMaps.UpdateAsync(existing, request.CancellationToken).ConfigureAwait(false), "User role map");
            await WroteAsync(context, tenantId, updated.Active ? AuditEventTypeEnum.RoleAssigned : AuditEventTypeEnum.RoleUnassigned, ResourceTypeEnum.Assignment, id, "user role map " + (updated.Active ? "activated" : "deactivated"), 200, request).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> DeleteUserRoleMapAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            UserRoleMap existing = IdentityRules.Found(await _Api.Database.UserRoleMaps.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false), "User role map");
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected map cannot be deleted.");
            await _Api.Database.UserRoleMaps.DeleteAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await WroteAsync(context, tenantId, AuditEventTypeEnum.RoleUnassigned, ResourceTypeEnum.Assignment, id, "user role map deleted", 204, request).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task<object> ListCredentialScopesAsync(ApiRequest request, EnumerationQuery query)
        {
            string tenantId = ManagementApi.Tenant(request);
            string? credentialId = QueryParameters.Text(request, "credentialId");
            if (!String.IsNullOrEmpty(credentialId)) return await _Api.Database.CredentialScopeAssignments.EnumerateByCredentialAsync(tenantId, credentialId, query, request.CancellationToken).ConfigureAwait(false);
            return await _Api.Database.CredentialScopeAssignments.EnumerateAsync(tenantId, query, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> CreateCredentialScopeAsync(RequestContext context, ApiRequest request)
        {
            string tenantId = ManagementApi.Tenant(request);
            CredentialScopeAssignmentRequest body = ManagementApi.ReadBody<CredentialScopeAssignmentRequest>(request);
            CredentialScopeAssignment grant = new CredentialScopeAssignment();
            grant.CredentialId = body.CredentialId ?? String.Empty;
            grant.RoleId = String.IsNullOrEmpty(body.RoleId) ? null : body.RoleId;
            grant.RoleName = String.IsNullOrEmpty(body.RoleName) ? null : body.RoleName;
            grant.ResourceScope = body.ResourceScope ?? ResourceScopeEnum.Tenant;
            grant.ResourceId = body.ResourceId;
            if (body.ResourceTypes != null) grant.ResourceTypes = body.ResourceTypes;
            if (body.OperationTypes != null) grant.OperationTypes = body.OperationTypes;
            grant.Active = body.Active ?? true;
            CredentialScopeAssignment created = await _Assignments.GrantAsync(tenantId, grant, request.CancellationToken).ConfigureAwait(false);
            await WroteAsync(context, tenantId, AuditEventTypeEnum.CredentialScopeGranted, ResourceTypeEnum.Assignment, created.Id, "scope granted to credential " + created.CredentialId, 201, request).ConfigureAwait(false);
            return ManagementApi.Created(request, created);
        }

        private async Task<object> UpdateCredentialScopeAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            CredentialScopeAssignmentRequest body = ManagementApi.ReadBody<CredentialScopeAssignmentRequest>(request);
            CredentialScopeAssignment existing = IdentityRules.Found(await _Api.Database.CredentialScopeAssignments.ReadAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false), "Grant");
            if (existing.IsProtected) throw new IdentityRuleException(IdentityRuleEnum.Protected, "A protected grant cannot be changed.");
            if (body.CredentialId != null && !String.Equals(body.CredentialId, existing.CredentialId, StringComparison.Ordinal)) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A grant's credential cannot change; create a new grant.");
            if (body.RoleId != null || body.RoleName != null || body.ResourceTypes != null || body.OperationTypes != null) throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A grant's role and direct permissions cannot change; create a new grant.");
            if (body.ResourceScope != null) existing.ResourceScope = body.ResourceScope.Value;
            if (body.ResourceId != null) existing.ResourceId = body.ResourceId.Length == 0 ? null : body.ResourceId;
            existing.ResourceId = Scope(existing.ResourceScope, existing.ResourceId);
            if (body.Active != null) existing.Active = body.Active.Value;
            CredentialScopeAssignment updated = IdentityRules.Found(await _Api.Database.CredentialScopeAssignments.UpdateAsync(existing, request.CancellationToken).ConfigureAwait(false), "Grant");
            await WroteAsync(context, tenantId, updated.Active ? AuditEventTypeEnum.CredentialScopeGranted : AuditEventTypeEnum.CredentialScopeRevoked, ResourceTypeEnum.Assignment, id, "grant updated", 200, request).ConfigureAwait(false);
            return updated;
        }

        private async Task<object> DeleteCredentialScopeAsync(RequestContext context, ApiRequest request, string id)
        {
            string tenantId = ManagementApi.Tenant(request);
            await _Assignments.RevokeGrantAsync(tenantId, id, request.CancellationToken).ConfigureAwait(false);
            await WroteAsync(context, tenantId, AuditEventTypeEnum.CredentialScopeRevoked, ResourceTypeEnum.Assignment, id, "grant deleted", 204, request).ConfigureAwait(false);
            return ManagementApi.NoContent(request);
        }

        private async Task WroteAsync(RequestContext context, string tenantId, AuditEventTypeEnum eventType, ResourceTypeEnum resourceType, string resourceId, string description, int status, ApiRequest request)
        {
            await _Api.NotifyAsync(tenantId, request.CancellationToken).ConfigureAwait(false);
            await _Api.AuditAsync(eventType, context, tenantId, resourceType, resourceId, description, status, request.CancellationToken).ConfigureAwait(false);
        }

        private static void RequirePairUnchanged(string? first, string existingFirst, string? second, string existingSecond)
        {
            if ((first != null && !String.Equals(first, existingFirst, StringComparison.Ordinal)) || (second != null && !String.Equals(second, existingSecond, StringComparison.Ordinal)))
            {
                throw new IdentityRuleException(IdentityRuleEnum.Invalid, "A map's pair cannot change; create a new map.");
            }
        }

        private static string? Scope(ResourceScopeEnum scope, string? resourceId)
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
