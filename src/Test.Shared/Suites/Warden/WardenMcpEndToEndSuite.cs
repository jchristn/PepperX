namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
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
    /// W10: PepperX's MCP server through Warden's MCP over HTTP port to an in-process PepperX node (Memory mode), over
    /// the real container namespace (W7). Two tenants with the same container name, sessions bound to their principal
    /// (and honored by a second Warden replica sharing the database), <c>tools/list</c> filtered by role, denials per
    /// role, unknown methods and tools, batches, system administrator tools, and no backend (<c>wx-</c>) name in any
    /// response.
    /// </summary>
    public static class WardenMcpEndToEndSuite
    {
        private const string _SuiteId = "WardenMcpEndToEnd";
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
                displayName: "Warden MCP over HTTP data plane end to end",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "McpHttp", "MCP through Warden to PepperX: sessions, tenants, roles, batches, rewrites, replicas", ct => McpAsync(ct))
                });
        }

        private static async Task McpAsync(CancellationToken ct)
        {
            await using (RestTestServer node = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, true, null, ct).ConfigureAwait(false))
            using (HttpClient http = new HttpClient())
            {
                http.Timeout = TimeSpan.FromSeconds(120);
                WardenSettings settings = NewSettings(node, null);
                LoggingModule logging = new LoggingModule();
                logging.Settings.EnableConsole = false;

                using (CancellationTokenSource cts = new CancellationTokenSource())
                using (WardenServer server = new WardenServer(settings, logging))
                {
                    Task run = await StartAsync(server, cts.Token, ct).ConfigureAwait(false);
                    Check.NotNull(server.Mcp, "MCP handler registered");

                    string rest = "http://127.0.0.1:" + settings.DataPlane.Rest.Port;
                    string mcp = "http://127.0.0.1:" + settings.DataPlane.McpHttp.Port + "/mcp";
                    byte[]? secretKey;
                    KeyMaterial.TryDecode(settings.Auth.SecretEncryptionKey, out secretKey);
                    CredentialService credentials = new CredentialService(server.Database!, new SecretProtector(secretKey!));
                    TenantService tenants = new TenantService(server.Database!);
                    UserService users = new UserService(server.Database!, new IdentityOptions { PasswordIterations = 1000 });
                    AssignmentService assignments = new AssignmentService(server.Database!);

                    Tenant a = await tenants.CreateAsync(new Tenant { Name = "tenant-a" }, ct).ConfigureAwait(false);
                    Tenant b = await tenants.CreateAsync(new Tenant { Name = "tenant-b" }, ct).ConfigureAwait(false);
                    Dictionary<string, string> adminA = await CredentialAsync(users, credentials, assignments, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                    Dictionary<string, string> adminB = await CredentialAsync(users, credentials, assignments, b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                    Dictionary<string, string> viewerA = await CredentialAsync(users, credentials, assignments, a.Id, "viewer@a.example", BuiltInRoles.Viewer, ct).ConfigureAwait(false);
                    Dictionary<string, string> nobodyA = await CredentialAsync(users, credentials, assignments, a.Id, "nobody@a.example", null, ct).ConfigureAwait(false);
                    WardenRestReply reply;

                    // Authentication on every request.
                    reply = await PostAsync(http, mcp, new Dictionary<string, string>(), Request(1, "ping", null), ct).ConfigureAwait(false);
                    Check.Equal(401, reply.Status, "no credentials: " + reply);
                    Check.True(reply.Headers.Contains("WWW-Authenticate", StringComparison.OrdinalIgnoreCase), "401 names the scheme: " + reply.Headers);
                    Check.Equal(-32040, ErrorCode(reply), "authentication error code");
                    Dictionary<string, string> wrong = new Dictionary<string, string>(adminA);
                    wrong["x-secret-key"] = "not-the-secret";
                    reply = await PostAsync(http, mcp, wrong, Request(1, "ping", null), ct).ConfigureAwait(false);
                    Check.Equal(401, reply.Status, "a wrong secret: " + reply);

                    // Sessions: bound at initialize to the principal and tenant.
                    string sessionA = await InitializeAsync(http, mcp, adminA, ct).ConfigureAwait(false);
                    string sessionB = await InitializeAsync(http, mcp, adminB, ct).ConfigureAwait(false);
                    Check.False(String.Equals(sessionA, sessionB, StringComparison.Ordinal), "separate sessions");
                    Check.NotNull(await server.Database!.McpSessions.ReadAsync(sessionA, ct).ConfigureAwait(false), "session A bound in mcpsessions");
                    reply = await PostAsync(http, mcp, With(adminB, sessionA), Request(2, "ping", null), ct).ConfigureAwait(false);
                    Check.Equal(404, reply.Status, "tenant B cannot use tenant A's session: " + reply);
                    Check.Equal(-32001, ErrorCode(reply), "session not found code");
                    reply = await PostAsync(http, mcp, With(viewerA, sessionA), Request(2, "ping", null), ct).ConfigureAwait(false);
                    Check.Equal(404, reply.Status, "another principal of tenant A cannot use it either: " + reply);
                    reply = await PostAsync(http, mcp, With(adminA, "made-up-session"), Request(2, "ping", null), ct).ConfigureAwait(false);
                    Check.Equal(404, reply.Status, "an unknown session: " + reply);
                    reply = await PostAsync(http, mcp, With(adminA, sessionA), Request(2, "ping", null), ct).ConfigureAwait(false);
                    Check.Equal(200, reply.Status, "the owner pings: " + reply);
                    Check.True(reply.Body.Contains("\"result\"", StringComparison.Ordinal), "ping result: " + reply);
                    reply = await PostAsync(http, mcp, With(adminA, sessionA), Notification("notifications/initialized"), ct).ConfigureAwait(false);
                    Check.Equal(202, reply.Status, "a notification is accepted: " + reply);

                    // Containers: created through the namespace; the same name in two tenants.
                    reply = await CallAsync(http, mcp, adminA, sessionA, 3, "pepperx_container_create", "{\"name\":\"images\"}", ct).ConfigureAwait(false);
                    Check.Equal("images", Structured(reply).GetProperty("Name").GetString(), "create answers the frontend name: " + reply);
                    reply = await CallAsync(http, mcp, adminA, sessionA, 4, "pepperx_container_create", "{\"name\":\"images\"}", ct).ConfigureAwait(false);
                    Check.True(IsToolError(reply), "create an existing container fails: " + reply);
                    reply = await CallAsync(http, mcp, adminB, sessionB, 3, "pepperx_container_create", "{\"name\":\"images\"}", ct).ConfigureAwait(false);
                    Check.False(IsToolError(reply), "tenant B creates its own images: " + reply);
                    FrontendContainer imagesA = (await server.Namespace!.ResolveAsync(a.Id, "images", ct).ConfigureAwait(false))!;
                    FrontendContainer imagesB = (await server.Namespace!.ResolveAsync(b.Id, "images", ct).ConfigureAwait(false))!;
                    Check.False(String.Equals(imagesA.BackendName, imagesB.BackendName, StringComparison.Ordinal), "separate backend containers");

                    // Objects: the same key in both tenants' images.
                    reply = await CallAsync(http, mcp, adminA, sessionA, 5, "pepperx_object_write", Write("images", "k1", "hello from tenant a"), ct).ConfigureAwait(false);
                    Check.False(IsToolError(reply), "tenant A writes: " + reply);
                    reply = await CallAsync(http, mcp, adminB, sessionB, 5, "pepperx_object_write", Write("images", "k1", "tenant b"), ct).ConfigureAwait(false);
                    Check.False(IsToolError(reply), "tenant B writes: " + reply);
                    reply = await CallAsync(http, mcp, adminA, sessionA, 6, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}", ct).ConfigureAwait(false);
                    Check.True(reply.Body.Contains(Base64("hello from tenant a"), StringComparison.Ordinal) || reply.Body.Contains("hello from tenant a", StringComparison.Ordinal), "tenant A reads its own object: " + reply);
                    reply = await CallAsync(http, mcp, adminB, sessionB, 6, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}", ct).ConfigureAwait(false);
                    Check.False(reply.Body.Contains(Base64("hello from tenant a"), StringComparison.Ordinal), "tenant B never reads tenant A's object: " + reply);
                    reply = await CallAsync(http, mcp, adminB, sessionB, 7, "pepperx_object_read", "{\"container\":\"missing\",\"key\":\"k1\"}", ct).ConfigureAwait(false);
                    Check.True(IsToolError(reply), "a missing container is a tool error: " + reply);
                    reply = await CallAsync(http, mcp, adminA, sessionA, 8, "pepperx_container_read", "{\"container\":\"images\"}", ct).ConfigureAwait(false);
                    Check.Equal("images", Structured(reply).GetProperty("Name").GetString(), "container read shows the frontend name: " + reply);
                    reply = await CallAsync(http, mcp, adminA, sessionA, 9, "pepperx_object_enumerate", "{\"container\":\"images\"}", ct).ConfigureAwait(false);
                    Check.True(reply.Body.Contains("k1", StringComparison.Ordinal), "enumerate in the frontend container: " + reply);

                    // Lists: Warden answers from the namespace.
                    reply = await CallAsync(http, mcp, adminA, sessionA, 10, "pepperx_container_create", "{\"name\":\"archive\"}", ct).ConfigureAwait(false);
                    Check.False(IsToolError(reply), "tenant A creates archive: " + reply);
                    reply = await CallAsync(http, mcp, adminA, sessionA, 11, "pepperx_container_list", "{}", ct).ConfigureAwait(false);
                    Check.Equal("archive,images", Names(Structured(reply), "Name"), "tenant A lists its own containers: " + reply);
                    reply = await CallAsync(http, mcp, adminB, sessionB, 11, "pepperx_container_enumerate", "{}", ct).ConfigureAwait(false);
                    Check.Equal("images", Names(Structured(reply), "Name"), "tenant B lists only its own: " + reply);
                    reply = await CallAsync(http, mcp, adminA, sessionA, 12, "pepperx_container_list", "{\"ordering\":\"x\"}", ct).ConfigureAwait(false);
                    Check.True(IsToolError(reply), "an unexpected list argument is refused: " + reply);
                    Check.True(reply.Body.Contains("pepperx_container_list", StringComparison.Ordinal) && reply.Body.Contains("arguments has unexpected property", StringComparison.Ordinal) && reply.Body.Contains("the schema does not allow additional properties", StringComparison.Ordinal), "in the node's wording: " + reply);
                    reply = await CallAsync(http, mcp, adminA, sessionA, 12, "pepperx_container_delete", "{}", ct).ConfigureAwait(false);
                    Check.True(IsToolError(reply) && reply.Body.Contains("arguments is missing required property", StringComparison.Ordinal), "a missing argument reads like the node's: " + reply);

                    // Backups on a Memory-mode node: the node's NotSupportedInMode reaches the caller whether or not the
                    // selection names a container, never an empty list Warden made up.
                    reply = await CallAsync(http, mcp, adminA, sessionA, 14, "pepperx_backup_list", "{}", ct).ConfigureAwait(false);
                    Check.True(reply.Body.Contains("NotSupportedInMode", StringComparison.Ordinal), "backup list on a Memory-mode node: " + reply);
                    reply = await CallAsync(http, mcp, adminA, sessionA, 14, "pepperx_backup_list", "{\"container\":\"no-such-container\"}", ct).ConfigureAwait(false);
                    Check.True(reply.Body.Contains("NotSupportedInMode", StringComparison.Ordinal), "backup list naming no visible container on a Memory-mode node: " + reply);

                    // Search: narrowed to the caller's containers.
                    reply = await CallAsync(http, mcp, adminA, sessionA, 13, "pepperx_search", "{}", ct).ConfigureAwait(false);
                    Check.False(IsToolError(reply), "tenant A searches: " + reply);
                    Check.Equal(1, Structured(reply).GetProperty("Objects").GetArrayLength(), "tenant A finds only its own object: " + reply);
                    reply = await CallAsync(http, mcp, adminB, sessionB, 13, "pepperx_search", "{\"containers\":[\"archive\"]}", ct).ConfigureAwait(false);
                    Check.Equal(-32041, ErrorCode(reply), "tenant B cannot search a container it does not have: " + reply);

                    // Commands: classified from the payload; the first write creates the container.
                    reply = await CallAsync(http, mcp, adminA, sessionA, 14, "pepperx_command", "{\"container\":\"cache\",\"key\":\"counter\",\"command\":\"INCR\"}", ct).ConfigureAwait(false);
                    Check.False(IsToolError(reply), "INCR creates the container: " + reply);
                    Check.NotNull(await server.Namespace!.ResolveAsync(a.Id, "cache", ct).ConfigureAwait(false), "cache mapped in tenant A");
                    reply = await CallAsync(http, mcp, adminA, sessionA, 15, "pepperx_transaction", "{\"container\":\"cache\",\"commands\":[{\"key\":\"counter\",\"command\":\"GET\"}]}", ct).ConfigureAwait(false);
                    Check.False(reply.Body.Contains("\"error\"", StringComparison.Ordinal), "a transaction is classified and forwarded: " + reply);
                    reply = await CallAsync(http, mcp, adminA, sessionA, 16, "pepperx_command", "{\"container\":\"cache\",\"command\":\"NOT-A-COMMAND\"}", ct).ConfigureAwait(false);
                    Check.Equal(-32041, ErrorCode(reply), "an unmapped command is refused: " + reply);

                    // Roles: a viewer reads but cannot write; a principal without roles can do nothing.
                    string sessionViewer = await InitializeAsync(http, mcp, viewerA, ct).ConfigureAwait(false);
                    reply = await CallAsync(http, mcp, viewerA, sessionViewer, 20, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}", ct).ConfigureAwait(false);
                    Check.Equal(0, ErrorCode(reply), "a tenant-wide viewer reads: " + reply);
                    FrontendContainer archiveA = (await server.Namespace!.ResolveAsync(a.Id, "archive", ct).ConfigureAwait(false))!;
                    Dictionary<string, string> viewerArchive = await CredentialAsync(users, credentials, assignments, a.Id, "viewer-archive@a.example", BuiltInRoles.Viewer, ct, archiveA.Id).ConfigureAwait(false);
                    string sessionViewerArchive = await InitializeAsync(http, mcp, viewerArchive, ct).ConfigureAwait(false);
                    reply = await CallAsync(http, mcp, viewerArchive, sessionViewerArchive, 20, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}", ct).ConfigureAwait(false);
                    Check.Equal(-32041, ErrorCode(reply), "a viewer of archive cannot read images: " + reply);
                    Dictionary<string, string> viewerImages = await CredentialAsync(users, credentials, assignments, a.Id, "viewer-images@a.example", BuiltInRoles.Viewer, ct, imagesA.Id).ConfigureAwait(false);
                    string sessionViewerImages = await InitializeAsync(http, mcp, viewerImages, ct).ConfigureAwait(false);
                    reply = await CallAsync(http, mcp, viewerImages, sessionViewerImages, 21, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}", ct).ConfigureAwait(false);
                    Check.False(IsToolError(reply) || ErrorCode(reply) != 0, "a viewer of images reads: " + reply);
                    reply = await CallAsync(http, mcp, viewerImages, sessionViewerImages, 22, "pepperx_object_write", Write("images", "k2", "nope"), ct).ConfigureAwait(false);
                    Check.Equal(-32041, ErrorCode(reply), "a viewer cannot write: " + reply);
                    using (JsonDocument doc = reply.Json())
                    {
                        JsonElement data = doc.RootElement.GetProperty("error").GetProperty("data");
                        Check.True(data.ToString().Contains("ObjectWrite", StringComparison.Ordinal), "the denial names the operation: " + reply);
                    }

                    reply = await CallAsync(http, mcp, viewerImages, sessionViewerImages, 23, "pepperx_container_list", "{}", ct).ConfigureAwait(false);
                    Check.Equal("images", Names(Structured(reply), "Name"), "a viewer lists only what it may read: " + reply);
                    reply = await CallAsync(http, mcp, viewerImages, sessionViewerImages, 24, "pepperx_command", "{\"container\":\"images\",\"key\":\"k1\",\"command\":\"DEL\"}", ct).ConfigureAwait(false);
                    Check.Equal(-32041, ErrorCode(reply), "a viewer cannot run a write command: " + reply);
                    string sessionNobody = await InitializeAsync(http, mcp, nobodyA, ct).ConfigureAwait(false);
                    reply = await CallAsync(http, mcp, nobodyA, sessionNobody, 25, "pepperx_container_create", "{\"name\":\"mine\"}", ct).ConfigureAwait(false);
                    Check.Equal(-32041, ErrorCode(reply), "no role, no create: " + reply);

                    // tools/list: only the tools the caller could ever call.
                    List<string> tools = await ToolsAsync(http, mcp, adminA, sessionA, ct).ConfigureAwait(false);
                    Check.True(tools.Contains("pepperx_object_write"), "a tenant administrator sees object write: " + String.Join(",", tools));
                    Check.False(tools.Contains("pepperx_stats"), "a tenant administrator never sees system tools");
                    tools = await ToolsAsync(http, mcp, viewerImages, sessionViewerImages, ct).ConfigureAwait(false);
                    Check.True(tools.Contains("pepperx_object_read"), "a viewer sees object read: " + String.Join(",", tools));
                    Check.True(tools.Contains("pepperx_command"), "a viewer sees the command tool (read commands)");
                    Check.False(tools.Contains("pepperx_object_write"), "a viewer does not see object write: " + String.Join(",", tools));
                    Check.False(tools.Contains("pepperx_container_create"), "a viewer does not see container create");
                    tools = await ToolsAsync(http, mcp, nobodyA, sessionNobody, ct).ConfigureAwait(false);
                    Check.Equal(0, tools.Count, "no role, no tools: " + String.Join(",", tools));

                    // Fail closed: unknown methods and tools, and other paths.
                    reply = await CallAsync(http, mcp, adminA, sessionA, 30, "pepperx_not_a_tool", "{}", ct).ConfigureAwait(false);
                    Check.Equal(-32602, ErrorCode(reply), "an unknown tool: " + reply);
                    reply = await PostAsync(http, mcp, With(adminA, sessionA), Request(31, "resources/list", null), ct).ConfigureAwait(false);
                    Check.Equal(-32601, ErrorCode(reply), "an unknown method: " + reply);
                    reply = await PostAsync(http, mcp, With(adminA, sessionA), Request(32, "warden/authenticate", null), ct).ConfigureAwait(false);
                    Check.Equal(-32601, ErrorCode(reply), "the MCP over TCP handshake is not an HTTP method: " + reply);
                    reply = await PostAsync(http, mcp, With(adminA, sessionA), "{not json", ct).ConfigureAwait(false);
                    Check.Equal(400, reply.Status, "not JSON: " + reply);
                    Check.Equal(-32700, ErrorCode(reply), "parse error code");
                    reply = await PostAsync(http, mcp, With(adminA, sessionA), "[]", ct).ConfigureAwait(false);
                    Check.Equal(-32600, ErrorCode(reply), "an empty batch: " + reply);
                    reply = await PostAsync(http, "http://127.0.0.1:" + settings.DataPlane.McpHttp.Port + "/other", With(adminA, sessionA), Request(33, "ping", null), ct).ConfigureAwait(false);
                    Check.Equal(403, reply.Status, "an unmapped path: " + reply);
                    Dictionary<string, string> mismatched = With(adminA, sessionA);
                    mismatched["Mcp-Method"] = "ping";
                    reply = await PostAsync(http, mcp, mismatched, Call(34, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}"), ct).ConfigureAwait(false);
                    Check.Equal(-32600, ErrorCode(reply), "routing headers must match the body: " + reply);

                    // Batches: each message on its own; Warden's refusals merged with the node's replies.
                    string batch = "["
                        + Request(40, "ping", null) + ","
                        + Call(41, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}") + ","
                        + Call(42, "pepperx_not_a_tool", "{}") + ","
                        + Call(43, "pepperx_stats", "{}") + ","
                        + Notification("notifications/initialized") + ","
                        + "{\"jsonrpc\":\"2.0\",\"id\":44}"
                        + "]";
                    reply = await PostAsync(http, mcp, With(adminA, sessionA), batch, ct).ConfigureAwait(false);
                    Check.Equal(200, reply.Status, "batch: " + reply);
                    Dictionary<int, JsonElement> replies = Batch(reply);
                    Check.Equal(5, replies.Count, "one reply per request: " + reply);
                    Check.True(replies[40].TryGetProperty("result", out _), "ping answered by the node");
                    Check.True(replies[41].TryGetProperty("result", out _), "read answered by the node: " + reply);
                    Check.Equal(-32602, replies[42].GetProperty("error").GetProperty("code").GetInt32(), "unknown tool refused in the batch");
                    Check.Equal(-32041, replies[43].GetProperty("error").GetProperty("code").GetInt32(), "system tool refused in the batch");
                    Check.Equal(-32600, replies[44].GetProperty("error").GetProperty("code").GetInt32(), "an invalid message in the batch");
                    string refusedOnly = "[" + Call(50, "pepperx_stats", "{}") + "," + Call(51, "pepperx_not_a_tool", "{}") + "]";
                    reply = await PostAsync(http, mcp, With(adminA, sessionA), refusedOnly, ct).ConfigureAwait(false);
                    Check.Equal(2, Batch(reply).Count, "a batch Warden answers alone: " + reply);
                    string mixed = "[" + Call(52, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}") + "," + Call(53, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}") + "]";
                    reply = await PostAsync(http, mcp, With(adminB, sessionB), mixed, ct).ConfigureAwait(false);
                    Check.Equal(2, Batch(reply).Count, "tenant B's batch: " + reply);
                    Check.False(reply.Body.Contains(Base64("hello from tenant a"), StringComparison.Ordinal), "tenant B's batch never reads tenant A's data");

                    // System administrators: system tools, and tenant tools only with a tenant.
                    Administrator admin = new Administrator { FirstName = "Mcp", LastName = "Admin", Email = "root@example.com" };
                    await new AdministratorService(server.Database!, new IdentityOptions { PasswordIterations = 1000 }).CreateAsync(admin, _Password, ct).ConfigureAwait(false);
                    Dictionary<string, string> root = await AdminTokenAsync(http, rest, ct).ConfigureAwait(false);
                    string sessionRoot = await InitializeAsync(http, mcp, root, ct).ConfigureAwait(false);
                    reply = await CallAsync(http, mcp, root, sessionRoot, 60, "pepperx_stats", "{}", ct, true).ConfigureAwait(false);
                    Check.False(IsToolError(reply) || ErrorCode(reply) != 0, "a system administrator reads stats: " + reply.Status);
                    reply = await CallAsync(http, mcp, root, sessionRoot, 61, "pepperx_container_list", "{}", ct).ConfigureAwait(false);
                    Check.Equal(-32042, ErrorCode(reply), "a system administrator must name the tenant: " + reply);
                    tools = await ToolsAsync(http, mcp, root, sessionRoot, ct).ConfigureAwait(false);
                    Check.True(tools.Contains("pepperx_stats"), "a system administrator sees system tools");
                    Dictionary<string, string> rootInA = new Dictionary<string, string>(root);
                    rootInA["x-tenant-guid"] = a.Id;
                    reply = await PostAsync(http, mcp, With(rootInA, sessionRoot), Call(62, "pepperx_container_list", "{}"), ct).ConfigureAwait(false);
                    Check.Equal(404, reply.Status, "a session is bound to its tenant: " + reply);
                    string sessionRootA = await InitializeAsync(http, mcp, rootInA, ct).ConfigureAwait(false);
                    reply = await CallAsync(http, mcp, rootInA, sessionRootA, 63, "pepperx_container_list", "{}", ct).ConfigureAwait(false);
                    Check.Equal("archive,cache,images", Names(Structured(reply), "Name"), "a system administrator in tenant A: " + reply);

                    // A second Warden replica on the same database honors the bindings.
                    WardenSettings second = NewSettings(node, settings);
                    using (CancellationTokenSource replicaStop = new CancellationTokenSource())
                    using (WardenServer replica = new WardenServer(second, logging))
                    {
                        Task replicaRun = await StartAsync(replica, replicaStop.Token, ct).ConfigureAwait(false);
                        string mcp2 = "http://127.0.0.1:" + second.DataPlane.McpHttp.Port + "/mcp";
                        reply = await CallAsync(http, mcp2, adminA, sessionA, 70, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}", ct).ConfigureAwait(false);
                        Check.True(reply.Body.Contains(Base64("hello from tenant a"), StringComparison.Ordinal) || reply.Body.Contains("hello from tenant a", StringComparison.Ordinal), "the session works on the other replica: " + reply);
                        reply = await PostAsync(http, mcp2, With(adminB, sessionA), Request(71, "ping", null), ct).ConfigureAwait(false);
                        Check.Equal(404, reply.Status, "and stays bound to its principal there: " + reply);
                        replicaStop.Cancel();
                        await Task.WhenAny(replicaRun, Task.Delay(20000, CancellationToken.None)).ConfigureAwait(false);
                    }

                    // The session's event stream: the owner's opens; anyone else's is refused before it reaches the node.
                    reply = await SendAsync(http, HttpMethod.Get, mcp, With(adminA, sessionB), null, ct).ConfigureAwait(false);
                    Check.Equal(404, reply.Status, "another tenant's event stream: " + reply);
                    using (HttpRequestMessage open = new HttpRequestMessage(HttpMethod.Get, mcp))
                    {
                        foreach (KeyValuePair<string, string> header in With(adminA, sessionA)) open.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        open.Headers.TryAddWithoutValidation("Accept", "text/event-stream");
                        open.Headers.TryAddWithoutValidation("MCP-Protocol-Version", _Version);
                        using (CancellationTokenSource streamTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            streamTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                            using (HttpResponseMessage response = await http.SendAsync(open, HttpCompletionOption.ResponseHeadersRead, streamTimeout.Token).ConfigureAwait(false))
                            {
                                Check.Equal(200, (int)response.StatusCode, "the owner's event stream opens");
                                Check.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType, "an event stream");
                            }
                        }
                    }

                    // Ending a session removes the binding.
                    reply = await SendAsync(http, HttpMethod.Delete, mcp, With(adminA, sessionA), null, ct).ConfigureAwait(false);
                    Check.True(reply.Status >= 200 && reply.Status < 300, "end the session: " + reply);
                    Check.Equal(null, await server.Database!.McpSessions.ReadAsync(sessionA, ct).ConfigureAwait(false), "binding removed");
                    reply = await PostAsync(http, mcp, With(adminA, sessionA), Request(80, "ping", null), ct).ConfigureAwait(false);
                    Check.Equal(404, reply.Status, "an ended session: " + reply);

                    Check.True(server.Authorization!.Denials > 0, "denials counted");
                    cts.Cancel();
                    await Task.WhenAny(run, Task.Delay(20000, CancellationToken.None)).ConfigureAwait(false);
                }
            }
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
                    if (status.Identifier == DataPlaneIds.McpHttpOrigin && status.Health.HealthyInstanceCount > 0) return run;
                }

                await Task.Delay(200, ct).ConfigureAwait(false);
            }

            throw new Exception("Assertion failed: the MCP origin never became healthy");
        }

        private static async Task<string> InitializeAsync(HttpClient http, string url, Dictionary<string, string> headers, CancellationToken ct)
        {
            string body = Request(1, "initialize", "{\"protocolVersion\":\"" + _Version + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"warden-test\",\"version\":\"1.0.0\"}}");
            WardenRestReply reply = await PostAsync(http, url, headers, body, ct).ConfigureAwait(false);
            Check.Equal(200, reply.Status, "initialize: " + reply);
            string? session = null;
            foreach (string line in reply.Headers.Split('\n'))
            {
                if (line.StartsWith("MCP-Session-Id:", StringComparison.OrdinalIgnoreCase)) session = line.Substring(line.IndexOf(':') + 1).Trim();
            }

            Check.True(!String.IsNullOrEmpty(session), "initialize issues a session: " + reply.Headers);
            return session!;
        }

        private static async Task<List<string>> ToolsAsync(HttpClient http, string url, Dictionary<string, string> headers, string session, CancellationToken ct)
        {
            WardenRestReply reply = await PostAsync(http, url, With(headers, session), Request(90, "tools/list", null), ct).ConfigureAwait(false);
            Check.Equal(200, reply.Status, "tools/list: " + reply);
            List<string> names = new List<string>();
            using (JsonDocument doc = reply.Json())
            {
                foreach (JsonElement tool in doc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray()) names.Add(tool.GetProperty("name").GetString() ?? String.Empty);
            }

            return names;
        }

        private static Task<WardenRestReply> CallAsync(HttpClient http, string url, Dictionary<string, string> headers, string session, int id, string tool, string arguments, CancellationToken ct, bool raw = false)
        {
            return PostAsync(http, url, With(headers, session), Call(id, tool, arguments), ct, raw);
        }

        private static Task<WardenRestReply> PostAsync(HttpClient http, string url, Dictionary<string, string> headers, string body, CancellationToken ct, bool raw = false)
        {
            return SendAsync(http, HttpMethod.Post, url, headers, body, ct, raw);
        }

        private static async Task<WardenRestReply> SendAsync(HttpClient http, HttpMethod method, string url, Dictionary<string, string> headers, string? body, CancellationToken ct, bool raw = false)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", _Version);
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    WardenRestReply reply = new WardenRestReply();
                    reply.Status = (int)response.StatusCode;
                    reply.Bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    reply.Body = Encoding.UTF8.GetString(reply.Bytes);
                    StringBuilder sb = new StringBuilder();
                    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers) sb.Append(header.Key).Append(": ").Append(String.Join(",", header.Value)).Append('\n');
                    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Content.Headers) sb.Append(header.Key).Append(": ").Append(String.Join(",", header.Value)).Append('\n');
                    reply.Headers = sb.ToString();
                    if (!raw) NoLeak(reply.Body, method + " " + url);
                    if (!raw) NoLeak(reply.Headers, method + " " + url + " headers");
                    return reply;
                }
            }
        }

        private static void NoLeak(string text, string label)
        {
            Check.False(text.Contains("wx-", StringComparison.Ordinal), label + " never shows a backend name: " + (text.Length > 600 ? text.Substring(0, 600) : text));
        }

        private static Dictionary<string, string> With(Dictionary<string, string> headers, string session)
        {
            Dictionary<string, string> copy = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
            copy["MCP-Session-Id"] = session;
            return copy;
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

        private static int ErrorCode(WardenRestReply reply)
        {
            try
            {
                using (JsonDocument doc = reply.Json())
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

        private static bool IsToolError(WardenRestReply reply)
        {
            using (JsonDocument doc = reply.Json())
            {
                JsonElement result;
                if (!doc.RootElement.TryGetProperty("result", out result)) return false;
                JsonElement flag;
                return result.TryGetProperty("isError", out flag) && flag.ValueKind == JsonValueKind.True;
            }
        }

        private static JsonElement Structured(WardenRestReply reply)
        {
            using (JsonDocument doc = reply.Json())
            {
                JsonElement result;
                if (!doc.RootElement.TryGetProperty("result", out result)) throw new Exception("Assertion failed: no result: " + reply);
                JsonElement structured;
                if (result.TryGetProperty("structuredContent", out structured)) return structured.Clone();

                // Revisions before 2025-06-18 carry the value only as the JSON text block.
                string text = result.GetProperty("content")[0].GetProperty("text").GetString() ?? "null";
                using (JsonDocument inner = JsonDocument.Parse(text))
                {
                    return inner.RootElement.Clone();
                }
            }
        }

        private static string Names(JsonElement page, string property)
        {
            List<string> names = new List<string>();
            foreach (JsonElement item in page.GetProperty("Objects").EnumerateArray()) names.Add(item.GetProperty(property).GetString() ?? String.Empty);
            names.Sort(StringComparer.Ordinal);
            return String.Join(",", names);
        }

        private static Dictionary<int, JsonElement> Batch(WardenRestReply reply)
        {
            Dictionary<int, JsonElement> replies = new Dictionary<int, JsonElement>();
            using (JsonDocument doc = reply.Json())
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new Exception("Assertion failed: a batch reply is an array: " + reply);
                foreach (JsonElement item in doc.RootElement.EnumerateArray()) replies[item.GetProperty("id").GetInt32()] = item.Clone();
            }

            return replies;
        }

        private static async Task<Dictionary<string, string>> CredentialAsync(UserService users, CredentialService credentials, AssignmentService assignments, string tenantId, string email, string? role, CancellationToken ct, string? containerId = null)
        {
            User user = await users.CreateAsync(tenantId, new User { FirstName = "Mcp", LastName = "Test", Email = email }, _Password, ct).ConfigureAwait(false);
            CredentialSecret secret = await credentials.CreateAsync(tenantId, user.Id, "mcp", AuthModeEnum.Hybrid, null, ct).ConfigureAwait(false);
            if (role != null)
            {
                UserRoleAssignment assignment = new UserRoleAssignment { UserId = user.Id, RoleName = role, ResourceScope = ResourceScopeEnum.Tenant };
                CredentialScopeAssignment grant = new CredentialScopeAssignment { CredentialId = secret.Credential.Id, RoleName = role };
                if (containerId != null)
                {
                    assignment.ResourceScope = ResourceScopeEnum.Resource;
                    assignment.ResourceId = containerId;
                    grant.ResourceScope = ResourceScopeEnum.Resource;
                    grant.ResourceId = containerId;
                }

                await assignments.AssignAsync(tenantId, assignment, ct).ConfigureAwait(false);
                await assignments.GrantAsync(tenantId, grant, ct).ConfigureAwait(false);
            }

            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["x-access-key"] = secret.Credential.AccessKey;
            headers["x-secret-key"] = secret.SecretKey;
            return headers;
        }

        private static async Task<Dictionary<string, string>> AdminTokenAsync(HttpClient http, string rest, CancellationToken ct)
        {
            using (HttpRequestMessage issue = new HttpRequestMessage(HttpMethod.Post, rest + "/v1.0/token"))
            {
                issue.Headers.Add("x-email", "root@example.com");
                issue.Headers.Add("x-password", _Password);
                using (HttpResponseMessage response = await http.SendAsync(issue, ct).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)response.StatusCode, "administrator token: " + body);
                    using (JsonDocument doc = JsonDocument.Parse(body))
                    {
                        Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        headers["Authorization"] = "Bearer " + (doc.RootElement.GetProperty("token").GetString() ?? String.Empty);
                        return headers;
                    }
                }
            }
        }

        private static WardenSettings NewSettings(RestTestServer node, WardenSettings? share)
        {
            Uri rest = new Uri(node.BaseUrl);
            WardenSettings settings = new WardenSettings();
            settings.Management.Port = WardenTestPorts.Free();
            settings.Backend.NodeHostname = "127.0.0.1";
            settings.Backend.RestPort = rest.Port;
            settings.Backend.McpHttpPort = node.McpHttpPort;
            settings.Backend.HealthCheckTimeoutMs = 1000;
            settings.DataPlane.Rest.Port = WardenTestPorts.Free();
            settings.DataPlane.McpHttp.Port = WardenTestPorts.Free();
            settings.DataPlane.S3.Enabled = false;
            settings.DataPlane.Websockets.Enabled = false;
            settings.DataPlane.McpTcp.Enabled = false;
            settings.DataPlane.Resp.Enabled = false;
            settings.Shutdown.ReadinessGraceMs = 0;
            settings.Security.AllowSecretsWithoutTls = true;
            settings.Auth.TokenEncryptionKey = share?.Auth.TokenEncryptionKey ?? KeyMaterial.Generate();
            settings.Auth.SecretEncryptionKey = share?.Auth.SecretEncryptionKey ?? KeyMaterial.Generate();
            settings.Logging.FileLogging = false;
            settings.Logging.ConsoleLogging = false;
            settings.SharedState.Enabled = false;
            settings.Database.Filename = share?.Database.Filename ?? Path.Combine(Path.GetTempPath(), "warden-test", "mcp-" + Guid.NewGuid().ToString("N") + ".db");
            return settings;
        }
    }
}
