namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Settings;
    using Touchstone.Core;

    /// <summary>
    /// W15.5: the management REST API end to end on a running Warden in front of an in-process PepperX node: every
    /// route for each built-in role and admin flag, enumeration on every collection, secrets masked, settings and CORS,
    /// the first-run bootstrap, the tenant-delete 409, the tenant and user nukes, and IsAdmin and IsTenantAdmin
    /// escalation attempts.
    /// </summary>
    public static class WardenManagementSuite
    {
        private const string _SuiteId = "WardenManagement";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden management API (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Bootstrap", p + ": the first start seeds the default account, protected tenant, and administrator once; a generated password goes to a private file, never the log", _ => BootstrapAsync()),
                    new TestCaseDescriptor(_SuiteId, "BootstrapDefaults", p + ": with no bootstrap settings the administrator is admin@pepperx with password password in tenant default, flagged as default credentials; a database with the legacy ten_default tenant gets no second system tenant", _ => BootstrapDefaultsAsync()),
                    new TestCaseDescriptor(_SuiteId, "RouteMatrix", p + ": every management route answers each built-in role, admin flag, and system administrator exactly as the operation scope map and evaluator decide", _ => RouteMatrixAsync()),
                    new TestCaseDescriptor(_SuiteId, "Enumeration", p + ": every collection lists through GET and POST enumerate with paging", _ => EnumerationAsync()),
                    new TestCaseDescriptor(_SuiteId, "Secrets", p + ": password hashes, encrypted secrets, token IDs, and keys never leave the server; a credential secret is shown once", _ => SecretsAsync()),
                    new TestCaseDescriptor(_SuiteId, "Settings", p + ": settings read redacted, update partially with per-field errors, apply live or report restart, persist, and drive CORS", _ => SettingsAsync()),
                    new TestCaseDescriptor(_SuiteId, "TenantDelete", p + ": deleting a tenant with containers is refused with 409; without containers it succeeds", _ => TenantDeleteAsync()),
                    new TestCaseDescriptor(_SuiteId, "TenantNames", p + ": a tenant name another tenant has, ignoring case, is 409 Conflict on create and rename; older duplicates are warned about and audited at start (UT-11)", _ => TenantNamesAsync()),
                    new TestCaseDescriptor(_SuiteId, "TenantNuke", p + ": the tenant nuke is system-administrator only, needs confirmation, removes everything including backend containers, spares other tenants, and leaves a surviving audit record", _ => TenantNukeAsync()),
                    new TestCaseDescriptor(_SuiteId, "TenantNukeResume", p + ": a nuke that cannot delete a backend container keeps the tenant disabled, reports what remains, and completes when run again", _ => TenantNukeResumeAsync()),
                    new TestCaseDescriptor(_SuiteId, "UserNuke", p + ": the user nuke removes a user and what it owns; tenant administrators only in their tenant; protected users, the caller itself, and system administrators are refused", _ => UserNukeAsync()),
                    new TestCaseDescriptor(_SuiteId, "Escalation", p + ": IsAdmin is set only by system administrators and IsTenantAdmin by them or the tenant's administrators; RBAC roles and credentials never grant either", _ => EscalationAsync()),
                    new TestCaseDescriptor(_SuiteId, "OpenApi", p + ": the OpenAPI document lists every management route and schema without secret fields", _ => OpenApiAsync()),
                    new TestCaseDescriptor(_SuiteId, "S3Settings", p + ": S22.1: dataPlane.s3Protocol (base domains, POST uploads) reads and writes through the settings routes, saves normalized, refuses a bad domain naming the nested field, and has a described OpenAPI schema", _ => S3SettingsAsync()),
                    new TestCaseDescriptor(_SuiteId, "AuditFilters", p + ": S22.5: the audit lists filter by protocol, request type (the S3 operations' logical names), and status code, on the tenant and system routes, GET and enumerate", _ => AuditFiltersAsync())
                });
        }

        private static async Task BootstrapAsync()
        {
            WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false);
            try
            {
                FirstRunResult first = f.Server.FirstRun!;
                Check.True(first.AccountCreated && first.TenantCreated && first.AdministratorCreated, "the first start creates the account, tenant, and administrator");
                Check.True(first.GeneratedPassword == null, "no password is kept in the result");
                Tenant? tenant = await f.Server.Database!.Tenants.ReadAsync(FirstRunOptions.TenantId).ConfigureAwait(false);
                Check.True(tenant != null && tenant.IsProtected && tenant.Name == "default", "the default tenant is protected");
                Administrator? admin = await f.Server.Database.Administrators.ReadAsync(FirstRunOptions.AdministratorId).ConfigureAwait(false);
                Check.True(admin != null && admin.IsProtected && admin.Email == WardenManagementFixture.BootstrapEmail, "the administrator is protected");
                Dictionary<string, string> root = await f.LoginAsync(null, WardenManagementFixture.BootstrapEmail, WardenManagementFixture.BootstrapPassword).ConfigureAwait(false);
                ManagementAnswer tenants = await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants", root, null, 200, "the administrator lists tenants").ConfigureAwait(false);
                Check.Equal(1L, tenants.Json.GetProperty("totalRecords").GetInt64(), "one tenant");
                await f.ExpectAsync(HttpMethod.Delete, "/v1.0/tenants/" + FirstRunOptions.TenantId, root, null, 409, "the default tenant cannot be deleted").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, "/v1.0/admins/" + FirstRunOptions.AdministratorId, f.AdminKeyHeaders, null, 409, "the bootstrap administrator cannot be deleted").ConfigureAwait(false);

                await f.StopKeepingStateAsync().ConfigureAwait(false);
                WardenManagementFixture again = await WardenManagementFixture.StartAsync(null, f.DatabaseSettings, f.Node).ConfigureAwait(false);
                try
                {
                    FirstRunResult second = again.Server.FirstRun!;
                    Check.False(second.AccountCreated || second.TenantCreated || second.AdministratorCreated, "a second start creates nothing");
                    Check.Equal(1L, (await again.Server.Database!.Administrators.EnumerateAsync(new EnumerationQuery()).ConfigureAwait(false)).TotalRecords, "still one administrator");
                }
                finally
                {
                    await again.StopKeepingStateAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                await WardenTestDatabase.DropAsync(f.DatabaseSettings).ConfigureAwait(false);
                await f.Node.DisposeAsync().ConfigureAwait(false);
            }

            string file = Path.Combine(Path.GetTempPath(), "warden-bootstrap-" + Guid.NewGuid().ToString("N") + ".txt");
            await using (WardenManagementFixture g = await WardenManagementFixture.StartAsync(s =>
            {
                s.Bootstrap.AdministratorPassword = String.Empty;
                s.Bootstrap.PasswordFile = file;
            }).ConfigureAwait(false))
            {
                try
                {
                    Check.True(g.Server.FirstRun!.AdministratorCreated, "the administrator is created with a generated password");
                    Check.True(File.Exists(file), "the password file exists");
                    if (!OperatingSystem.IsWindows())
                    {
                        UnixFileMode mode = File.GetUnixFileMode(file);
                        Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode, "the password file is readable only by its owner");
                    }

                    string password = String.Empty;
                    foreach (string line in File.ReadAllLines(file))
                    {
                        if (line.StartsWith("password: ", StringComparison.Ordinal)) password = line.Substring("password: ".Length);
                    }

                    Check.True(password.Length >= 16, "a strong password was generated");
                    await g.LoginAsync(null, WardenManagementFixture.BootstrapEmail, password).ConfigureAwait(false);
                }
                finally
                {
                    if (File.Exists(file)) File.Delete(file);
                }
            }
        }

        private static async Task BootstrapDefaultsAsync()
        {
            FirstRunOptions options = new FirstRunOptions();
            Check.Equal("admin@pepperx", options.AdministratorEmail, "the default administrator email");
            Check.Equal("password", options.AdministratorPassword, "the default administrator password");
            Check.Equal("default", FirstRunOptions.TenantId, "the default tenant ID");

            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync(s => s.Bootstrap = new BootstrapSettings()).ConfigureAwait(false))
            {
                FirstRunResult first = f.Server.FirstRun!;
                Check.True(first.AdministratorCreated && first.DefaultPassword, "the administrator is created with the default password and flagged");
                Check.Equal("admin@pepperx", first.AdministratorEmail, "the administrator has the default email");
                Dictionary<string, string> root = await f.LoginAsync(null, "admin@pepperx", "password").ConfigureAwait(false);
                ManagementAnswer tenant = await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/default", root, null, 200, "the default tenant is read by its prefix-less ID").ConfigureAwait(false);
                Check.Equal("default", tenant.Get("name"), "the default tenant is named default");

                // A prefix-less tenant ID works in routes and in x-tenant-guid.
                await f.CreateUserAsync(FirstRunOptions.TenantId, "user@default.test").ConfigureAwait(false);
                Dictionary<string, string> user = await f.LoginAsync(FirstRunOptions.TenantId, "user@default.test").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/default/users", root, null, 200, "the default tenant's users are listed").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/whoami", user, null, 200, "a user of the default tenant is signed in").ConfigureAwait(false);
            }

            DatabaseSettings settings = WardenTestDatabase.NewSettings();
            try
            {
                await using (DatabaseDriverBase db = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false))
                {
                    Tenant legacy = new Tenant();
                    legacy.Id = FirstRunOptions.LegacyTenantId;
                    legacy.Name = "default";
                    legacy.IsProtected = true;
                    await db.Tenants.CreateAsync(legacy).ConfigureAwait(false);

                    FirstRunResult result = await new FirstRunSeeder(db).SeedAsync(new FirstRunOptions()).ConfigureAwait(false);
                    Check.False(result.TenantCreated, "no tenant is created beside the legacy ten_default");
                    Check.True(await db.Tenants.ReadAsync(FirstRunOptions.TenantId).ConfigureAwait(false) == null, "no tenant default exists");
                    Check.Equal(1L, (await db.Tenants.EnumerateAsync(new EnumerationQuery()).ConfigureAwait(false)).TotalRecords, "still one tenant");
                    Check.True(result.AccountCreated && result.AdministratorCreated, "the account and administrator are still created");
                }
            }
            finally
            {
                await WardenTestDatabase.DropAsync(settings).ConfigureAwait(false);
            }
        }

        private static async Task RouteMatrixAsync()
        {
            // Each principal is refused hundreds of times on purpose, which would throttle it.
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync(s => s.Audit.ThrottleRefusals = 0).ConfigureAwait(false))
            {
                DatabaseDriverBase db = f.Server.Database!;
                string a = await f.CreateTenantAsync("matrix-a").ConfigureAwait(false);
                string b = await f.CreateTenantAsync("matrix-b").ConfigureAwait(false);
                Tenant tenantA = (await db.Tenants.ReadAsync(a).ConfigureAwait(false))!;
                tenantA.IsProtected = true;
                await db.Tenants.UpdateAsync(tenantA).ConfigureAwait(false);
                FrontendContainer x = await f.CreateContainerAsync(a, "matrix-x").ConfigureAwait(false);

                Dictionary<string, Dictionary<string, string>> headers = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                Dictionary<string, RequestContext> oracle = new Dictionary<string, RequestContext>(StringComparer.Ordinal);
                headers["adminKey"] = f.AdminKeyHeaders;
                oracle["adminKey"] = WardenTestContexts.Administrator();
                headers["administrator"] = await f.LoginAsync(null, WardenManagementFixture.BootstrapEmail, WardenManagementFixture.BootstrapPassword).ConfigureAwait(false);
                oracle["administrator"] = WardenTestContexts.Administrator();

                await AddUserAsync(f, headers, oracle, "isAdminUser", b, "sys@matrix.test", true, false, null, null).ConfigureAwait(false);
                await AddUserAsync(f, headers, oracle, "tenantAdminFlag", a, "flag@matrix.test", false, true, null, null).ConfigureAwait(false);
                await AddUserAsync(f, headers, oracle, "unassigned", a, "none@matrix.test", false, false, null, null).ConfigureAwait(false);
                foreach (string role in new string[] { BuiltInRoles.TenantAdmin, BuiltInRoles.SecurityAdmin, BuiltInRoles.Auditor, BuiltInRoles.TenantMember, BuiltInRoles.Custom })
                {
                    await AddUserAsync(f, headers, oracle, role, a, role.ToLowerInvariant() + "@matrix.test", false, false, role, null).ConfigureAwait(false);
                }

                foreach (string role in new string[] { BuiltInRoles.ContainerAdmin, BuiltInRoles.Editor, BuiltInRoles.Viewer })
                {
                    await AddUserAsync(f, headers, oracle, role, a, role.ToLowerInvariant() + "@matrix.test", false, false, role, x.Id).ConfigureAwait(false);
                }

                List<string> failures = new List<string>();
                int checkedCount = 0;
                foreach (RouteTemplate route in OperationScopeMap.ManagementRoutes)
                {
                    OperationScope scope = route.Scope;
                    if (scope.Gate == OperationGateEnum.Anonymous || scope.Gate == OperationGateEnum.Authenticated) continue;
                    if (scope.RequestType == "Restart") continue;
                    string path = Fill(route.Template, a, scope.RequestType == "ContainerRelease" ? "wct_missing" : x.Id);
                    OperationScope classified = OperationScopeMap.ClassifyManagement(route.Method, path, out Dictionary<string, string>? parameters);
                    if (!Object.ReferenceEquals(classified, scope) && classified.RequestType != scope.RequestType) continue;
                    foreach (KeyValuePair<string, Dictionary<string, string>> principal in headers)
                    {
                        RequestContext context = oracle[principal.Key];
                        bool routeHasTenant = route.Template.StartsWith("/v1.0/tenants/{tenantGuid}", StringComparison.Ordinal);
                        string? home = context.Authentication.User?.TenantId;
                        context.TenantId = scope.RequestType == "TenantNuke" ? null : (routeHasTenant ? a : home);
                        string? resourceId = null;
                        if (scope.ResourceParameter != null && parameters != null && parameters.TryGetValue(scope.ResourceParameter, out string? value)) resourceId = value;
                        bool allowed;
                        if (scope.RequestType == "UserNuke") allowed = context.IsAdmin || principal.Key == "tenantAdminFlag";
                        else allowed = (await f.Server.Authorization!.AuthorizeAsync(context, scope, resourceId).ConfigureAwait(false)).IsPermitted;

                        ManagementAnswer answer = await f.SendAsync(new HttpMethod(route.Method), path, principal.Value, null).ConfigureAwait(false);
                        checkedCount++;
                        bool refused = answer.Status == 401 || answer.Status == 403 || (answer.Status == 404 && (answer.ErrorCode == AuthorizationFailure.NotFoundCode || answer.ErrorCode == "NotFound") && !allowed);
                        if (allowed && (answer.Status == 401 || answer.Status == 403))
                        {
                            failures.Add(principal.Key + " " + route.Method + " " + route.Template + ": expected allowed, got " + answer);
                        }
                        else if (!allowed && !refused)
                        {
                            failures.Add(principal.Key + " " + route.Method + " " + route.Template + ": expected refused, got " + answer);
                        }
                    }
                }

                Check.True(checkedCount > 1000, "the matrix covered " + checkedCount + " route and principal pairs");
                Check.True(failures.Count == 0, failures.Count + " mismatch(es):\n" + String.Join("\n", failures));

                // Spot checks that pin the semantics, not just the wiring.
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/users", headers["unassigned"], null, 403, "admin-class routes never fall back for an unassigned user (W5.7)").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/users", headers[BuiltInRoles.Auditor], null, 200, "an auditor lists users").ConfigureAwait(false);
                ManagementAnswer auditorCreate = await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a + "/users", headers[BuiltInRoles.Auditor], "{}", 403, "an auditor cannot create users").ConfigureAwait(false);
                Check.Equal("user:admin", auditorCreate.Json.GetProperty("details").GetProperty("requiredPermission").GetString(), "requiredPermission is camelCase resourceType:operationType");

                // Every enum in JSON is camelCase, effective-permission summaries included.
                ManagementAnswer viewerMe = await f.ExpectAsync(HttpMethod.Get, "/v1.0/whoami", headers[BuiltInRoles.Viewer], null, 200, "whoami as a viewer").ConfigureAwait(false);
                Check.Equal("user", viewerMe.Get("principalType"), "principalType camelCase: " + viewerMe.Text);
                JsonElement grant = viewerMe.Json.GetProperty("permissions")[0];
                Check.Equal("permit", grant.GetProperty("type").GetString(), "permission type camelCase: " + viewerMe.Text);
                foreach (JsonElement r in grant.GetProperty("resourceTypes").EnumerateArray()) Check.True(Char.IsLower(r.GetString()![0]), "resource types camelCase: " + viewerMe.Text);
                foreach (JsonElement o in grant.GetProperty("operationTypes").EnumerateArray()) Check.True(Char.IsLower(o.GetString()![0]), "operation types camelCase: " + viewerMe.Text);
                Check.True(Char.IsLower(grant.GetProperty("scope").GetString()![0]), "scope camelCase: " + viewerMe.Text);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/users", headers[BuiltInRoles.Viewer], null, 403, "a viewer cannot list users").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants", headers["tenantAdminFlag"], null, 403, "a tenant administrator cannot list tenants").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants", headers["isAdminUser"], null, 200, "an IsAdmin user lists tenants").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/users", headers["isAdminUser"], null, 200, "an IsAdmin user acts in another tenant").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + b + "/users", headers["tenantAdminFlag"], null, 404, "another tenant's routes are 404 for a tenant administrator").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/containers/" + x.Id, headers[BuiltInRoles.Viewer], null, 200, "a viewer reads its container").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/users", null, null, 401, "no credentials is 401").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/users", new Dictionary<string, string> { { "x-api-key", "wrong" } }, null, 401, "a wrong admin key is 401").ConfigureAwait(false);
                ManagementAnswer list = await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/containers", headers[BuiltInRoles.Viewer], null, 200, "a viewer lists containers").ConfigureAwait(false);
                Check.Equal(1, list.Json.GetProperty("objects").GetArrayLength(), "a viewer sees only its container");
            }
        }

        private static async Task AddUserAsync(WardenManagementFixture f, Dictionary<string, Dictionary<string, string>> headers, Dictionary<string, RequestContext> oracle, string key, string tenantId, string email, bool isAdmin, bool isTenantAdmin, string? role, string? resourceId)
        {
            string id = await f.CreateUserAsync(tenantId, email, isAdmin, isTenantAdmin).ConfigureAwait(false);
            if (role != null) await f.AssignAsync(tenantId, id, role, resourceId).ConfigureAwait(false);
            headers[key] = await f.LoginAsync(tenantId, email).ConfigureAwait(false);
            User user = (await f.Server.Database!.Users.ReadAsync(tenantId, id).ConfigureAwait(false))!;
            RequestContext context = WardenTestContexts.User(tenantId, id, isTenantAdmin);
            context.Authentication.User = user;
            oracle[key] = context;
        }

        private static string Fill(string template, string tenantId, string containerId)
        {
            string path = template.Replace("{tenantGuid}", tenantId, StringComparison.Ordinal).Replace("{containerGuid}", containerId, StringComparison.Ordinal);
            while (path.Contains('{'))
            {
                int start = path.IndexOf('{');
                int end = path.IndexOf('}', start);
                path = path.Substring(0, start) + "missing_" + path.Substring(start + 1, end - start - 1) + path.Substring(end + 1);
            }

            return path;
        }

        private static async Task EnumerationAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("enum-a").ConfigureAwait(false);
                List<string> users = new List<string>();
                for (int i = 0; i < 3; i++) users.Add(await f.CreateUserAsync(a, "user" + i + "@enum.test").ConfigureAwait(false));
                await f.AssignAsync(a, users[0], BuiltInRoles.Auditor).ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a + "/credentials", f.AdminKeyHeaders, "{\"userId\":\"" + users[0] + "\",\"name\":\"ci\"}", 201, "credential").ConfigureAwait(false);
                ManagementAnswer role = await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a + "/roles", f.AdminKeyHeaders, "{\"name\":\"readers\"}", 201, "role").ConfigureAwait(false);
                ManagementAnswer permission = await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a + "/permissions", f.AdminKeyHeaders, "{\"name\":\"read-users\",\"resourceTypes\":[\"user\"],\"operationTypes\":[\"read\"]}", 201, "permission").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a + "/rolepermissionmaps", f.AdminKeyHeaders, "{\"roleId\":\"" + role.Get("id") + "\",\"permissionId\":\"" + permission.Get("id") + "\"}", 201, "map").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a + "/userrolemaps", f.AdminKeyHeaders, "{\"userId\":\"" + users[1] + "\",\"roleId\":\"" + role.Get("id") + "\"}", 201, "user role map").ConfigureAwait(false);
                string credentialId = (await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants/" + a + "/credentials", f.AdminKeyHeaders, null, 200, "credentials").ConfigureAwait(false)).Json.GetProperty("objects")[0].GetProperty("id").GetString()!;
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a + "/credentialscopeassignments", f.AdminKeyHeaders, "{\"credentialId\":\"" + credentialId + "\",\"roleName\":\"Viewer\",\"resourceScope\":\"tenant\"}", 201, "credential scope").ConfigureAwait(false);
                await f.LoginAsync(a, "user1@enum.test").ConfigureAwait(false);
                await f.CreateContainerAsync(a, "enum-c").ConfigureAwait(false);
                await f.DrainHistoryAsync().ConfigureAwait(false);

                string t = "/v1.0/tenants/" + a;
                string[] collections = new string[]
                {
                    "/v1.0/accounts", "/v1.0/admins", "/v1.0/tenants", "/v1.0/audit", t + "/users", t + "/credentials", t + "/sessions", t + "/roles", t + "/permissions",
                    t + "/rolepermissionmaps", t + "/userroleassignments", t + "/userrolemaps", t + "/credentialscopeassignments", t + "/audit", t + "/containers",
                    "/v1.0/api/request-history"
                };
                foreach (string collection in collections)
                {
                    ManagementAnswer got = await f.ExpectAsync(HttpMethod.Get, collection, f.AdminKeyHeaders, null, 200, "GET " + collection).ConfigureAwait(false);
                    ManagementAnswer posted = await f.ExpectAsync(HttpMethod.Post, collection + "/enumerate", f.AdminKeyHeaders, "{\"maxResults\":5}", 200, "POST " + collection + "/enumerate").ConfigureAwait(false);
                    Check.True(got.Json.TryGetProperty("objects", out JsonElement objects) && objects.ValueKind == JsonValueKind.Array, collection + " is an EnumerationResult");
                    Check.True(got.Json.TryGetProperty("totalRecords", out _) && got.Json.TryGetProperty("endOfResults", out _), collection + " has paging fields");
                    long gotTotal = got.Json.GetProperty("totalRecords").GetInt64();
                    long postedTotal = posted.Json.GetProperty("totalRecords").GetInt64();
                    if (collection.EndsWith("/audit", StringComparison.Ordinal) || collection.EndsWith("/request-history", StringComparison.Ordinal)) Check.True(postedTotal >= gotTotal, collection + ": the POST sees at least what the GET saw (these grow as requests run)");
                    else Check.Equal(gotTotal, postedTotal, collection + ": GET and POST agree");
                    if (collection != "/v1.0/admins" && collection != "/v1.0/accounts") Check.True(got.Json.GetProperty("totalRecords").GetInt64() >= 1, collection + " lists the seeded record");
                }

                ManagementAnswer findings = await f.ExpectAsync(HttpMethod.Get, "/v1.0/containers/findings?refresh=true", f.AdminKeyHeaders, null, 200, "findings").ConfigureAwait(false);
                Check.True(findings.Json.TryGetProperty("objects", out _), "findings are an EnumerationResult");
                ManagementAnswer builtIn = await f.ExpectAsync(HttpMethod.Get, t + "/roles/builtin", f.AdminKeyHeaders, null, 200, "built-in roles").ConfigureAwait(false);
                Check.True(builtIn.Json.GetArrayLength() >= 8, "eight built-in roles");

                ManagementAnswer page = await f.ExpectAsync(HttpMethod.Get, t + "/users?maxResults=2", f.AdminKeyHeaders, null, 200, "first page").ConfigureAwait(false);
                Check.Equal(2, page.Json.GetProperty("objects").GetArrayLength(), "two per page");
                Check.False(page.Json.GetProperty("endOfResults").GetBoolean(), "more to come");
                string token = page.Json.GetProperty("continuationToken").GetString()!;
                ManagementAnswer next = await f.ExpectAsync(HttpMethod.Get, t + "/users?maxResults=2&continuationToken=" + Uri.EscapeDataString(token), f.AdminKeyHeaders, null, 200, "second page").ConfigureAwait(false);
                Check.Equal(1, next.Json.GetProperty("objects").GetArrayLength(), "the third user on page two");
                ManagementAnswer filtered = await f.ExpectAsync(HttpMethod.Get, t + "/userroleassignments?userId=" + users[0], f.AdminKeyHeaders, null, 200, "filtered assignments").ConfigureAwait(false);
                Check.Equal(1L, filtered.Json.GetProperty("totalRecords").GetInt64(), "the user filter");
                await f.ExpectAsync(HttpMethod.Get, t + "/users?ordering=Sideways", f.AdminKeyHeaders, null, 400, "a bad ordering is 400").ConfigureAwait(false);
            }
        }

        private static async Task SecretsAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("secrets-a").ConfigureAwait(false);
                string user = await f.CreateUserAsync(a, "owner@secrets.test").ConfigureAwait(false);
                await f.LoginAsync(a, "owner@secrets.test").ConfigureAwait(false);
                ManagementAnswer created = await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a + "/credentials", f.AdminKeyHeaders, "{\"userId\":\"" + user + "\",\"name\":\"deploy\"}", 201, "credential created").ConfigureAwait(false);
                string secret = created.Json.GetProperty("secretKey").GetString()!;
                string accessKey = created.Json.GetProperty("credential").GetProperty("accessKey").GetString()!;
                string credentialId = created.Json.GetProperty("credential").GetProperty("id").GetString()!;
                Check.True(secret.StartsWith("secret_", StringComparison.Ordinal), "the secret is shown on create");

                List<string> bodies = new List<string>();
                string t = "/v1.0/tenants/" + a;
                foreach (string path in new string[] { t + "/users", t + "/users/" + user, t + "/credentials", t + "/credentials/" + credentialId, t + "/sessions", "/v1.0/admins", "/v1.0/settings" })
                {
                    bodies.Add((await f.ExpectAsync(HttpMethod.Get, path, f.AdminKeyHeaders, null, 200, "GET " + path).ConfigureAwait(false)).Text);
                }

                foreach (string body in bodies)
                {
                    foreach (string field in new string[] { "passwordHash", "passwordSalt", "secretKeyEncrypted", "tokenId", WardenManagementFixture.Password, WardenManagementFixture.BootstrapPassword, WardenManagementFixture.AdminKey, secret, f.Settings.Auth.TokenEncryptionKey ?? "~no-token-key~", f.Settings.Auth.SecretEncryptionKey ?? "~no-secret-key~" })
                    {
                        Check.False(body.Contains(field, StringComparison.Ordinal), "no " + (field.Length > 20 ? "secret value" : field) + " in a response");
                    }
                }

                Check.True(bodies[3].Contains(accessKey, StringComparison.Ordinal), "the access key (an identifier) is shown");
                Check.True(bodies[6].Contains("[redacted]", StringComparison.Ordinal), "settings redact secrets");

                ManagementAnswer rotated = await f.ExpectAsync(HttpMethod.Post, t + "/credentials/" + credentialId + "/rotate", f.AdminKeyHeaders, null, 200, "rotated").ConfigureAwait(false);
                string fresh = rotated.Json.GetProperty("secretKey").GetString()!;
                Check.True(fresh != secret, "rotation shows a new secret once");
                Dictionary<string, string> keyHeaders = new Dictionary<string, string> { { "x-access-key", accessKey }, { "x-secret-key", secret } };
                await f.ExpectAsync(HttpMethod.Get, t + "/containers", keyHeaders, null, 401, "the old secret no longer works").ConfigureAwait(false);
                keyHeaders["x-secret-key"] = fresh;
                ManagementAnswer withKey = await f.SendAsync(HttpMethod.Get, t + "/containers", keyHeaders).ConfigureAwait(false);
                Check.True(withKey.Status != 401, "the new secret authenticates: " + withKey);
            }
        }

        private static async Task SettingsAsync()
        {
            string file = Path.Combine(Path.GetTempPath(), "warden-settings-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
                {
                    f.Server.ManagementRoutes!.SettingsFilePath = file;
                    ManagementAnswer read = await f.ExpectAsync(HttpMethod.Get, "/v1.0/settings", f.AdminKeyHeaders, null, 200, "settings read").ConfigureAwait(false);
                    JsonElement s = read.Json;
                    Check.Equal("[redacted]", s.GetProperty("auth").GetProperty("tokenEncryptionKey").GetString(), "token key redacted");
                    Check.Equal("[redacted]", s.GetProperty("auth").GetProperty("adminApiKeys")[0].GetString(), "admin keys redacted");
                    Check.Equal("[redacted]", s.GetProperty("bootstrap").GetProperty("administratorPassword").GetString(), "bootstrap password redacted");
                    Check.True(s.TryGetProperty("overriddenFields", out JsonElement overridden) && overridden.ValueKind == JsonValueKind.Array, "overridden fields listed");

                    // Sending the redacted document back changes nothing secret.
                    ManagementAnswer roundTrip = await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, read.Text, 200, "the GET answer can be sent back").ConfigureAwait(false);
                    Check.Equal(0, roundTrip.Json.GetProperty("restartRequired").GetArrayLength(), "an unchanged document changes nothing");
                    await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants", f.AdminKeyHeaders, null, 200, "the admin key still works after the round trip").ConfigureAwait(false);

                    ManagementAnswer live = await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "{\"audit\":{\"retentionDays\":100},\"management\":{\"port\":" + WardenTestPorts.Free() + "}}", 200, "partial update").ConfigureAwait(false);
                    List<string> applied = Strings(live.Json.GetProperty("appliedLive"));
                    List<string> restart = Strings(live.Json.GetProperty("restartRequired"));
                    Check.True(applied.Contains("Audit.RetentionDays"), "retention applies live: " + String.Join(",", applied));
                    Check.True(restart.Contains("Management.Port"), "the port needs a restart: " + String.Join(",", restart));
                    Check.Equal(100, f.Settings.Audit.RetentionDays, "the running settings changed");
                    Check.True(live.Json.GetProperty("persisted").GetBoolean(), "saved");
                    Check.True(File.ReadAllText(file).Contains("\"retentionDays\": 100", StringComparison.Ordinal), "the file has the new value");
                    Check.False(File.ReadAllText(file).Contains("[redacted]", StringComparison.Ordinal), "the file never stores the redaction marker");

                    // Undoing a change that waits for a restart: the running value did not change, but the file must.
                    int runningPort = f.Settings.Management.Port;
                    ManagementAnswer undo = await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "{\"management\":{\"port\":" + runningPort + "}}", 200, "undo the port change").ConfigureAwait(false);
                    Check.True(undo.Json.GetProperty("persisted").GetBoolean(), "the undo is saved: " + undo.Text);
                    Check.True(File.ReadAllText(file).Contains("\"port\": " + runningPort, StringComparison.Ordinal), "the file has the running port again, so a restart keeps it");
                    ManagementAnswer same = await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "{\"management\":{\"port\":" + runningPort + "}}", 200, "the same value again").ConfigureAwait(false);
                    Check.False(same.Json.GetProperty("persisted").GetBoolean(), "a value the file already has is not written again");

                    // The NFS and SMB listeners read their settings when they start, and a port of another listener would keep Warden from starting.
                    ManagementAnswer smb = await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "{\"dataPlane\":{\"smb\":{\"enabled\":true,\"port\":" + WardenTestPorts.Free() + ",\"serverHostnames\":[\"files.example\"]}}}", 200, "SMB turned on").ConfigureAwait(false);
                    List<string> waiting = Strings(smb.Json.GetProperty("restartRequired"));
                    Check.True(waiting.Contains("DataPlane.Smb.Enabled") && waiting.Contains("DataPlane.Smb.Port"), "SMB waits for a restart: " + smb.Text);
                    Check.True(Strings(smb.Json.GetProperty("appliedLive")).Contains("DataPlane.Smb.ServerHostnames"), "the host names apply live: " + smb.Text);
                    ManagementAnswer clash = await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "{\"dataPlane\":{\"smb\":{\"enabled\":true,\"port\":" + runningPort + "}}}", 400, "a port of another listener is refused").ConfigureAwait(false);
                    Check.True(clash.Text.Contains("DataPlane.Smb.Port " + runningPort + " is already used by Management.Port", StringComparison.Ordinal), "the answer names both: " + clash.Text);
                    ManagementAnswer both = await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "{\"dataPlane\":{\"nfs\":{\"enabled\":true},\"smb\":{\"enabled\":true,\"port\":2049}}}", 400, "NFS and SMB on one port are refused").ConfigureAwait(false);
                    Check.True(both.Text.Contains("DataPlane.Smb.Port 2049 is already used by DataPlane.Nfs.Port", StringComparison.Ordinal), "the answer names both: " + both.Text);
                    ManagementAnswer tls = await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "{\"dataPlane\":{\"nfs\":{\"enabled\":true,\"requireTls\":true}}}", 400, "TLS without a certificate is refused").ConfigureAwait(false);
                    Check.True(tls.Text.Contains("DataPlane.Nfs.PemCertificateFile", StringComparison.Ordinal), "the answer names the certificate: " + tls.Text);

                    ManagementAnswer invalid = await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "{\"audit\":{\"retentionDays\":0}}", 400, "an invalid value is refused").ConfigureAwait(false);
                    Check.Equal("InvalidSettings", invalid.ErrorCode, "error code");
                    Check.True(invalid.Json.GetProperty("details")[0].GetProperty("field").GetString()!.StartsWith("Audit", StringComparison.Ordinal), "the field is named: " + invalid.Text);
                    Check.False(invalid.Text.Contains("(Parameter", StringComparison.Ordinal), "no .NET parameter suffix in the message: " + invalid.Text);
                    Check.Equal(100, f.Settings.Audit.RetentionDays, "nothing changed");
                    await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "{\"auth\":{\"tokenEncryptionKey\":\"short\"}}", 400, "a bad key is refused").ConfigureAwait(false);
                    await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "[1]", 400, "a body that is not an object is refused").ConfigureAwait(false);

                    // CORS: "*" by default, then an allow-list applied live.
                    Dictionary<string, string> preflight = new Dictionary<string, string> { { "Origin", "http://127.0.0.1:5173" }, { "Access-Control-Request-Method", "PUT" }, { "Access-Control-Request-Headers", "authorization, content-type" } };
                    ManagementAnswer star = await f.SendAsync(HttpMethod.Options, "/v1.0/tenants", preflight).ConfigureAwait(false);
                    Check.Equal(204, star.Status, "preflight answered");
                    Check.Equal("*", star.Headers.GetValueOrDefault("Access-Control-Allow-Origin"), "any origin by default");
                    Check.True((star.Headers.GetValueOrDefault("Access-Control-Allow-Methods") ?? String.Empty).Contains("PUT", StringComparison.Ordinal), "methods listed");
                    ManagementAnswer document = await f.SendAsync(HttpMethod.Get, "/openapi.json", new Dictionary<string, string> { { "Origin", "http://127.0.0.1:5173" } }).ConfigureAwait(false);
                    Check.Equal(200, document.Status, "OpenAPI document served");
                    Check.Equal("*", document.Headers.GetValueOrDefault("Access-Control-Allow-Origin"), "the OpenAPI document sends Access-Control-Allow-Origin once");
                    ManagementAnswer tenants = await f.SendAsync(HttpMethod.Get, "/v1.0/tenants", new Dictionary<string, string>(f.AdminKeyHeaders) { { "Origin", "http://127.0.0.1:5173" } }).ConfigureAwait(false);
                    Check.Equal("*", tenants.Headers.GetValueOrDefault("Access-Control-Allow-Origin"), "other answers keep their CORS header");
                    Check.True((tenants.Headers.GetValueOrDefault("Access-Control-Expose-Headers") ?? String.Empty).Contains("Retry-After", StringComparison.Ordinal), "and their exposed headers");
                    await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "{\"management\":{\"corsOrigins\":[\"http://127.0.0.1:5173\"]}}", 200, "allow-list set").ConfigureAwait(false);
                    ManagementAnswer echoed = await f.SendAsync(HttpMethod.Options, "/v1.0/tenants", preflight).ConfigureAwait(false);
                    Check.Equal(204, echoed.Status, "an allowed origin passes the preflight");
                    Check.Equal("http://127.0.0.1:5173", echoed.Headers.GetValueOrDefault("Access-Control-Allow-Origin"), "the origin is echoed");
                    Check.True((echoed.Headers.GetValueOrDefault("Vary") ?? String.Empty).Contains("Origin", StringComparison.Ordinal), "Vary: Origin");
                    preflight["Origin"] = "http://127.0.0.1:6666";
                    ManagementAnswer refused = await f.SendAsync(HttpMethod.Options, "/v1.0/tenants", preflight).ConfigureAwait(false);
                    Check.Equal(403, refused.Status, "another origin fails the preflight");
                    Check.False(refused.Headers.ContainsKey("Access-Control-Allow-Origin"), "and gets no CORS header");
                    Dictionary<string, string> simple = new Dictionary<string, string>(f.AdminKeyHeaders) { { "Origin", "http://127.0.0.1:6666" } };
                    ManagementAnswer plain = await f.ExpectAsync(HttpMethod.Get, "/v1.0/tenants", simple, null, 200, "a request from another origin still runs").ConfigureAwait(false);
                    Check.False(plain.Headers.ContainsKey("Access-Control-Allow-Origin"), "without a CORS header the browser refuses it");

                    Dictionary<string, string> tenantAdmin = await TenantAdminAsync(f).ConfigureAwait(false);
                    await f.ExpectAsync(HttpMethod.Get, "/v1.0/settings", tenantAdmin, null, 403, "settings are for system administrators").ConfigureAwait(false);
                    await f.ExpectAsync(HttpMethod.Post, "/v1.0/restart", tenantAdmin, null, 403, "so is restart").ConfigureAwait(false);
                    await f.ExpectAsync(HttpMethod.Post, "/v1.0/restart", f.AdminKeyHeaders, null, 202, "restart accepted").ConfigureAwait(false);
                    DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                    while (!f.Server.RestartRequested && DateTime.UtcNow < deadline) await Task.Delay(50).ConfigureAwait(false);
                    Check.True(f.Server.RestartRequested, "the server stops for a restart");
                }
            }
            finally
            {
                if (File.Exists(file)) File.Delete(file);
            }
        }

        private static async Task<Dictionary<string, string>> TenantAdminAsync(WardenManagementFixture f)
        {
            string tenant = await f.CreateTenantAsync("ta-" + Guid.NewGuid().ToString("N").Substring(0, 8)).ConfigureAwait(false);
            string email = "ta" + Guid.NewGuid().ToString("N").Substring(0, 6) + "@example.test";
            await f.CreateUserAsync(tenant, email, false, true).ConfigureAwait(false);
            return await f.LoginAsync(tenant, email).ConfigureAwait(false);
        }

        private static List<string> Parameters(JsonElement paths, string path, string method)
        {
            List<string> names = new List<string>();
            JsonElement operation = paths.GetProperty(path).GetProperty(method);
            if (!operation.TryGetProperty("parameters", out JsonElement parameters)) return names;
            foreach (JsonElement parameter in parameters.EnumerateArray()) names.Add(parameter.GetProperty("name").GetString() ?? String.Empty);
            return names;
        }

        private static List<string> Strings(JsonElement array)
        {
            List<string> values = new List<string>();
            foreach (JsonElement item in array.EnumerateArray()) values.Add(item.GetString() ?? String.Empty);
            return values;
        }

        private static async Task TenantDeleteAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("delete-a").ConfigureAwait(false);
                await f.CreateUserAsync(a, "member@delete.test").ConfigureAwait(false);
                FrontendContainer c = await f.CreateContainerAsync(a, "keep-me").ConfigureAwait(false);
                ManagementAnswer refused = await f.ExpectAsync(HttpMethod.Delete, "/v1.0/tenants/" + a, f.AdminKeyHeaders, null, 409, "a tenant with containers is not deleted").ConfigureAwait(false);
                Check.Equal("TenantHasContainers", refused.ErrorCode, "error code");
                Check.Equal(1L, refused.Json.GetProperty("details").GetProperty("containerCount").GetInt64(), "the count is reported");
                Check.NotNull(await f.Server.Database!.Tenants.ReadAsync(a).ConfigureAwait(false), "the tenant is still there");

                // Adopt and release by a caller that is not a system administrator answer the standard denial body.
                await f.CreateUserAsync(a, "owner@delete.test", false, true).ConfigureAwait(false);
                Dictionary<string, string> owner = await f.LoginAsync(a, "owner@delete.test").ConfigureAwait(false);
                ManagementAnswer release = await f.ExpectAsync(HttpMethod.Post, "/v1.0/tenants/" + a + "/containers/" + c.Id + "/release", owner, null, 403, "a tenant administrator cannot release").ConfigureAwait(false);
                Check.Equal("AuthorizationDenied", release.ErrorCode, "release denial code: " + release.Text);
                Check.True(release.Json.GetProperty("details").TryGetProperty("requiredPermission", out JsonElement _), "release denial details: " + release.Text);
                Check.True(!String.IsNullOrEmpty(release.Get("requestId")), "release denial carries the request ID");
                ManagementAnswer adopt = await f.ExpectAsync(HttpMethod.Post, "/v1.0/tenants/" + a + "/containers/adopt", owner, "{\"backendName\":\"someone-else\",\"name\":\"taken\"}", 403, "a tenant administrator cannot adopt").ConfigureAwait(false);
                Check.Equal("AuthorizationDenied", adopt.ErrorCode, "adopt denial code: " + adopt.Text);
                Check.Equal("ContainerAdopt", adopt.Json.GetProperty("details").GetProperty("requestType").GetString(), "adopt denial names the request type: " + adopt.Text);

                await f.ExpectAsync(HttpMethod.Post, "/v1.0/tenants/" + a + "/containers/" + c.Id + "/release", f.AdminKeyHeaders, null, 204, "released").ConfigureAwait(false);
                Check.True((await f.Backend.Inner.ExistsAsync(c.BackendName).ConfigureAwait(false)).IsSuccess, "a release keeps the backend container");
                await f.ExpectAsync(HttpMethod.Delete, "/v1.0/tenants/" + a, f.AdminKeyHeaders, null, 204, "without containers the tenant is deleted").ConfigureAwait(false);
                Check.True(await f.Server.Database.Tenants.ReadAsync(a).ConfigureAwait(false) == null, "gone");
                Check.Equal(0L, (await f.Server.Database.Users.EnumerateAsync(a, new EnumerationQuery()).ConfigureAwait(false)).TotalRecords, "its users went with it");
                await f.Backend.Inner.DeleteAsync(c.BackendName, true).ConfigureAwait(false);
            }
        }

        private static async Task TenantNamesAsync()
        {
            WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false);
            bool stopped = false;
            try
            {
                string a = await f.CreateTenantAsync("Names-A").ConfigureAwait(false);
                string b = await f.CreateTenantAsync("names-b").ConfigureAwait(false);
                ManagementAnswer same = await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants", f.AdminKeyHeaders, "{\"name\":\"Names-A\"}", 409, "a duplicate name is refused").ConfigureAwait(false);
                Check.Equal("Conflict", same.ErrorCode, "error code: " + same.Text);
                ManagementAnswer cased = await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants", f.AdminKeyHeaders, "{\"name\":\"NAMES-a\"}", 409, "a different case is refused").ConfigureAwait(false);
                Check.Equal("Conflict", cased.ErrorCode, "error code: " + cased.Text);
                ManagementAnswer rename = await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + b, f.AdminKeyHeaders, "{\"name\":\"names-a\"}", 409, "a rename to another tenant's name is refused").ConfigureAwait(false);
                Check.Equal("Conflict", rename.ErrorCode, "error code: " + rename.Text);
                ManagementAnswer own = await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + a, f.AdminKeyHeaders, "{\"name\":\"NAMES-A\"}", 200, "a tenant may change the case of its own name").ConfigureAwait(false);
                Check.Equal("NAMES-A", own.Get("name"), "renamed");
                await f.ExpectAsync(HttpMethod.Put, "/v1.0/tenants", f.AdminKeyHeaders, "{\"name\":\"names-c\"}", 201, "an unused name is accepted").ConfigureAwait(false);
                ManagementAnswer doc = await f.ExpectAsync(HttpMethod.Get, "/openapi.json", null, null, 200, "OpenAPI document").ConfigureAwait(false);
                Check.True(doc.Text.Contains("Tenant names are unique ignoring case", StringComparison.Ordinal), "the OpenAPI document states the rule");

                // Duplicates from before names were unique: written through the data layer, then a restart.
                DatabaseDriverBase db = f.Server.Database!;
                Tenant oldA = await db.Tenants.CreateAsync(new Tenant { Name = "Legacy" }).ConfigureAwait(false);
                Tenant oldB = await db.Tenants.CreateAsync(new Tenant { Name = "legacy" }).ConfigureAwait(false);
                await f.StopKeepingStateAsync().ConfigureAwait(false);
                stopped = true;
                WardenManagementFixture again = await WardenManagementFixture.StartAsync(null, f.DatabaseSettings, f.Node).ConfigureAwait(false);
                try
                {
                    AuditFilter filter = new AuditFilter();
                    filter.EventTypes = new List<AuditEventTypeEnum> { AuditEventTypeEnum.ConfigurationWarning };
                    EnumerationResult<AuditRecord> page = await again.Server.Audit!.EnumerateSystemAsync(filter, null).ConfigureAwait(false);
                    List<string> descriptions = page.Objects.ConvertAll(r => r.StatusDescription ?? String.Empty);
                    string all = String.Join(" | ", descriptions);
                    List<string> named = descriptions.FindAll(d => d.Contains("share the name", StringComparison.Ordinal));
                    Check.Equal(1, named.Count, "one ConfigurationWarning for the duplicated name: " + all);
                    Check.True(named[0].Contains(oldA.Id, StringComparison.Ordinal) && named[0].Contains(oldB.Id, StringComparison.Ordinal), "it names both tenants: " + named[0]);
                    Check.NotNull(await again.Server.Database!.Tenants.ReadAsync(oldA.Id).ConfigureAwait(false), "the duplicates are left as they are");
                    Check.NotNull(await again.Server.Database.Tenants.ReadAsync(oldB.Id).ConfigureAwait(false), "both of them");
                    await again.ExpectAsync(HttpMethod.Put, "/v1.0/tenants", again.AdminKeyHeaders, "{\"name\":\"LEGACY\"}", 409, "a third copy is refused").ConfigureAwait(false);
                }
                finally
                {
                    await again.StopKeepingStateAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                if (!stopped)
                {
                    await f.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    await WardenTestDatabase.DropAsync(f.DatabaseSettings).ConfigureAwait(false);
                    await f.Node.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task TenantNukeAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                DatabaseDriverBase db = f.Server.Database!;
                string keep = await f.CreateTenantAsync("nuke-keep").ConfigureAwait(false);
                string keepUser = await f.CreateUserAsync(keep, "keeper@nuke.test").ConfigureAwait(false);
                FrontendContainer kept = await f.CreateContainerAsync(keep, "kept").ConfigureAwait(false);

                string n = await f.CreateTenantAsync("nuke-me").ConfigureAwait(false);
                string t = "/v1.0/tenants/" + n;
                string admin = await f.CreateUserAsync(n, "admin@nuke.test", false, true).ConfigureAwait(false);
                string roleAdmin = await f.CreateUserAsync(n, "roleadmin@nuke.test").ConfigureAwait(false);
                await f.AssignAsync(n, roleAdmin, BuiltInRoles.TenantAdmin).ConfigureAwait(false);
                ManagementAnswer credential = await f.ExpectAsync(HttpMethod.Put, t + "/credentials", f.AdminKeyHeaders, "{\"userId\":\"" + roleAdmin + "\",\"name\":\"ci\"}", 201, "credential").ConfigureAwait(false);
                string credentialId = credential.Json.GetProperty("credential").GetProperty("id").GetString()!;
                await f.ExpectAsync(HttpMethod.Put, t + "/credentialscopeassignments", f.AdminKeyHeaders, "{\"credentialId\":\"" + credentialId + "\",\"roleName\":\"Viewer\",\"resourceScope\":\"tenant\"}", 201, "credential scope").ConfigureAwait(false);
                ManagementAnswer role = await f.ExpectAsync(HttpMethod.Put, t + "/roles", f.AdminKeyHeaders, "{\"name\":\"custom\"}", 201, "role").ConfigureAwait(false);
                ManagementAnswer permission = await f.ExpectAsync(HttpMethod.Put, t + "/permissions", f.AdminKeyHeaders, "{\"name\":\"p\",\"resourceTypes\":[\"container\"],\"operationTypes\":[\"read\"]}", 201, "permission").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/rolepermissionmaps", f.AdminKeyHeaders, "{\"roleId\":\"" + role.Get("id") + "\",\"permissionId\":\"" + permission.Get("id") + "\"}", 201, "map").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/userrolemaps", f.AdminKeyHeaders, "{\"userId\":\"" + admin + "\",\"roleId\":\"" + role.Get("id") + "\"}", 201, "user role map").ConfigureAwait(false);
                FrontendContainer c1 = await f.CreateContainerAsync(n, "doomed-one").ConfigureAwait(false);
                FrontendContainer c2 = await f.CreateContainerAsync(n, "doomed-two").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/containers/" + c1.Id + "/resp-index", f.AdminKeyHeaders, "{\"index\":3}", 200, "resp index").ConfigureAwait(false);
                Dictionary<string, string> tenantAdmin = await f.LoginAsync(n, "admin@nuke.test").ConfigureAwait(false);
                Dictionary<string, string> rbacAdmin = await f.LoginAsync(n, "roleadmin@nuke.test").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, t + "/users", tenantAdmin, null, 200, "request history for the tenant").ConfigureAwait(false);
                await f.DrainHistoryAsync().ConfigureAwait(false);
                Check.True((await db.RequestHistory.EnumerateAsync(n, new RequestHistoryFilter(), new EnumerationQuery()).ConfigureAwait(false)).TotalRecords > 0, "the tenant has request history");
                Check.True((await db.AuditRecords.EnumerateAsync(n, null, new EnumerationQuery()).ConfigureAwait(false)).TotalRecords > 0, "the tenant has audit records");

                ManagementAnswer byTenantAdmin = await f.ExpectAsync(HttpMethod.Delete, t + "/nuke?confirm=" + n, tenantAdmin, null, 403, "a tenant administrator cannot nuke its tenant").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, t + "/nuke?confirm=" + n, rbacAdmin, null, 403, "nor can the TenantAdmin role").ConfigureAwait(false);
                Dictionary<string, string> outsider = await TenantAdminAsync(f).ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, t + "/nuke?confirm=" + n, outsider, null, 404, "another tenant's administrator gets 404").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, t + "/nuke", f.AdminKeyHeaders, null, 400, "confirmation required").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, t + "/nuke?confirm=" + keep, f.AdminKeyHeaders, null, 400, "the confirmation must name this tenant").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, "/v1.0/tenants/" + FirstRunOptions.TenantId + "/nuke?confirm=" + FirstRunOptions.TenantId, f.AdminKeyHeaders, null, 409, "a protected tenant is refused").ConfigureAwait(false);
                Check.NotNull(await db.Tenants.ReadAsync(n).ConfigureAwait(false), "nothing happened yet");
                await f.DrainHistoryAsync().ConfigureAwait(false);

                ManagementAnswer nuked = await f.ExpectAsync(HttpMethod.Delete, t + "/nuke", f.AdminKeyHeaders, "{\"confirm\":\"" + n + "\"}", 200, "nuked with a body confirmation").ConfigureAwait(false);
                JsonElement result = nuked.Json;
                Check.True(result.GetProperty("completed").GetBoolean(), "completed");
                Check.Equal(2, result.GetProperty("containersDeleted").GetInt32(), "two containers");
                Check.Equal(1, result.GetProperty("respIndexesDeleted").GetInt32(), "one RESP index");
                Check.Equal(2, result.GetProperty("usersDeleted").GetInt32(), "two users");
                Check.Equal(1, result.GetProperty("credentialsDeleted").GetInt32(), "one credential");
                Check.True(result.GetProperty("sessionsDeleted").GetInt32() >= 2, "the sessions");
                Check.Equal(1, result.GetProperty("rolesDeleted").GetInt32(), "one role");
                Check.Equal(1, result.GetProperty("permissionsDeleted").GetInt32(), "one permission");
                Check.Equal(1, result.GetProperty("rolePermissionMapsDeleted").GetInt32(), "one map");
                Check.Equal(1, result.GetProperty("userRoleAssignmentsDeleted").GetInt32(), "one assignment");
                Check.Equal(1, result.GetProperty("userRoleMapsDeleted").GetInt32(), "one user role map");
                Check.Equal(1, result.GetProperty("credentialScopeAssignmentsDeleted").GetInt32(), "one credential scope");
                Check.True(result.GetProperty("requestHistoryDeleted").GetInt64() > 0, "request history");
                Check.True(result.GetProperty("auditRecordsDeleted").GetInt64() > 0, "audit records");
                string auditId = result.GetProperty("auditRecordId").GetString()!;

                Check.True(await db.Tenants.ReadAsync(n).ConfigureAwait(false) == null, "the tenant is gone");
                EnumerationQuery all = new EnumerationQuery();
                Check.Equal(0L, (await db.Users.EnumerateAsync(n, all).ConfigureAwait(false)).TotalRecords, "users");
                Check.Equal(0L, (await db.Credentials.EnumerateAsync(n, all).ConfigureAwait(false)).TotalRecords, "credentials");
                Check.Equal(0L, (await db.Sessions.EnumerateAsync(n, all).ConfigureAwait(false)).TotalRecords, "sessions");
                Check.Equal(0L, (await db.Roles.EnumerateAsync(n, all).ConfigureAwait(false)).TotalRecords, "roles");
                Check.Equal(0L, (await db.Permissions.EnumerateAsync(n, all).ConfigureAwait(false)).TotalRecords, "permissions");
                Check.Equal(0L, (await db.RolePermissionMaps.EnumerateAsync(n, all).ConfigureAwait(false)).TotalRecords, "maps");
                Check.Equal(0L, (await db.UserRoleAssignments.EnumerateAsync(n, all).ConfigureAwait(false)).TotalRecords, "assignments");
                Check.Equal(0L, (await db.UserRoleMaps.EnumerateAsync(n, all).ConfigureAwait(false)).TotalRecords, "user role maps");
                Check.Equal(0L, (await db.CredentialScopeAssignments.EnumerateAsync(n, all).ConfigureAwait(false)).TotalRecords, "credential scopes");
                Check.Equal(0L, (await db.Containers.EnumerateAsync(n, all).ConfigureAwait(false)).TotalRecords, "container mappings");
                Check.Equal(0, (await db.ContainerRespIndexes.ListAsync(n).ConfigureAwait(false)).Count, "RESP index mappings");
                await f.DrainHistoryAsync().ConfigureAwait(false);
                EnumerationResult<RequestHistoryEntry> leftover = await db.RequestHistory.EnumerateAsync(n, new RequestHistoryFilter(), new EnumerationQuery()).ConfigureAwait(false);
                Check.Equal(0L, leftover.TotalRecords, "request history: " + (leftover.Objects.Count > 0 ? leftover.Objects[0].Method + " " + leftover.Objects[0].Path : String.Empty));
                Check.Equal(0L, (await db.AuditRecords.EnumerateAsync(n, null, new EnumerationQuery()).ConfigureAwait(false)).TotalRecords, "tenant audit records");
                foreach (FrontendContainer c in new FrontendContainer[] { c1, c2 })
                {
                    Check.Equal(BackendOutcomeEnum.NotFound, (await f.Backend.Inner.ExistsAsync(c.BackendName).ConfigureAwait(false)).Outcome, "backend container " + c.BackendName + " deleted in PepperX");
                }

                await f.ExpectAsync(HttpMethod.Get, t + "/users", tenantAdmin, null, 401, "the nuked tenant's tokens no longer work").ConfigureAwait(false);

                Check.NotNull(await db.Tenants.ReadAsync(keep).ConfigureAwait(false), "the other tenant is intact");
                Check.NotNull(await db.Users.ReadAsync(keep, keepUser).ConfigureAwait(false), "its user is intact");
                Check.NotNull(await db.Containers.ReadAsync(keep, kept.Id).ConfigureAwait(false), "its container mapping is intact");
                Check.True((await f.Backend.Inner.ExistsAsync(kept.BackendName).ConfigureAwait(false)).IsSuccess, "its backend container is intact");

                ManagementAnswer survivor = await f.ExpectAsync(HttpMethod.Get, "/v1.0/audit/" + auditId, f.AdminKeyHeaders, null, 200, "the nuke's audit record survives").ConfigureAwait(false);
                Check.Equal("tenantNuked", survivor.Get("eventType"), "event type");
                Check.Equal(n, survivor.Get("resourceId"), "names the tenant");
                Check.True((survivor.Get("statusDescription") ?? String.Empty).Contains("containers 2", StringComparison.Ordinal), "carries the counts: " + survivor.Get("statusDescription"));
                ManagementAnswer listed = await f.ExpectAsync(HttpMethod.Get, "/v1.0/audit?eventType=TenantNuked", f.AdminKeyHeaders, null, 200, "listed").ConfigureAwait(false);
                Check.Equal(1L, listed.Json.GetProperty("totalRecords").GetInt64(), "exactly one nuke record");

                await f.ExpectAsync(HttpMethod.Delete, t + "/nuke?confirm=" + n, f.AdminKeyHeaders, null, 404, "a second nuke finds nothing").ConfigureAwait(false);
                Dictionary<string, string> root = await f.LoginAsync(null, WardenManagementFixture.BootstrapEmail, WardenManagementFixture.BootstrapPassword).ConfigureAwait(false);
                string other = await f.CreateTenantAsync("nuke-by-root").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, "/v1.0/tenants/" + other + "/nuke?confirm=" + other, root, null, 200, "an Administrator principal may nuke").ConfigureAwait(false);
                string sysTenant = await f.CreateTenantAsync("nuke-sys").ConfigureAwait(false);
                await f.CreateUserAsync(sysTenant, "sys@nuke.test", true).ConfigureAwait(false);
                Dictionary<string, string> sysUser = await f.LoginAsync(sysTenant, "sys@nuke.test").ConfigureAwait(false);
                string victim = await f.CreateTenantAsync("nuke-by-user").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, "/v1.0/tenants/" + victim + "/nuke?confirm=" + victim, sysUser, null, 200, "an IsAdmin user may nuke another tenant").ConfigureAwait(false);
            }
        }

        private static async Task TenantNukeResumeAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                DatabaseDriverBase db = f.Server.Database!;
                string n = await f.CreateTenantAsync("resume-me").ConfigureAwait(false);
                await f.CreateUserAsync(n, "member@resume.test").ConfigureAwait(false);
                FrontendContainer c = await f.CreateContainerAsync(n, "stubborn").ConfigureAwait(false);

                f.Backend.FailDeletes = true;
                ManagementAnswer partial = await f.ExpectAsync(HttpMethod.Delete, "/v1.0/tenants/" + n + "/nuke?confirm=" + n, f.AdminKeyHeaders, null, 503, "an unreachable node leaves the nuke incomplete").ConfigureAwait(false);
                Check.Equal("TenantNukeIncomplete", partial.ErrorCode, "error code");
                JsonElement details = partial.Json.GetProperty("details");
                Check.False(details.GetProperty("completed").GetBoolean(), "not completed");
                Check.Equal(1, details.GetProperty("remainingContainers").GetArrayLength(), "what remains is listed");
                Check.Equal(c.BackendName, details.GetProperty("remainingContainers")[0].GetProperty("backendName").GetString(), "by backend name");
                Tenant? marked = await db.Tenants.ReadAsync(n).ConfigureAwait(false);
                Check.True(marked != null && !marked.Active, "the tenant stays, disabled");
                Check.Equal(1L, (await db.Users.EnumerateAsync(n, new EnumerationQuery()).ConfigureAwait(false)).TotalRecords, "its identity records stay until the containers are gone");
                Check.True((await f.Backend.Inner.ExistsAsync(c.BackendName).ConfigureAwait(false)).IsSuccess, "the backend container is still there");
                ManagementAnswer incomplete = await f.ExpectAsync(HttpMethod.Get, "/v1.0/audit?eventType=TenantNukeIncomplete", f.AdminKeyHeaders, null, 200, "audited").ConfigureAwait(false);
                Check.Equal(1L, incomplete.Json.GetProperty("totalRecords").GetInt64(), "one incomplete record");

                f.Backend.FailDeletes = false;
                ManagementAnswer done = await f.ExpectAsync(HttpMethod.Delete, "/v1.0/tenants/" + n + "/nuke?confirm=" + n, f.AdminKeyHeaders, null, 200, "the second run completes").ConfigureAwait(false);
                Check.True(done.Json.GetProperty("completed").GetBoolean(), "completed");
                Check.True(await db.Tenants.ReadAsync(n).ConfigureAwait(false) == null, "gone");
                Check.Equal(BackendOutcomeEnum.NotFound, (await f.Backend.Inner.ExistsAsync(c.BackendName).ConfigureAwait(false)).Outcome, "the backend container is deleted");
            }
        }

        private static async Task UserNukeAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                DatabaseDriverBase db = f.Server.Database!;
                string a = await f.CreateTenantAsync("unuke-a").ConfigureAwait(false);
                string b = await f.CreateTenantAsync("unuke-b").ConfigureAwait(false);
                string t = "/v1.0/tenants/" + a;
                string adminId = await f.CreateUserAsync(a, "admin@unuke.test", false, true).ConfigureAwait(false);
                string target = await f.CreateUserAsync(a, "target@unuke.test").ConfigureAwait(false);
                string rbacAdmin = await f.CreateUserAsync(a, "rbac@unuke.test").ConfigureAwait(false);
                await f.AssignAsync(a, rbacAdmin, BuiltInRoles.TenantAdmin).ConfigureAwait(false);
                string sysTarget = await f.CreateUserAsync(a, "sys@unuke.test", true).ConfigureAwait(false);
                string guarded = await f.CreateUserAsync(a, "guarded@unuke.test").ConfigureAwait(false);
                User guardedUser = (await db.Users.ReadAsync(a, guarded).ConfigureAwait(false))!;
                guardedUser.IsProtected = true;
                await db.Users.UpdateAsync(guardedUser).ConfigureAwait(false);
                string bUser = await f.CreateUserAsync(b, "other@unuke.test").ConfigureAwait(false);

                await f.AssignAsync(a, target, BuiltInRoles.Auditor).ConfigureAwait(false);
                ManagementAnswer credential = await f.ExpectAsync(HttpMethod.Put, t + "/credentials", f.AdminKeyHeaders, "{\"userId\":\"" + target + "\",\"name\":\"ci\"}", 201, "credential").ConfigureAwait(false);
                string credentialId = credential.Json.GetProperty("credential").GetProperty("id").GetString()!;
                await f.ExpectAsync(HttpMethod.Put, t + "/credentialscopeassignments", f.AdminKeyHeaders, "{\"credentialId\":\"" + credentialId + "\",\"roleName\":\"Viewer\",\"resourceScope\":\"tenant\"}", 201, "credential scope").ConfigureAwait(false);
                Dictionary<string, string> targetSession = await f.LoginAsync(a, "target@unuke.test").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, t + "/users", targetSession, null, 200, "the target works before the nuke").ConfigureAwait(false);
                await f.DrainHistoryAsync().ConfigureAwait(false);

                Dictionary<string, string> tenantAdmin = await f.LoginAsync(a, "admin@unuke.test").ConfigureAwait(false);
                Dictionary<string, string> rbac = await f.LoginAsync(a, "rbac@unuke.test").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, t + "/users/" + target + "/nuke", rbac, null, 403, "the TenantAdmin role is not enough").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, "/v1.0/tenants/" + b + "/users/" + bUser + "/nuke", tenantAdmin, null, 404, "a tenant administrator cannot reach another tenant").ConfigureAwait(false);
                ManagementAnswer protectedAnswer = await f.ExpectAsync(HttpMethod.Delete, t + "/users/" + guarded + "/nuke", tenantAdmin, null, 409, "a protected user is refused").ConfigureAwait(false);
                Check.Equal("Protected", protectedAnswer.ErrorCode, "protected code");
                await f.ExpectAsync(HttpMethod.Delete, t + "/users/" + adminId + "/nuke", tenantAdmin, null, 403, "a caller cannot nuke itself").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, t + "/users/" + sysTarget + "/nuke", tenantAdmin, null, 403, "a tenant administrator cannot nuke a system administrator").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, t + "/users/usr_missing/nuke", tenantAdmin, null, 404, "a missing user is 404").ConfigureAwait(false);

                ManagementAnswer nuked = await f.ExpectAsync(HttpMethod.Delete, t + "/users/" + target + "/nuke", tenantAdmin, null, 200, "the tenant administrator nukes a user of its tenant").ConfigureAwait(false);
                JsonElement result = nuked.Json;
                Check.Equal(1, result.GetProperty("credentialsDeleted").GetInt32(), "one credential");
                Check.Equal(1, result.GetProperty("credentialScopeAssignmentsDeleted").GetInt32(), "one credential scope");
                Check.True(result.GetProperty("sessionsDeleted").GetInt32() >= 1, "its sessions");
                Check.Equal(1, result.GetProperty("userRoleAssignmentsDeleted").GetInt32(), "one assignment");
                Check.True(result.GetProperty("requestHistoryDeleted").GetInt64() >= 1, "its request history");
                Check.True(await db.Users.ReadAsync(a, target).ConfigureAwait(false) == null, "the user is gone");
                Check.True(await db.Credentials.ReadAsync(a, credentialId).ConfigureAwait(false) == null, "its credential is gone");
                Check.Equal(0L, (await db.UserRoleAssignments.EnumerateByUserAsync(a, target, new EnumerationQuery()).ConfigureAwait(false)).TotalRecords, "its assignments are gone");
                await f.ExpectAsync(HttpMethod.Get, t + "/users", targetSession, null, 401, "its token no longer works").ConfigureAwait(false);
                ManagementAnswer audit = await f.ExpectAsync(HttpMethod.Get, t + "/audit?eventType=UserNuked", f.AdminKeyHeaders, null, 200, "audited").ConfigureAwait(false);
                Check.Equal(1L, audit.Json.GetProperty("totalRecords").GetInt64(), "one UserNuked record");
                Check.Equal(target, audit.Json.GetProperty("objects")[0].GetProperty("resourceId").GetString(), "for the user");

                await f.ExpectAsync(HttpMethod.Delete, t + "/users/" + sysTarget + "/nuke", f.AdminKeyHeaders, null, 200, "a system administrator nukes an IsAdmin user").ConfigureAwait(false);
                Check.NotNull(await db.Users.ReadAsync(b, bUser).ConfigureAwait(false), "the other tenant's user is untouched");
            }
        }

        private static async Task EscalationAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string a = await f.CreateTenantAsync("esc-a").ConfigureAwait(false);
                string t = "/v1.0/tenants/" + a;
                string flagAdmin = await f.CreateUserAsync(a, "flag@esc.test", false, true).ConfigureAwait(false);
                string rbacAdmin = await f.CreateUserAsync(a, "rbac@esc.test").ConfigureAwait(false);
                await f.AssignAsync(a, rbacAdmin, BuiltInRoles.TenantAdmin).ConfigureAwait(false);
                string plain = await f.CreateUserAsync(a, "plain@esc.test").ConfigureAwait(false);
                string sys = await f.CreateUserAsync(a, "sys@esc.test", true).ConfigureAwait(false);
                Dictionary<string, string> flag = await f.LoginAsync(a, "flag@esc.test").ConfigureAwait(false);
                Dictionary<string, string> rbac = await f.LoginAsync(a, "rbac@esc.test").ConfigureAwait(false);
                Dictionary<string, string> plainSession = await f.LoginAsync(a, "plain@esc.test").ConfigureAwait(false);

                // The flags are first-class on the user object.
                ManagementAnswer sysRead = await f.ExpectAsync(HttpMethod.Get, t + "/users/" + sys, f.AdminKeyHeaders, null, 200, "read").ConfigureAwait(false);
                Check.True(sysRead.Json.GetProperty("isAdmin").GetBoolean(), "isAdmin is readable");
                Check.True(sysRead.Json.GetProperty("isTenantAdmin").ValueKind == JsonValueKind.False, "isTenantAdmin is readable");
                ManagementAnswer whoami = await f.ExpectAsync(HttpMethod.Get, "/v1.0/whoami", flag, null, 200, "whoami").ConfigureAwait(false);
                Check.True(whoami.Json.GetProperty("isTenantAdmin").GetBoolean(), "the request context reflects IsTenantAdmin");

                // IsAdmin: system administrators only.
                await f.ExpectAsync(HttpMethod.Put, t + "/users", flag, "{\"email\":\"new@esc.test\",\"password\":\"" + WardenManagementFixture.Password + "\",\"isAdmin\":true}", 403, "a tenant administrator cannot create an IsAdmin user").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/users/" + plain, flag, "{\"isAdmin\":true}", 403, "a tenant administrator cannot grant IsAdmin").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/users/" + flagAdmin, flag, "{\"isAdmin\":true}", 403, "nor to itself").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/users/" + plain, rbac, "{\"isAdmin\":true}", 403, "the TenantAdmin role cannot grant IsAdmin").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/users/" + sys, flag, "{\"firstName\":\"Renamed\"}", 403, "a tenant administrator cannot change a system administrator").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/users/" + sys, flag, "{\"isAdmin\":false}", 403, "or demote one").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, t + "/users/" + sys, flag, null, 403, "or delete one").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/credentials", flag, "{\"userId\":\"" + sys + "\",\"name\":\"steal\"}", 403, "or mint a credential for one").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Delete, t + "/users/" + sys + "/sessions", flag, null, 403, "or revoke its sessions").ConfigureAwait(false);
                ManagementAnswer granted = await f.ExpectAsync(HttpMethod.Put, t + "/users/" + plain, f.AdminKeyHeaders, "{\"isAdmin\":true}", 200, "a system administrator grants IsAdmin").ConfigureAwait(false);
                Check.True(granted.Json.GetProperty("isAdmin").GetBoolean(), "granted");
                await f.ExpectAsync(HttpMethod.Put, t + "/users/" + plain, f.AdminKeyHeaders, "{\"isAdmin\":false}", 200, "and clears it").ConfigureAwait(false);

                // IsTenantAdmin: system administrators and the tenant's administrators.
                await f.ExpectAsync(HttpMethod.Put, t + "/users/" + plain, rbac, "{\"isTenantAdmin\":true}", 403, "the TenantAdmin role cannot grant IsTenantAdmin").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/users/" + rbacAdmin, rbac, "{\"isTenantAdmin\":true}", 403, "not even to itself").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/users", rbac, "{\"email\":\"ta@esc.test\",\"password\":\"" + WardenManagementFixture.Password + "\",\"isTenantAdmin\":true}", 403, "nor create a tenant administrator").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/users/" + plain, plainSession, "{\"isTenantAdmin\":true}", 403, "a plain user cannot promote itself").ConfigureAwait(false);
                ManagementAnswer promoted = await f.ExpectAsync(HttpMethod.Put, t + "/users/" + plain, flag, "{\"isTenantAdmin\":true}", 200, "a tenant administrator grants IsTenantAdmin").ConfigureAwait(false);
                Check.True(promoted.Json.GetProperty("isTenantAdmin").GetBoolean(), "promoted");
                await f.ExpectAsync(HttpMethod.Put, t + "/users", rbac, "{\"email\":\"fine@esc.test\",\"password\":\"" + WardenManagementFixture.Password + "\"}", 201, "the TenantAdmin role still creates ordinary users").ConfigureAwait(false);

                // A tenant administrator of another tenant has no say here.
                Dictionary<string, string> outsider = await TenantAdminAsync(f).ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Put, t + "/users/" + rbacAdmin, outsider, "{\"isTenantAdmin\":true}", 404, "another tenant's administrator gets 404").ConfigureAwait(false);

                // Credentials never inherit either flag.
                ManagementAnswer key = await f.ExpectAsync(HttpMethod.Put, t + "/credentials", f.AdminKeyHeaders, "{\"userId\":\"" + flagAdmin + "\",\"name\":\"ci\"}", 201, "credential of a tenant administrator").ConfigureAwait(false);
                Dictionary<string, string> keyHeaders = new Dictionary<string, string>
                {
                    { "x-access-key", key.Json.GetProperty("credential").GetProperty("accessKey").GetString()! },
                    { "x-secret-key", key.Json.GetProperty("secretKey").GetString()! }
                };
                await f.ExpectAsync(HttpMethod.Put, t + "/users/" + rbacAdmin, keyHeaders, "{\"isTenantAdmin\":true}", 403, "a tenant administrator's credential is not a tenant administrator").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, t + "/users", keyHeaders, null, 403, "and gets no bypass").ConfigureAwait(false);
            }
        }

        private static async Task OpenApiAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                ManagementAnswer doc = await f.ExpectAsync(HttpMethod.Get, "/openapi.json", null, null, 200, "the document is anonymous").ConfigureAwait(false);
                JsonElement paths = doc.Json.GetProperty("paths");
                foreach (string route in f.Server.ManagementRoutes!.Registered)
                {
                    int space = route.IndexOf(' ');
                    string method = route.Substring(0, space).ToLowerInvariant();
                    string path = route.Substring(space + 1);
                    Check.True(paths.TryGetProperty(path, out JsonElement item) && item.TryGetProperty(method, out _), "documented: " + route);
                }

                Check.True(paths.TryGetProperty("/v1.0/tenants/{tenantGuid}/nuke", out JsonElement nukePath), "the tenant nuke is documented");
                string nukeText = nukePath.GetProperty("delete").GetProperty("description").GetString() ?? String.Empty;
                Check.False(nukeText.Contains("Idempotent", StringComparison.Ordinal), "the nuke is not described as idempotent: " + nukeText);
                Check.True(nukeText.Contains("404", StringComparison.Ordinal), "the nuke says a repeat answers 404: " + nukeText);
                Check.True(paths.TryGetProperty("/v1.0/tenants/{tenantGuid}/users/{userGuid}/nuke", out _), "the user nuke is documented");
                JsonElement schemas = doc.Json.GetProperty("components").GetProperty("schemas");
                foreach (string schema in new string[] { "User", "Credential", "Tenant", "TenantNukeResult", "UserNukeResult", "ErrorResponse", "UserEnumerationResult", "CredentialSecret" })
                {
                    Check.True(schemas.TryGetProperty(schema, out _), "schema " + schema);
                }

                Check.True(schemas.GetProperty("User").GetProperty("properties").TryGetProperty("isAdmin", out _), "User has isAdmin");

                // List filters, orderings, array and create-response shapes, and articles.
                Check.True(Parameters(paths, "/v1.0/tenants/{tenantGuid}/credentials", "get").Contains("userId"), "credentials list documents userId");
                Check.True(Parameters(paths, "/v1.0/tenants/{tenantGuid}/userroleassignments", "get").Contains("userId"), "assignments list documents userId");
                Check.True(Parameters(paths, "/v1.0/tenants/{tenantGuid}/userrolemaps", "get").Contains("userId"), "user role maps list documents userId");
                List<string> mapFilters = Parameters(paths, "/v1.0/tenants/{tenantGuid}/rolepermissionmaps", "get");
                Check.True(mapFilters.Contains("roleId") && mapFilters.Contains("permissionId"), "role permission maps list documents roleId and permissionId");
                Check.True(Parameters(paths, "/v1.0/tenants/{tenantGuid}/credentialscopeassignments", "get").Contains("credentialId"), "credential scopes list documents credentialId");
                List<string> userFilters = Parameters(paths, "/v1.0/tenants/{tenantGuid}/users", "get");
                Check.True(userFilters.Contains("createdAfterUtc") && userFilters.Contains("createdBeforeUtc"), "lists document the creation-time range");
                Check.True(doc.Text.Contains("NameAscending", StringComparison.Ordinal) && doc.Text.Contains("NameDescending", StringComparison.Ordinal), "the name orderings are documented");
                JsonElement builtIn = paths.GetProperty("/v1.0/tenants/{tenantGuid}/roles/builtin").GetProperty("get").GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema");
                Check.Equal("array", builtIn.GetProperty("type").GetString(), "the built-in roles answer an array");
                JsonElement credentialCreate = paths.GetProperty("/v1.0/tenants/{tenantGuid}/credentials").GetProperty("put").GetProperty("responses").GetProperty("201").GetProperty("content").GetProperty("application/json").GetProperty("schema");
                Check.Equal("#/components/schemas/CredentialSecret", credentialCreate.GetProperty("$ref").GetString(), "credential create answers {credential, secretKey}");
                Check.False(doc.Text.Contains("Create a Account", StringComparison.Ordinal) || doc.Text.Contains("Create a Administrator", StringComparison.Ordinal), "an before a vowel");
                Check.True(doc.Text.Contains("Create an Account", StringComparison.Ordinal), "Create an Account");
                Check.False(doc.Text.Contains("passwordHash", StringComparison.Ordinal) || doc.Text.Contains("secretKeyEncrypted", StringComparison.Ordinal), "no secret fields in the document");
                Check.Equal(0, f.Server.ManagementRoutes.UnmappedRoutes().Count, "every route is in the operation scope map");
            }
        }

        private static async Task S3SettingsAsync()
        {
            string file = Path.Combine(Path.GetTempPath(), "warden-s3-settings-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
                {
                    f.Server.ManagementRoutes!.SettingsFilePath = file;
                    ManagementAnswer read = await f.ExpectAsync(HttpMethod.Get, "/v1.0/settings", f.AdminKeyHeaders, null, 200, "settings read").ConfigureAwait(false);
                    JsonElement s3 = read.Json.GetProperty("dataPlane").GetProperty("s3Protocol");
                    Check.Equal(JsonValueKind.Array, s3.GetProperty("baseDomains").ValueKind, "baseDomains is listed");
                    Check.Equal(0, s3.GetProperty("baseDomains").GetArrayLength(), "no base domain by default");
                    Check.True(s3.GetProperty("postObjectEnabled").GetBoolean(), "POST uploads on by default");
                    Check.True(s3.GetProperty("verifyChunkSignatures").GetBoolean(), "chunk signatures verified by default (S19.3)");
                    Check.Equal("us-west-1", s3.GetProperty("regions")[0].GetString(), "the default region");

                    // Both written in one update and saved normalized. This fixture runs no data plane, so the fields
                    // are reported as waiting for a restart; with one they apply live (WardenS3EndToEnd.DataPlaneParity).
                    string body = "{\"dataPlane\":{\"s3Protocol\":{\"baseDomains\":[\"*.S3.Example.com.\",\"s3.localhost\"],\"postObjectEnabled\":false,\"verifyChunkSignatures\":false}}}";
                    ManagementAnswer put = await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, body, 200, "S3 settings written").ConfigureAwait(false);
                    List<string> reported = Strings(put.Json.GetProperty("appliedLive"));
                    reported.AddRange(Strings(put.Json.GetProperty("restartRequired")));
                    Check.True(reported.Contains("DataPlane.S3Protocol.BaseDomains"), "base domains reported: " + put.Text);
                    Check.True(reported.Contains("DataPlane.S3Protocol.PostObjectEnabled"), "POST uploads reported: " + put.Text);
                    Check.True(reported.Contains("DataPlane.S3Protocol.VerifyChunkSignatures"), "the chunk switch reported: " + put.Text);
                    Check.True(put.Json.GetProperty("persisted").GetBoolean(), "saved");
                    string saved = File.ReadAllText(file);
                    Check.True(saved.Contains("\"s3.example.com\"", StringComparison.Ordinal) && saved.Contains("\"s3.localhost\"", StringComparison.Ordinal), "saved normalized: " + saved);
                    Check.False(saved.Contains("S3.Example", StringComparison.Ordinal), "the raw spelling is not kept");
                    Check.True(saved.Contains("\"postObjectEnabled\": false", StringComparison.Ordinal), "the switch is saved");
                    Check.True(saved.Contains("\"verifyChunkSignatures\": false", StringComparison.Ordinal), "the chunk switch is saved");

                    // A bad domain changes nothing and names the field.
                    ManagementAnswer bad = await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", f.AdminKeyHeaders, "{\"dataPlane\":{\"s3Protocol\":{\"baseDomains\":[\"not a domain\"]}}}", 400, "a bad base domain is refused").ConfigureAwait(false);
                    Check.Equal("InvalidSettings", bad.ErrorCode, "error code");
                    Check.Equal("DataPlane.S3Protocol.BaseDomains", bad.Json.GetProperty("details")[0].GetProperty("field").GetString(), "the nested field is named in full: " + bad.Text);
                    Check.Equal(saved, File.ReadAllText(file), "nothing changed in the file");

                    Dictionary<string, string> tenantAdmin = await TenantAdminAsync(f).ConfigureAwait(false);
                    await f.ExpectAsync(HttpMethod.Put, "/v1.0/settings", tenantAdmin, body, 403, "a tenant administrator cannot change them").ConfigureAwait(false);

                    // The OpenAPI document describes the settings, the S3 section included.
                    ManagementAnswer doc = await f.ExpectAsync(HttpMethod.Get, "/openapi.json", null, null, 200, "OpenAPI document").ConfigureAwait(false);
                    JsonElement schemas = doc.Json.GetProperty("components").GetProperty("schemas");
                    JsonElement settings = schemas.GetProperty("WardenSettings").GetProperty("properties");
                    Check.True(settings.TryGetProperty("dataPlane", out _) && settings.TryGetProperty("overriddenFields", out _), "WardenSettings has dataPlane and overriddenFields");
                    JsonElement dataPlane = schemas.GetProperty("DataPlaneSettings").GetProperty("properties");
                    Check.Equal("#/components/schemas/S3Options", dataPlane.GetProperty("s3Protocol").GetProperty("$ref").GetString(), "dataPlane.s3Protocol is S3Options");
                    JsonElement s3Schema = schemas.GetProperty("S3Options").GetProperty("properties");
                    Check.Equal("array", s3Schema.GetProperty("baseDomains").GetProperty("type").GetString(), "baseDomains is an array");
                    Check.Equal("boolean", s3Schema.GetProperty("postObjectEnabled").GetProperty("type").GetString(), "postObjectEnabled is a boolean");
                    Check.True((s3Schema.GetProperty("baseDomains").GetProperty("description").GetString() ?? String.Empty).Contains("virtual-hosted", StringComparison.Ordinal), "baseDomains is described");
                    Check.True((s3Schema.GetProperty("postObjectEnabled").GetProperty("description").GetString() ?? String.Empty).Contains("403 AccessDenied", StringComparison.Ordinal), "postObjectEnabled is described");
                    Check.Equal("boolean", s3Schema.GetProperty("verifyChunkSignatures").GetProperty("type").GetString(), "verifyChunkSignatures is a boolean");
                    Check.True((s3Schema.GetProperty("verifyChunkSignatures").GetProperty("description").GetString() ?? String.Empty).Contains("SignatureDoesNotMatch", StringComparison.Ordinal), "verifyChunkSignatures is described");
                    JsonElement settingsPath = doc.Json.GetProperty("paths").GetProperty("/v1.0/settings");
                    Check.Equal("#/components/schemas/WardenSettings", settingsPath.GetProperty("get").GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString(), "GET answers WardenSettings");
                    Check.Equal("#/components/schemas/WardenSettings", settingsPath.GetProperty("put").GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString(), "PUT takes WardenSettings");
                    Check.False(doc.Text.Contains("passwordHash", StringComparison.Ordinal) || doc.Text.Contains("secretKeyEncrypted", StringComparison.Ordinal), "still no secret fields");
                }
            }
            finally
            {
                if (File.Exists(file)) File.Delete(file);
            }
        }

        private static async Task AuditFiltersAsync()
        {
            await using (WardenManagementFixture f = await WardenManagementFixture.StartAsync().ConfigureAwait(false))
            {
                string tenant = await f.CreateTenantAsync("audit-filters").ConfigureAwait(false);
                string other = await f.CreateTenantAsync("audit-filters-other").ConfigureAwait(false);
                AuditService audit = f.Server.Audit!;
                (string Type, int Status, ProtocolEnum Protocol, string Tenant)[] rows = new (string, int, ProtocolEnum, string)[]
                {
                    ("ContainerAclRead", 403, ProtocolEnum.S3, tenant),
                    ("ObjectWrite", 403, ProtocolEnum.S3, tenant),
                    ("ObjectWrite", 400, ProtocolEnum.S3, tenant),
                    ("ObjectWrite", 403, ProtocolEnum.Rest, tenant),
                    ("ObjectWrite", 403, ProtocolEnum.S3, other),
                };
                foreach ((string type, int status, ProtocolEnum protocol, string owner) in rows)
                {
                    AuditRecord record = new AuditRecord();
                    record.EventType = AuditEventTypeEnum.AuthorizationDenied;
                    record.TenantId = owner;
                    record.RequestType = type;
                    record.StatusCode = status;
                    record.Protocol = protocol;
                    record.UrlPath = "/bucket/key";
                    Check.True(await audit.RecordAsync(record).ConfigureAwait(false), "recorded " + type);
                }

                string t = "/v1.0/tenants/" + tenant + "/audit";
                async Task<long> CountAsync(string path)
                {
                    ManagementAnswer answer = await f.ExpectAsync(HttpMethod.Get, path, f.AdminKeyHeaders, null, 200, path).ConfigureAwait(false);
                    return answer.Json.GetProperty("totalRecords").GetInt64();
                }

                Check.Equal(3L, await CountAsync(t + "?requestType=ObjectWrite").ConfigureAwait(false), "request type narrows the tenant's records");
                Check.Equal(1L, await CountAsync(t + "?requestType=ContainerAclRead").ConfigureAwait(false), "an S3 ACL operation's logical name");
                Check.Equal(0L, await CountAsync(t + "?requestType=objectwrite").ConfigureAwait(false), "matched exactly, as recorded");
                Check.Equal(3L, await CountAsync(t + "?statusCode=403").ConfigureAwait(false), "status code narrows");
                Check.Equal(3L, await CountAsync(t + "?protocol=S3").ConfigureAwait(false), "protocol narrows");
                Check.Equal(1L, await CountAsync(t + "?protocol=s3&requestType=ObjectWrite&statusCode=403").ConfigureAwait(false), "the filters combine");
                Check.Equal(2L, await CountAsync("/v1.0/audit?protocol=S3&requestType=ObjectWrite&statusCode=403").ConfigureAwait(false), "the system route sees both tenants");
                Check.Equal(1L, await CountAsync("/v1.0/audit?protocol=S3&requestType=ObjectWrite&statusCode=403&tenantId=" + other).ConfigureAwait(false), "and narrows to one");
                ManagementAnswer enumerated = await f.ExpectAsync(HttpMethod.Post, t + "/enumerate", f.AdminKeyHeaders, "{\"protocol\":\"S3\",\"requestType\":\"ObjectWrite\",\"statusCode\":400}", 200, "enumerate with the same filters").ConfigureAwait(false);
                Check.Equal(1L, enumerated.Json.GetProperty("totalRecords").GetInt64(), "AuditQuery carries them too: " + enumerated.Text);
                await f.ExpectAsync(HttpMethod.Get, t + "?statusCode=forbidden", f.AdminKeyHeaders, null, 400, "a status code that is not a number").ConfigureAwait(false);
                await f.ExpectAsync(HttpMethod.Get, t + "?protocol=Gopher", f.AdminKeyHeaders, null, 400, "an unknown protocol").ConfigureAwait(false);

                ManagementAnswer doc = await f.ExpectAsync(HttpMethod.Get, "/openapi.json", null, null, 200, "OpenAPI document").ConfigureAwait(false);
                List<string> filters = Parameters(doc.Json.GetProperty("paths"), "/v1.0/tenants/{tenantGuid}/audit", "get");
                Check.True(filters.Contains("protocol") && filters.Contains("requestType") && filters.Contains("statusCode"), "the new filters are documented: " + String.Join(",", filters));
                Check.True(doc.Json.GetProperty("components").GetProperty("schemas").GetProperty("AuditQuery").GetProperty("properties").TryGetProperty("requestType", out _), "AuditQuery has requestType");
            }
        }
    }
}
