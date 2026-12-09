namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Reflection;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core.Models;
    using SyslogLogging;
    using Touchstone.Core;

    /// <summary>
    /// W13: PepperX's MCP server through Warden's MCP over TCP port to an in-process PepperX node (Memory mode, MCP over
    /// TCP behind inbound PROXY v2 from 127.0.0.1), over the real container namespace (W7). Pre-authentication refusals,
    /// <c>warden/authenticate</c> success and failure in both forms, two tenants with the same container name, both
    /// framings, denials per role, <c>tools/list</c> filtering, unknown tools and methods, batches, system administrator
    /// tools, revocation closing the connection after a JSON-RPC error, session history, and no backend (<c>wx-</c>) name
    /// in any frame.
    /// </summary>
    public static class WardenMcpTcpEndToEndSuite
    {
        private const string _SuiteId = "WardenMcpTcpEndToEnd";
        private const string _Password = "correct horse battery";
        private const string _Version = "2025-03-26";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden MCP over TCP data plane end to end",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "McpTcp", "MCP over TCP through Warden to PepperX: handshake, tenants, roles, batches, rewrites, revocation", ct => McpTcpAsync(ct))
                });
        }

        private static async Task McpTcpAsync(CancellationToken ct)
        {
            await using (RestTestServer node = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, true, s =>
            {
                s.Mcp.ProxyProtocol.Enabled = true;
                s.Mcp.ProxyProtocol.TrustedProxies = new List<string> { "127.0.0.1" };
            }, ct).ConfigureAwait(false))
            {
                WardenSettings settings = NewSettings(node);
                LoggingModule logging = new LoggingModule();
                logging.Settings.EnableConsole = false;
                List<McpTcpTestClient> clients = new List<McpTcpTestClient>();

                using (CancellationTokenSource cts = new CancellationTokenSource())
                using (WardenServer server = new WardenServer(settings, logging))
                {
                    try
                    {
                        Task run = await StartAsync(server, cts.Token, ct).ConfigureAwait(false);
                        Check.NotNull(server.McpTcpSessions, "MCP over TCP handler registered");
                        await RunAsync(server, settings, node, clients, ct).ConfigureAwait(false);
                        cts.Cancel();
                        await Task.WhenAny(run, Task.Delay(20000, CancellationToken.None)).ConfigureAwait(false);
                    }
                    finally
                    {
                        foreach (McpTcpTestClient client in clients) client.Dispose();
                    }
                }
            }
        }

        private static async Task RunAsync(WardenServer server, WardenSettings settings, RestTestServer node, List<McpTcpTestClient> clients, CancellationToken ct)
        {
            int port = settings.DataPlane.McpTcp.Port;
            byte[]? secretKey;
            KeyMaterial.TryDecode(settings.Auth.SecretEncryptionKey, out secretKey);
            CredentialService credentials = new CredentialService(server.Database!, new SecretProtector(secretKey!));
            TenantService tenants = new TenantService(server.Database!);
            UserService users = new UserService(server.Database!, new IdentityOptions { PasswordIterations = 1000 });
            AssignmentService assignments = new AssignmentService(server.Database!);

            Tenant a = await tenants.CreateAsync(new Tenant { Name = "tenant-a" }, ct).ConfigureAwait(false);
            Tenant b = await tenants.CreateAsync(new Tenant { Name = "tenant-b" }, ct).ConfigureAwait(false);
            string adminA = await CredentialAsync(users, credentials, assignments, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
            string adminB = await CredentialAsync(users, credentials, assignments, b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
            string nobodyA = await CredentialAsync(users, credentials, assignments, a.Id, "nobody@a.example", null, ct).ConfigureAwait(false);
            string reply;

            // Before authentication: only warden/authenticate; nothing reaches a node.
            McpTcpTestClient anon = await ConnectAsync(port, false, clients, ct).ConfigureAwait(false);
            reply = await anon.CallAsync(Request(1, "ping", null), "1", ct).ConfigureAwait(false);
            Check.Equal(-32040, ErrorCode(reply), "a ping before authenticating: " + reply);
            reply = await anon.CallAsync(Request(2, "initialize", Initialize()), "2", ct).ConfigureAwait(false);
            Check.Equal(-32040, ErrorCode(reply), "initialize before authenticating: " + reply);
            reply = await anon.CallAsync(Call(3, "pepperx_container_list", "{}"), "3", ct).ConfigureAwait(false);
            Check.Equal(-32040, ErrorCode(reply), "a tool call before authenticating: " + reply);
            await anon.SendAsync(Notification("notifications/initialized"), ct).ConfigureAwait(false);
            reply = await anon.CallAsync("[" + Request(4, "ping", null) + "," + Authenticate(5, adminA) + "]", "4", ct).ConfigureAwait(false);
            Dictionary<int, JsonElement> batch = Batch(reply);
            Check.Equal(2, batch.Count, "a batch before authenticating gets one reply per request (the notification got none): " + reply);
            Check.Equal(-32040, Code(batch[4]), "the ping in it");
            Check.Equal(-32600, Code(batch[5]), "warden/authenticate cannot be batched");

            // Authentication failures keep the connection open.
            reply = await anon.CallAsync(Authenticate(6, "{\"accessKey\":\"" + Field(adminA, "accessKey") + "\",\"secretKey\":\"wrong\"}"), "6", ct).ConfigureAwait(false);
            Check.Equal(-32040, ErrorCode(reply), "a wrong secret: " + reply);
            reply = await anon.CallAsync(Authenticate(7, "{\"token\":\"not-a-token\"}"), "7", ct).ConfigureAwait(false);
            Check.Equal(-32040, ErrorCode(reply), "a bad token: " + reply);
            reply = await anon.CallAsync(Request(8, "warden/authenticate", null), "8", ct).ConfigureAwait(false);
            Check.Equal(-32602, ErrorCode(reply), "no params: " + reply);
            reply = await anon.CallAsync(Authenticate(9, "{\"email\":\"admin@a.example\",\"password\":\"" + _Password + "\"}"), "9", ct).ConfigureAwait(false);
            Check.Equal(-32602, ErrorCode(reply), "email and password are not accepted: " + reply);
            Check.Equal(0, server.McpTcpSessions!.OpenSessions, "no authenticated session yet");

            // Success: an access key pair.
            reply = await anon.CallAsync(Authenticate(10, adminA), "10", ct).ConfigureAwait(false);
            using (JsonDocument doc = JsonDocument.Parse(reply))
            {
                JsonElement result = doc.RootElement.GetProperty("result");
                Check.True(result.GetProperty("authenticated").GetBoolean(), "authenticated: " + reply);
                Check.Equal(a.Id, result.GetProperty("tenantGuid").GetString(), "the credential's tenant");
                Check.Equal("credential", result.GetProperty("principalType").GetString(), "principal type");
            }

            McpTcpTestClient ca = anon;
            reply = await ca.CallAsync(Authenticate(11, adminA), "11", ct).ConfigureAwait(false);
            Check.Equal(-32600, ErrorCode(reply), "a second warden/authenticate is refused: " + reply);
            await InitializeAsync(ca, ct).ConfigureAwait(false);
            Check.Equal(1, server.McpTcpSessions.OpenSessions, "one authenticated session");

            // Tenant B over newline-delimited JSON.
            McpTcpTestClient cb = await AuthenticatedAsync(port, true, adminB, clients, ct).ConfigureAwait(false);
            Check.True(cb.Seen.Count > 0 && !cb.Seen[0].StartsWith("Content-Length", StringComparison.Ordinal), "newline replies");

            // Containers: created through the namespace; the same name in two tenants.
            reply = await ca.CallAsync(Call(20, "pepperx_container_create", "{\"name\":\"images\"}"), "20", ct).ConfigureAwait(false);
            Check.Equal("images", Structured(reply).GetProperty("Name").GetString(), "create answers the frontend name: " + reply);
            reply = await cb.CallAsync(Call(20, "pepperx_container_create", "{\"name\":\"images\"}"), "20", ct).ConfigureAwait(false);
            Check.False(IsToolError(reply), "tenant B creates its own images: " + reply);
            FrontendContainer imagesA = (await server.Namespace!.ResolveAsync(a.Id, "images", ct).ConfigureAwait(false))!;
            FrontendContainer imagesB = (await server.Namespace!.ResolveAsync(b.Id, "images", ct).ConfigureAwait(false))!;
            Check.False(String.Equals(imagesA.BackendName, imagesB.BackendName, StringComparison.Ordinal), "separate backend containers");

            // Objects: the same key in both tenants' images.
            reply = await ca.CallAsync(Call(21, "pepperx_object_write", Write("images", "k1", "hello from tenant a")), "21", ct).ConfigureAwait(false);
            Check.False(IsToolError(reply) || ErrorCode(reply) != 0, "tenant A writes: " + reply);
            reply = await cb.CallAsync(Call(21, "pepperx_object_write", Write("images", "k1", "tenant b")), "21", ct).ConfigureAwait(false);
            Check.False(IsToolError(reply) || ErrorCode(reply) != 0, "tenant B writes: " + reply);
            reply = await ca.CallAsync(Call(22, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}"), "22", ct).ConfigureAwait(false);
            Check.True(reply.Contains(Base64("hello from tenant a"), StringComparison.Ordinal) || reply.Contains("hello from tenant a", StringComparison.Ordinal), "tenant A reads its own object: " + reply);
            reply = await cb.CallAsync(Call(22, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}"), "22", ct).ConfigureAwait(false);
            Check.False(reply.Contains(Base64("hello from tenant a"), StringComparison.Ordinal), "tenant B never reads tenant A's object: " + reply);
            reply = await cb.CallAsync(Call(23, "pepperx_object_read", "{\"container\":\"missing\",\"key\":\"k1\"}"), "23", ct).ConfigureAwait(false);
            Check.True(IsToolError(reply), "a missing container is a tool error: " + reply);
            reply = await ca.CallAsync(Call(24, "pepperx_container_read", "{\"container\":\"images\"}"), "24", ct).ConfigureAwait(false);
            Check.Equal("images", Structured(reply).GetProperty("Name").GetString(), "container read shows the frontend name: " + reply);
            reply = await ca.CallAsync(Call(25, "pepperx_container_create", "{\"name\":\"archive\"}"), "25", ct).ConfigureAwait(false);
            Check.False(IsToolError(reply), "tenant A creates archive: " + reply);
            reply = await ca.CallAsync(Call(26, "pepperx_container_list", "{}"), "26", ct).ConfigureAwait(false);
            Check.Equal("archive,images", Names(Structured(reply)), "tenant A lists its own containers: " + reply);
            reply = await cb.CallAsync(Call(26, "pepperx_container_list", "{}"), "26", ct).ConfigureAwait(false);
            Check.Equal("images", Names(Structured(reply)), "tenant B lists only its own: " + reply);
            reply = await ca.CallAsync(Call(27, "pepperx_search", "{}"), "27", ct).ConfigureAwait(false);
            Check.Equal(1, Structured(reply).GetProperty("Objects").GetArrayLength(), "tenant A finds only its own object: " + reply);
            reply = await cb.CallAsync(Call(27, "pepperx_search", "{\"containers\":[\"archive\"]}"), "27", ct).ConfigureAwait(false);
            Check.Equal(-32041, ErrorCode(reply), "tenant B cannot search a container it does not have: " + reply);
            reply = await ca.CallAsync(Call(28, "pepperx_command", "{\"container\":\"cache\",\"key\":\"counter\",\"command\":\"INCR\"}"), "28", ct).ConfigureAwait(false);
            Check.False(IsToolError(reply) || ErrorCode(reply) != 0, "INCR creates the container: " + reply);
            reply = await ca.CallAsync(Call(29, "pepperx_command", "{\"container\":\"cache\",\"command\":\"NOT-A-COMMAND\"}"), "29", ct).ConfigureAwait(false);
            Check.Equal(-32041, ErrorCode(reply), "an unmapped command is refused: " + reply);

            // Roles: a viewer of images authenticates with a session token; it reads but cannot write.
            User viewerUser = await users.CreateAsync(a.Id, new User { FirstName = "Mcp", LastName = "Viewer", Email = "viewer@a.example" }, _Password, ct).ConfigureAwait(false);
            await assignments.AssignAsync(a.Id, new UserRoleAssignment { UserId = viewerUser.Id, RoleName = BuiltInRoles.Viewer, ResourceScope = ResourceScopeEnum.Resource, ResourceId = imagesA.Id }, ct).ConfigureAwait(false);
            string viewerToken = await TokenAsync(server, a.Id, viewerUser.Email, ct).ConfigureAwait(false);
            McpTcpTestClient cv = await AuthenticatedAsync(port, false, "{\"token\":\"" + viewerToken + "\"}", clients, ct).ConfigureAwait(false);
            reply = await cv.CallAsync(Call(30, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}"), "30", ct).ConfigureAwait(false);
            Check.False(IsToolError(reply) || ErrorCode(reply) != 0, "a viewer of images reads: " + reply);
            reply = await cv.CallAsync(Call(31, "pepperx_object_write", Write("images", "k2", "nope")), "31", ct).ConfigureAwait(false);
            Check.Equal(-32041, ErrorCode(reply), "a viewer cannot write: " + reply);
            Check.True(reply.Contains("ObjectWrite", StringComparison.Ordinal), "the denial names the operation: " + reply);
            reply = await cv.CallAsync(Call(32, "pepperx_object_read", "{\"container\":\"archive\",\"key\":\"k1\"}"), "32", ct).ConfigureAwait(false);
            Check.Equal(-32041, ErrorCode(reply), "a viewer of images cannot read archive: " + reply);
            reply = await cv.CallAsync(Call(33, "pepperx_container_list", "{}"), "33", ct).ConfigureAwait(false);
            Check.Equal("images", Names(Structured(reply)), "a viewer lists only what it may read: " + reply);
            reply = await cv.CallAsync(Call(34, "pepperx_command", "{\"container\":\"images\",\"key\":\"k1\",\"command\":\"DEL\"}"), "34", ct).ConfigureAwait(false);
            Check.Equal(-32041, ErrorCode(reply), "a viewer cannot run a write command: " + reply);
            McpTcpTestClient cn = await AuthenticatedAsync(port, false, nobodyA, clients, ct).ConfigureAwait(false);
            reply = await cn.CallAsync(Call(35, "pepperx_container_create", "{\"name\":\"mine\"}"), "35", ct).ConfigureAwait(false);
            Check.Equal(-32041, ErrorCode(reply), "no role, no create: " + reply);

            // tools/list: only the tools the caller could ever call.
            List<string> tools = await ToolsAsync(ca, ct).ConfigureAwait(false);
            Check.True(tools.Contains("pepperx_object_write"), "a tenant administrator sees object write: " + String.Join(",", tools));
            Check.False(tools.Contains("pepperx_stats"), "a tenant administrator never sees system tools");
            tools = await ToolsAsync(cv, ct).ConfigureAwait(false);
            Check.True(tools.Contains("pepperx_object_read"), "a viewer sees object read: " + String.Join(",", tools));
            Check.False(tools.Contains("pepperx_object_write"), "a viewer does not see object write: " + String.Join(",", tools));
            tools = await ToolsAsync(cn, ct).ConfigureAwait(false);
            Check.Equal(0, tools.Count, "no role, no tools: " + String.Join(",", tools));

            // Fail closed: unknown tools and methods, malformed messages; the connection stays usable.
            reply = await ca.CallAsync(Call(40, "pepperx_not_a_tool", "{}"), "40", ct).ConfigureAwait(false);
            Check.Equal(-32602, ErrorCode(reply), "an unknown tool: " + reply);
            reply = await ca.CallAsync(Request(41, "resources/list", null), "41", ct).ConfigureAwait(false);
            Check.Equal(-32601, ErrorCode(reply), "an unknown method: " + reply);
            reply = await ca.CallAsync("{\"jsonrpc\":\"2.0\",\"id\":42}", "42", ct).ConfigureAwait(false);
            Check.Equal(-32600, ErrorCode(reply), "an invalid message: " + reply);
            await ca.SendAsync("{not json", ct).ConfigureAwait(false);
            reply = await ca.ReadAsync(ct).ConfigureAwait(false);
            Check.Equal(-32700, ErrorCode(reply), "not JSON: " + reply);
            await ca.SendAsync("[]", ct).ConfigureAwait(false);
            reply = await ca.ReadAsync(ct).ConfigureAwait(false);
            Check.Equal(-32600, ErrorCode(reply), "an empty batch: " + reply);
            reply = await ca.CallAsync(Request(43, "ping", null), "43", ct).ConfigureAwait(false);
            Check.True(reply.Contains("\"result\"", StringComparison.Ordinal), "the connection still works: " + reply);

            // Batches: each message on its own; Warden's refusals join the node's reply array.
            string mixed = "["
                + Request(50, "ping", null) + ","
                + Call(51, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}") + ","
                + Call(52, "pepperx_not_a_tool", "{}") + ","
                + Call(53, "pepperx_stats", "{}") + ","
                + Notification("notifications/initialized") + ","
                + "{\"jsonrpc\":\"2.0\",\"id\":54}" + ","
                + Call(55, "pepperx_container_list", "{}")
                + "]";
            reply = await ca.CallAsync(mixed, "50", ct).ConfigureAwait(false);
            batch = Batch(reply);
            Check.Equal(6, batch.Count, "one reply per request, in one array: " + reply);
            Check.True(batch[50].TryGetProperty("result", out _), "ping answered by the node");
            Check.True(batch[51].TryGetProperty("result", out _), "read answered by the node: " + reply);
            Check.Equal(-32602, Code(batch[52]), "unknown tool refused in the batch");
            Check.Equal(-32041, Code(batch[53]), "system tool refused in the batch");
            Check.Equal(-32600, Code(batch[54]), "an invalid message in the batch");
            Check.True(batch[55].TryGetProperty("result", out _), "a list Warden answers itself, in the batch: " + reply);
            reply = await ca.CallAsync("[" + Call(56, "pepperx_stats", "{}") + "," + Call(57, "pepperx_not_a_tool", "{}") + "]", "56", ct).ConfigureAwait(false);
            Check.Equal(2, Batch(reply).Count, "a batch Warden answers alone: " + reply);
            reply = await ca.CallAsync("[" + Call(58, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}") + "," + Call(58, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}") + "]", "58", ct).ConfigureAwait(false);
            Check.True(reply.Contains("-32600", StringComparison.Ordinal), "a repeated ID in a batch is refused: " + reply);
            reply = await cb.CallAsync("[" + Call(59, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}") + "," + Notification("notifications/initialized") + "]", "59", ct).ConfigureAwait(false);
            Check.Equal(1, Batch(reply).Count, "tenant B's batch: " + reply);
            Check.False(reply.Contains(Base64("hello from tenant a"), StringComparison.Ordinal), "tenant B's batch never reads tenant A's data");

            // System administrators: system tools; tenant tools only with tenantGuid.
            Administrator admin = new Administrator { FirstName = "Mcp", LastName = "Admin", Email = "root@example.com" };
            await new AdministratorService(server.Database!, new IdentityOptions { PasswordIterations = 1000 }).CreateAsync(admin, _Password, ct).ConfigureAwait(false);
            string rootToken = await TokenAsync(server, null, admin.Email, ct).ConfigureAwait(false);
            McpTcpTestClient root = await AuthenticatedAsync(port, false, "{\"token\":\"" + rootToken + "\"}", null, ct).ConfigureAwait(false);
            using (root)
            {
                reply = await root.CallAsync(Call(60, "pepperx_stats", "{}"), "60", ct).ConfigureAwait(false);
                Check.False(IsToolError(reply) || ErrorCode(reply) != 0, "a system administrator reads stats");
                reply = await root.CallAsync(Call(61, "pepperx_container_list", "{}"), "61", ct).ConfigureAwait(false);
                Check.Equal(-32042, ErrorCode(reply), "a system administrator must name the tenant: " + reply);
                Check.True(reply.Contains("tenantGuid", StringComparison.Ordinal), "and is told how: " + reply);
                tools = await ToolsAsync(root, ct).ConfigureAwait(false);
                Check.True(tools.Contains("pepperx_stats"), "a system administrator sees system tools");
            }

            McpTcpTestClient rootA = await AuthenticatedAsync(port, false, "{\"token\":\"" + rootToken + "\",\"tenantGuid\":\"" + a.Id + "\"}", clients, ct).ConfigureAwait(false);
            reply = await rootA.CallAsync(Call(62, "pepperx_container_list", "{}"), "62", ct).ConfigureAwait(false);
            Check.Equal("archive,cache,images", Names(Structured(reply)), "a system administrator in tenant A: " + reply);

            // Revocation: deleting the user and moving the tenant's authorization version closes its connection after
            // a JSON-RPC error; the other sessions stay open.
            User doomed = await users.CreateAsync(a.Id, new User { FirstName = "Mcp", LastName = "Doomed", Email = "doomed@a.example" }, _Password, ct).ConfigureAwait(false);
            await assignments.AssignAsync(a.Id, new UserRoleAssignment { UserId = doomed.Id, RoleName = BuiltInRoles.Editor, ResourceScope = ResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
            McpTcpTestClient cd = await AuthenticatedAsync(port, false, "{\"token\":\"" + await TokenAsync(server, a.Id, doomed.Email, ct).ConfigureAwait(false) + "\"}", clients, ct).ConfigureAwait(false);
            reply = await cd.CallAsync(Request(70, "ping", null), "70", ct).ConfigureAwait(false);
            Check.True(reply.Contains("\"result\"", StringComparison.Ordinal), "the doomed session works first: " + reply);
            await users.DeleteAsync(a.Id, doomed.Id, ct).ConfigureAwait(false);
            await server.Database!.AuthzVersions.IncrementAsync(a.Id, ct).ConfigureAwait(false);
            await server.AuthorizationVersions!.PollAsync(ct).ConfigureAwait(false);
            reply = await cd.ReadAsync(ct).ConfigureAwait(false);
            Check.Equal(-32040, ErrorCode(reply), "a JSON-RPC error is written before closing: " + reply);
            Check.True(reply.Contains("\"id\":null", StringComparison.Ordinal) && reply.Contains("no longer valid", StringComparison.Ordinal), "the error explains: " + reply);
            Check.Equal(McpTcpTestClient.Closed, await cd.ReadAsync(ct).ConfigureAwait(false), "then the connection closes");
            reply = await cv.CallAsync(Request(71, "ping", null), "71", ct).ConfigureAwait(false);
            Check.True(reply.Contains("\"result\"", StringComparison.Ordinal), "a still-valid session of the tenant stays open: " + reply);

            // Deactivating a tenant closes its sessions: the tenant's scope is watched once a session authenticates, so
            // the write is seen without a permission lookup first.
            Tenant paused = await tenants.CreateAsync(new Tenant { Name = "mcp-paused" }, ct).ConfigureAwait(false);
            User pausedUser = await users.CreateAsync(paused.Id, new User { FirstName = "Mcp", LastName = "Paused", Email = "paused@p.example" }, _Password, ct).ConfigureAwait(false);
            McpTcpTestClient cpz = await AuthenticatedAsync(port, false, "{\"token\":\"" + await TokenAsync(server, paused.Id, pausedUser.Email, ct).ConfigureAwait(false) + "\"}", clients, ct).ConfigureAwait(false);
            reply = await cpz.CallAsync(Request(72, "ping", null), "72", ct).ConfigureAwait(false);
            Check.True(reply.Contains("\"result\"", StringComparison.Ordinal), "the paused tenant's session works first: " + reply);
            paused.Active = false;
            await tenants.UpdateAsync(paused, ct).ConfigureAwait(false);
            await server.AuthorizationVersions!.NotifyWriteAsync(paused.Id, ct).ConfigureAwait(false);
            reply = await cpz.ReadAsync(ct).ConfigureAwait(false);
            Check.Equal(-32040, ErrorCode(reply), "a JSON-RPC error is written before closing the deactivated tenant's session: " + reply);
            Check.Equal(McpTcpTestClient.Closed, await cpz.ReadAsync(ct).ConfigureAwait(false), "then the connection closes");

            // Keepalive: the node's pings reach the client through Warden and the client's answers reach the node, so the
            // node keeps the connection. The interval is read when a session initializes, so only this one pings fast.
            SetNodePing(node, 400);
            McpTcpTestClient cp = await AuthenticatedAsync(port, false, adminA, clients, ct).ConfigureAwait(false);
            SetNodePing(node, 30000);
            for (int i = 0; i < 6; i++)
            {
                await Task.Delay(350, ct).ConfigureAwait(false);
                reply = await cp.CallAsync(Request(80 + i, "ping", null), (80 + i).ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                Check.True(reply.Contains("\"result\"", StringComparison.Ordinal), "the pinged session stays open: " + reply);
            }

            Check.True(cp.PingsAnswered >= 2, "the node's pings pass through Warden: " + cp.PingsAnswered);

            // Session history: one row per connection, with the tenant and the message counts.
            cb.Dispose();
            clients.Remove(cb);
            RequestHistoryEntry? row = null;
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (row == null && DateTime.UtcNow < deadline)
            {
                foreach (RequestHistoryEntry entry in (await server.Database!.RequestHistory.EnumerateAsync(b.Id, null, null, ct).ConfigureAwait(false)).Objects)
                {
                    if (entry.Protocol == ProtocolEnum.McpTcp && entry.Path == "/mcp-tcp") row = entry;
                }

                if (row == null) await Task.Delay(200, ct).ConfigureAwait(false);
            }

            Check.NotNull(row, "tenant B's session is in request history");
            row = await server.Database!.RequestHistory.ReadAsync(b.Id, row!.Id, ct).ConfigureAwait(false);
            Check.NotNull(row, "read with its counts");
            Check.True(row!.SessionCommands >= 10, "its messages are counted: " + row.SessionCommands);
            Check.True(row.SessionDenials >= 1, "and its denials: " + row.SessionDenials);

            // No frame to a tenant ever named a backend container.
            foreach (McpTcpTestClient client in clients)
            {
                foreach (string seen in client.Seen) NoLeak(seen);
            }

            Check.True(server.Authorization!.Denials > 0, "denials counted");
        }

        private static void SetNodePing(RestTestServer node, int intervalMs)
        {
            // PepperX does not expose the MCP TCP keepalive interval as a setting; reach the Voltaic server it hosts.
            BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            object? handler = node.Server.GetType().GetField("_McpHandler", flags)?.GetValue(node.Server);
            object? tcp = handler?.GetType().GetField("_Tcp", flags)?.GetValue(handler);
            PropertyInfo? interval = tcp?.GetType().GetProperty("PingIntervalMs");
            PropertyInfo? timeout = tcp?.GetType().GetProperty("PingTimeoutMs");
            if (interval == null || timeout == null) throw new Exception("Assertion failed: the node's MCP TCP server was not found");
            timeout.SetValue(tcp, intervalMs >= 30000 ? 10000 : 1500);
            interval.SetValue(tcp, intervalMs);
        }

        private static async Task<Task> StartAsync(WardenServer server, CancellationToken stop, CancellationToken ct)
        {
            TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.Started += (s, e) => started.TrySetResult(true);
            Task run = server.RunAsync(stop);
            await Task.WhenAny(started.Task, run, Task.Delay(20000, ct)).ConfigureAwait(false);
            if (run.IsFaulted) throw run.Exception!.GetBaseException();
            Check.True(started.Task.IsCompleted, "Warden started");
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                foreach (OriginStatus status in server.DataPlane!.Daemon!.Origins.List())
                {
                    if (status.Identifier == DataPlaneIds.McpTcpOrigin && status.Health.HealthyInstanceCount > 0) return run;
                }

                await Task.Delay(200, ct).ConfigureAwait(false);
            }

            throw new Exception("Assertion failed: the MCP over TCP origin never became healthy");
        }

        private static async Task<McpTcpTestClient> ConnectAsync(int port, bool newline, List<McpTcpTestClient>? clients, CancellationToken ct)
        {
            McpTcpTestClient client = await McpTcpTestClient.ConnectAsync(port, newline, ct).ConfigureAwait(false);
            clients?.Add(client);
            return client;
        }

        private static async Task<McpTcpTestClient> AuthenticatedAsync(int port, bool newline, string parameters, List<McpTcpTestClient>? clients, CancellationToken ct)
        {
            McpTcpTestClient client = await ConnectAsync(port, newline, clients, ct).ConfigureAwait(false);
            string reply = await client.CallAsync(Authenticate(1, parameters), "1", ct).ConfigureAwait(false);
            Check.True(reply.Contains("\"authenticated\":true", StringComparison.Ordinal), "warden/authenticate: " + reply);
            await InitializeAsync(client, ct).ConfigureAwait(false);
            return client;
        }

        private static async Task InitializeAsync(McpTcpTestClient client, CancellationToken ct)
        {
            string reply = await client.CallAsync(Request(1000, "initialize", Initialize()), "1000", ct).ConfigureAwait(false);
            Check.True(reply.Contains("\"protocolVersion\"", StringComparison.Ordinal), "initialize: " + reply);
            await client.SendAsync(Notification("notifications/initialized"), ct).ConfigureAwait(false);
        }

        private static async Task<List<string>> ToolsAsync(McpTcpTestClient client, CancellationToken ct)
        {
            string reply = await client.CallAsync(Request(90, "tools/list", null), "90", ct).ConfigureAwait(false);
            List<string> names = new List<string>();
            using (JsonDocument doc = JsonDocument.Parse(reply))
            {
                foreach (JsonElement tool in doc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()) names.Add(tool.GetProperty("name").GetString() ?? String.Empty);
            }

            return names;
        }

        private static async Task<string> TokenAsync(WardenServer server, string? tenantId, string email, CancellationToken ct)
        {
            AuthenticationRequest request = new AuthenticationRequest();
            request.Protocol = ProtocolEnum.Rest;
            request.Method = "POST";
            request.Path = "/v1.0/token";
            request.IsTls = true;
            request.SourceIp = "127.0.0.1";
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["x-email"] = email;
            headers["x-password"] = _Password;
            if (tenantId != null) headers["x-tenant-guid"] = tenantId;
            request.Headers = headers;
            TokenResult result = await server.Authentication!.IssueTokenAsync(request, new RequestContext(), ct).ConfigureAwait(false);
            if (result.Issue == null) throw new InvalidOperationException("Token not issued: " + result.Outcome.StatusCode + " " + result.Outcome.Message);
            return result.Issue.Token;
        }

        private static async Task<string> CredentialAsync(UserService users, CredentialService credentials, AssignmentService assignments, string tenantId, string email, string? role, CancellationToken ct)
        {
            User user = await users.CreateAsync(tenantId, new User { FirstName = "Mcp", LastName = "Test", Email = email }, _Password, ct).ConfigureAwait(false);
            CredentialSecret secret = await credentials.CreateAsync(tenantId, user.Id, "mcp-tcp", AuthModeEnum.Hybrid, null, ct).ConfigureAwait(false);
            if (role != null)
            {
                await assignments.AssignAsync(tenantId, new UserRoleAssignment { UserId = user.Id, RoleName = role, ResourceScope = ResourceScopeEnum.Tenant }, ct).ConfigureAwait(false);
                await assignments.GrantAsync(tenantId, new CredentialScopeAssignment { CredentialId = secret.Credential.Id, RoleName = role }, ct).ConfigureAwait(false);
            }

            return "{\"accessKey\":\"" + secret.Credential.AccessKey + "\",\"secretKey\":\"" + secret.SecretKey + "\"}";
        }

        private static string Field(string json, string name)
        {
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                return doc.RootElement.GetProperty(name).GetString() ?? String.Empty;
            }
        }

        private static void NoLeak(string text)
        {
            Check.False(text.Contains("wx-", StringComparison.Ordinal), "no frame shows a backend name: " + (text.Length > 600 ? text.Substring(0, 600) : text));
        }

        private static string Initialize()
        {
            return "{\"protocolVersion\":\"" + _Version + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"warden-tcp-test\",\"version\":\"1.0.0\"}}";
        }

        private static string Authenticate(int id, string parameters)
        {
            return Request(id, "warden/authenticate", parameters);
        }

        private static string Request(int id, string method, string? parameters)
        {
            return "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\"" + (parameters == null ? String.Empty : ",\"params\":" + parameters) + "}";
        }

        private static string Notification(string method)
        {
            return "{\"jsonrpc\":\"2.0\",\"method\":\"" + method + "\"}";
        }

        private static string Call(int id, string tool, string arguments)
        {
            return Request(id, "tools/call", "{\"name\":\"" + tool + "\",\"arguments\":" + arguments + "}");
        }

        private static string Write(string container, string key, string text)
        {
            return "{\"container\":\"" + container + "\",\"key\":\"" + key + "\",\"dataBase64\":\"" + Base64(text) + "\",\"contentType\":\"text/plain\"}";
        }

        private static string Base64(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        }

        private static int ErrorCode(string reply)
        {
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(reply))
                {
                    JsonElement error;
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out error)) return error.GetProperty("code").GetInt32();
                }
            }
            catch (JsonException)
            {
                return Int32.MinValue;
            }

            return 0;
        }

        private static int Code(JsonElement reply)
        {
            JsonElement error;
            return reply.TryGetProperty("error", out error) ? error.GetProperty("code").GetInt32() : 0;
        }

        private static bool IsToolError(string reply)
        {
            using (JsonDocument doc = JsonDocument.Parse(reply))
            {
                JsonElement result;
                if (!doc.RootElement.TryGetProperty("result", out result)) return false;
                JsonElement flag;
                return result.TryGetProperty("isError", out flag) && flag.ValueKind == JsonValueKind.True;
            }
        }

        private static JsonElement Structured(string reply)
        {
            using (JsonDocument doc = JsonDocument.Parse(reply))
            {
                JsonElement result;
                if (!doc.RootElement.TryGetProperty("result", out result)) throw new Exception("Assertion failed: no result: " + reply);
                JsonElement structured;
                if (result.TryGetProperty("structuredContent", out structured)) return structured.Clone();
                string text = result.GetProperty("content")[0].GetProperty("text").GetString() ?? "null";
                using (JsonDocument inner = JsonDocument.Parse(text))
                {
                    return inner.RootElement.Clone();
                }
            }
        }

        private static string Names(JsonElement page)
        {
            List<string> names = new List<string>();
            foreach (JsonElement item in page.GetProperty("Objects").EnumerateArray()) names.Add(item.GetProperty("Name").GetString() ?? String.Empty);
            names.Sort(StringComparer.Ordinal);
            return String.Join(",", names);
        }

        private static Dictionary<int, JsonElement> Batch(string reply)
        {
            Dictionary<int, JsonElement> replies = new Dictionary<int, JsonElement>();
            using (JsonDocument doc = JsonDocument.Parse(reply))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new Exception("Assertion failed: a batch reply is an array: " + reply);
                foreach (JsonElement item in doc.RootElement.EnumerateArray()) replies[item.GetProperty("id").GetInt32()] = item.Clone();
            }

            return replies;
        }

        private static WardenSettings NewSettings(RestTestServer node)
        {
            Uri rest = new Uri(node.BaseUrl);
            WardenSettings settings = new WardenSettings();
            settings.Management.Port = WardenTestPorts.Free();
            settings.Backend.NodeHostname = "127.0.0.1";
            settings.Backend.RestPort = rest.Port;
            settings.Backend.McpTcpPort = node.McpTcpPort;
            settings.Backend.HealthCheckTimeoutMs = 1000;
            settings.Backend.HealthCheckIntervalMs = 1000;
            settings.Backend.ProxyProtocol = true;
            settings.DataPlane.Rest.Enabled = false;
            settings.DataPlane.McpHttp.Enabled = false;
            settings.DataPlane.S3.Enabled = false;
            settings.DataPlane.Websockets.Enabled = false;
            settings.DataPlane.Resp.Enabled = false;
            settings.DataPlane.McpTcp.Port = WardenTestPorts.Free();
            settings.RequestHistory.Enabled = true;
            settings.Shutdown.ReadinessGraceMs = 0;
            settings.Security.AllowSecretsWithoutTls = true;
            settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
            settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
            settings.Logging.FileLogging = false;
            settings.Logging.ConsoleLogging = false;
            settings.SharedState.Enabled = false;
            settings.Database.Filename = Path.Combine(Path.GetTempPath(), "warden-test", "mcp-tcp-" + Guid.NewGuid().ToString("N") + ".db");
            return settings;
        }
    }
}
