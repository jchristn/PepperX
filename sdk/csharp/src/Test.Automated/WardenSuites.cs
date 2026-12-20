namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk;
    using PepperX.Sdk.Models;
    using PepperX.Sdk.Warden;
    using Touchstone.Core;

    /// <summary>
    /// W18.3 end-to-end suites for <see cref="WardenManagementClient"/> against a PepperX.Warden and a PepperX node that
    /// <see cref="WardenHarness"/> starts on free ports: login and token refresh, CRUD on every identity and RBAC
    /// collection, paging, a credential used for signed data-plane requests through Warden's REST port, the tenant and
    /// user nuke rules, the IsAdmin and IsTenantAdmin rules, and error mapping.
    /// </summary>
    public static class WardenSuites
    {
        #region Private-Members

        private const string S = "SdkWarden";
        private static WardenHarness? _Harness = null;
        private static Exception? _StartError = null;
        private static int _Counter = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite. The harness starts before the first case and stops after the last.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Suite()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("Health", "Health, readiness, and the OpenAPI document", HealthAsync),
                Case("AdminLogin", "Administrator login, whoami, refresh through the authenticator and explicitly, details, validate, revoke, logout", AdminLoginAsync),
                Case("ApiKey", "The admin API key acts as a system administrator; a wrong key is NotAuthorized", ApiKeyAsync),
                Case("Tenants", "Tenant create, read, update, list, enumerate, delete; reads of missing tenants are null", TenantsAsync),
                Case("Users", "User create, read, partial update, list, effective permissions, session revoke, delete", UsersAsync),
                Case("Credentials", "Credential secret shown once, last 4 characters, rotation, token exchange, update, delete", CredentialsAsync),
                Case("Rbac", "Roles, built-in roles, clone, permissions, role-permission maps, assignments, user role maps, credential scopes", RbacAsync),
                Case("Sessions", "A tenant user's session is listed and revoked; its token stops working", SessionsAsync),
                Case("Paging", "GET list and POST enumerate page by continuation token and skip; All yields every record once; ordering", PagingAsync),
                Case("DataPlane", "A credential signs data-plane requests through Warden's REST port; direct keys; a bad secret is 401", DataPlaneAsync),
                Case("TenantNuke", "Tenant nuke: system administrators only, confirmation required, protected tenant refused, everything removed", TenantNukeAsync),
                Case("UserNuke", "User nuke: tenant administrators within their tenant, never themselves, IsAdmin users, or protected users", UserNukeAsync),
                Case("AdminFlags", "IsAdmin is granted by system administrators only; IsTenantAdmin by them or the tenant's administrators", AdminFlagsAsync),
                Case("AuditAndHistory", "Audit search and read, request history list, read, summary, container findings, settings", AuditAndHistoryAsync),
                Case("Errors", "Errors map to WardenException with the server's code, status, classification, and request ID", ErrorsAsync),
                Case("S3Example", "The S3 example through Warden's S3 data plane, path-style and virtual-hosted, with the REST read through Warden; the S3 audit filters", S3ExampleAsync),
                Case("S3Settings", "S3 data plane settings: typed read, a live update restored, a bad base domain is 400 with the field, overridden fields", S3SettingsAsync)
            };

            return new TestSuiteDescriptor(S, "SDK: Warden management client (end to end)", cases, StartAsync, StopAsync);
        }

        #endregion

        #region Private-Methods-Cases

        private static async Task HealthAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient client = new WardenManagementClient(h.ManagementUrl))
            {
                WardenHealth health = await client.HealthAsync(ct).ConfigureAwait(false);
                SdkSuites.AssertEqual("Healthy", health.Status, "health status");
                SdkSuites.AssertEqual("PepperX.Warden", health.Product, "product");
                WardenReadiness ready = await client.ReadyAsync(ct).ConfigureAwait(false);
                SdkSuites.Assert(ready.Ready && ready.Checks.Count > 0, "ready with checks");
                JsonElement openApi = await client.OpenApiAsync(ct).ConfigureAwait(false);
                SdkSuites.Assert(openApi.GetProperty("paths").TryGetProperty("/v1.0/tenants/{tenantGuid}/nuke", out JsonElement _), "the OpenAPI document lists the tenant nuke");
                await ExpectAsync(() => client.Tenants.ListAsync(null, ct), 401, "NotAuthorized", "no credentials").ConfigureAwait(false);
            }
        }

        private static async Task AdminLoginAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = new WardenManagementClient(h.ManagementUrl, PepperXAuthOptions.FromLogin(WardenHarness.AdminEmail, WardenHarness.AdminPassword)))
            {
                TokenDetails me = await admin.WhoAmIAsync(ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(WardenPrincipalTypeEnum.Administrator, me.PrincipalType, "principal type");
                SdkSuites.Assert(me.IsAdmin, "an administrator is a system administrator");
                string first = admin.Authenticator!.Token!;
                SdkSuites.Assert(await admin.ValidateTokenAsync(first, ct).ConfigureAwait(false), "the session token is valid");

                TokenResponse refreshed = await admin.Authenticator.RefreshAsync(ct).ConfigureAwait(false);
                SdkSuites.Assert(refreshed.Token != first, "refresh issues a new token");
                SdkSuites.Assert(!await admin.ValidateTokenAsync(first, ct).ConfigureAwait(false), "the old token stops working");
                WardenEnumerationResult<WardenTenant> tenants = await admin.Tenants.ListAsync(null, ct).ConfigureAwait(false);
                SdkSuites.Assert(tenants.TotalRecords >= 1, "the refreshed session works");

                TokenResponse issued = await admin.IssueTokenAsync(WardenHarness.AdminEmail, WardenHarness.AdminPassword, null, ct).ConfigureAwait(false);
                TokenResponse again = await admin.RefreshTokenAsync(issued.Token, ct).ConfigureAwait(false);
                TokenDetails details = await admin.TokenDetailsAsync(again.Token, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(me.PrincipalId, details.PrincipalId, "details name the same administrator");
                await admin.RevokeTokenAsync(again.Token, ct).ConfigureAwait(false);
                SdkSuites.Assert(!await admin.ValidateTokenAsync(again.Token, ct).ConfigureAwait(false), "a revoked token is invalid");

                await admin.LogoutAsync(ct).ConfigureAwait(false);
                SdkSuites.Assert(admin.Authenticator.Token == null, "logout forgets the session");
                tenants = await admin.Tenants.ListAsync(null, ct).ConfigureAwait(false);
                SdkSuites.Assert(admin.Authenticator.Token != null && tenants.TotalRecords >= 1, "the next request signs in again");
            }

            using (WardenManagementClient anonymous = new WardenManagementClient(h.ManagementUrl))
            {
                await ExpectAsync(() => anonymous.IssueTokenAsync(WardenHarness.AdminEmail, "wrong-password", null, ct), 401, null, "a wrong password").ConfigureAwait(false);
            }
        }

        private static async Task ApiKeyAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                TokenDetails me = await admin.WhoAmIAsync(ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(WardenAuthSchemeEnum.AdminApiKey, me.Scheme, "scheme");
                SdkSuites.Assert(me.IsAdmin, "the key is a system administrator");
            }

            using (WardenManagementClient wrong = WardenManagementClient.WithApiKey(h.ManagementUrl, "not-a-key"))
            {
                WardenException ex = await ExpectAsync(() => wrong.WhoAmIAsync(ct), 401, null, "a wrong key").ConfigureAwait(false);
                SdkSuites.AssertEqual(ApiErrorEnum.NotAuthorized, ex.ErrorType, "classification");
            }
        }

        private static async Task TenantsAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                string name = Unique("tenant");
                WardenTenant created = await admin.Tenants.CreateAsync(new WardenTenantRequest { Name = name, Region = "us-west-1" }, ct).ConfigureAwait(false);
                SdkSuites.Assert(!String.IsNullOrEmpty(created.Id), "tenant ID");
                SdkSuites.AssertEqual(name, created.Name, "name");
                SdkSuites.Assert(created.Active, "active by default");

                WardenTenant? read = await admin.Tenants.ReadAsync(created.Id, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(name, read!.Name, "read back");

                WardenTenant updated = await admin.Tenants.UpdateAsync(created.Id, new WardenTenantRequest { Name = name + "-renamed" }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(name + "-renamed", updated.Name, "renamed");
                SdkSuites.AssertEqual("us-west-1", updated.Region, "fields left out keep their values");

                WardenEnumerationResult<WardenTenant> listed = await admin.Tenants.ListAsync(new WardenEnumerationQuery { Search = name, MaxResults = 10 }, ct).ConfigureAwait(false);
                SdkSuites.Assert(listed.Objects.Any(t => t.Id == created.Id), "listed by search");
                WardenEnumerationResult<WardenTenant> enumerated = await admin.Tenants.EnumerateAsync(new WardenEnumerationQuery { Search = name, MaxResults = 10 }, ct).ConfigureAwait(false);
                SdkSuites.Assert(enumerated.Objects.Any(t => t.Id == created.Id), "enumerated by search");

                await admin.Tenants.DeleteAsync(created.Id, ct).ConfigureAwait(false);
                SdkSuites.Assert(await admin.Tenants.ReadAsync(created.Id, ct).ConfigureAwait(false) == null, "a deleted tenant reads as null");
                await ExpectAsync(() => admin.Tenants.DeleteAsync(created.Id, ct), 404, "NotFound", "deleting it again").ConfigureAwait(false);

                WardenEnumerationResult<WardenAccount> accounts = await admin.Accounts.ListAsync(null, ct).ConfigureAwait(false);
                SdkSuites.Assert(accounts.TotalRecords >= 1, "the default account is listed");
                WardenEnumerationResult<WardenAdministrator> administrators = await admin.Administrators.EnumerateAsync(null, ct).ConfigureAwait(false);
                SdkSuites.Assert(administrators.Objects.Any(a => a.Email == WardenHarness.AdminEmail), "the bootstrap administrator is listed");
                WardenAccount account = await admin.Accounts.CreateAsync(new WardenAccountRequest { Name = Unique("account") }, ct).ConfigureAwait(false);
                WardenAdministrator extra = await admin.Administrators.CreateAsync(new WardenAdministratorRequest { AccountId = account.Id, Email = Unique("adm") + "@warden.test", Password = WardenHarness.UserPassword, FirstName = "Second" }, ct).ConfigureAwait(false);
                WardenAdministrator renamed = await admin.Administrators.UpdateAsync(extra.Id, new WardenAdministratorRequest { LastName = "Admin" }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual("Second", renamed.FirstName, "administrator partial update");
                await admin.Administrators.DeleteAsync(extra.Id, ct).ConfigureAwait(false);
                await admin.Accounts.DeleteAsync(account.Id, ct).ConfigureAwait(false);
            }
        }

        private static async Task UsersAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                WardenTenantScope t = admin.Tenant(await NewTenantAsync(admin, ct).ConfigureAwait(false));
                string email = Unique("user") + "@warden.test";
                WardenUser user = await t.Users.CreateAsync(new WardenUserRequest { Email = email, Password = WardenHarness.UserPassword, FirstName = "Ada", LastName = "Lovelace" }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(email, user.Email, "email");
                SdkSuites.Assert(!user.IsAdmin && !user.IsTenantAdmin, "no flags by default");

                WardenUser updated = await t.Users.UpdateAsync(user.Id, new WardenUserRequest { FirstName = "Augusta" }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual("Augusta", updated.FirstName, "first name changed");
                SdkSuites.AssertEqual("Lovelace", updated.LastName, "last name kept");

                WardenEnumerationResult<WardenUser> listed = await t.Users.ListAsync(null, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(1L, listed.TotalRecords, "one user in the new tenant");

                WardenEffectivePermissions none = await t.Users.PermissionsAsync(user.Id, ct).ConfigureAwait(false);
                SdkSuites.Assert(!none.FullAccess && none.Permissions.Count == 0, "no permissions without an assignment");
                await t.UserRoleAssignments.CreateAsync(new WardenUserRoleAssignmentRequest { UserId = user.Id, RoleName = "Viewer", ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
                WardenEffectivePermissions viewer = await t.Users.PermissionsAsync(user.Id, ct).ConfigureAwait(false);
                SdkSuites.Assert(viewer.Roles.Contains("Viewer") && viewer.Permissions.Count > 0, "the Viewer role shows in the effective permissions");

                using (WardenManagementClient self = Login(h, t.TenantId, email))
                {
                    TokenDetails me = await self.WhoAmIAsync(ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual(user.Id, me.UserId, "the user signs in");
                    await t.Users.RevokeSessionsAsync(user.Id, ct).ConfigureAwait(false);
                    SdkSuites.Assert(!await self.ValidateTokenAsync(self.Authenticator!.Token!, ct).ConfigureAwait(false), "revoked sessions stop working");
                }

                await t.Users.DeleteAsync(user.Id, ct).ConfigureAwait(false);
                SdkSuites.Assert(await t.Users.ReadAsync(user.Id, ct).ConfigureAwait(false) == null, "deleted");
            }
        }

        private static async Task CredentialsAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                WardenTenantScope t = admin.Tenant(await NewTenantAsync(admin, ct).ConfigureAwait(false));
                WardenUser owner = await NewUserAsync(t, ct).ConfigureAwait(false);
                WardenCredentialSecret created = await t.Credentials.CreateAsync(new WardenCredentialRequest { UserId = owner.Id, Name = "ci", AuthMode = WardenCredentialAuthModeEnum.Hybrid }, ct).ConfigureAwait(false);
                string secret = created.SecretKey!;
                WardenCredential credential = created.Credential!;
                SdkSuites.Assert(!String.IsNullOrEmpty(credential.AccessKey), "access key");
                SdkSuites.AssertEqual(secret.Substring(secret.Length - 4), credential.SecretKeyLast4, "last 4 characters");
                SdkSuites.AssertEqual(WardenCredentialAuthModeEnum.Hybrid, credential.AuthMode, "mode");

                WardenCredential? read = await t.Credentials.ReadAsync(credential.Id, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(credential.SecretKeyLast4, read!.SecretKeyLast4, "reads show only the last 4 characters");

                TokenResponse exchanged = await admin.IssueCredentialTokenAsync(credential.AccessKey!, secret, t.TenantId, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(WardenPrincipalTypeEnum.Credential, exchanged.PrincipalType, "the keys exchange for a credential session");

                WardenCredentialSecret rotated = await t.Credentials.RotateAsync(credential.Id, ct).ConfigureAwait(false);
                SdkSuites.Assert(rotated.SecretKey != secret, "a new secret");
                SdkSuites.AssertEqual(rotated.SecretKey!.Substring(rotated.SecretKey.Length - 4), rotated.Credential!.SecretKeyLast4, "new last 4 characters");
                await ExpectAsync(() => admin.IssueCredentialTokenAsync(credential.AccessKey!, secret, t.TenantId, ct), 401, null, "the old secret stops working").ConfigureAwait(false);
                await admin.IssueCredentialTokenAsync(credential.AccessKey!, rotated.SecretKey, t.TenantId, ct).ConfigureAwait(false);

                WardenCredential renamed = await t.Credentials.UpdateAsync(credential.Id, new WardenCredentialRequest { Name = "ci-renamed" }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual("ci-renamed", renamed.Name, "renamed");
                SdkSuites.AssertEqual(owner.Id, renamed.UserId, "owner kept");

                WardenEffectivePermissions permissions = await t.Credentials.PermissionsAsync(credential.Id, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(WardenPrincipalTypeEnum.Credential, permissions.PrincipalType, "credential permissions");

                WardenEnumerationResult<WardenCredential> listed = await t.Credentials.ListAsync(null, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(1L, listed.TotalRecords, "listed");
                await t.Credentials.DeleteAsync(credential.Id, ct).ConfigureAwait(false);
                SdkSuites.Assert(await t.Credentials.ReadAsync(credential.Id, ct).ConfigureAwait(false) == null, "deleted");
            }
        }

        private static async Task RbacAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                WardenTenantScope t = admin.Tenant(await NewTenantAsync(admin, ct).ConfigureAwait(false));
                WardenUser user = await NewUserAsync(t, ct).ConfigureAwait(false);

                List<WardenRole> builtIn = await t.Roles.BuiltInAsync(ct).ConfigureAwait(false);
                WardenRole editor = builtIn.First(r => r.Name == "Editor");
                SdkSuites.Assert(builtIn.Any(r => r.Name == "TenantAdmin") && editor.IsBuiltIn, "built-in roles");

                WardenRole role = await t.Roles.CreateAsync(new WardenRoleRequest { Name = "reader", Description = "Reads" }, ct).ConfigureAwait(false);
                WardenRole role2 = await t.Roles.UpdateAsync(role.Id, new WardenRoleRequest { Description = "Reads containers" }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual("reader", role2.Name, "name kept");
                SdkSuites.AssertEqual("Reads containers", role2.Description, "description changed");
                WardenRole clone = await t.Roles.CloneAsync(editor.Id, new WardenRoleRequest { Name = "editor-copy" }, ct).ConfigureAwait(false);
                SdkSuites.Assert(!clone.IsBuiltIn && clone.TenantId == t.TenantId, "the clone belongs to the tenant");

                WardenPermission permission = await t.Permissions.CreateAsync(new WardenPermissionRequest
                {
                    Name = "read containers",
                    PermissionType = WardenPermissionTypeEnum.Permit,
                    ResourceTypes = new List<WardenResourceTypeEnum> { WardenResourceTypeEnum.Container, WardenResourceTypeEnum.Object },
                    OperationTypes = new List<WardenOperationTypeEnum> { WardenOperationTypeEnum.Read }
                }, ct).ConfigureAwait(false);
                SdkSuites.Assert(permission.ResourceTypes.Contains(WardenResourceTypeEnum.Object) && permission.OperationTypes.Count == 1, "permission lists round-trip");
                WardenPermission permission2 = await t.Permissions.UpdateAsync(permission.Id, new WardenPermissionRequest { Name = "read" }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(2, permission2.ResourceTypes.Count, "resource types kept");

                WardenRolePermissionMap map = await t.RolePermissionMaps.CreateAsync(new WardenRolePermissionMapRequest { RoleId = role.Id, PermissionId = permission.Id }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(role.Id, (await t.RolePermissionMaps.ReadAsync(map.Id, ct).ConfigureAwait(false))!.RoleId, "map read");

                WardenUserRoleAssignment assignment = await t.UserRoleAssignments.CreateAsync(new WardenUserRoleAssignmentRequest { UserId = user.Id, RoleId = role.Id, ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
                WardenUserRoleAssignment assignment2 = await t.UserRoleAssignments.UpdateAsync(assignment.Id, new WardenUserRoleAssignmentRequest { InheritsToChildren = false }, ct).ConfigureAwait(false);
                SdkSuites.Assert(!assignment2.InheritsToChildren && assignment2.RoleId == role.Id, "assignment updated");
                WardenEffectivePermissions effective = await t.Users.PermissionsAsync(user.Id, ct).ConfigureAwait(false);
                SdkSuites.Assert(effective.Permissions.Any(p => p.Name == "read"), "the custom permission is effective");

                WardenUserRoleMap userMap = await t.UserRoleMaps.CreateAsync(new WardenUserRoleMapRequest { UserId = user.Id, RoleId = clone.Id }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(1L, (await t.UserRoleMaps.ListAsync(null, ct).ConfigureAwait(false)).TotalRecords, "user role map listed");

                WardenCredentialSecret credential = await t.Credentials.CreateAsync(new WardenCredentialRequest { UserId = user.Id, Name = "scoped" }, ct).ConfigureAwait(false);
                WardenCredentialScopeAssignment scope = await t.CredentialScopeAssignments.CreateAsync(new WardenCredentialScopeAssignmentRequest
                {
                    CredentialId = credential.Credential!.Id,
                    ResourceScope = WardenResourceScopeEnum.Tenant,
                    ResourceTypes = new List<WardenResourceTypeEnum> { WardenResourceTypeEnum.Container },
                    OperationTypes = new List<WardenOperationTypeEnum> { WardenOperationTypeEnum.Read }
                }, ct).ConfigureAwait(false);
                SdkSuites.Assert(scope.OperationTypes.Contains(WardenOperationTypeEnum.Read) && scope.ResourceTypes.Contains(WardenResourceTypeEnum.Container), "a direct grant of container reads");
                WardenCredentialScopeAssignment byRole = await t.CredentialScopeAssignments.CreateAsync(new WardenCredentialScopeAssignmentRequest { CredentialId = credential.Credential.Id, RoleId = role.Id, ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(role.Id, byRole.RoleId, "a grant by role");
                await ExpectAsync(() => t.CredentialScopeAssignments.CreateAsync(new WardenCredentialScopeAssignmentRequest { CredentialId = credential.Credential.Id, RoleId = role.Id, OperationTypes = new List<WardenOperationTypeEnum> { WardenOperationTypeEnum.Read } }, ct), 400, null, "a grant names a role or direct types, not both").ConfigureAwait(false);
                await t.CredentialScopeAssignments.DeleteAsync(byRole.Id, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(1L, (await t.CredentialScopeAssignments.EnumerateAsync(null, ct).ConfigureAwait(false)).TotalRecords, "scope enumerated");

                await t.CredentialScopeAssignments.DeleteAsync(scope.Id, ct).ConfigureAwait(false);
                await t.UserRoleMaps.DeleteAsync(userMap.Id, ct).ConfigureAwait(false);
                await t.UserRoleAssignments.DeleteAsync(assignment.Id, ct).ConfigureAwait(false);
                await t.RolePermissionMaps.DeleteAsync(map.Id, ct).ConfigureAwait(false);
                await t.Permissions.DeleteAsync(permission.Id, ct).ConfigureAwait(false);
                await t.Roles.DeleteAsync(role.Id, ct).ConfigureAwait(false);
                SdkSuites.Assert(await t.Roles.ReadAsync(role.Id, ct).ConfigureAwait(false) == null, "role deleted");
                await ExpectAsync(() => t.Roles.DeleteAsync(editor.Id, ct), -1, null, "a built-in role cannot be deleted through a tenant").ConfigureAwait(false);
            }
        }

        private static async Task SessionsAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                WardenTenantScope t = admin.Tenant(await NewTenantAsync(admin, ct).ConfigureAwait(false));
                WardenUser user = await NewUserAsync(t, ct).ConfigureAwait(false);
                using (WardenManagementClient self = Login(h, t.TenantId, user.Email!))
                {
                    TokenDetails me = await self.WhoAmIAsync(ct).ConfigureAwait(false);
                    List<WardenSession> sessions = new List<WardenSession>();
                    await foreach (WardenSession session in t.Sessions.AllAsync(null, ct).ConfigureAwait(false)) sessions.Add(session);
                    WardenSession? mine = sessions.FirstOrDefault(s => s.Id == me.SessionId);
                    SdkSuites.Assert(mine != null, "the session is listed");
                    SdkSuites.AssertEqual(WardenPrincipalTypeEnum.User, mine!.PrincipalType, "principal type");
                    await t.Sessions.RevokeAsync(mine.Id, ct).ConfigureAwait(false);
                    SdkSuites.Assert(!await self.ValidateTokenAsync(self.Authenticator!.Token!, ct).ConfigureAwait(false), "a revoked session's token is invalid");
                }
            }
        }

        private static async Task PagingAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                WardenTenantScope t = admin.Tenant(await NewTenantAsync(admin, ct).ConfigureAwait(false));
                List<string> names = new List<string> { "role-c", "role-a", "role-e", "role-b", "role-d" };
                HashSet<string> created = new HashSet<string>();
                foreach (string name in names) created.Add((await t.Roles.CreateAsync(new WardenRoleRequest { Name = name }, ct).ConfigureAwait(false)).Id);

                List<string> byGet = new List<string>();
                WardenEnumerationQuery query = new WardenEnumerationQuery { MaxResults = 2 };
                int pages = 0;
                while (true)
                {
                    WardenEnumerationResult<WardenRole> page = await t.Roles.ListAsync(query, ct).ConfigureAwait(false);
                    pages++;
                    SdkSuites.Assert(page.Objects.Count <= 2, "page size honored");
                    SdkSuites.AssertEqual(5L, page.TotalRecords, "total records");
                    byGet.AddRange(page.Objects.Select(r => r.Id));
                    if (page.EndOfResults) break;
                    SdkSuites.Assert(!String.IsNullOrEmpty(page.ContinuationToken), "a continuation token before the end");
                    query = new WardenEnumerationQuery { MaxResults = 2, ContinuationToken = page.ContinuationToken };
                    SdkSuites.Assert(pages < 10, "paging ends");
                }

                SdkSuites.AssertEqual(3, pages, "three pages of two");
                SdkSuites.Assert(byGet.Count == 5 && created.SetEquals(byGet), "GET paging returns every record once");

                List<string> byPost = new List<string>();
                WardenEnumerationQuery post = new WardenEnumerationQuery { MaxResults = 2 };
                while (true)
                {
                    WardenEnumerationResult<WardenRole> page = await t.Roles.EnumerateAsync(post, ct).ConfigureAwait(false);
                    byPost.AddRange(page.Objects.Select(r => r.Id));
                    if (page.EndOfResults) break;
                    post = new WardenEnumerationQuery { MaxResults = 2, ContinuationToken = page.ContinuationToken };
                }

                SdkSuites.Assert(byPost.SequenceEqual(byGet), "POST enumerate pages equal GET pages");

                List<string> all = new List<string>();
                WardenEnumerationQuery allQuery = new WardenEnumerationQuery { MaxResults = 2 };
                await foreach (WardenRole role in t.Roles.AllAsync(allQuery, ct).ConfigureAwait(false)) all.Add(role.Id);
                SdkSuites.Assert(all.SequenceEqual(byGet), "All yields every record once, in order");
                SdkSuites.Assert(allQuery.ContinuationToken == null, "All does not modify the query");

                WardenEnumerationResult<WardenRole> skipped = await t.Roles.ListAsync(new WardenEnumerationQuery { Skip = 4 }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(1, skipped.Objects.Count, "skip");
                WardenEnumerationResult<WardenRole> ordered = await t.Roles.EnumerateAsync(new WardenEnumerationQuery { Ordering = WardenEnumerationOrderEnum.NameAscending }, ct).ConfigureAwait(false);
                SdkSuites.Assert(ordered.Objects.Select(r => r.Name).SequenceEqual(names.OrderBy(n => n, StringComparer.Ordinal)), "name ordering");
                WardenEnumerationResult<WardenRole> searched = await t.Roles.ListAsync(new WardenEnumerationQuery { Search = "role-d" }, ct).ConfigureAwait(false);
                SdkSuites.Assert(searched.Objects.Count == 1 && searched.Objects[0].Name == "role-d", "search");
                WardenEnumerationResult<WardenRole> empty = await t.Roles.ListAsync(new WardenEnumerationQuery { Skip = 10 }, ct).ConfigureAwait(false);
                SdkSuites.Assert(empty.Objects.Count == 0 && empty.EndOfResults, "an empty page");

                SdkSuites.Assert(ThrowsArgument(() => t.Roles.ListAsync(new WardenEnumerationQuery { CreatedAfterUtc = DateTime.UtcNow }, ct)), "GET refuses fields only enumerate accepts");
                SdkSuites.Assert(ThrowsArgument(() => new WardenEnumerationQuery { MaxResults = 1001 }), "MaxResults is capped at 1000");
            }
        }

        private static async Task DataPlaneAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                WardenTenantScope t = admin.Tenant(await NewTenantAsync(admin, ct).ConfigureAwait(false));
                WardenUser owner = await NewUserAsync(t, ct).ConfigureAwait(false);
                await t.UserRoleAssignments.CreateAsync(new WardenUserRoleAssignmentRequest { UserId = owner.Id, RoleName = "TenantAdmin", ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
                WardenCredentialSecret key = await t.Credentials.CreateAsync(new WardenCredentialRequest { UserId = owner.Id, Name = "signer", AuthMode = WardenCredentialAuthModeEnum.Hybrid }, ct).ConfigureAwait(false);
                await t.CredentialScopeAssignments.CreateAsync(new WardenCredentialScopeAssignmentRequest { CredentialId = key.Credential!.Id, RoleName = "TenantAdmin", ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);

                string container = SdkSuites.NewContainerName();
                byte[] payload = Encoding.UTF8.GetBytes("signed through warden");
                using (PepperXRestClient signed = new PepperXRestClient(h.RestUrl, PepperXAuthOptions.FromSignedRequests(key.Credential.AccessKey!, key.SecretKey!, t.TenantId)))
                {
                    ContainerResponse made = await signed.CreateContainerAsync(container, null, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual(container, made.Name, "the tenant sees its own container name");
                    await signed.WriteObjectAsync(container, "greeting.txt", payload, new WriteObjectRequest { ContentType = "text/plain" }, ct).ConfigureAwait(false);
                    ObjectReadResult? read = await signed.ReadObjectAsync(container, "greeting.txt", ct).ConfigureAwait(false);
                    SdkSuites.Assert(read != null && read.Data.SequenceEqual(payload), "signed write and read round-trip");
                }

                using (PepperXRestClient direct = new PepperXRestClient(h.RestUrl, PepperXAuthOptions.FromAccessKey(key.Credential.AccessKey!, key.SecretKey!, t.TenantId)))
                {
                    EnumerationResult<ContainerResponse> containers = await direct.EnumerateContainersAsync(null, ct).ConfigureAwait(false);
                    SdkSuites.Assert(containers.Objects.Any(c => c.Name == container), "direct keys list the container");
                }

                WardenEnumerationResult<WardenContainer> registry = await t.Containers.ListAsync(null, ct).ConfigureAwait(false);
                WardenContainer entry = registry.Objects.Single(c => c.Name == container);
                SdkSuites.AssertEqual(WardenContainerStateEnum.Active, entry.State, "the registry holds the container");
                SdkSuites.Assert(entry.BackendName != container && !String.IsNullOrEmpty(entry.BackendName), "a distinct backend name");
                SdkSuites.AssertEqual(key.Credential.Id, entry.CreatedBy, "created by the credential");
                WardenContainer? byId = await t.Containers.ReadAsync(entry.Id, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(container, byId!.Name, "registry read");
                WardenContainer indexed = await t.Containers.SetRespIndexAsync(entry.Id, 2, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(2, indexed.RespIndex, "RESP index mapped");

                WardenProtectionPolicyPublication published = await admin.PublishPolicyAsync("pol_default", new WardenProtectionPolicyPublicationRequest { Scope = WardenPublicationScopeEnum.Tenants, TenantIds = new List<string> { t.TenantId } }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(WardenPublicationScopeEnum.Tenants, published.Scope, "published to the tenant");
                SdkSuites.AssertEqual(t.TenantId, (await admin.ReadPolicyPublicationAsync("pol_default", ct).ConfigureAwait(false)).TenantIds.Single(), "read again");
                WardenTenantProtectionPolicy offered = (await t.ProtectionPolicies.ListAsync(null, ct).ConfigureAwait(false)).Objects.Single();
                SdkSuites.Assert(offered.Id == "pol_default" && offered.IsDefault && offered.Copies >= 1, "the tenant is offered the default policy");

                using (PepperXRestClient wrong = new PepperXRestClient(h.RestUrl, PepperXAuthOptions.FromAccessKey(key.Credential.AccessKey!, "secret_wrong", t.TenantId)))
                {
                    try
                    {
                        await wrong.EnumerateContainersAsync(null, ct).ConfigureAwait(false);
                        throw new Exception("Assertion failed: a bad secret must be refused");
                    }
                    catch (PepperXException ex) when (!(ex is WardenException))
                    {
                        SdkSuites.AssertEqual(401, ex.StatusCode, "a bad secret is 401");
                        SdkSuites.AssertEqual(ApiErrorEnum.NotAuthorized, ex.ErrorType, "a bad secret is NotAuthorized");
                    }
                }

                await WebsocketDenialAsync(h, key.Credential.AccessKey!, key.SecretKey!, t.TenantId, ct).ConfigureAwait(false);

                WardenException conflict = await ExpectAsync(() => admin.Tenants.DeleteAsync(t.TenantId, ct), 409, "TenantHasContainers", "a tenant with containers cannot be deleted").ConfigureAwait(false);
                SdkSuites.AssertEqual(ApiErrorEnum.Conflict, conflict.ErrorType, "classification");
                WardenTenantNukeResult nuked = await admin.Tenants.NukeAsync(t.TenantId, t.TenantId, ct).ConfigureAwait(false);
                SdkSuites.Assert(nuked.Completed && nuked.ContainersDeleted == 1 && nuked.RespIndexesDeleted == 1, "the nuke deletes the container and its RESP index");
            }
        }

        private static async Task WebsocketDenialAsync(WardenHarness h, string accessKey, string secretKey, string tenantId, CancellationToken ct)
        {
            // Warden routes WebSocket upgrades a moment after it reports ready (its WebSocket endpoint checks the node
            // on its own schedule), so a 502 upgrade is retried for a while.
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (true)
            {
                await using (PepperXWebsocketClient ws = new PepperXWebsocketClient(h.WebsocketUrl, PepperXAuthOptions.FromAccessKey(accessKey, secretKey, tenantId)))
                {
                    try
                    {
                        await ws.ConnectAsync(ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!(ex is PepperXException) && ex.ToString().Contains("502", StringComparison.Ordinal) && DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(250, ct).ConfigureAwait(false);
                        continue;
                    }

                    try
                    {
                        await ws.MemoryStatisticsAsync(ct).ConfigureAwait(false);
                        throw new Exception("Assertion failed: a tenant must be refused the Memory operation");
                    }
                    catch (PepperXException ex)
                    {
                        SdkSuites.AssertEqual(403, ex.StatusCode, "the Memory operation is 403 for a tenant");
                        SdkSuites.AssertEqual(ApiErrorEnum.Forbidden, ex.ErrorType, "Warden's AuthorizationDenied is Forbidden");
                    }

                    return;
                }
            }
        }

        private static async Task TenantNukeAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                string keepId = await NewTenantAsync(admin, ct).ConfigureAwait(false);
                WardenUser keeper = await NewUserAsync(admin.Tenant(keepId), ct).ConfigureAwait(false);

                string doomedId = await NewTenantAsync(admin, ct).ConfigureAwait(false);
                WardenTenantScope t = admin.Tenant(doomedId);
                WardenUser flagAdmin = await NewUserAsync(t, ct, false, true).ConfigureAwait(false);
                WardenUser roleAdmin = await NewUserAsync(t, ct).ConfigureAwait(false);
                await t.UserRoleAssignments.CreateAsync(new WardenUserRoleAssignmentRequest { UserId = roleAdmin.Id, RoleName = "TenantAdmin", ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
                WardenCredentialSecret credential = await t.Credentials.CreateAsync(new WardenCredentialRequest { UserId = roleAdmin.Id, Name = "ci" }, ct).ConfigureAwait(false);
                await t.Roles.CreateAsync(new WardenRoleRequest { Name = "custom" }, ct).ConfigureAwait(false);

                string sysTenant = await NewTenantAsync(admin, ct).ConfigureAwait(false);
                WardenUser sysUser = await NewUserAsync(admin.Tenant(sysTenant), ct, true, false).ConfigureAwait(false);

                using (WardenManagementClient tenantAdmin = Login(h, doomedId, flagAdmin.Email!))
                using (WardenManagementClient rbacAdmin = Login(h, doomedId, roleAdmin.Email!))
                using (WardenManagementClient outsider = Login(h, keepId, keeper.Email!))
                {
                    await tenantAdmin.WhoAmIAsync(ct).ConfigureAwait(false);
                    await ExpectAsync(() => tenantAdmin.Tenants.NukeAsync(doomedId, doomedId, ct), 403, null, "a tenant administrator cannot nuke its tenant").ConfigureAwait(false);
                    await ExpectAsync(() => rbacAdmin.Tenants.NukeAsync(doomedId, doomedId, ct), 403, null, "nor can the TenantAdmin role").ConfigureAwait(false);
                    await ExpectAsync(() => outsider.Tenants.NukeAsync(doomedId, doomedId, ct), -1, null, "nor another tenant's user").ConfigureAwait(false);
                    await ExpectAsync(() => admin.Tenants.NukeAsync(doomedId, keepId, ct), -1, null, "the confirmation must name this tenant").ConfigureAwait(false);
                    WardenException wrongConfirm = await ExpectAsync(() => admin.Tenants.NukeAsync(doomedId, "not-the-tenant", ct), 400, "ConfirmationRequired", "a wrong confirmation").ConfigureAwait(false);
                    SdkSuites.AssertEqual(ApiErrorEnum.BadRequest, wrongConfirm.ErrorType, "classification");
                    SdkSuites.Assert(ThrowsArgument(() => admin.Tenants.NukeAsync(doomedId, String.Empty, ct)), "the client requires a confirmation");
                    await ExpectAsync(() => admin.Tenants.NukeAsync("default", "default", ct), 409, "Protected", "the protected default tenant").ConfigureAwait(false);
                    SdkSuites.Assert(await admin.Tenants.ReadAsync(doomedId, ct).ConfigureAwait(false) != null, "nothing happened yet");

                    WardenTenantNukeResult result = await admin.Tenants.NukeAsync(doomedId, doomedId, ct).ConfigureAwait(false);
                    SdkSuites.Assert(result.Completed, "completed");
                    SdkSuites.AssertEqual(doomedId, result.TenantId, "tenant");
                    SdkSuites.AssertEqual(2L, result.UsersDeleted, "two users");
                    SdkSuites.AssertEqual(1L, result.CredentialsDeleted, "one credential");
                    SdkSuites.AssertEqual(1L, result.RolesDeleted, "one role");
                    SdkSuites.AssertEqual(1L, result.UserRoleAssignmentsDeleted, "one assignment");
                    SdkSuites.Assert(result.SessionsDeleted >= 2, "the sessions");
                    SdkSuites.Assert(!String.IsNullOrEmpty(result.AuditRecordId), "a surviving audit record");

                    SdkSuites.Assert(await admin.Tenants.ReadAsync(doomedId, ct).ConfigureAwait(false) == null, "the tenant is gone");
                    await ExpectAsync(() => tenantAdmin.Tenant(doomedId).Users.ListAsync(null, ct), 401, null, "its users' sessions are gone").ConfigureAwait(false);
                    await ExpectAsync(() => admin.IssueCredentialTokenAsync(credential.Credential!.AccessKey!, credential.SecretKey!, doomedId, ct), 401, null, "its credentials are gone").ConfigureAwait(false);
                    WardenAuditRecord? survivor = await admin.Audit.ReadAsync(result.AuditRecordId!, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual(WardenAuditEventTypeEnum.TenantNuked, survivor!.EventType, "the nuke's audit record");
                    await ExpectAsync(() => admin.Tenants.NukeAsync(doomedId, doomedId, ct), 404, "NotFound", "a second nuke").ConfigureAwait(false);
                    SdkSuites.Assert(await admin.Tenant(keepId).Users.ReadAsync(keeper.Id, ct).ConfigureAwait(false) != null, "the other tenant is intact");
                }

                string victim = await NewTenantAsync(admin, ct).ConfigureAwait(false);
                using (WardenManagementClient sys = Login(h, sysTenant, sysUser.Email!))
                {
                    WardenTenantNukeResult bySys = await sys.Tenants.NukeAsync(victim, victim, ct).ConfigureAwait(false);
                    SdkSuites.Assert(bySys.Completed, "an IsAdmin user may nuke another tenant");
                }

                string byLogin = await NewTenantAsync(admin, ct).ConfigureAwait(false);
                using (WardenManagementClient root = new WardenManagementClient(h.ManagementUrl, PepperXAuthOptions.FromLogin(WardenHarness.AdminEmail, WardenHarness.AdminPassword)))
                {
                    WardenTenantNukeResult byRoot = await root.Tenants.NukeAsync(byLogin, byLogin, ct).ConfigureAwait(false);
                    SdkSuites.Assert(byRoot.Completed, "an administrator session may nuke");
                }
            }
        }

        private static async Task UserNukeAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                string a = await NewTenantAsync(admin, ct).ConfigureAwait(false);
                string b = await NewTenantAsync(admin, ct).ConfigureAwait(false);
                WardenTenantScope t = admin.Tenant(a);
                WardenUser flagAdmin = await NewUserAsync(t, ct, false, true).ConfigureAwait(false);
                WardenUser target = await NewUserAsync(t, ct).ConfigureAwait(false);
                WardenUser roleAdmin = await NewUserAsync(t, ct).ConfigureAwait(false);
                await t.UserRoleAssignments.CreateAsync(new WardenUserRoleAssignmentRequest { UserId = roleAdmin.Id, RoleName = "TenantAdmin", ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
                WardenUser sysTarget = await NewUserAsync(t, ct, true, false).ConfigureAwait(false);
                WardenUser other = await NewUserAsync(admin.Tenant(b), ct).ConfigureAwait(false);
                await t.UserRoleAssignments.CreateAsync(new WardenUserRoleAssignmentRequest { UserId = target.Id, RoleName = "Auditor", ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
                WardenCredentialSecret credential = await t.Credentials.CreateAsync(new WardenCredentialRequest { UserId = target.Id, Name = "ci" }, ct).ConfigureAwait(false);
                await t.CredentialScopeAssignments.CreateAsync(new WardenCredentialScopeAssignmentRequest { CredentialId = credential.Credential!.Id, RoleName = "Viewer", ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);

                using (WardenManagementClient targetSession = Login(h, a, target.Email!))
                using (WardenManagementClient tenantAdmin = Login(h, a, flagAdmin.Email!))
                using (WardenManagementClient rbac = Login(h, a, roleAdmin.Email!))
                {
                    await targetSession.Tenant(a).Users.ListAsync(null, ct).ConfigureAwait(false);
                    await ExpectAsync(() => rbac.Tenant(a).Users.NukeAsync(target.Id, ct), 403, null, "the TenantAdmin role is not enough").ConfigureAwait(false);
                    await ExpectAsync(() => tenantAdmin.Tenant(b).Users.NukeAsync(other.Id, ct), 404, "NotFound", "another tenant's user").ConfigureAwait(false);
                    await ExpectAsync(() => tenantAdmin.Tenant(a).Users.NukeAsync(flagAdmin.Id, ct), 403, null, "the caller itself").ConfigureAwait(false);
                    await ExpectAsync(() => tenantAdmin.Tenant(a).Users.NukeAsync(sysTarget.Id, ct), 403, null, "a system administrator, by a tenant administrator").ConfigureAwait(false);
                    await ExpectAsync(() => tenantAdmin.Tenant(a).Users.NukeAsync("usr_missing", ct), 404, "NotFound", "a missing user").ConfigureAwait(false);

                    WardenUserNukeResult result = await tenantAdmin.Tenant(a).Users.NukeAsync(target.Id, ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual(target.Id, result.UserId, "user");
                    SdkSuites.AssertEqual(1L, result.CredentialsDeleted, "its credential");
                    SdkSuites.AssertEqual(1L, result.CredentialScopeAssignmentsDeleted, "its credential scope");
                    SdkSuites.AssertEqual(1L, result.UserRoleAssignmentsDeleted, "its assignment");
                    SdkSuites.Assert(result.SessionsDeleted >= 1, "its sessions");
                    SdkSuites.Assert(await t.Users.ReadAsync(target.Id, ct).ConfigureAwait(false) == null, "the user is gone");
                    SdkSuites.Assert(await t.Credentials.ReadAsync(credential.Credential.Id, ct).ConfigureAwait(false) == null, "its credential is gone");
                    await ExpectAsync(() => targetSession.WhoAmIAsync(ct), 401, null, "its token no longer works").ConfigureAwait(false);
                    WardenEnumerationResult<WardenAuditRecord> audit = await t.Audit.ListAsync(new WardenAuditQuery { EventTypes = new List<WardenAuditEventTypeEnum> { WardenAuditEventTypeEnum.UserNuked } }, ct).ConfigureAwait(false);
                    SdkSuites.Assert(audit.Objects.Count == 1 && audit.Objects[0].ResourceId == target.Id, "one UserNuked record");
                }

                WardenUserNukeResult bySystem = await t.Users.NukeAsync(sysTarget.Id, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(sysTarget.Id, bySystem.UserId, "a system administrator nukes an IsAdmin user");
                SdkSuites.Assert(await admin.Tenant(b).Users.ReadAsync(other.Id, ct).ConfigureAwait(false) != null, "the other tenant's user is untouched");
            }
        }

        private static async Task AdminFlagsAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                string a = await NewTenantAsync(admin, ct).ConfigureAwait(false);
                WardenTenantScope t = admin.Tenant(a);
                WardenUser flag = await NewUserAsync(t, ct, false, true).ConfigureAwait(false);
                WardenUser roleAdmin = await NewUserAsync(t, ct).ConfigureAwait(false);
                await t.UserRoleAssignments.CreateAsync(new WardenUserRoleAssignmentRequest { UserId = roleAdmin.Id, RoleName = "TenantAdmin", ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
                WardenUser plain = await NewUserAsync(t, ct).ConfigureAwait(false);
                WardenUser sys = await NewUserAsync(t, ct, true, false).ConfigureAwait(false);
                SdkSuites.Assert(sys.IsAdmin && !sys.IsTenantAdmin, "flags round-trip");

                using (WardenManagementClient tenantAdmin = Login(h, a, flag.Email!))
                using (WardenManagementClient rbac = Login(h, a, roleAdmin.Email!))
                using (WardenManagementClient self = Login(h, a, plain.Email!))
                {
                    TokenDetails me = await tenantAdmin.WhoAmIAsync(ct).ConfigureAwait(false);
                    SdkSuites.Assert(me.IsTenantAdmin && !me.IsAdmin, "whoami reflects IsTenantAdmin");
                    WardenTenantScope asTenantAdmin = tenantAdmin.Tenant(a);

                    await ExpectAsync(() => asTenantAdmin.Users.CreateAsync(new WardenUserRequest { Email = Unique("x") + "@warden.test", Password = WardenHarness.UserPassword, IsAdmin = true }, ct), 403, null, "a tenant administrator cannot create an IsAdmin user").ConfigureAwait(false);
                    await ExpectAsync(() => asTenantAdmin.Users.UpdateAsync(plain.Id, new WardenUserRequest { IsAdmin = true }, ct), 403, null, "nor grant IsAdmin").ConfigureAwait(false);
                    await ExpectAsync(() => asTenantAdmin.Users.UpdateAsync(flag.Id, new WardenUserRequest { IsAdmin = true }, ct), 403, null, "nor to itself").ConfigureAwait(false);
                    await ExpectAsync(() => asTenantAdmin.Users.UpdateAsync(sys.Id, new WardenUserRequest { FirstName = "Renamed" }, ct), 403, null, "nor change a system administrator").ConfigureAwait(false);
                    await ExpectAsync(() => rbac.Tenant(a).Users.UpdateAsync(plain.Id, new WardenUserRequest { IsAdmin = true }, ct), 403, null, "the TenantAdmin role cannot grant IsAdmin").ConfigureAwait(false);
                    await ExpectAsync(() => rbac.Tenant(a).Users.UpdateAsync(plain.Id, new WardenUserRequest { IsTenantAdmin = true }, ct), 403, null, "nor IsTenantAdmin").ConfigureAwait(false);
                    await ExpectAsync(() => self.Tenant(a).Users.UpdateAsync(plain.Id, new WardenUserRequest { IsTenantAdmin = true }, ct), 403, null, "a plain user cannot promote itself").ConfigureAwait(false);

                    WardenUser granted = await t.Users.UpdateAsync(plain.Id, new WardenUserRequest { IsAdmin = true }, ct).ConfigureAwait(false);
                    SdkSuites.Assert(granted.IsAdmin, "a system administrator grants IsAdmin");
                    WardenUser cleared = await t.Users.UpdateAsync(plain.Id, new WardenUserRequest { IsAdmin = false }, ct).ConfigureAwait(false);
                    SdkSuites.Assert(!cleared.IsAdmin, "and clears it");
                    WardenUser promoted = await asTenantAdmin.Users.UpdateAsync(plain.Id, new WardenUserRequest { IsTenantAdmin = true }, ct).ConfigureAwait(false);
                    SdkSuites.Assert(promoted.IsTenantAdmin, "a tenant administrator grants IsTenantAdmin");
                    WardenUser ordinary = await rbac.Tenant(a).Users.CreateAsync(new WardenUserRequest { Email = Unique("fine") + "@warden.test", Password = WardenHarness.UserPassword }, ct).ConfigureAwait(false);
                    SdkSuites.Assert(!ordinary.IsAdmin && !ordinary.IsTenantAdmin, "the TenantAdmin role still creates ordinary users");
                }

                WardenCredentialSecret key = await t.Credentials.CreateAsync(new WardenCredentialRequest { UserId = flag.Id, Name = "ci", AuthMode = WardenCredentialAuthModeEnum.DirectHeader }, ct).ConfigureAwait(false);
                using (WardenManagementClient credential = new WardenManagementClient(h.ManagementUrl, PepperXAuthOptions.FromAccessKey(key.Credential!.AccessKey!, key.SecretKey!, a)))
                {
                    await ExpectAsync(() => credential.Tenant(a).Users.UpdateAsync(roleAdmin.Id, new WardenUserRequest { IsTenantAdmin = true }, ct), 403, null, "a tenant administrator's credential is not a tenant administrator").ConfigureAwait(false);
                }
            }
        }

        private static async Task AuditAndHistoryAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                string tenantId = await NewTenantAsync(admin, ct).ConfigureAwait(false);
                WardenTenantScope t = admin.Tenant(tenantId);
                WardenUser user = await NewUserAsync(t, ct).ConfigureAwait(false);

                WardenEnumerationResult<WardenAuditRecord> created = await admin.Audit.ListAsync(new WardenAuditQuery { EventTypes = new List<WardenAuditEventTypeEnum> { WardenAuditEventTypeEnum.TenantCreated }, ResourceId = tenantId }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(1, created.Objects.Count, "the tenant's creation is audited");
                WardenAuditRecord record = created.Objects[0];
                SdkSuites.AssertEqual(WardenProtocolEnum.Management, record.Protocol, "protocol");
                WardenAuditRecord? read = await admin.Audit.ReadAsync(record.Id, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(record.Id, read!.Id, "audit read");

                WardenAuditQuery userEvents = new WardenAuditQuery { EventTypes = new List<WardenAuditEventTypeEnum> { WardenAuditEventTypeEnum.UserCreated, WardenAuditEventTypeEnum.UserUpdated }, Protocol = WardenProtocolEnum.Management };
                WardenEnumerationResult<WardenAuditRecord> tenantAudit = await t.Audit.EnumerateAsync(userEvents, ct).ConfigureAwait(false);
                SdkSuites.Assert(tenantAudit.Objects.Any(r => r.ResourceId == user.Id), "the tenant audit holds the user's creation");
                SdkSuites.Assert(ThrowsArgument(() => t.Audit.ListAsync(userEvents, ct)), "GET refuses two event types");
                int seen = 0;
                await foreach (WardenAuditRecord unused in t.Audit.AllAsync(new WardenAuditQuery { MaxResults = 1 }, ct).ConfigureAwait(false)) seen++;
                SdkSuites.Assert(seen >= 1, "All over the tenant audit");
                long pruned = await t.Audit.PruneAsync(DateTime.UtcNow.AddYears(-10), ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(0L, pruned, "nothing is ten years old");

                WardenEnumerationResult<WardenRequestHistoryEntry> history = await admin.RequestHistory.ListAsync(new WardenRequestHistoryQuery { MaxResults = 5, PathContains = "/v1.0/tenants" }, ct).ConfigureAwait(false);
                SdkSuites.Assert(history.Objects.Count > 0, "request history is captured");
                WardenRequestHistoryEntry? entry = await admin.RequestHistory.ReadAsync(history.Objects[0].Id, ct).ConfigureAwait(false);
                SdkSuites.Assert(entry != null && entry.StatusCode > 0 && !String.IsNullOrEmpty(entry.Path), "request history read");
                WardenEnumerationResult<WardenRequestHistoryEntry> posted = await admin.RequestHistory.EnumerateAsync(new WardenRequestHistoryQuery { MaxResults = 1, Method = "PUT" }, ct).ConfigureAwait(false);
                SdkSuites.Assert(posted.Objects.All(e => e.Method == "PUT"), "request history enumerate filters");
                WardenRequestHistorySummary summary = await admin.RequestHistory.SummaryAsync(DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddMinutes(1), 10, null, ct).ConfigureAwait(false);
                SdkSuites.Assert(summary.TotalCount > 0 && summary.Buckets.Count > 0, "summary");

                WardenEnumerationResult<WardenReconcileFinding> findings = await admin.ListContainerFindingsAsync(null, true, ct).ConfigureAwait(false);
                SdkSuites.Assert(findings.Success, "findings listed");
                await foreach (WardenReconcileFinding finding in admin.AllContainerFindingsAsync(null, false, ct).ConfigureAwait(false)) SdkSuites.Assert(finding.Kind != null, "finding kind");

                JsonElement settings = await admin.GetSettingsAsync(ct).ConfigureAwait(false);
                SdkSuites.Assert(settings.TryGetProperty("management", out JsonElement _), "settings read");
                WardenSettingsUpdateResult update = await admin.UpdateSettingsAsync(new Dictionary<string, object> { { "audit", new Dictionary<string, object> { { "retentionDays", 300 } } } }, ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(300, update.Settings!.Value.GetProperty("audit").GetProperty("retentionDays").GetInt32(), "settings update");
                await ExpectAsync(() => admin.UpdateSettingsAsync(new Dictionary<string, object> { { "audit", new Dictionary<string, object> { { "retentionDays", -5 } } } }, ct), 400, null, "an invalid setting").ConfigureAwait(false);
            }
        }

        private static async Task ErrorsAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                string a = await NewTenantAsync(admin, ct).ConfigureAwait(false);
                WardenUser plain = await NewUserAsync(admin.Tenant(a), ct).ConfigureAwait(false);
                SdkSuites.Assert(await admin.Tenants.ReadAsync("ten_missing", ct).ConfigureAwait(false) == null, "a missing read is null");
                WardenException notFound = await ExpectAsync(() => admin.Tenants.UpdateAsync("ten_missing", new WardenTenantRequest { Name = "x" }, ct), 404, "NotFound", "update of a missing tenant").ConfigureAwait(false);
                SdkSuites.AssertEqual(ApiErrorEnum.NotFound, notFound.ErrorType, "NotFound classification");
                SdkSuites.Assert(!String.IsNullOrEmpty(notFound.RequestId), "request ID");
                SdkSuites.Assert(notFound is PepperXException, "a PepperXException");

                using (WardenManagementClient user = Login(h, a, plain.Email!))
                {
                    WardenException forbidden = await ExpectAsync(() => user.Tenants.CreateAsync(new WardenTenantRequest { Name = "nope" }, ct), 403, null, "a plain user cannot create tenants").ConfigureAwait(false);
                    SdkSuites.AssertEqual(ApiErrorEnum.Forbidden, forbidden.ErrorType, "Forbidden classification");
                }

                await ExpectAsync(() => admin.Tenant(a).Users.CreateAsync(new WardenUserRequest { Email = plain.Email, Password = WardenHarness.UserPassword }, ct), 409, "Conflict", "a duplicate email").ConfigureAwait(false);
            }
        }

        private static async Task S3ExampleAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                // Both grants are needed: a TenantAdmin role for the user and a TenantAdmin scope for the credential.
                WardenTenantScope t = admin.Tenant(await NewTenantAsync(admin, ct).ConfigureAwait(false));
                WardenUser owner = await NewUserAsync(t, ct, isTenantAdmin: true).ConfigureAwait(false);
                await t.UserRoleAssignments.CreateAsync(new WardenUserRoleAssignmentRequest { UserId = owner.Id, RoleName = "TenantAdmin", ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
                WardenCredentialSecret key = await t.Credentials.CreateAsync(new WardenCredentialRequest { UserId = owner.Id, Name = "s3-example", AuthMode = WardenCredentialAuthModeEnum.Hybrid }, ct).ConfigureAwait(false);
                await t.CredentialScopeAssignments.CreateAsync(new WardenCredentialScopeAssignmentRequest { CredentialId = key.Credential!.Id, RoleName = "TenantAdmin", ResourceScope = WardenResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
                DateTime started = DateTime.UtcNow.AddSeconds(-5);

                using (PepperXRestClient rest = new PepperXRestClient(h.RestUrl, PepperXAuthOptions.FromAccessKey(key.Credential.AccessKey!, key.SecretKey!, t.TenantId)))
                {
                    foreach (bool virtualHosted in new[] { false, true })
                    {
                        using (System.IO.StringWriter output = new System.IO.StringWriter())
                        {
                            try
                            {
                                await PepperX.Sdk.ConsoleApp.S3Example.RunAsync(virtualHosted ? h.S3VirtualUrl : h.S3Url, key.Credential.AccessKey!, key.SecretKey!, WardenHarness.S3Region, virtualHosted, output, rest, ct).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                throw new Exception("S3 example through Warden (" + (virtualHosted ? "virtual-hosted" : "path-style") + "): " + ex.GetType().Name + ": " + ex.Message + "\nOutput:\n" + output, ex);
                            }

                            SdkSuites.Assert(output.ToString().Contains("PepperX REST read: UserMetadata owner=ada", StringComparison.Ordinal), "the REST read through Warden sees the S3 object");
                        }
                    }
                }

                // Audit filters: the two CreateBucket requests are S3 ContainerCreate records answered 200.
                WardenAuditQuery created = new WardenAuditQuery { Protocol = WardenProtocolEnum.S3, RequestType = "ContainerCreate", StatusCode = 200, FromUtc = started };
                WardenEnumerationResult<WardenAuditRecord> listed = await t.Audit.ListAsync(created, ct).ConfigureAwait(false);
                SdkSuites.Assert(listed.Objects.Count >= 2, "the GET list filters by protocol, request type, and status (" + listed.Objects.Count + " records)");
                foreach (WardenAuditRecord record in listed.Objects)
                {
                    SdkSuites.AssertEqual(WardenProtocolEnum.S3, record.Protocol, "protocol");
                    SdkSuites.AssertEqual("ContainerCreate", record.RequestType, "request type");
                    SdkSuites.AssertEqual(200, record.StatusCode, "status");
                }

                // Warden audits refusals, not every permitted request, so provoke an S3 ObjectWrite record: a PutObject by a
                // credential with no scope assignment is denied.
                WardenCredentialSecret unscoped = await t.Credentials.CreateAsync(new WardenCredentialRequest { UserId = owner.Id, Name = "s3-unscoped", AuthMode = WardenCredentialAuthModeEnum.Hybrid }, ct).ConfigureAwait(false);
                string bucket = "s3denied-" + Guid.NewGuid().ToString("N").Substring(0, 10);
                using (Amazon.S3.AmazonS3Client granted = S3Client(h, key.Credential.AccessKey!, key.SecretKey!))
                using (Amazon.S3.AmazonS3Client denied = S3Client(h, unscoped.Credential!.AccessKey!, unscoped.SecretKey!))
                {
                    await granted.PutBucketAsync(new Amazon.S3.Model.PutBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                    try
                    {
                        await denied.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = bucket, Key = "nope", ContentBody = "x" }, ct).ConfigureAwait(false);
                        throw new Exception("Assertion failed: a credential with no scope must not write");
                    }
                    catch (Amazon.S3.AmazonS3Exception ex)
                    {
                        SdkSuites.AssertEqual(System.Net.HttpStatusCode.Forbidden, ex.StatusCode, "the unscoped PutObject is 403");
                    }
                    finally
                    {
                        await granted.DeleteBucketAsync(new Amazon.S3.Model.DeleteBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
                    }
                }

                WardenEnumerationResult<WardenAuditRecord> writes = await t.Audit.EnumerateAsync(new WardenAuditQuery { Protocol = WardenProtocolEnum.S3, RequestType = "ObjectWrite", StatusCode = 403, FromUtc = started, MaxResults = 1000 }, ct).ConfigureAwait(false);
                if (writes.Objects.Count == 0)
                {
                    WardenEnumerationResult<WardenAuditRecord> all = await t.Audit.EnumerateAsync(new WardenAuditQuery { FromUtc = started, MaxResults = 1000 }, ct).ConfigureAwait(false);
                    throw new Exception("Assertion failed: enumerate filters the denied S3 ObjectWrite; records since the start: "
                        + String.Join("; ", all.Objects.Select(r => r.EventType + "/" + r.Protocol + "/" + r.RequestType + "/" + r.StatusCode)));
                }

                SdkSuites.Assert(writes.Objects.All(r => r.Protocol == WardenProtocolEnum.S3 && r.RequestType == "ObjectWrite" && r.StatusCode == 403), "only S3 ObjectWrite records answered 403");
                SdkSuites.Assert(writes.Objects.Any(r => r.CredentialId == unscoped.Credential.Id), "the denied credential's record");
                WardenEnumerationResult<WardenAuditRecord> rest200 = await t.Audit.EnumerateAsync(new WardenAuditQuery { Protocol = WardenProtocolEnum.Rest, StatusCode = 200, FromUtc = started, MaxResults = 1000 }, ct).ConfigureAwait(false);
                SdkSuites.Assert(rest200.Objects.All(r => r.Protocol == WardenProtocolEnum.Rest && r.StatusCode == 200), "the status filter holds on another protocol");

                // The typed StatusCode cannot be non-numeric, so check the server's 400 with a raw request.
                using (System.Net.Http.HttpClient http = new System.Net.Http.HttpClient())
                using (System.Net.Http.HttpRequestMessage request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, h.ManagementUrl + "/v1.0/tenants/" + t.TenantId + "/audit?statusCode=abc"))
                {
                    request.Headers.TryAddWithoutValidation("x-api-key", h.ApiKey);
                    using (System.Net.Http.HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                    {
                        SdkSuites.AssertEqual(400, (int)response.StatusCode, "a non-numeric statusCode is 400");
                    }
                }
            }
        }

        private static async Task S3SettingsAsync(WardenHarness h, CancellationToken ct)
        {
            using (WardenManagementClient admin = Admin(h))
            {
                WardenS3ProtocolSettings before = await admin.GetS3ProtocolSettingsAsync(ct).ConfigureAwait(false);
                SdkSuites.Assert(before.BaseDomains != null && before.BaseDomains.Contains(WardenHarness.S3BaseDomain), "the harness base domain");
                SdkSuites.Assert(before.Regions != null && before.Regions.Contains(WardenHarness.S3Region), "the default region");
                SdkSuites.AssertEqual("s3", before.Service, "service");
                SdkSuites.AssertEqual(true, before.PostObjectEnabled, "POST uploads on by default");
                SdkSuites.Assert(before.ClockSkewSeconds > 0 && before.MaxPresignedExpirySeconds > 0 && before.ListBufferLimitBytes > 0, "limits");

                try
                {
                    WardenSettingsUpdateResult off = await admin.UpdateS3ProtocolSettingsAsync(new WardenS3ProtocolSettings { PostObjectEnabled = false }, ct).ConfigureAwait(false);
                    SdkSuites.Assert(off.RestartRequired.Count == 0, "the S3 section applies live (restart required: " + String.Join(", ", off.RestartRequired) + ")");
                    WardenS3ProtocolSettings changed = await admin.GetS3ProtocolSettingsAsync(ct).ConfigureAwait(false);
                    SdkSuites.AssertEqual(false, changed.PostObjectEnabled, "POST uploads off");
                    SdkSuites.Assert(changed.BaseDomains!.Contains(WardenHarness.S3BaseDomain), "a partial update keeps the base domains");

                    WardenException refused = await ExpectAsync(() => admin.UpdateS3ProtocolSettingsAsync(new WardenS3ProtocolSettings { BaseDomains = new List<string> { "bad domain!" } }, ct), 400, "InvalidSettings", "a bad base domain").ConfigureAwait(false);
                    SdkSuites.Assert(refused.FieldErrors().Any(f => f.Field == "DataPlane.S3Protocol.BaseDomains"), "the field error names DataPlane.S3Protocol.BaseDomains");
                    WardenS3ProtocolSettings unchanged = await admin.GetS3ProtocolSettingsAsync(ct).ConfigureAwait(false);
                    SdkSuites.Assert(unchanged.BaseDomains!.Contains(WardenHarness.S3BaseDomain), "a refused update changes nothing");
                }
                finally
                {
                    await admin.UpdateS3ProtocolSettingsAsync(new WardenS3ProtocolSettings { PostObjectEnabled = before.PostObjectEnabled ?? true }, ct).ConfigureAwait(false);
                }

                WardenS3ProtocolSettings restored = await admin.GetS3ProtocolSettingsAsync(ct).ConfigureAwait(false);
                SdkSuites.AssertEqual(before.PostObjectEnabled, restored.PostObjectEnabled, "restored");
                List<string> overridden = await admin.GetOverriddenFieldsAsync(ct).ConfigureAwait(false);
                SdkSuites.Assert(overridden.Contains("Bootstrap.AdministratorEmail"), "the bootstrap environment variables are overridden fields");
            }
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<WardenHarness, CancellationToken, Task> body)
        {
            if (WardenHarness.Disabled) return new TestCaseDescriptor(S, caseId, displayName, _ => Task.CompletedTask, skip: true, skipReason: "PEPPERX_WARDEN_TESTS=0");
            return new TestCaseDescriptor(S, caseId, displayName, ct =>
            {
                if (_Harness == null) throw new InvalidOperationException("The Warden harness did not start: " + (_StartError?.Message ?? "unknown error"));
                return body(_Harness, ct);
            });
        }

        private static async ValueTask StartAsync(CancellationToken ct)
        {
            if (WardenHarness.Disabled) return;
            try
            {
                _Harness = await WardenHarness.StartAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _StartError = ex;
            }
        }

        private static ValueTask StopAsync(CancellationToken ct)
        {
            _Harness?.Dispose();
            _Harness = null;
            return ValueTask.CompletedTask;
        }

        private static Amazon.S3.AmazonS3Client S3Client(WardenHarness h, string accessKey, string secretKey)
        {
            Amazon.S3.AmazonS3Config config = new Amazon.S3.AmazonS3Config
            {
                ServiceURL = h.S3Url,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = WardenHarness.S3Region,
                MaxErrorRetry = 0
            };
            return new Amazon.S3.AmazonS3Client(new Amazon.Runtime.BasicAWSCredentials(accessKey, secretKey), config);
        }

        private static WardenManagementClient Admin(WardenHarness h)
        {
            return WardenManagementClient.WithApiKey(h.ManagementUrl, h.ApiKey);
        }

        private static WardenManagementClient Login(WardenHarness h, string tenantId, string email)
        {
            return new WardenManagementClient(h.ManagementUrl, PepperXAuthOptions.FromLogin(email, WardenHarness.UserPassword, tenantId));
        }

        private static async Task<string> NewTenantAsync(WardenManagementClient admin, CancellationToken ct)
        {
            WardenTenant tenant = await admin.Tenants.CreateAsync(new WardenTenantRequest { Name = Unique("tenant") }, ct).ConfigureAwait(false);
            return tenant.Id;
        }

        private static Task<WardenUser> NewUserAsync(WardenTenantScope tenant, CancellationToken ct, bool isAdmin = false, bool isTenantAdmin = false)
        {
            return tenant.Users.CreateAsync(new WardenUserRequest
            {
                Email = Unique("user") + "@warden.test",
                Password = WardenHarness.UserPassword,
                FirstName = "Test",
                LastName = "User",
                IsAdmin = isAdmin,
                IsTenantAdmin = isTenantAdmin
            }, ct);
        }

        private static string Unique(string prefix)
        {
            return prefix + "-" + Interlocked.Increment(ref _Counter) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        private static async Task<WardenException> ExpectAsync(Func<Task> action, int status, string? code, string message)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (WardenException ex)
            {
                if (status >= 0 && ex.StatusCode != status) throw new Exception("Assertion failed: " + message + " (expected status " + status + ", got " + ex.StatusCode + " " + ex.Code + ": " + ex.Message + ")");
                if (status < 0 && ex.StatusCode < 400) throw new Exception("Assertion failed: " + message + " (expected an error, got " + ex.StatusCode + ")");
                if (code != null && ex.Code != code) throw new Exception("Assertion failed: " + message + " (expected code " + code + ", got " + ex.Code + ")");
                return ex;
            }
            catch (PepperXException ex)
            {
                // The token helpers reuse the data-plane error type; wrap so callers see one type.
                if (status >= 0 && ex.StatusCode != status) throw new Exception("Assertion failed: " + message + " (expected status " + status + ", got " + ex.StatusCode + ": " + ex.Message + ")");
                if (code != null) throw new Exception("Assertion failed: " + message + " (expected a WardenException with code " + code + ")");
                return new WardenException(ex.StatusCode, null, ex.Message);
            }

            throw new Exception("Assertion failed: " + message + " (expected an error, the call succeeded)");
        }

        private static bool ThrowsArgument(Func<object> action)
        {
            try
            {
                object result = action();
                Task? task = result as Task;
                if (task != null && task.IsFaulted && task.Exception!.InnerException is ArgumentException) return true;
                return false;
            }
            catch (ArgumentException)
            {
                return true;
            }
        }

        #endregion
    }
}
