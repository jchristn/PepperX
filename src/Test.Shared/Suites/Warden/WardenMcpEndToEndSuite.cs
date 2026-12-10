namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.Settings;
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
                    new TestCaseDescriptor(_SuiteId, "McpHttp", "MCP through Warden to PepperX: sessions, tenants, roles, batches, rewrites, replicas", ct => McpAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "StreamedReply", "A POST the node answers as a server-sent event stream is rewritten event by event, with Warden's own batch replies at the end, not 502 (SB-2)", ct => StreamedReplyAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "BufferBudget", "A body the buffer budget cannot hold is refused with 503 and Retry-After, not parsed (SB-5)", ct => BufferBudgetAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "SharedAffinity", "Two replicas sharing the store: a session initialized on one routes and works through the other (W10.5); ending a binding forgets the route (SB-3)", ct => SharedAffinityAsync(ct))
                });
        }

        private static async Task McpAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpTcp = false;
            options.Resp = false;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                HttpClient http = h.Http;
                WardenServer server = h.Server;
                WardenSettings settings = h.Settings;
                Check.NotNull(server.Mcp, "MCP handler registered");
                Switchboard.Core.SwitchboardCallbacks callbacks = server.DataPlane!.Daemon!.Callbacks;
                Check.True(callbacks.ResponseTransforms.ContainsKey(PepperX.Warden.Server.DataPlane.DataPlaneIds.McpHttpHandler), "the MCP response transform is in Switchboard's keyed registry (SB-4)");
                Check.True(callbacks.EventTransforms.ContainsKey(PepperX.Warden.Server.DataPlane.DataPlaneIds.McpHttpHandler), "and so is its event transform");
                Check.True(callbacks.ResponseTransforms.ContainsKey(PepperX.Warden.Server.DataPlane.DataPlaneIds.RestHandler), "and the REST transform");
                Check.True(callbacks.TransformResponse == null && callbacks.TransformEvent == null, "Warden assigns no global transform to dispatch itself");

                string rest = h.RestUrl;
                string mcp = h.McpUrl;
                Tenant a = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                Tenant b = await h.TenantAsync("tenant-b", ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = await CredentialAsync(h, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                Dictionary<string, string> adminB = await CredentialAsync(h, b.Id, "admin@b.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                Dictionary<string, string> viewerA = await CredentialAsync(h, a.Id, "viewer@a.example", BuiltInRoles.Viewer, ct).ConfigureAwait(false);
                Dictionary<string, string> nobodyA = await CredentialAsync(h, a.Id, "nobody@a.example", null, ct).ConfigureAwait(false);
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
                Dictionary<string, string> viewerArchive = await CredentialAsync(h, a.Id, "viewer-archive@a.example", BuiltInRoles.Viewer, ct, archiveA.Id).ConfigureAwait(false);
                string sessionViewerArchive = await InitializeAsync(http, mcp, viewerArchive, ct).ConfigureAwait(false);
                reply = await CallAsync(http, mcp, viewerArchive, sessionViewerArchive, 20, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}", ct).ConfigureAwait(false);
                Check.Equal(-32041, ErrorCode(reply), "a viewer of archive cannot read images: " + reply);
                Dictionary<string, string> viewerImages = await CredentialAsync(h, a.Id, "viewer-images@a.example", BuiltInRoles.Viewer, ct, imagesA.Id).ConfigureAwait(false);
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

                // CORS on the answers Warden builds itself follows Management.CorsOrigins, like the REST port.
                Dictionary<string, string> fromPage = new Dictionary<string, string>();
                fromPage["Origin"] = "http://127.0.0.1:5173";
                reply = await PostAsync(http, mcp, fromPage, Request(35, "ping", null), ct).ConfigureAwait(false);
                Check.Equal(401, reply.Status, "a refusal from a page: " + reply);
                Check.Equal("*", HeaderOf(reply, "Access-Control-Allow-Origin"), "a refusal carries CORS (any origin by default): " + reply.Headers);
                Check.True((HeaderOf(reply, "Access-Control-Expose-Headers") ?? String.Empty).Contains("MCP-Session-Id", StringComparison.OrdinalIgnoreCase), "the session header is exposed: " + reply.Headers);
                settings.Management.CorsOrigins = new List<string> { "http://127.0.0.1:5173" };
                reply = await PostAsync(http, mcp, fromPage, Request(35, "ping", null), ct).ConfigureAwait(false);
                Check.Equal("http://127.0.0.1:5173", HeaderOf(reply, "Access-Control-Allow-Origin"), "an allowed origin is echoed: " + reply.Headers);
                Check.True((HeaderOf(reply, "Vary") ?? String.Empty).Contains("Origin", StringComparison.OrdinalIgnoreCase), "and varies by origin: " + reply.Headers);
                Dictionary<string, string> fromElsewhere = new Dictionary<string, string>();
                fromElsewhere["Origin"] = "http://127.0.0.1:6666";
                reply = await PostAsync(http, mcp, fromElsewhere, Request(35, "ping", null), ct).ConfigureAwait(false);
                Check.Equal(null, HeaderOf(reply, "Access-Control-Allow-Origin"), "another origin gets no CORS header: " + reply.Headers);
                fromPage["Access-Control-Request-Method"] = "POST";
                reply = await SendAsync(http, HttpMethod.Options, mcp, fromPage, null, ct).ConfigureAwait(false);
                Check.Equal(204, reply.Status, "an allowed origin passes the MCP preflight: " + reply);
                Check.Equal("http://127.0.0.1:5173", HeaderOf(reply, "Access-Control-Allow-Origin"), "the preflight echoes the origin: " + reply.Headers);
                Check.True((HeaderOf(reply, "Access-Control-Allow-Headers") ?? String.Empty).Contains("MCP-Session-Id", StringComparison.OrdinalIgnoreCase), "the preflight allows the session header: " + reply.Headers);
                fromElsewhere["Access-Control-Request-Method"] = "POST";
                reply = await SendAsync(http, HttpMethod.Options, mcp, fromElsewhere, null, ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "another origin fails the MCP preflight: " + reply);
                Check.Equal(null, HeaderOf(reply, "Access-Control-Allow-Origin"), "and gets no CORS header: " + reply.Headers);

                // Forwarded replies: the node's CORS headers are replaced by Warden's policy.
                Dictionary<string, string> ownerFromPage = With(adminA, sessionA);
                ownerFromPage["Origin"] = "http://127.0.0.1:5173";
                reply = await PostAsync(http, mcp, ownerFromPage, Request(36, "ping", null), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "a forwarded ping from an allowed page: " + reply);
                Check.Equal("http://127.0.0.1:5173", HeaderOf(reply, "Access-Control-Allow-Origin"), "one echoed Access-Control-Allow-Origin on a forwarded reply: " + reply.Headers);
                Check.Equal(null, HeaderOf(reply, "Access-Control-Allow-Methods"), "no preflight headers from the node: " + reply.Headers);
                Dictionary<string, string> ownerFromElsewhere = With(adminA, sessionA);
                ownerFromElsewhere["Origin"] = "http://127.0.0.1:6666";
                reply = await PostAsync(http, mcp, ownerFromElsewhere, Request(37, "ping", null), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "a forwarded ping from another page: " + reply);
                Check.Equal(null, HeaderOf(reply, "Access-Control-Allow-Origin"), "gets no CORS header from the node either: " + reply.Headers);
                settings.Management.CorsOrigins = new List<string> { "*" };
                reply = await PostAsync(http, mcp, ownerFromElsewhere, Request(38, "ping", null), ct).ConfigureAwait(false);
                Check.Equal("*", HeaderOf(reply, "Access-Control-Allow-Origin"), "one Access-Control-Allow-Origin with any origin allowed: " + reply.Headers);
                Check.True((HeaderOf(reply, "Access-Control-Expose-Headers") ?? String.Empty).Contains("MCP-Session-Id", StringComparison.OrdinalIgnoreCase), "the session header stays exposed: " + reply.Headers);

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
                WardenSettings second = await h.StartReplicaAsync(ct).ConfigureAwait(false);
                string mcp2 = "http://127.0.0.1:" + second.DataPlane.McpHttp.Port + "/mcp";
                Check.True(await LearnedAsync(h.Servers[h.Servers.Count - 1], sessionA, false, ct).ConfigureAwait(false) == null, "without the shared store, the other replica does not know the session's route");
                reply = await CallAsync(http, mcp2, adminA, sessionA, 70, "pepperx_object_read", "{\"container\":\"images\",\"key\":\"k1\"}", ct).ConfigureAwait(false);
                Check.True(reply.Body.Contains(Base64("hello from tenant a"), StringComparison.Ordinal) || reply.Body.Contains("hello from tenant a", StringComparison.Ordinal), "the session works on the other replica: " + reply);
                reply = await PostAsync(http, mcp2, With(adminB, sessionA), Request(71, "ping", null), ct).ConfigureAwait(false);
                Check.Equal(404, reply.Status, "and stays bound to its principal there: " + reply);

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
            }
        }

        private static async Task SharedAffinityAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = s => s.SharedState.Enabled = true;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                HttpClient http = h.Http;
                Check.NotNull(h.Server.SharedStore, "the shared store is on");
                Check.NotNull(h.Server.DataPlane!.AffinityStore, "and backs learned affinity");
                Tenant a = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = await CredentialAsync(h, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);

                // The second replica starts before the session exists, so it can only know the route from the store.
                WardenSettings second = await h.StartReplicaAsync(ct).ConfigureAwait(false);
                WardenServer replica = h.Servers[h.Servers.Count - 1];
                string mcp1 = h.McpUrl;
                string mcp2 = "http://127.0.0.1:" + second.DataPlane.McpHttp.Port + "/mcp";

                string session = await InitializeAsync(http, mcp1, adminA, ct).ConfigureAwait(false);
                string? learned = await LearnedAsync(replica, session, true, ct).ConfigureAwait(false);
                Check.True(learned != null && learned.StartsWith(PepperX.Warden.Server.DataPlane.DataPlaneIds.McpHttpOrigin, StringComparison.Ordinal), "replica 2 sees the route replica 1 learned: " + learned);
                Check.Equal(learned, await LearnedAsync(h.Server, session, true, ct).ConfigureAwait(false), "both replicas name the same node");

                WardenRestReply reply = await PostAsync(http, mcp2, With(adminA, session), Request(2, "ping", null), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "the session works through replica 2: " + reply);
                reply = await PostAsync(http, mcp2, With(adminA, session), Notification("notifications/initialized"), ct).ConfigureAwait(false);
                Check.Equal(202, reply.Status, "replica 2 forwards the session's notification: " + reply);
                reply = await CallAsync(http, mcp2, adminA, session, 3, "pepperx_container_create", "{\"name\":\"images\"}", ct).ConfigureAwait(false);
                Check.False(IsToolError(reply), "a tool call through replica 2: " + reply);
                reply = await CallAsync(http, mcp1, adminA, session, 4, "pepperx_container_read", "{\"container\":\"images\"}", ct).ConfigureAwait(false);
                Check.Equal("images", Structured(reply).GetProperty("Name").GetString(), "and back through replica 1: " + reply);

                // SB-3: when Warden ends a binding itself (not a proxied DELETE), the shared route goes with it.
                string revoked = await InitializeAsync(http, mcp1, adminA, ct).ConfigureAwait(false);
                Check.True(await LearnedAsync(replica, revoked, true, ct).ConfigureAwait(false) != null, "the second session's route is shared");
                await h.Server.Mcp!.Sessions.EndAsync(revoked, ct).ConfigureAwait(false);
                Check.True(await LearnedAsync(replica, revoked, false, ct).ConfigureAwait(false) == null, "ending the binding forgets the route on every replica");
                Check.True(await LearnedAsync(replica, session, true, ct).ConfigureAwait(false) != null, "and leaves other sessions' routes alone");
                reply = await PostAsync(http, mcp2, With(adminA, revoked), Request(5, "ping", null), ct).ConfigureAwait(false);
                Check.Equal(404, reply.Status, "the ended session is refused: " + reply);

                // A proxied DELETE ends the session at the node, the binding, and the route.
                reply = await SendAsync(http, HttpMethod.Delete, mcp2, With(adminA, session), null, ct).ConfigureAwait(false);
                Check.True(reply.Status == 200 || reply.Status == 204, "DELETE ends the session: " + reply);
                Check.True(await LearnedAsync(h.Server, session, false, ct).ConfigureAwait(false) == null, "and its route is gone on replica 1 too");
            }
        }

        private static async Task StreamedReplyAsync(CancellationToken ct)
        {
            using (StreamingMcpOrigin origin = new StreamingMcpOrigin())
            {
                WardenHarnessOptions options = new WardenHarnessOptions();
                options.NodeCount = 1;
                options.S3 = false;
                options.Websockets = false;
                options.McpTcp = false;
                options.Resp = false;
                options.Configure = s => s.Backend.McpHttpPort = origin.Port;
                await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
                {
                    HttpClient http = h.Http;
                    string mcp = h.McpUrl;
                    Tenant a = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                    Dictionary<string, string> adminA = await CredentialAsync(h, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                    WardenRestReply reply = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", adminA, "{\"Name\":\"images\"}", ct).ConfigureAwait(false);
                    Check.True(reply.Status == 200 || reply.Status == 201, "container created through REST: " + reply);
                    string session = await InitializeAsync(http, mcp, adminA, ct).ConfigureAwait(false);

                    // One tool call answered as a stream: keep-alive comment, progress notification, then the reply.
                    reply = await CallAsync(http, mcp, adminA, session, 10, "pepperx_container_read", "{\"container\":\"images\"}", ct).ConfigureAwait(false);
                    Check.Equal(200, reply.Status, "a streamed reply is relayed, not 502: " + reply);
                    Check.True(reply.Headers.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase), "as an event stream: " + reply.Headers);
                    Check.True(origin.ContainersSeen.Count == 1 && origin.ContainersSeen[0].StartsWith("wx-", StringComparison.Ordinal), "the node saw the backend name: " + String.Join(",", origin.ContainersSeen));
                    Check.True(reply.Body.Contains(StreamingMcpOrigin.KeepAlive, StringComparison.Ordinal), "the keep-alive comment passes: " + reply.Body);
                    Check.True(reply.Body.Contains("notifications/progress", StringComparison.Ordinal), "the progress notification passes: " + reply.Body);
                    Check.True(reply.Body.Contains("\"Name\":\"images\"", StringComparison.Ordinal), "the reply event is rewritten to the frontend name: " + reply.Body);

                    // A batch: the forwarded call streams, and Warden's refusal of the other arrives as the last event.
                    string batch = "[" + Call(11, "pepperx_container_read", "{\"container\":\"images\"}") + "," + Call(12, "pepperx_not_a_tool", "{}") + "]";
                    reply = await PostAsync(http, mcp, With(adminA, session), batch, ct).ConfigureAwait(false);
                    Check.Equal(200, reply.Status, "a streamed batch: " + reply);
                    int forwarded = reply.Body.IndexOf("\"id\":11", StringComparison.Ordinal);
                    int refused = reply.Body.IndexOf("\"id\":12", StringComparison.Ordinal);
                    Check.True(forwarded >= 0 && refused > forwarded, "the node's reply, then Warden's own at the end of the stream: " + reply.Body);
                    Check.True(reply.Body.Contains("-32602", StringComparison.Ordinal), "Warden's refusal of the unknown tool: " + reply.Body);

                    // Only a notification and a refusal: Warden's synthetic ping is answered on the stream and removed.
                    string joined = "[" + Notification("notifications/initialized") + "," + Call(13, "pepperx_not_a_tool", "{}") + "]";
                    reply = await PostAsync(http, mcp, With(adminA, session), joined, ct).ConfigureAwait(false);
                    Check.Equal(200, reply.Status, "notification and refusal: " + reply);
                    Check.True(reply.Body.Contains("\"id\":13", StringComparison.Ordinal), "Warden's refusal is sent: " + reply.Body);
                    Check.False(reply.Body.Contains("warden-", StringComparison.Ordinal), "the synthetic ping's reply is removed: " + reply.Body);
                }
            }
        }

        private static async Task BufferBudgetAsync(CancellationToken ct)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = s => s.DataPlane.HookBufferBudgetBytes = 16 * 1024;
            await using (WardenHarness h = await WardenHarness.StartAsync(options, ct).ConfigureAwait(false))
            {
                Tenant a = await h.TenantAsync("tenant-a", ct).ConfigureAwait(false);
                Dictionary<string, string> adminA = await CredentialAsync(h, a.Id, "admin@a.example", BuiltInRoles.TenantAdmin, ct).ConfigureAwait(false);
                string session = await InitializeAsync(h.Http, h.McpUrl, adminA, ct).ConfigureAwait(false);
                string padded = Request(2, "ping", "{\"padding\":\"" + new string('p', 32 * 1024) + "\"}");
                WardenRestReply reply = await PostAsync(h.Http, h.McpUrl, With(adminA, session), padded, ct).ConfigureAwait(false);
                Check.Equal(503, reply.Status, "a body over the budget: " + reply.Status);
                Check.True(HeaderOf(reply, "Retry-After") == "1", "with Retry-After: " + reply.Headers);
                reply = await PostAsync(h.Http, h.McpUrl, With(adminA, session), Request(3, "ping", null), ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "a small body still fits: " + reply);
            }
        }

        private static async Task<string?> LearnedAsync(WardenServer server, string session, bool expectRoute, CancellationToken ct)
        {
            Switchboard.Core.SwitchboardLearnedAffinity affinity = server.DataPlane!.Daemon!.LearnedAffinity;
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            string? origin = null;
            while (true)
            {
                origin = await affinity.LookupAsync(PepperX.Warden.Server.DataPlane.DataPlaneIds.McpHttpEndpoint, session, ct).ConfigureAwait(false);
                if ((origin != null) == expectRoute || DateTime.UtcNow > deadline) return origin;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }

        private static string? HeaderOf(WardenRestReply reply, string name)
        {
            string? value = null;
            foreach (string line in reply.Headers.Split('\n'))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0 || !String.Equals(line.Substring(0, colon).Trim(), name, StringComparison.OrdinalIgnoreCase)) continue;
                string found = line.Substring(colon + 1).Trim();
                value = value == null ? found : value + "," + found;
            }

            return value;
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
            Check.False(text.Contains("ctr_", StringComparison.Ordinal), label + " never shows a backend container ID: " + (text.Length > 600 ? text.Substring(0, 600) : text));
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

        private static async Task<Dictionary<string, string>> CredentialAsync(WardenHarness h, string tenantId, string email, string? role, CancellationToken ct, string? containerId = null)
        {
            CredentialSecret secret = await h.CredentialAsync(tenantId, email, role, containerId, ct).ConfigureAwait(false);
            return WardenHarness.Headers(secret);
        }

        private static async Task<Dictionary<string, string>> AdminTokenAsync(HttpClient http, string rest, CancellationToken ct)
        {
            using (HttpRequestMessage issue = new HttpRequestMessage(HttpMethod.Post, rest + "/v1.0/token"))
            {
                issue.Headers.Add("x-email", WardenHarness.AdminEmail);
                issue.Headers.Add("x-password", WardenHarness.Password);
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
    }
}
