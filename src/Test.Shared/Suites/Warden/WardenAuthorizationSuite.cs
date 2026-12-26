namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Text;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Resp;
    using PepperX.Server.Api.Websockets;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Core.Telemetry;
    using Touchstone.Core;

    /// <summary>
    /// W5.10: authorization on the provider <see cref="WardenTestDatabase.Provider"/> selects. Built-in role seeding
    /// (idempotent, concurrent), the evaluation order and bypasses, every built-in role against every resource and
    /// operation, a generated matrix against an independent reference evaluator (the acceptance criterion),
    /// resource scope, inheritance, the owner ceiling, deny over permit, role fallback, cloning, admin routes refusing
    /// the unassigned fallback, cache invalidation across two replicas within 2 seconds, and the operation scope map.
    /// </summary>
    public static class WardenAuthorizationSuite
    {
        private const string X = "wct_container_x";
        private const string Y = "wct_container_y";
        private const string Z = "wct_container_z";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string p = WardenTestDatabase.Provider.ToString();
            return new TestSuiteDescriptor(
                suiteId: "WardenAuthorization",
                displayName: "Warden authorization (" + p + ")",
                cases: new List<TestCaseDescriptor>
                {
                    Plain("ScopeMap", "the operation scope map classifies every route, operation, tool, and command, failing closed", ScopeMapAsync),
                    Case("SeedIdempotent", p + ": built-in roles are seeded once, refreshed in place, and keep their IDs", SeedIdempotentAsync),
                    Plain("SeedConcurrent", p + ": several seeders at once leave exactly one copy of every built-in record", SeedConcurrentAsync),
                    Case("EvaluationOrder", p + ": gate, administrator, IsAdmin, IsTenantAdmin, tenant check, then RBAC; bypasses and denials are reported", EvaluationOrderAsync),
                    Case("BuiltInMatrix", p + ": every built-in role at every scope against every resource and operation matches the reference", BuiltInMatrixAsync),
                    Case("GeneratedMatrix", p + ": a generated matrix of roles, denies, scopes, and credentials matches the reference evaluator", GeneratedMatrixAsync),
                    Case("ResourceScope", p + ": a resource-scoped grant refuses other resources and tenant-level operations, but lists", ResourceScopeAsync),
                    Case("Inheritance", p + ": a tenant grant covers individual resources only when it inherits", InheritanceAsync),
                    Case("OwnerCeiling", p + ": a credential never exceeds its owner's current access", OwnerCeilingAsync),
                    Case("DenyWins", p + ": deny beats permit at tenant and resource scope", DenyWinsAsync),
                    Case("RoleFallback", p + ": roles resolve by ID, then name, then built-in definition", RoleFallbackAsync),
                    Case("Clone", p + ": built-in roles are cloned into editable tenant roles and cannot be edited", CloneAsync),
                    Case("AdminRoutesNoFallback", p + ": admin-class operations never use the unassigned fallback", AdminRoutesNoFallbackAsync),
                    Plain("CacheTelemetry", "the permission cache reports hits, misses, evictions, and clears in warden_cache_events_total", CacheTelemetryAsync),
                    Plain("CacheAcrossReplicas", p + ": a grant or revocation on one replica reaches another within 2 seconds", CacheAcrossReplicasAsync)
                });
        }

        #region Harness

        private static TestCaseDescriptor Case(string id, string name, Func<WardenAuthorizationFixture, Task> body)
        {
            return new TestCaseDescriptor("WardenAuthorization", id, name, async _ =>
            {
                await using (WardenAuthorizationFixture f = await WardenAuthorizationFixture.OpenAsync().ConfigureAwait(false))
                {
                    await body(f).ConfigureAwait(false);
                }
            });
        }

        private static TestCaseDescriptor Plain(string id, string name, Func<Task> body)
        {
            return new TestCaseDescriptor("WardenAuthorization", id, name, async _ =>
            {
                await body().ConfigureAwait(false);
            });
        }

        private static async Task ExpectRuleAsync(IdentityRuleEnum rule, Func<Task> action, string message)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (IdentityRuleException ex)
            {
                Check.Equal(rule, ex.Rule, message + " (" + ex.Message + ")");
                return;
            }

            throw new Exception("Assertion failed: " + message + " (expected " + rule + ", nothing thrown)");
        }

        private static async Task<AuthorizationResultEnum> UserAsync(WardenAuthorizationFixture f, string tenantId, string userId, ResourceTypeEnum type, OperationTypeEnum op, string? resourceId)
        {
            return (await f.Evaluator.EvaluateAsync(tenantId, PrincipalTypeEnum.User, userId, type, op, resourceId, false).ConfigureAwait(false)).Result;
        }

        private static async Task<AuthorizationResultEnum> CredentialAsync(WardenAuthorizationFixture f, string tenantId, string credentialId, ResourceTypeEnum type, OperationTypeEnum op, string? resourceId)
        {
            return (await f.Evaluator.EvaluateAsync(tenantId, PrincipalTypeEnum.Credential, credentialId, type, op, resourceId, false).ConfigureAwait(false)).Result;
        }

        private static async Task<User> UserAsync(WardenAuthorizationFixture f, string tenantId, string email, bool isAdmin = false, bool isTenantAdmin = false)
        {
            User user = new User();
            user.FirstName = "Test";
            user.LastName = "User";
            user.Email = email;
            user.IsAdmin = isAdmin;
            user.IsTenantAdmin = isTenantAdmin;
            return await f.Identity.Users.CreateAsync(tenantId, user, "correct horse battery").ConfigureAwait(false);
        }

        private static Task<UserRoleAssignment> AssignAsync(WardenAuthorizationFixture f, string tenantId, string userId, string? roleId, string? roleName, ResourceScopeEnum scope, string? resourceId, bool inherits = true)
        {
            UserRoleAssignment a = new UserRoleAssignment();
            a.UserId = userId;
            a.RoleId = roleId;
            a.RoleName = roleName;
            a.ResourceScope = scope;
            a.ResourceId = resourceId;
            a.InheritsToChildren = inherits;
            return f.Identity.Assignments.AssignAsync(tenantId, a);
        }

        private static async Task<UserRole> CustomRoleAsync(WardenAuthorizationFixture f, string tenantId, string name, PermissionTypeEnum type, ResourceTypeEnum[] resources, OperationTypeEnum[] ops)
        {
            UserRole role = await f.Identity.Roles.CreateRoleAsync(tenantId, name, null).ConfigureAwait(false);
            Permission p = await f.Identity.Roles.CreatePermissionAsync(tenantId, name + "-permission", type, resources, ops).ConfigureAwait(false);
            await f.Identity.Roles.MapAsync(tenantId, role.Id, p.Id).ConfigureAwait(false);
            return role;
        }

        private static List<ResourceTypeEnum> RequestTypes()
        {
            List<ResourceTypeEnum> list = new List<ResourceTypeEnum>();
            foreach (ResourceTypeEnum t in Enum.GetValues<ResourceTypeEnum>())
            {
                if (t != ResourceTypeEnum.All) list.Add(t);
            }

            return list;
        }

        #endregion

        #region Scope-Map

        private static Task ScopeMapAsync()
        {
            // RESP and payload commands: every command PepperX accepts classifies from the catalog or the explicit table.
            List<string> unmapped = new List<string>();
            foreach (RespCommandSpec spec in DataTypeCommandCatalog.AllWithSubcommands)
            {
                string name = spec.Name;
                int bar = name.IndexOf('|');
                OperationScope scope = bar < 0 ? OperationScopeMap.ClassifyResp(name, null) : OperationScopeMap.ClassifyResp(name.Substring(0, bar), name.Substring(bar + 1));
                if (OperationScopeMap.DeniedRespCommands.Contains(name))
                {
                    Check.False(scope.IsMapped, name + " is refused to every caller");
                    continue;
                }
                if (!scope.IsMapped && (bar >= 0 || spec.Subcommands.Count == 0)) unmapped.Add(name);
            }

            Check.True(unmapped.Count == 0, "every catalog command or subcommand classifies; unmapped: " + String.Join(", ", unmapped));

            Expect(OperationScopeMap.ClassifyResp("GET", null), ResourceTypeEnum.Object, OperationTypeEnum.Read, "GET");
            Expect(OperationScopeMap.ClassifyResp("set", null), ResourceTypeEnum.Object, OperationTypeEnum.Update, "SET");
            Expect(OperationScopeMap.ClassifyResp("DEL", null), ResourceTypeEnum.Object, OperationTypeEnum.Delete, "DEL");
            Expect(OperationScopeMap.ClassifyResp("UNLINK", null), ResourceTypeEnum.Object, OperationTypeEnum.Delete, "UNLINK");
            OperationScope flushdb = OperationScopeMap.ClassifyResp("FLUSHDB", null);
            Expect(flushdb, ResourceTypeEnum.Container, OperationTypeEnum.Delete, "FLUSHDB");
            Check.True(flushdb.IsAdminClass, "FLUSHDB is admin-class");
            Check.Equal(OperationGateEnum.SystemOnly, OperationScopeMap.ClassifyResp("FLUSHALL", null).Gate, "FLUSHALL is system only");
            Expect(OperationScopeMap.ClassifyResp("KEYS", null), ResourceTypeEnum.Object, OperationTypeEnum.Read, "KEYS");
            Expect(OperationScopeMap.ClassifyResp("FT.CREATE", null), ResourceTypeEnum.SearchIndex, OperationTypeEnum.Create, "FT.CREATE");
            Expect(OperationScopeMap.ClassifyResp("FT.SEARCH", null), ResourceTypeEnum.SearchIndex, OperationTypeEnum.Read, "FT.SEARCH");
            Expect(OperationScopeMap.ClassifyResp("FT.DROPINDEX", null), ResourceTypeEnum.SearchIndex, OperationTypeEnum.Delete, "FT.DROPINDEX");
            Expect(OperationScopeMap.ClassifyResp("FT.SUGADD", null), ResourceTypeEnum.Object, OperationTypeEnum.Update, "FT.SUGADD");
            Expect(OperationScopeMap.ClassifyResp("XGROUP", "CREATE"), ResourceTypeEnum.Object, OperationTypeEnum.Update, "XGROUP CREATE");
            Expect(OperationScopeMap.ClassifyResp("xinfo", "stream"), ResourceTypeEnum.Object, OperationTypeEnum.Read, "XINFO STREAM");
            Check.False(OperationScopeMap.ClassifyResp("XGROUP", null).IsMapped, "a container command without a subcommand is unmapped");
            Check.False(OperationScopeMap.ClassifyResp("XGROUP", "NOPE").IsMapped, "an unknown subcommand is unmapped");
            Check.Equal(OperationGateEnum.SystemOnly, OperationScopeMap.ClassifyResp("CLIENT", "LIST").Gate, "CLIENT LIST");
            Check.Equal(OperationGateEnum.Authenticated, OperationScopeMap.ClassifyResp("client", "setname").Gate, "CLIENT SETNAME");
            Check.Equal(OperationGateEnum.SystemOnly, OperationScopeMap.ClassifyResp("CONFIG", "SET").Gate, "CONFIG SET");
            Check.Equal(OperationGateEnum.Authenticated, OperationScopeMap.ClassifyResp("PING", null).Gate, "PING");
            Check.Equal(OperationGateEnum.Anonymous, OperationScopeMap.ClassifyResp("AUTH", "x").Gate, "AUTH");
            Expect(OperationScopeMap.ClassifyResp("SELECT", "1"), ResourceTypeEnum.Container, OperationTypeEnum.Read, "SELECT");
            Expect(OperationScopeMap.ClassifyResp("PUBLISH", "ch"), ResourceTypeEnum.Channel, OperationTypeEnum.Update, "PUBLISH");
            Expect(OperationScopeMap.ClassifyResp("SUBSCRIBE", "ch"), ResourceTypeEnum.Channel, OperationTypeEnum.Read, "SUBSCRIBE");

            // Fail closed: unknown, empty, and unparseable are Write and unmapped (D6).
            foreach (OperationScope s in new OperationScope[] { OperationScopeMap.ClassifyResp("NOSUCHCOMMAND", null), OperationScopeMap.ClassifyResp("", null), OperationScopeMap.ClassifyResp("DEBUG", "SEGFAULT"), OperationScopeMap.ClassifyResp("SHUTDOWN", null), OperationScopeMap.ClassifyCommand(null), OperationScopeMap.ClassifyCommand(new List<string>()) })
            {
                Check.False(s.IsMapped, "unknown is unmapped: " + s);
                Check.Equal(OperationTypeEnum.Write, s.OperationType, "unknown costs Write");
            }

            // Payloads and transactions.
            Expect(OperationScopeMap.ClassifyCommand(new List<string> { "HGET", "k", "f" }), ResourceTypeEnum.Object, OperationTypeEnum.Read, "payload HGET");
            Expect(OperationScopeMap.ClassifyCommand(new List<string> { "OBJECT", "ENCODING", "k" }), ResourceTypeEnum.Object, OperationTypeEnum.Read, "payload OBJECT ENCODING");
            List<OperationScope> tx = OperationScopeMap.ClassifyTransaction(new List<IReadOnlyList<string>?> { new List<string> { "GET", "a" }, new List<string> { "GET", "b" } });
            Check.Equal(3, tx.Count, "a transaction costs each command plus the baseline");
            Check.Equal(OperationTypeEnum.Update, tx[2].OperationType, "a read-only transaction still needs Update");
            Check.False(OperationScopeMap.ClassifyTransaction(new List<IReadOnlyList<string>?>())[0].IsMapped, "an empty transaction is unmapped");
            Check.False(OperationScopeMap.ClassifyTransaction(new List<IReadOnlyList<string>?> { new List<string> { "GET", "a" }, null })[0].IsMapped, "a transaction with an unparseable command is unmapped");

            // Every WebSocket operation PepperX defines.
            foreach (WsOperationEnum op in Enum.GetValues<WsOperationEnum>())
            {
                Check.True(OperationScopeMap.ClassifyWebSocket(op.ToString()).IsMapped, "WebSocket " + op + " is mapped");
            }

            Check.False(OperationScopeMap.ClassifyWebSocket("Nope").IsMapped, "unknown WebSocket operation");

            // The snapshot operations and tools beyond read and create are scoped as their REST routes.
            foreach (string[] pair in new string[][]
            {
                new string[] { "SnapshotDelete", "pepperx_snapshot_delete", "SnapshotDelete" }, new string[] { "SnapshotRestore", "pepperx_snapshot_restore", "SnapshotRestore" },
                new string[] { "SnapshotSpace", "pepperx_snapshot_space", "SnapshotSpaceRead" }, new string[] { "SnapshotScheduleList", "pepperx_snapshot_schedule_list", "SnapshotScheduleList" },
                new string[] { "SnapshotScheduleRead", "pepperx_snapshot_schedule_read", "SnapshotScheduleRead" }, new string[] { "CloneCreate", "pepperx_clone_create", OperationScopeMap.CloneFromContainerRequestType },
                new string[] { "CloneRead", "pepperx_clone_read", "CloneRead" }, new string[] { "ContainerLineage", "pepperx_container_lineage", "ContainerLineageRead" }
            })
            {
                OperationScope ws = OperationScopeMap.ClassifyWebSocket(pair[0]);
                OperationScope mcp = OperationScopeMap.ClassifyMcp("tools/call", pair[1]);
                Check.Equal(pair[2], ws.RequestType, "WebSocket " + pair[0] + " request type");
                Check.Equal(pair[2], mcp.RequestType, "MCP " + pair[1] + " request type");
                Check.Equal(ws.ResourceType + ":" + ws.OperationType + ":" + ws.IsAdminClass, mcp.ResourceType + ":" + mcp.OperationType + ":" + mcp.IsAdminClass, pair[0] + " and " + pair[1] + " agree");
            }

            Expect(OperationScopeMap.ClassifyWebSocket("SnapshotDelete"), ResourceTypeEnum.Snapshot, OperationTypeEnum.Delete, "WebSocket SnapshotDelete");
            Expect(OperationScopeMap.ClassifyWebSocket("SnapshotRestore"), ResourceTypeEnum.Snapshot, OperationTypeEnum.Admin, "WebSocket SnapshotRestore");
            Check.True(OperationScopeMap.ClassifyWebSocket("SnapshotRestore").IsAdminClass, "SnapshotRestore is admin-class, as on REST");
            Expect(OperationScopeMap.ClassifyWebSocket("CloneCreate"), ResourceTypeEnum.Snapshot, OperationTypeEnum.Create, "WebSocket CloneCreate (of the live container)");
            Expect(OperationScopeMap.CloneFromSnapshot, ResourceTypeEnum.SnapshotContent, OperationTypeEnum.Read, "a clone that names a snapshot");
            Expect(OperationScopeMap.ClassifyWebSocket("ContainerLineage"), ResourceTypeEnum.Container, OperationTypeEnum.Read, "WebSocket ContainerLineage");

            // Every MCP tool PepperX lists (docs/MCP_API.md: exactly 55).
            string[] tools = new string[]
            {
                "pepperx_analytics", "pepperx_backup_create", "pepperx_backup_delete", "pepperx_backup_list", "pepperx_backup_read",
                "pepperx_backup_restore", "pepperx_command", "pepperx_container_create", "pepperx_container_delete",
                "pepperx_container_enumerate", "pepperx_container_list", "pepperx_container_read", "pepperx_container_set_default_ttl",
                "pepperx_container_update_tags", "pepperx_memory_stats", "pepperx_memory_top_keys", "pepperx_memory_update",
                "pepperx_nodes", "pepperx_object_delete", "pepperx_object_enumerate", "pepperx_object_exists",
                "pepperx_object_read_metadata", "pepperx_object_read", "pepperx_object_set_expiry", "pepperx_object_update_metadata",
                "pepperx_object_write", "pepperx_search", "pepperx_stats", "pepperx_transaction",
                "pepperx_container_set_versioning", "pepperx_container_set_retention", "pepperx_object_versions", "pepperx_object_restore_version",
                "pepperx_cluster", "pepperx_storage_health", "pepperx_storage_policy_list", "pepperx_storage_job_list",
                "pepperx_job_cancel", "pepperx_job_get", "pepperx_job_kinds", "pepperx_job_list", "pepperx_job_retry", "pepperx_job_schedule_list", "pepperx_job_schedule_run", "pepperx_job_schedule_update", "pepperx_job_summary", "pepperx_liveness_list",
                "pepperx_snapshot_create", "pepperx_snapshot_list", "pepperx_snapshot_read", "pepperx_snapshot_object_list", "pepperx_snapshot_object_read",
                "pepperx_snapshot_delete", "pepperx_snapshot_restore", "pepperx_snapshot_space", "pepperx_snapshot_schedule_list", "pepperx_snapshot_schedule_read",
                "pepperx_clone_create", "pepperx_clone_read", "pepperx_container_lineage",
                "pepperx_file_list", "pepperx_file_stat", "pepperx_file_read", "pepperx_file_write", "pepperx_file_delete", "pepperx_file_delete_read", "pepperx_file_delete_cancel", "pepperx_file_hold_list", "pepperx_file_hold_release", "pepperx_key_renames"
            };
            Check.Equal(70, tools.Length, "tool count");
            Check.Equal(70, OperationScopeMap.McpTools.Count, "the map has exactly the 70 tools");
            foreach (string tool in tools) Check.True(OperationScopeMap.ClassifyMcp("tools/call", tool).IsMapped, "MCP tool " + tool);
            Check.False(OperationScopeMap.ClassifyMcp("tools/call", "pepperx_nope").IsMapped, "unknown tool");
            Check.True(OperationScopeMap.ClassifyMcp("initialize", null).IsMapped, "initialize");
            Check.False(OperationScopeMap.ClassifyMcp("resources/list", null).IsMapped, "undeclared MCP method");
            Check.Equal(OperationGateEnum.SystemOnly, OperationScopeMap.ClassifyAnalyticsView("gauges").Gate, "node-wide analytics view");
            Expect(OperationScopeMap.ClassifyAnalyticsView("slowRequests"), ResourceTypeEnum.Analytics, OperationTypeEnum.Read, "per-container analytics view");

            // Every PepperX REST route (PepperX.Server/Api/Rest), with a concrete path.
            string[] rest = new string[]
            {
                "GET /", "HEAD /", "GET /v1.0/api/health",
                "PUT /v1.0/containers", "GET /v1.0/containers", "POST /v1.0/containers/enumerate", "GET /v1.0/containers/c1",
                "HEAD /v1.0/containers/c1", "DELETE /v1.0/containers/c1", "PUT /v1.0/containers/c1/tags", "GET /v1.0/containers/c1/cache",
                "PUT /v1.0/containers/c1/cache", "PUT /v1.0/containers/c1/resp-index", "PUT /v1.0/containers/c1/multipart-expiry",
                "PUT /v1.0/containers/c1/default-ttl", "GET /v1.0/containers/c1/multipart-uploads", "POST /v1.0/containers/c1/multipart-uploads?key=k",
                "DELETE /v1.0/containers/c1/multipart-uploads/u1", "PUT /v1.0/containers/c1/multipart-uploads/u1/parts/1",
                "GET /v1.0/containers/c1/multipart-uploads/u1/parts", "GET /v1.0/containers/c1/multipart-uploads/u1/parts/1",
                "DELETE /v1.0/containers/c1/multipart-uploads/u1/parts/1", "POST /v1.0/containers/c1/multipart-uploads/u1/complete",
                "PUT /v1.0/containers/c1/object?key=k", "POST /v1.0/containers/c1/object?key=k", "GET /v1.0/containers/c1/object?key=k",
                "HEAD /v1.0/containers/c1/object?key=k", "DELETE /v1.0/containers/c1/object?key=k", "GET /v1.0/containers/c1/object/metadata?key=k",
                "PUT /v1.0/containers/c1/object/metadata?key=k", "PUT /v1.0/containers/c1/object/expiry?key=k", "GET /v1.0/containers/c1/objects",
                "POST /v1.0/containers/c1/objects/enumerate", "POST /v1.0/objects/enumerate", "POST /v1.0/containers/c1/command",
                "POST /v1.0/containers/c1/transaction", "GET /v1.0/containers/c1/indexes", "GET /v1.0/containers/c1/indexes/idx",
                "GET /v1.0/backups", "POST /v1.0/backups/enumerate", "GET /v1.0/backups/b1", "POST /v1.0/backups", "DELETE /v1.0/backups/b1",
                "POST /v1.0/backups/b1/restore", "GET /v1.0/admin/analytics/series", "GET /v1.0/admin/analytics/breakdown",
                "GET /v1.0/admin/analytics/histogram", "GET /v1.0/admin/analytics/gauges", "GET /v1.0/admin/analytics/live",
                "GET /v1.0/admin/analytics/slow-requests", "GET /v1.0/admin/analytics/top-keys", "GET /v1.0/admin/analytics/catalog",
                "DELETE /v1.0/admin/analytics", "GET /v1.0/admin/stats", "GET /v1.0/admin/nodes", "GET /v1.0/admin/memory",
                "PUT /v1.0/admin/memory", "GET /v1.0/admin/memory/top-keys", "GET /v1.0/admin/settings", "PUT /v1.0/admin/settings",
                "GET /v1.0/admin/settings/raw", "PUT /v1.0/admin/settings/raw", "POST /v1.0/admin/restart", "POST /v1.0/admin/rehydrate",
                "GET /v1.0/api/request-history", "GET /v1.0/api/request-history/r1", "GET /v1.0/api/request-history/summary",
                "DELETE /v1.0/api/request-history/r1", "DELETE /v1.0/api/request-history",
                "GET /v1.0/containers/c1/versioning", "PUT /v1.0/containers/c1/versioning", "GET /v1.0/containers/c1/retention",
                "PUT /v1.0/containers/c1/retention", "GET /v1.0/containers/c1/versions", "POST /v1.0/containers/c1/versions/enumerate",
                "POST /v1.0/containers/c1/object/restore?key=k&versionId=null"
            };
            foreach (string route in rest)
            {
                string[] parts = route.Split(' ');
                OperationScope s = OperationScopeMap.ClassifyRest(parts[0], parts[1], out Dictionary<string, string>? parameters);
                Check.True(s.IsMapped, "REST " + route + " is mapped");
                if (s.ResourceParameter == "container" && parts[1].Contains("/containers/", StringComparison.Ordinal)) Check.True(parameters != null && parameters.ContainsKey("container"), "REST " + route + " yields its container");
            }

            Check.False(OperationScopeMap.ClassifyRest("GET", "/v1.0/nope", out Dictionary<string, string>? none).IsMapped, "unknown REST route");
            Check.False(OperationScopeMap.ClassifyRest("PATCH", "/v1.0/containers/c1", out none).IsMapped, "unknown REST method");
            Check.Equal(OperationGateEnum.SystemOnly, OperationScopeMap.ClassifyRest("GET", "/v1.0/admin/settings/raw", out none).Gate, "node settings are system only");
            Check.Equal("NodeRequestHistory", OperationScopeMap.ClassifyRest("GET", "/v1.0/api/request-history/summary", out none).RequestType, "literal segments win over parameters");
            Check.True(OperationScopeMap.ClassifyRest("POST", "/v1.0/containers/c1/command", out none).IsPayloadDependent, "commands are payload-dependent");
            OperationScope obj = OperationScopeMap.ClassifyRest("GET", "/v1.0/containers/my%2Dbox/object?key=a", out Dictionary<string, string>? objParams);
            Check.Equal("my-box", objParams!["container"], "parameters are URL-decoded");
            Check.Equal("ObjectRead", obj.RequestType, "object read");

            // Management routes (W15).
            Check.Equal("RoleListBuiltIn", OperationScopeMap.ClassifyManagement("GET", "/v1.0/tenants/t1/roles/builtin", out none).RequestType, "built-in role list beats role read");
            Check.Equal("RoleRead", OperationScopeMap.ClassifyManagement("GET", "/v1.0/tenants/t1/roles/r1", out none).RequestType, "role read");
            OperationScope perms = OperationScopeMap.ClassifyManagement("GET", "/v1.0/tenants/t1/users/u1/permissions", out Dictionary<string, string>? permParams);
            Check.True(perms.AllowSelf && perms.IsAdminClass, "effective permissions: self or admin");
            Check.Equal("u1", permParams![perms.ResourceParameter!], "self parameter");
            Check.Equal(OperationGateEnum.SystemOnly, OperationScopeMap.ClassifyManagement("PUT", "/v1.0/tenants", out none).Gate, "tenant creation is system only");
            Check.Equal(OperationGateEnum.Anonymous, OperationScopeMap.ClassifyManagement("POST", "/v1.0/token", out none).Gate, "token issue");
            Check.Equal(OperationGateEnum.Authenticated, OperationScopeMap.ClassifyManagement("GET", "/v1.0/whoami", out none).Gate, "whoami");
            foreach (RouteTemplate route in OperationScopeMap.ManagementRoutes)
            {
                if (route.Template.Contains("/users", StringComparison.Ordinal) || route.Template.Contains("/credentials", StringComparison.Ordinal) || route.Template.Contains("/roles", StringComparison.Ordinal) || route.Template.Contains("/permissions", StringComparison.Ordinal) || route.Template.Contains("assignments", StringComparison.Ordinal) || route.Template.Contains("/audit", StringComparison.Ordinal))
                {
                    Check.True(route.Scope.IsAdminClass, "identity route is admin-class: " + route);
                }
            }

            // S3 (docs/S3_API.md).
            foreach (string op in new string[] { "ListBuckets", "CreateBucket", "HeadBucket", "ListObjects", "ListObjectsV2", "GetBucketLocation", "DeleteBucket", "GetBucketTagging", "PutBucketTagging", "DeleteBucketTagging", "PutObject", "PostObject", "CopyObject", "GetObject", "HeadObject", "DeleteObject", "DeleteObjects", "GetObjectTagging", "PutObjectTagging", "DeleteObjectTagging", "CreateMultipartUpload", "UploadPart", "UploadPartCopy", "CompleteMultipartUpload", "AbortMultipartUpload", "ListParts", "ListMultipartUploads", "GetBucketAcl", "PutBucketAcl", "GetObjectAcl", "PutObjectAcl", "GetBucketOwnershipControls", "PutBucketOwnershipControls" })
            {
                Check.True(OperationScopeMap.ClassifyS3(op).IsMapped, "S3 " + op);
            }

            Check.False(OperationScopeMap.ClassifyS3("PutBucketPolicy").IsMapped, "unsupported S3 operation");
            Expect(OperationScopeMap.ClassifyS3("GetBucketAcl"), ResourceTypeEnum.Container, OperationTypeEnum.Read, "GetBucketAcl");
            Expect(OperationScopeMap.ClassifyS3("GetBucketOwnershipControls"), ResourceTypeEnum.Container, OperationTypeEnum.Read, "GetBucketOwnershipControls");
            Expect(OperationScopeMap.ClassifyS3("PutBucketAcl"), ResourceTypeEnum.Container, OperationTypeEnum.Update, "PutBucketAcl");
            Expect(OperationScopeMap.ClassifyS3("PutBucketOwnershipControls"), ResourceTypeEnum.Container, OperationTypeEnum.Update, "PutBucketOwnershipControls");
            Expect(OperationScopeMap.ClassifyS3("GetObjectAcl"), ResourceTypeEnum.Object, OperationTypeEnum.Read, "GetObjectAcl");
            Expect(OperationScopeMap.ClassifyS3("PutObjectAcl"), ResourceTypeEnum.Object, OperationTypeEnum.Update, "PutObjectAcl");
            return Task.CompletedTask;
        }

        private static void Expect(OperationScope scope, ResourceTypeEnum type, OperationTypeEnum op, string what)
        {
            Check.True(scope.IsMapped, what + " is mapped (" + scope + ")");
            Check.Equal(type, scope.ResourceType, what + " resource type");
            Check.Equal(op, scope.OperationType, what + " operation");
        }

        #endregion

        #region Seeding

        private static int DefinedPermissionCount()
        {
            int n = 0;
            foreach (BuiltInRoleDefinition d in BuiltInRoles.All) n += d.Permissions.Count;
            return n;
        }

        private static async Task CheckSeededAsync(DatabaseDriverBase db, string what)
        {
            EnumerationResult<UserRole> roles = await db.Roles.EnumerateBuiltInAsync(new EnumerationQuery { MaxResults = 1000 }).ConfigureAwait(false);
            Check.Equal(8L, roles.TotalRecords, what + ": eight built-in roles");
            foreach (UserRole r in roles.Objects)
            {
                Check.True(r.IsBuiltIn && r.IsProtected && r.Active && r.TenantId == null, what + ": " + r.Name + " is built in, protected, active, tenantless");
            }

            Check.Equal((long)DefinedPermissionCount(), (await db.Permissions.EnumerateBuiltInAsync(new EnumerationQuery { MaxResults = 1000 }).ConfigureAwait(false)).TotalRecords, what + ": built-in permissions");
            Check.Equal((long)DefinedPermissionCount(), (await db.RolePermissionMaps.EnumerateBuiltInAsync(new EnumerationQuery { MaxResults = 1000 }).ConfigureAwait(false)).TotalRecords, what + ": built-in maps");
        }

        private static async Task SeedIdempotentAsync(WardenAuthorizationFixture f)
        {
            DatabaseDriverBase db = f.Database;
            await CheckSeededAsync(db, "after the first seed").ConfigureAwait(false);
            foreach (BuiltInRoleDefinition d in BuiltInRoles.All)
            {
                UserRole? r = await db.Roles.ReadBuiltInByNameAsync(d.Name).ConfigureAwait(false);
                Check.Equal(d.RoleId, r!.Id, d.Name + " has its stable ID");
            }

            long global = await db.AuthzVersions.ReadAsync(AuthzScopes.Global).ConfigureAwait(false);
            Check.Equal(0, await new BuiltInRoleSeeder(db).SeedAsync().ConfigureAwait(false), "a second seed writes nothing");
            Check.Equal(global, await db.AuthzVersions.ReadAsync(AuthzScopes.Global).ConfigureAwait(false), "a second seed leaves the global version alone");

            // Tamper with built-in records; the seed restores them in place.
            Permission viewer = (await db.Permissions.ReadBuiltInAsync("prm_builtin_viewer_0").ConfigureAwait(false))!;
            viewer.OperationTypes = new List<OperationTypeEnum> { OperationTypeEnum.All };
            await db.Permissions.UpdateAsync(viewer).ConfigureAwait(false);
            Check.True(await db.RolePermissionMaps.DeleteBuiltInAsync("rpm_builtin_editor_1").ConfigureAwait(false), "map removed");
            UserRole editor = (await db.Roles.ReadBuiltInAsync("rol_builtin_editor").ConfigureAwait(false))!;
            editor.Description = "tampered";
            await db.Roles.UpdateAsync(editor).ConfigureAwait(false);
            Permission stray = new Permission { Id = "prm_builtin_viewer_7", TenantId = null, Name = "stray", ResourceTypes = new List<ResourceTypeEnum> { ResourceTypeEnum.All }, OperationTypes = new List<OperationTypeEnum> { OperationTypeEnum.All } };
            await db.Permissions.CreateAsync(stray).ConfigureAwait(false);
            await db.RolePermissionMaps.CreateAsync(new RolePermissionMap { Id = "rpm_builtin_viewer_9", TenantId = null, RoleId = "rol_builtin_viewer", PermissionId = stray.Id }).ConfigureAwait(false);

            int changes = await new BuiltInRoleSeeder(db).SeedAsync().ConfigureAwait(false);
            Check.True(changes >= 4, "the refresh wrote the changes back (" + changes + ")");
            await CheckSeededAsync(db, "after the refresh").ConfigureAwait(false);
            Check.Equal(1, (await db.Permissions.ReadBuiltInAsync("prm_builtin_viewer_0").ConfigureAwait(false))!.OperationTypes.Count, "viewer permission restored");
            Check.NotNull(await db.RolePermissionMaps.ReadBuiltInAsync("rpm_builtin_editor_1").ConfigureAwait(false), "editor map restored");
            Check.True(await db.Permissions.ReadBuiltInAsync("prm_builtin_viewer_7").ConfigureAwait(false) == null, "stray permission removed");
            Check.True(await db.RolePermissionMaps.ReadBuiltInAsync("rpm_builtin_viewer_9").ConfigureAwait(false) == null, "stray map removed");
            Check.Equal(BuiltInRoles.Find(BuiltInRoles.Editor)!.Description, (await db.Roles.ReadBuiltInAsync("rol_builtin_editor").ConfigureAwait(false))!.Description, "description restored");

            // A built-in role found by name under another ID keeps that ID.
            Check.True(await db.Roles.DeleteBuiltInAsync("rol_builtin_auditor").ConfigureAwait(false), "auditor removed");
            UserRole legacy = new UserRole { Id = "rol_legacy_auditor", TenantId = null, Name = BuiltInRoles.Auditor, IsBuiltIn = true, IsProtected = false };
            await db.Roles.CreateAsync(legacy).ConfigureAwait(false);
            await new BuiltInRoleSeeder(db).SeedAsync().ConfigureAwait(false);
            UserRole auditor = (await db.Roles.ReadBuiltInByNameAsync(BuiltInRoles.Auditor).ConfigureAwait(false))!;
            Check.Equal("rol_legacy_auditor", auditor.Id, "the existing ID is preserved");
            Check.True(auditor.IsProtected, "and refreshed");
            Check.Equal(1L, (await db.RolePermissionMaps.EnumerateBuiltInByRoleAsync(auditor.Id, new EnumerationQuery()).ConfigureAwait(false)).TotalRecords, "its permissions are mapped to it");
            Check.True(await db.Roles.ReadBuiltInAsync("rol_builtin_auditor").ConfigureAwait(false) == null, "no duplicate role");
            await CheckSeededAsync(db, "after an ID change").ConfigureAwait(false);
        }

        private static async Task SeedConcurrentAsync()
        {
            await using (WardenIdentityFixture identity = await WardenIdentityFixture.OpenAsync().ConfigureAwait(false))
            {
                // SQLite allows one writer per file, so its replicas share one driver; the others use two.
                bool sqlite = WardenTestDatabase.Provider == DatabaseTypeEnum.Sqlite;
                DatabaseDriverBase second = sqlite ? identity.Database : await WardenTestDatabase.OpenAsync(identity.Settings).ConfigureAwait(false);
                try
                {
                    List<Task<int>> runs = new List<Task<int>>();
                    for (int i = 0; i < 4; i++)
                    {
                        DatabaseDriverBase db = i % 2 == 0 ? identity.Database : second;
                        runs.Add(Task.Run(() => new BuiltInRoleSeeder(db).SeedAsync()));
                    }

                    await Task.WhenAll(runs).ConfigureAwait(false);
                    await CheckSeededAsync(identity.Database, "after concurrent seeds").ConfigureAwait(false);
                    Check.Equal(0, await new BuiltInRoleSeeder(second).SeedAsync().ConfigureAwait(false), "then nothing to do");
                }
                finally
                {
                    if (!sqlite) await second.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        #endregion

        #region Evaluation-Order

        private static async Task EvaluationOrderAsync(WardenAuthorizationFixture f)
        {
            RecordingAuditSink sink = new RecordingAuditSink();
            f.Evaluator.AuditSink = sink;
            Tenant t1 = await f.Identity.TenantAsync("one").ConfigureAwait(false);
            Tenant t2 = await f.Identity.TenantAsync("two").ConfigureAwait(false);
            User plain = await UserAsync(f, t1.Id, "plain@example.com").ConfigureAwait(false);
            User other = await UserAsync(f, t1.Id, "other@example.com").ConfigureAwait(false);
            User sysAdmin = await UserAsync(f, t1.Id, "sys@example.com", isAdmin: true).ConfigureAwait(false);
            User tenantAdmin = await UserAsync(f, t1.Id, "ta@example.com", isTenantAdmin: true).ConfigureAwait(false);
            CredentialSecret sysCred = await f.Identity.Credentials.CreateAsync(t1.Id, sysAdmin.Id, "ci", AuthModeEnum.Hybrid).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);

            OperationScope objRead = OperationScopeMap.ClassifyRest("GET", "/v1.0/containers/c/object", out Dictionary<string, string>? none);
            OperationScope nodeStats = OperationScopeMap.ClassifyRest("GET", "/v1.0/admin/stats", out none);
            OperationScope unmapped = OperationScopeMap.ClassifyRest("GET", "/v1.0/nope", out none);
            OperationScope health = OperationScopeMap.ClassifyRest("GET", "/v1.0/api/health", out none);
            OperationScope whoami = OperationScopeMap.ClassifyManagement("GET", "/v1.0/whoami", out none);
            OperationScope permissions = OperationScopeMap.ClassifyManagement("GET", "/v1.0/tenants/t/users/u/permissions", out none);

            // Anonymous operations pass without authentication; nothing else does.
            RequestContext anonymous = new RequestContext();
            Check.Equal(AuthorizationResultEnum.Permitted, (await f.Evaluator.AuthorizeAsync(anonymous, health, null).ConfigureAwait(false)).Result, "anonymous health");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(new RequestContext(), objRead, X).ConfigureAwait(false)).Result, "unauthenticated");

            // 1. Administrator, even on system-only operations; never on unmapped ones.
            RequestContext admin = WardenAuthorizationFixture.ForAdministrator(null);
            AuthorizationDecision d = await f.Evaluator.AuthorizeAsync(admin, nodeStats, null).ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.Permitted, d.Result, "administrator");
            Check.Equal(AuthorizationEvaluator.BypassAdministrator, admin.Authorization.Bypass, "administrator bypass recorded in the context");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForAdministrator(null), unmapped, null).ConfigureAwait(false)).Result, "unmapped is denied even to administrators");

            // 2. IsAdmin users, in any tenant.
            Check.Equal(AuthorizationEvaluator.BypassIsAdmin, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(sysAdmin, t1.Id), nodeStats, null).ConfigureAwait(false)).Bypass, "IsAdmin on a system route");
            Check.Equal(AuthorizationEvaluator.BypassIsAdmin, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(sysAdmin, t2.Id), objRead, X).ConfigureAwait(false)).Bypass, "IsAdmin in another tenant");

            // 3. IsTenantAdmin, in its own tenant only, and never on system routes.
            RequestContext ta = WardenAuthorizationFixture.ForUser(tenantAdmin, t1.Id);
            Check.Equal(AuthorizationEvaluator.BypassIsTenantAdmin, (await f.Evaluator.AuthorizeAsync(ta, objRead, X).ConfigureAwait(false)).Bypass, "IsTenantAdmin in its tenant");
            Check.Equal(AuthorizationResultEnum.Conflict, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(tenantAdmin, t2.Id), objRead, X).ConfigureAwait(false)).Result, "IsTenantAdmin against another tenant");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(tenantAdmin, t1.Id), nodeStats, null).ConfigureAwait(false)).Result, "IsTenantAdmin on a system route");

            // A credential never inherits its owner's bypass.
            RequestContext cred = WardenAuthorizationFixture.ForCredential(sysCred.Credential, sysAdmin, t1.Id);
            AuthorizationDecision credDecision = await f.Evaluator.AuthorizeAsync(cred, objRead, X).ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, credDecision.Result, "an IsAdmin user's credential is still subject to RBAC");
            Check.True(credDecision.Bypass == null, "no bypass through a credential");

            // 4. RBAC: a user with no grants, in its tenant and across tenants.
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(plain, t1.Id), objRead, X).ConfigureAwait(false)).Result, "no grant");
            Check.Equal(AuthorizationResultEnum.Conflict, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(plain, t2.Id), objRead, X).ConfigureAwait(false)).Result, "another tenant");
            Check.Equal(AuthorizationResultEnum.Permitted, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(plain, t1.Id), whoami, null).ConfigureAwait(false)).Result, "authenticated-only");
            Check.Equal(AuthorizationResultEnum.Permitted, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(plain, t1.Id), permissions, plain.Id).ConfigureAwait(false)).Result, "self");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(plain, t1.Id), permissions, other.Id).ConfigureAwait(false)).Result, "not self");

            await AssignAsync(f, t1.Id, plain.Id, null, BuiltInRoles.Viewer, ResourceScopeEnum.Tenant, null).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);
            RequestContext granted = WardenAuthorizationFixture.ForUser(plain, t1.Id);
            AuthorizationDecision ok = await f.Evaluator.AuthorizeAsync(granted, objRead, X).ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.Permitted, ok.Result, "granted");
            Check.Equal("ObjectRead", granted.RequestType, "request type recorded");
            Check.Equal(ResourceTypeEnum.Object, granted.Authorization.ResourceType!.Value, "resource type recorded");
            Check.Equal(X, granted.Authorization.ResourceId, "resource recorded");
            Check.True(granted.Authorization.MatchedPermissions.Contains("prm_builtin_viewer_0"), "matched permission recorded");

            // The failure body never lists permissions.
            RequestContext deniedCtx = WardenAuthorizationFixture.ForUser(other, t1.Id);
            AuthorizationDecision denied = await f.Evaluator.AuthorizeAsync(deniedCtx, objRead, X).ConfigureAwait(false);
            ErrorResponse body = AuthorizationFailure.Build(deniedCtx, objRead, denied);
            AuthorizationFailure details = (AuthorizationFailure)body.Details!;
            Check.Equal(AuthorizationFailure.DeniedCode, body.Error, "error code");
            Check.Equal("object:read", details.RequiredPermission, "required permission");
            Check.Equal(t1.Id, details.TenantGuid, "tenant echoed");
            Check.Equal(403, AuthorizationFailure.StatusCode(deniedCtx, denied), "403");

            Check.Equal(4, sink.Bypasses.Count, "every bypass reported");
            Check.Equal(9, sink.Denials.Count, "every denial reported");
            Check.True(f.Evaluator.Bypasses == 4 && f.Evaluator.Denials == 9, "counters");
        }

        #endregion

        #region Matrices

        private static async Task BuiltInMatrixAsync(WardenAuthorizationFixture f)
        {
            Tenant t = await f.Identity.TenantAsync("matrix").ConfigureAwait(false);
            List<string> userIds = new List<string>();
            List<List<ReferenceGrant>> expected = new List<List<ReferenceGrant>>();
            List<string> labels = new List<string>();
            int n = 0;
            foreach (BuiltInRoleDefinition def in BuiltInRoles.All)
            {
                for (int variant = 0; variant < 3; variant++)
                {
                    bool scoped = variant == 2;
                    bool inherits = variant != 1;
                    User u = await UserAsync(f, t.Id, "m" + n + "@example.com").ConfigureAwait(false);
                    string? roleId = n % 2 == 0 ? (await f.Database.Roles.ReadBuiltInByNameAsync(def.Name).ConfigureAwait(false))!.Id : null;
                    string? roleName = n % 2 == 0 ? null : def.Name;
                    await AssignAsync(f, t.Id, u.Id, roleId, roleName, scoped ? ResourceScopeEnum.Resource : ResourceScopeEnum.Tenant, scoped ? X : null, inherits).ConfigureAwait(false);
                    userIds.Add(u.Id);
                    expected.Add(ReferenceAuthorizer.BuiltIn(def.Name, scoped, X, inherits));
                    labels.Add(def.Name + (scoped ? "@X" : inherits ? "@tenant" : "@tenant-noinherit"));
                    n++;
                }
            }

            await f.SyncAsync().ConfigureAwait(false);
            await CompareUsersAsync(f, t.Id, userIds, expected, labels, new string?[] { null, X, Y }).ConfigureAwait(false);
        }

        private static async Task GeneratedMatrixAsync(WardenAuthorizationFixture f)
        {
            Random rng = new Random(20261209);
            Tenant t = await f.Identity.TenantAsync("generated").ConfigureAwait(false);
            string[] containers = new string[] { X, Y, Z };
            ResourceTypeEnum[] types = RequestTypes().ToArray();
            OperationTypeEnum[] ops = new OperationTypeEnum[] { OperationTypeEnum.Create, OperationTypeEnum.Read, OperationTypeEnum.Write, OperationTypeEnum.Update, OperationTypeEnum.Delete, OperationTypeEnum.Execute, OperationTypeEnum.Admin };

            // Custom roles with random permits and denies.
            List<UserRole> roles = new List<UserRole>();
            List<List<ReferenceGrant>> rolePermissions = new List<List<ReferenceGrant>>();
            for (int r = 0; r < 10; r++)
            {
                UserRole role = await f.Identity.Roles.CreateRoleAsync(t.Id, "custom" + r, null).ConfigureAwait(false);
                List<ReferenceGrant> perms = new List<ReferenceGrant>();
                int count = 1 + rng.Next(3);
                for (int i = 0; i < count; i++)
                {
                    ReferenceGrant g = new ReferenceGrant();
                    g.Deny = rng.Next(4) == 0;
                    if (rng.Next(10) < 2) g.Types.Add(ResourceTypeEnum.All);
                    else for (int k = 1 + rng.Next(3); k > 0; k--) g.Types.Add(types[rng.Next(types.Length)]);
                    if (rng.Next(10) < 2) g.Operations.Add(OperationTypeEnum.All);
                    else for (int k = 1 + rng.Next(3); k > 0; k--) g.Operations.Add(ops[rng.Next(ops.Length)]);
                    Permission p = await f.Identity.Roles.CreatePermissionAsync(t.Id, "p" + r + "_" + i, g.Deny ? PermissionTypeEnum.Deny : PermissionTypeEnum.Permit, g.Types, g.Operations).ConfigureAwait(false);
                    await f.Identity.Roles.MapAsync(t.Id, role.Id, p.Id).ConfigureAwait(false);
                    perms.Add(g);
                }

                roles.Add(role);
                rolePermissions.Add(perms);
            }

            // Users with one to three assignments at random scopes; user 0 is a tenant administrator (full owner).
            List<string> userIds = new List<string>();
            List<User> users = new List<User>();
            List<List<ReferenceGrant>> userGrants = new List<List<ReferenceGrant>>();
            List<string> labels = new List<string>();
            for (int u = 0; u < 8; u++)
            {
                User user = await UserAsync(f, t.Id, "g" + u + "@example.com", false, u == 0).ConfigureAwait(false);
                List<ReferenceGrant> grants = new List<ReferenceGrant>();
                StringBuilder label = new StringBuilder("user" + u + ":");
                for (int a = 1 + rng.Next(3); a > 0; a--)
                {
                    int r = rng.Next(roles.Count);
                    bool scoped = rng.Next(2) == 0;
                    string? resource = scoped ? containers[rng.Next(containers.Length)] : null;
                    bool inherits = rng.Next(3) != 0;
                    await AssignAsync(f, t.Id, user.Id, roles[r].Id, null, scoped ? ResourceScopeEnum.Resource : ResourceScopeEnum.Tenant, resource, inherits).ConfigureAwait(false);
                    foreach (ReferenceGrant g in rolePermissions[r]) grants.Add(Scoped(g, scoped, resource, inherits));
                    label.Append(" custom" + r + (scoped ? "@" + resource : inherits ? "@tenant" : "@tenant-noinherit"));
                }

                users.Add(user);
                userIds.Add(user.Id);
                userGrants.Add(grants);
                labels.Add(label.ToString());
            }

            // Credentials with role or direct grants, under the owner ceiling.
            List<string> credentialIds = new List<string>();
            List<List<ReferenceGrant>> credentialGrants = new List<List<ReferenceGrant>>();
            List<int> owners = new List<int>();
            for (int c = 0; c < 8; c++)
            {
                int owner = rng.Next(users.Count);
                CredentialSecret secret = await f.Identity.Credentials.CreateAsync(t.Id, users[owner].Id, "c" + c, AuthModeEnum.Hybrid).ConfigureAwait(false);
                List<ReferenceGrant> grants = new List<ReferenceGrant>();
                for (int a = 1 + rng.Next(2); a > 0; a--)
                {
                    bool scoped = rng.Next(2) == 0;
                    string? resource = scoped ? containers[rng.Next(containers.Length)] : null;
                    CredentialScopeAssignment grant = new CredentialScopeAssignment();
                    grant.CredentialId = secret.Credential.Id;
                    grant.ResourceScope = scoped ? ResourceScopeEnum.Resource : ResourceScopeEnum.Tenant;
                    grant.ResourceId = resource;
                    if (rng.Next(2) == 0)
                    {
                        int r = rng.Next(roles.Count);
                        grant.RoleId = roles[r].Id;
                        foreach (ReferenceGrant g in rolePermissions[r]) grants.Add(Scoped(g, scoped, resource, true));
                    }
                    else
                    {
                        ReferenceGrant g = new ReferenceGrant();
                        for (int k = 1 + rng.Next(3); k > 0; k--) g.Types.Add(types[rng.Next(types.Length)]);
                        for (int k = 1 + rng.Next(2); k > 0; k--) g.Operations.Add(ops[rng.Next(ops.Length)]);
                        grant.ResourceTypes = new List<ResourceTypeEnum>(g.Types);
                        grant.OperationTypes = new List<OperationTypeEnum>(g.Operations);
                        grants.Add(Scoped(g, scoped, resource, true));
                    }

                    await f.Identity.Assignments.GrantAsync(t.Id, grant).ConfigureAwait(false);
                }

                credentialIds.Add(secret.Credential.Id);
                credentialGrants.Add(grants);
                owners.Add(owner);
            }

            await f.SyncAsync().ConfigureAwait(false);
            string?[] resources = new string?[] { null, X, Y, Z };
            await CompareUsersAsync(f, t.Id, userIds, userGrants, labels, resources).ConfigureAwait(false);

            List<string> mismatches = new List<string>();
            int checks = 0;
            for (int c = 0; c < credentialIds.Count; c++)
            {
                foreach (ResourceTypeEnum type in RequestTypes())
                {
                    foreach (OperationTypeEnum op in Enum.GetValues<OperationTypeEnum>())
                    {
                        foreach (string? resource in resources)
                        {
                            checks++;
                            AuthorizationResultEnum want = ReferenceAuthorizer.DecideCredential(credentialGrants[c], userGrants[owners[c]], owners[c] == 0, type, op, resource);
                            AuthorizationResultEnum got = await CredentialAsync(f, t.Id, credentialIds[c], type, op, resource).ConfigureAwait(false);
                            if (want != got && mismatches.Count < 10) mismatches.Add("credential" + c + " (owner user" + owners[c] + ") " + type + ":" + op + "@" + (resource ?? "tenant") + " want " + want + " got " + got);
                        }
                    }
                }
            }

            Check.True(mismatches.Count == 0, checks + " credential checks; mismatches: " + String.Join("; ", mismatches));
        }

        private static ReferenceGrant Scoped(ReferenceGrant source, bool scoped, string? resource, bool inherits)
        {
            ReferenceGrant g = new ReferenceGrant();
            g.Deny = source.Deny;
            g.Types = new HashSet<ResourceTypeEnum>(source.Types);
            g.Operations = new HashSet<OperationTypeEnum>(source.Operations);
            g.ResourceScoped = scoped;
            g.ResourceId = scoped ? resource : null;
            g.Inherits = inherits;
            return g;
        }

        private static async Task CompareUsersAsync(WardenAuthorizationFixture f, string tenantId, List<string> userIds, List<List<ReferenceGrant>> expected, List<string> labels, string?[] resources)
        {
            List<string> mismatches = new List<string>();
            int checks = 0;
            for (int i = 0; i < userIds.Count; i++)
            {
                foreach (ResourceTypeEnum type in RequestTypes())
                {
                    foreach (OperationTypeEnum op in Enum.GetValues<OperationTypeEnum>())
                    {
                        foreach (string? resource in resources)
                        {
                            checks++;
                            AuthorizationResultEnum want = ReferenceAuthorizer.Decide(expected[i], type, op, resource);
                            AuthorizationResultEnum got = await UserAsync(f, tenantId, userIds[i], type, op, resource).ConfigureAwait(false);
                            if (want != got && mismatches.Count < 10) mismatches.Add(labels[i] + " " + type + ":" + op + "@" + (resource ?? "tenant") + " want " + want + " got " + got);
                        }
                    }
                }
            }

            Check.True(checks > 1000, "the matrix is not trivial (" + checks + ")");
            Check.True(mismatches.Count == 0, checks + " checks; mismatches: " + String.Join("; ", mismatches));
        }

        #endregion

        #region Scope-Inheritance-Ceiling-Deny

        private static async Task ResourceScopeAsync(WardenAuthorizationFixture f)
        {
            Tenant t = await f.Identity.TenantAsync("scope").ConfigureAwait(false);
            User u = await UserAsync(f, t.Id, "editor@example.com").ConfigureAwait(false);
            await AssignAsync(f, t.Id, u.Id, null, BuiltInRoles.Editor, ResourceScopeEnum.Resource, X).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);

            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, u.Id, ResourceTypeEnum.Object, OperationTypeEnum.Update, X).ConfigureAwait(false), "write in X");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await UserAsync(f, t.Id, u.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, Y).ConfigureAwait(false), "read in Y");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await UserAsync(f, t.Id, u.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, null).ConfigureAwait(false), "tenant-level read");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await UserAsync(f, t.Id, u.Id, ResourceTypeEnum.Channel, OperationTypeEnum.Read, X).ConfigureAwait(false), "channels are tenant-wide, so a container grant does not reach them");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await UserAsync(f, t.Id, u.Id, ResourceTypeEnum.Script, OperationTypeEnum.Read, X).ConfigureAwait(false), "and so are scripts");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await UserAsync(f, t.Id, u.Id, ResourceTypeEnum.Container, OperationTypeEnum.Delete, X).ConfigureAwait(false), "editors cannot delete the container");

            OperationScope list = OperationScopeMap.ClassifyRest("GET", "/v1.0/containers", out Dictionary<string, string>? none);
            Check.True(list.IsCollection, "container list is a collection");
            Check.Equal(AuthorizationResultEnum.Permitted, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(u, t.Id), list, null).ConfigureAwait(false)).Result, "a container grant lets the user list");
            EffectivePermissionSet set = await f.Resolver.ResolveAsync(t.Id, PrincipalTypeEnum.User, u.Id).ConfigureAwait(false);
            List<string> visible = PermissionEvaluator.Filter(set, ResourceTypeEnum.Container, OperationTypeEnum.Read, new string[] { X, Y, Z }, false);
            Check.Equal(1, visible.Count, "only X is visible");
            Check.Equal(X, visible[0], "X");

            User nobody = await UserAsync(f, t.Id, "nobody@example.com").ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(nobody, t.Id), list, null).ConfigureAwait(false)).Result, "no grant, no list");
        }

        private static async Task InheritanceAsync(WardenAuthorizationFixture f)
        {
            Tenant t = await f.Identity.TenantAsync("inherit").ConfigureAwait(false);
            User off = await UserAsync(f, t.Id, "off@example.com").ConfigureAwait(false);
            User on = await UserAsync(f, t.Id, "on@example.com").ConfigureAwait(false);
            await AssignAsync(f, t.Id, off.Id, null, BuiltInRoles.Viewer, ResourceScopeEnum.Tenant, null, false).ConfigureAwait(false);
            await AssignAsync(f, t.Id, on.Id, null, BuiltInRoles.Viewer, ResourceScopeEnum.Tenant, null, true).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);

            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, off.Id, ResourceTypeEnum.Container, OperationTypeEnum.Read, null).ConfigureAwait(false), "tenant-level read without inheritance");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await UserAsync(f, t.Id, off.Id, ResourceTypeEnum.Container, OperationTypeEnum.Read, X).ConfigureAwait(false), "no resource read without inheritance");
            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, off.Id, ResourceTypeEnum.Channel, OperationTypeEnum.Read, X).ConfigureAwait(false), "a resource ID plays no part for channels");
            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, on.Id, ResourceTypeEnum.Container, OperationTypeEnum.Read, X).ConfigureAwait(false), "resource read with inheritance");
            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, on.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, Y).ConfigureAwait(false), "any resource with inheritance");
        }

        private static async Task OwnerCeilingAsync(WardenAuthorizationFixture f)
        {
            Tenant t = await f.Identity.TenantAsync("ceiling").ConfigureAwait(false);
            User viewer = await UserAsync(f, t.Id, "viewer@example.com").ConfigureAwait(false);
            await AssignAsync(f, t.Id, viewer.Id, null, BuiltInRoles.Viewer, ResourceScopeEnum.Resource, X).ConfigureAwait(false);
            CredentialSecret wide = await f.Identity.Credentials.CreateAsync(t.Id, viewer.Id, "wide", AuthModeEnum.Hybrid).ConfigureAwait(false);
            await f.Identity.Assignments.GrantAsync(t.Id, new CredentialScopeAssignment { CredentialId = wide.Credential.Id, RoleName = BuiltInRoles.TenantAdmin }).ConfigureAwait(false);

            User denier = await UserAsync(f, t.Id, "denier@example.com").ConfigureAwait(false);
            await AssignAsync(f, t.Id, denier.Id, null, BuiltInRoles.TenantAdmin, ResourceScopeEnum.Tenant, null).ConfigureAwait(false);
            UserRole noDelete = await CustomRoleAsync(f, t.Id, "no-delete", PermissionTypeEnum.Deny, new ResourceTypeEnum[] { ResourceTypeEnum.Object }, new OperationTypeEnum[] { OperationTypeEnum.Delete }).ConfigureAwait(false);
            await AssignAsync(f, t.Id, denier.Id, noDelete.Id, null, ResourceScopeEnum.Tenant, null).ConfigureAwait(false);
            CredentialSecret denied = await f.Identity.Credentials.CreateAsync(t.Id, denier.Id, "d", AuthModeEnum.Hybrid).ConfigureAwait(false);
            await f.Identity.Assignments.GrantAsync(t.Id, new CredentialScopeAssignment { CredentialId = denied.Credential.Id, RoleName = BuiltInRoles.TenantAdmin }).ConfigureAwait(false);

            User full = await UserAsync(f, t.Id, "full@example.com", false, true).ConfigureAwait(false);
            CredentialSecret narrow = await f.Identity.Credentials.CreateAsync(t.Id, full.Id, "n", AuthModeEnum.Hybrid).ConfigureAwait(false);
            await f.Identity.Assignments.GrantAsync(t.Id, new CredentialScopeAssignment { CredentialId = narrow.Credential.Id, RoleName = BuiltInRoles.Viewer, ResourceScope = ResourceScopeEnum.Resource, ResourceId = X }).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);

            Check.Equal(AuthorizationResultEnum.Permitted, await CredentialAsync(f, t.Id, wide.Credential.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X).ConfigureAwait(false), "within the owner's access");
            AuthorizationDecision capped = await f.Evaluator.EvaluateAsync(t.Id, PrincipalTypeEnum.Credential, wide.Credential.Id, ResourceTypeEnum.Object, OperationTypeEnum.Update, X, false).ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, capped.Result, "beyond the owner's access");
            Check.True(capped.Reason.Contains("owner ceiling", StringComparison.Ordinal), "the reason names the ceiling: " + capped.Reason);
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await CredentialAsync(f, t.Id, wide.Credential.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, Y).ConfigureAwait(false), "another container");
            Check.Equal(AuthorizationResultEnum.DeniedExplicit, await CredentialAsync(f, t.Id, denied.Credential.Id, ResourceTypeEnum.Object, OperationTypeEnum.Delete, X).ConfigureAwait(false), "an owner's deny reaches the credential");
            Check.Equal(AuthorizationResultEnum.Permitted, await CredentialAsync(f, t.Id, denied.Credential.Id, ResourceTypeEnum.Object, OperationTypeEnum.Update, X).ConfigureAwait(false), "the rest of the owner's access");
            Check.Equal(AuthorizationResultEnum.Permitted, await CredentialAsync(f, t.Id, narrow.Credential.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X).ConfigureAwait(false), "a tenant administrator's credential");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await CredentialAsync(f, t.Id, narrow.Credential.Id, ResourceTypeEnum.Object, OperationTypeEnum.Update, X).ConfigureAwait(false), "is still held to its own grants");

            // With the ceiling off, the credential's grants stand alone.
            EffectivePermissionResolver noCeiling = new EffectivePermissionResolver(f.Database, new AuthorizationOptions { OwnerCeiling = false });
            EffectivePermissionSet alone = await noCeiling.ResolveAsync(t.Id, PrincipalTypeEnum.Credential, wide.Credential.Id).ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.Permitted, PermissionEvaluator.Evaluate(alone, ResourceTypeEnum.Object, OperationTypeEnum.Update, X, false).Result, "ceiling off");

            // A disabled owner disables the credential.
            viewer.Active = false;
            await f.Identity.Users.UpdateAsync(t.Id, viewer).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await CredentialAsync(f, t.Id, wide.Credential.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X).ConfigureAwait(false), "owner disabled");

            // A credential without an owner is denied under the ceiling.
            Credential orphan = new Credential { TenantId = t.Id, UserId = "", Name = "orphan", AccessKey = "access_orphan_" + Guid.NewGuid().ToString("N"), SecretKeyEncrypted = "x", SecretKeyLast4 = "xxxx" };
            await f.Database.Credentials.CreateAsync(orphan).ConfigureAwait(false);
            await f.Identity.Assignments.GrantAsync(t.Id, new CredentialScopeAssignment { CredentialId = orphan.Id, RoleName = BuiltInRoles.TenantAdmin }).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);
            AuthorizationDecision orphaned = await f.Evaluator.EvaluateAsync(t.Id, PrincipalTypeEnum.Credential, orphan.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X, false).ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, orphaned.Result, "no owner");
        }

        private static async Task DenyWinsAsync(WardenAuthorizationFixture f)
        {
            Tenant t = await f.Identity.TenantAsync("deny").ConfigureAwait(false);

            // A resource-scoped deny beats a tenant-wide permit, for that resource only.
            User a = await UserAsync(f, t.Id, "a@example.com").ConfigureAwait(false);
            await AssignAsync(f, t.Id, a.Id, null, BuiltInRoles.TenantAdmin, ResourceScopeEnum.Tenant, null).ConfigureAwait(false);
            UserRole denyObjects = await CustomRoleAsync(f, t.Id, "deny-objects", PermissionTypeEnum.Deny, new ResourceTypeEnum[] { ResourceTypeEnum.Object }, new OperationTypeEnum[] { OperationTypeEnum.All }).ConfigureAwait(false);
            await AssignAsync(f, t.Id, a.Id, denyObjects.Id, null, ResourceScopeEnum.Resource, X).ConfigureAwait(false);

            // A tenant-wide deny beats a resource-scoped permit.
            User b = await UserAsync(f, t.Id, "b@example.com").ConfigureAwait(false);
            await AssignAsync(f, t.Id, b.Id, null, BuiltInRoles.ContainerAdmin, ResourceScopeEnum.Resource, X).ConfigureAwait(false);
            UserRole denyDelete = await CustomRoleAsync(f, t.Id, "deny-delete", PermissionTypeEnum.Deny, new ResourceTypeEnum[] { ResourceTypeEnum.All }, new OperationTypeEnum[] { OperationTypeEnum.Delete }).ConfigureAwait(false);
            await AssignAsync(f, t.Id, b.Id, denyDelete.Id, null, ResourceScopeEnum.Tenant, null).ConfigureAwait(false);

            // A tenant deny that does not inherit stays at tenant level.
            User c = await UserAsync(f, t.Id, "c@example.com").ConfigureAwait(false);
            await AssignAsync(f, t.Id, c.Id, null, BuiltInRoles.Viewer, ResourceScopeEnum.Resource, X).ConfigureAwait(false);
            UserRole denyRead = await CustomRoleAsync(f, t.Id, "deny-read", PermissionTypeEnum.Deny, new ResourceTypeEnum[] { ResourceTypeEnum.Container }, new OperationTypeEnum[] { OperationTypeEnum.Read }).ConfigureAwait(false);
            await AssignAsync(f, t.Id, c.Id, denyRead.Id, null, ResourceScopeEnum.Tenant, null, false).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);

            AuthorizationDecision explicitDeny = await f.Evaluator.EvaluateAsync(t.Id, PrincipalTypeEnum.User, a.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X, false).ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.DeniedExplicit, explicitDeny.Result, "resource deny over tenant permit");
            Check.Equal(1, explicitDeny.MatchedPermissions.Count, "the deny is the matched permission");
            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, a.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, Y).ConfigureAwait(false), "other resources unaffected");
            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, a.Id, ResourceTypeEnum.Container, OperationTypeEnum.Read, X).ConfigureAwait(false), "other types unaffected");
            Check.Equal(AuthorizationResultEnum.DeniedExplicit, await UserAsync(f, t.Id, b.Id, ResourceTypeEnum.Object, OperationTypeEnum.Delete, X).ConfigureAwait(false), "tenant deny over resource permit");
            Check.Equal(AuthorizationResultEnum.DeniedExplicit, await UserAsync(f, t.Id, b.Id, ResourceTypeEnum.Object, OperationTypeEnum.Write, X).ConfigureAwait(false), "Write includes Delete, so the deny matches");
            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, b.Id, ResourceTypeEnum.Object, OperationTypeEnum.Update, X).ConfigureAwait(false), "other operations unaffected");
            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, c.Id, ResourceTypeEnum.Container, OperationTypeEnum.Read, X).ConfigureAwait(false), "a non-inheriting deny does not reach resources");
            Check.Equal(AuthorizationResultEnum.DeniedExplicit, await UserAsync(f, t.Id, c.Id, ResourceTypeEnum.Container, OperationTypeEnum.Read, null).ConfigureAwait(false), "but applies at tenant level");
        }

        #endregion

        #region Roles

        private static async Task RoleFallbackAsync(WardenAuthorizationFixture f)
        {
            Tenant t = await f.Identity.TenantAsync("fallback").ConfigureAwait(false);
            User byName = await UserAsync(f, t.Id, "byname@example.com").ConfigureAwait(false);
            await AssignAsync(f, t.Id, byName.Id, null, BuiltInRoles.Viewer, ResourceScopeEnum.Tenant, null).ConfigureAwait(false);
            User staleId = await UserAsync(f, t.Id, "stale@example.com").ConfigureAwait(false);
            await f.Database.UserRoleAssignments.CreateAsync(new UserRoleAssignment { TenantId = t.Id, UserId = staleId.Id, RoleId = "rol_gone", RoleName = BuiltInRoles.Editor }).ConfigureAwait(false);
            User deadRef = await UserAsync(f, t.Id, "dead@example.com").ConfigureAwait(false);
            await f.Database.UserRoleAssignments.CreateAsync(new UserRoleAssignment { TenantId = t.Id, UserId = deadRef.Id, RoleId = "rol_gone" }).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);

            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, byName.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X).ConfigureAwait(false), "by name");
            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, staleId.Id, ResourceTypeEnum.Object, OperationTypeEnum.Update, X).ConfigureAwait(false), "unknown ID falls back to the name");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await UserAsync(f, t.Id, deadRef.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X).ConfigureAwait(false), "unknown ID without a name resolves to nothing");

            // The built-in record is gone: the definition in code answers.
            Check.True(await f.Database.Roles.DeleteBuiltInAsync("rol_builtin_viewer").ConfigureAwait(false), "viewer record removed");
            await f.SyncAsync().ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, byName.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X).ConfigureAwait(false), "built-in definition fallback");
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await UserAsync(f, t.Id, byName.Id, ResourceTypeEnum.Object, OperationTypeEnum.Update, X).ConfigureAwait(false), "with the definition's permissions only");
            await new BuiltInRoleSeeder(f.Database).SeedAsync().ConfigureAwait(false);
            Check.NotNull(await f.Database.Roles.ReadBuiltInAsync("rol_builtin_viewer").ConfigureAwait(false), "reseeded with the same ID");

            // A tenant role with the same name wins the name lookup.
            UserRole shadow = await CustomRoleAsync(f, t.Id, BuiltInRoles.Viewer, PermissionTypeEnum.Deny, new ResourceTypeEnum[] { ResourceTypeEnum.Object }, new OperationTypeEnum[] { OperationTypeEnum.Read }).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.DeniedExplicit, await UserAsync(f, t.Id, byName.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X).ConfigureAwait(false), "tenant role shadows the built-in name");

            // A disabled role grants nothing.
            shadow.Active = false;
            await f.Identity.Roles.UpdateRoleAsync(t.Id, shadow).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await UserAsync(f, t.Id, byName.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X).ConfigureAwait(false), "disabled role");

            // A legacy tenant-wide map grants its role.
            User legacy = await UserAsync(f, t.Id, "legacy@example.com").ConfigureAwait(false);
            await f.Identity.Assignments.MapAsync(t.Id, legacy.Id, "rol_builtin_editor").ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, legacy.Id, ResourceTypeEnum.Object, OperationTypeEnum.Delete, Y).ConfigureAwait(false), "legacy map");
        }

        private static async Task CloneAsync(WardenAuthorizationFixture f)
        {
            Tenant t = await f.Identity.TenantAsync("clone").ConfigureAwait(false);
            UserRole clone = await f.Identity.Roles.CloneRoleAsync(t.Id, "rol_builtin_editor", "MyEditor", null).ConfigureAwait(false);
            Check.Equal(t.Id, clone.TenantId, "the clone is a tenant role");
            Check.False(clone.IsBuiltIn || clone.IsProtected, "the clone is a plain custom role");
            EnumerationResult<RolePermissionMap> maps = await f.Identity.Roles.EnumerateMapsAsync(t.Id, clone.Id, new EnumerationQuery()).ConfigureAwait(false);
            Check.Equal(3L, maps.TotalRecords, "every permission copied");
            foreach (RolePermissionMap m in maps.Objects)
            {
                Check.NotNull(await f.Database.Permissions.ReadAsync(t.Id, m.PermissionId).ConfigureAwait(false), "copied into tenant permissions");
            }

            User u = await UserAsync(f, t.Id, "clone@example.com").ConfigureAwait(false);
            await AssignAsync(f, t.Id, u.Id, clone.Id, null, ResourceScopeEnum.Resource, X).ConfigureAwait(false);
            await f.SyncAsync().ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.Permitted, await UserAsync(f, t.Id, u.Id, ResourceTypeEnum.Object, OperationTypeEnum.Update, X).ConfigureAwait(false), "the clone grants what Editor grants");

            // The copy is editable.
            foreach (RolePermissionMap m in maps.Objects)
            {
                Permission p = (await f.Database.Permissions.ReadAsync(t.Id, m.PermissionId).ConfigureAwait(false))!;
                if (!p.ResourceTypes.Contains(ResourceTypeEnum.Object)) continue;
                p.OperationTypes = new List<OperationTypeEnum> { OperationTypeEnum.Read };
                await f.Identity.Roles.UpdatePermissionAsync(t.Id, p).ConfigureAwait(false);
            }

            await f.SyncAsync().ConfigureAwait(false);
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, await UserAsync(f, t.Id, u.Id, ResourceTypeEnum.Object, OperationTypeEnum.Update, X).ConfigureAwait(false), "the edited clone");
            Check.Equal(4, (await f.Database.Permissions.ReadBuiltInAsync("prm_builtin_editor_0").ConfigureAwait(false))!.OperationTypes.Count + 1, "the built-in permission is untouched");

            UserRole byName = await f.Identity.Roles.CloneRoleAsync(t.Id, BuiltInRoles.Viewer, "MyViewer", "mine").ConfigureAwait(false);
            Check.Equal("mine", byName.Description, "clone by built-in name");
            await ExpectRuleAsync(IdentityRuleEnum.NotFound, () => f.Identity.Roles.CloneRoleAsync(t.Id, "rol_nope", "x", null), "unknown source").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.Conflict, () => f.Identity.Roles.CloneRoleAsync(t.Id, BuiltInRoles.Viewer, "MyViewer", null), "name taken").ConfigureAwait(false);
            UserRole builtIn = (await f.Database.Roles.ReadBuiltInAsync("rol_builtin_editor").ConfigureAwait(false))!;
            await ExpectRuleAsync(IdentityRuleEnum.BuiltIn, () => f.Identity.Roles.UpdateRoleAsync(t.Id, builtIn), "built-in role edit").ConfigureAwait(false);
            Permission builtInPermission = (await f.Database.Permissions.ReadBuiltInAsync("prm_builtin_editor_0").ConfigureAwait(false))!;
            await ExpectRuleAsync(IdentityRuleEnum.BuiltIn, () => f.Identity.Roles.UpdatePermissionAsync(t.Id, builtInPermission), "built-in permission edit").ConfigureAwait(false);
            await ExpectRuleAsync(IdentityRuleEnum.BuiltIn, () => f.Identity.Roles.DeleteRoleAsync(t.Id, builtIn.Id), "built-in role delete").ConfigureAwait(false);
        }

        private static async Task AdminRoutesNoFallbackAsync(WardenAuthorizationFixture strict)
        {
            Tenant st = await strict.Identity.TenantAsync("strict").ConfigureAwait(false);
            User su = await UserAsync(strict, st.Id, "strict@example.com").ConfigureAwait(false);
            await strict.SyncAsync().ConfigureAwait(false);
            OperationScope tenantRead = OperationScopeMap.ClassifyManagement("GET", "/v1.0/tenants/t/", out Dictionary<string, string>? none);
            Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await strict.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(su, st.Id), tenantRead, null).ConfigureAwait(false)).Result, "the fallback is off by default");

            AuthorizationOptions options = new AuthorizationOptions { UnassignedFallback = true };
            await using (WardenAuthorizationFixture f = await WardenAuthorizationFixture.OpenAsync(options).ConfigureAwait(false))
            {
                Tenant t = await f.Identity.TenantAsync("compat").ConfigureAwait(false);
                User unassigned = await UserAsync(f, t.Id, "unassigned@example.com").ConfigureAwait(false);
                User other = await UserAsync(f, t.Id, "other@example.com").ConfigureAwait(false);
                User custom = await UserAsync(f, t.Id, "custom@example.com").ConfigureAwait(false);
                await AssignAsync(f, t.Id, custom.Id, null, BuiltInRoles.Custom, ResourceScopeEnum.Tenant, null).ConfigureAwait(false);
                User owner = await UserAsync(f, t.Id, "owner@example.com").ConfigureAwait(false);
                await AssignAsync(f, t.Id, owner.Id, null, BuiltInRoles.ContainerAdmin, ResourceScopeEnum.Resource, X).ConfigureAwait(false);
                CredentialSecret bare = await f.Identity.Credentials.CreateAsync(t.Id, owner.Id, "bare", AuthModeEnum.Hybrid).ConfigureAwait(false);
                await f.SyncAsync().ConfigureAwait(false);

                RequestContext ctx = WardenAuthorizationFixture.ForUser(unassigned, t.Id);
                Check.Equal(AuthorizationResultEnum.Permitted, (await f.Evaluator.AuthorizeAsync(ctx, tenantRead, null).ConfigureAwait(false)).Result, "an unassigned user is a tenant member");
                string[] adminRoutes = new string[]
                {
                    "GET /v1.0/tenants/t/users", "PUT /v1.0/tenants/t/users", "GET /v1.0/tenants/t/roles", "PUT /v1.0/tenants/t/userroleassignments",
                    "GET /v1.0/tenants/t/credentials", "GET /v1.0/tenants/t/audit", "PUT /v1.0/tenants/t"
                };
                foreach (string route in adminRoutes)
                {
                    string[] parts = route.Split(' ');
                    OperationScope scope = OperationScopeMap.ClassifyManagement(parts[0], parts[1], out none);
                    Check.True(scope.IsAdminClass, route + " is admin-class");
                    Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(unassigned, t.Id), scope, null).ConfigureAwait(false)).Result, route + " refuses the unassigned user");
                }

                OperationScope inspect = OperationScopeMap.ClassifyManagement("GET", "/v1.0/tenants/t/users/u/permissions", out none);
                Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(unassigned, t.Id), inspect, other.Id).ConfigureAwait(false)).Result, "permission inspection of another user");
                Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForUser(custom, t.Id), tenantRead, null).ConfigureAwait(false)).Result, "an assigned user gets no fallback");

                // A credential without grants falls back to its owner's access, never on admin-class operations.
                OperationScope objWrite = OperationScopeMap.ClassifyRest("PUT", "/v1.0/containers/c/object", out none);
                OperationScope backup = OperationScopeMap.ClassifyRest("POST", "/v1.0/backups", out none);
                OperationScope flush = OperationScopeMap.ClassifyCommand(new List<string> { "FLUSHDB" });
                RequestContext credCtx = WardenAuthorizationFixture.ForCredential(bare.Credential, owner, t.Id);
                Check.Equal(AuthorizationResultEnum.Permitted, (await f.Evaluator.AuthorizeAsync(credCtx, objWrite, X).ConfigureAwait(false)).Result, "fallback within the owner's access");
                Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForCredential(bare.Credential, owner, t.Id), objWrite, Y).ConfigureAwait(false)).Result, "fallback capped by the owner");
                Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForCredential(bare.Credential, owner, t.Id), backup, X).ConfigureAwait(false)).Result, "backups never use the fallback");
                Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await f.Evaluator.AuthorizeAsync(WardenAuthorizationFixture.ForCredential(bare.Credential, owner, t.Id), flush, X).ConfigureAwait(false)).Result, "flush never uses the fallback");
            }
        }

        #endregion

        #region Cache

        private static Task CacheTelemetryAsync()
        {
            using (WardenMetricCapture capture = new WardenMetricCapture())
            {
                AuthorizationCache cache = new AuthorizationCache(1);
                string key = AuthorizationCache.Key("ten_a", PrincipalTypeEnum.User, "usr_a");
                EffectivePermissionSet? found;
                Check.False(cache.TryGet(key, 1, 1, out found), "an empty cache misses");
                EffectivePermissionSet set = new EffectivePermissionSet("ten_a", PrincipalTypeEnum.User, "usr_a", true, null, false, null, null, null, null, 1, 1);
                cache.Set(key, set);
                Check.True(cache.TryGet(key, 1, 1, out found), "a cached set hits");
                Check.False(cache.TryGet(key, 2, 1, out found), "a newer tenant version misses");
                cache.Set(AuthorizationCache.Key("ten_a", PrincipalTypeEnum.User, "usr_b"), set);
                cache.Clear();
                capture.Observe();
                Check.Equal(1L, capture.Sum(WardenTelemetry.CacheEventsTotal, "cache=authorization", "event=hit"), "hits");
                Check.Equal(2L, capture.Sum(WardenTelemetry.CacheEventsTotal, "cache=authorization", "event=miss"), "misses");
                Check.Equal(1L, capture.Sum(WardenTelemetry.CacheEventsTotal, "cache=authorization", "event=evict"), "evictions at MaxEntries");
                Check.Equal(1L, capture.Sum(WardenTelemetry.CacheEventsTotal, "cache=authorization", "event=clear"), "clears");
            }

            return Task.CompletedTask;
        }

        private static async Task CacheAcrossReplicasAsync()
        {
            AuthorizationOptions options = new AuthorizationOptions();
            await using (WardenAuthorizationFixture a = await WardenAuthorizationFixture.OpenAsync(options).ConfigureAwait(false))
            {
                DatabaseDriverBase driverB = await WardenTestDatabase.OpenAsync(a.Identity.Settings).ConfigureAwait(false);
                AuthzVersionMonitor monitorB = new AuthzVersionMonitor(driverB.AuthzVersions, options.VersionPollIntervalMs);
                try
                {
                    AuthorizationCache cacheB = new AuthorizationCache();
                    EffectivePermissionResolver resolverB = new EffectivePermissionResolver(driverB, options, monitorB, cacheB);
                    AuthorizationEvaluator replicaB = new AuthorizationEvaluator(resolverB);
                    int changes = 0;
                    monitorB.Changed += (s, e) => System.Threading.Interlocked.Increment(ref changes);
                    monitorB.Start();

                    Tenant t = await a.Identity.TenantAsync("replicas").ConfigureAwait(false);
                    User u = await UserAsync(a, t.Id, "replica@example.com").ConfigureAwait(false);
                    Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await replicaB.EvaluateAsync(t.Id, PrincipalTypeEnum.User, u.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X, false).ConfigureAwait(false)).Result, "no grant yet");
                    long hits = cacheB.Hits;
                    Check.Equal(AuthorizationResultEnum.DeniedImplicit, (await replicaB.EvaluateAsync(t.Id, PrincipalTypeEnum.User, u.Id, ResourceTypeEnum.Object, OperationTypeEnum.Read, X, false).ConfigureAwait(false)).Result, "still no grant");
                    Check.True(cacheB.Hits > hits, "the second check is answered from the cache");

                    // Grant on replica A; replica B sees it within 2 seconds.
                    UserRoleAssignment grant = await AssignAsync(a, t.Id, u.Id, null, BuiltInRoles.Viewer, ResourceScopeEnum.Tenant, null).ConfigureAwait(false);
                    long grantMs = await WaitForAsync(replicaB, t.Id, u.Id, AuthorizationResultEnum.Permitted).ConfigureAwait(false);
                    Check.True(grantMs <= 2000, "grant seen in " + grantMs + " ms");

                    // Revoke on replica A; replica B sees it within 2 seconds.
                    await a.Identity.Assignments.UnassignAsync(t.Id, grant.Id).ConfigureAwait(false);
                    long revokeMs = await WaitForAsync(replicaB, t.Id, u.Id, AuthorizationResultEnum.DeniedImplicit).ConfigureAwait(false);
                    Check.True(revokeMs <= 2000, "revocation seen in " + revokeMs + " ms");
                    Check.True(System.Threading.Volatile.Read(ref changes) >= 2, "the monitor reported the changes");
                    Check.True(monitorB.Polls > 0, "the monitor polled");
                }
                finally
                {
                    monitorB.Dispose();
                    await driverB.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        private static async Task<long> WaitForAsync(AuthorizationEvaluator evaluator, string tenantId, string userId, AuthorizationResultEnum wanted)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000)
            {
                AuthorizationDecision d = await evaluator.EvaluateAsync(tenantId, PrincipalTypeEnum.User, userId, ResourceTypeEnum.Object, OperationTypeEnum.Read, X, false).ConfigureAwait(false);
                if (d.Result == wanted) return sw.ElapsedMilliseconds;
                await Task.Delay(25).ConfigureAwait(false);
            }

            return sw.ElapsedMilliseconds;
        }

        #endregion
    }
}
