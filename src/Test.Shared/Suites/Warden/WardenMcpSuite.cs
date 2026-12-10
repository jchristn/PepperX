namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.Mcp;
    using PepperX.Warden.Server.DataPlane.Rest;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// W10 without a node: JSON-RPC parsing (requests, notifications, responses, invalid messages, batches), tool
    /// classification, reply rewriting by plan with batch merging, <c>tools/list</c> filtering, session bindings on the
    /// selected database provider, the MCP protocol settings, and the endpoint's body routes and affinity.
    /// </summary>
    public static class WardenMcpSuite
    {
        private const string _SuiteId = "WardenMcp";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden MCP over HTTP data plane",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Parse", "JSON-RPC bodies: requests, notifications, responses, invalid messages, batches", _ => ParseAsync()),
                    new TestCaseDescriptor(_SuiteId, "Classify", "Every tool and method PepperX serves is mapped; unknown ones are not; payload tools classify from arguments", _ => ClassifyAsync()),
                    new TestCaseDescriptor(_SuiteId, "Replies", "Replies are rewritten by plan; foreign rows dropped; tenant data untouched; Warden's replies merged into batches", _ => RepliesAsync()),
                    new TestCaseDescriptor(_SuiteId, "ToolsList", "tools/list keeps only the allowed tools", _ => ToolsListAsync()),
                    new TestCaseDescriptor(_SuiteId, "Sessions", "Session bindings: owner only, expiry, renewal, end, prune", ct => SessionsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Settings", "DataPlane.McpProtocol validates its ranges and configures the endpoint", _ => SettingsAsync())
                });
        }

        private static Task ParseAsync()
        {
            McpEnvelope single = McpEnvelope.Parse(Bytes("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"pepperx_object_read\",\"arguments\":{\"container\":\"images\"}}}"));
            Check.False(single.IsBatch, "single");
            Check.Equal(1, single.Messages.Count, "one message");
            McpMessage call = single.Messages[0];
            Check.Equal(McpMessageKindEnum.Request, call.Kind, "request");
            Check.Equal("pepperx_object_read", call.ToolName, "tool");
            Check.Equal("images", call.Arguments!["container"]!.GetValue<string>(), "arguments");
            Check.Equal("7", call.IdKey, "numeric ID key");
            Check.False(String.Equals(McpMessage.KeyOf(JsonValue.Create("7")), call.IdKey, StringComparison.Ordinal), "string and number IDs differ");

            McpEnvelope noArgs = McpEnvelope.Parse(Bytes("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"tools/call\",\"params\":{\"name\":\"pepperx_stats\"}}"));
            Check.NotNull(noArgs.Messages[0].Arguments, "absent arguments become an empty object");
            McpEnvelope badArgs = McpEnvelope.Parse(Bytes("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"tools/call\",\"params\":{\"name\":\"pepperx_stats\",\"arguments\":[1]}}"));
            Check.Equal(null, badArgs.Messages[0].Arguments, "non-object arguments are refused");

            McpEnvelope batch = McpEnvelope.Parse(Bytes("[{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"},{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}},{\"jsonrpc\":\"1.0\",\"id\":2,\"method\":\"ping\"},{\"jsonrpc\":\"2.0\",\"id\":{},\"method\":\"ping\"},3,{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":5}]"));
            Check.True(batch.IsBatch, "batch");
            Check.Equal(6, batch.Messages.Count, "six elements");
            Check.Equal(McpMessageKindEnum.Notification, batch.Messages[0].Kind, "notification");
            Check.Equal(McpMessageKindEnum.Response, batch.Messages[1].Kind, "client response");
            Check.Equal(McpMessageKindEnum.Invalid, batch.Messages[2].Kind, "wrong version");
            Check.Equal(McpMessageKindEnum.Invalid, batch.Messages[3].Kind, "object ID");
            Check.Equal(McpMessageKindEnum.Invalid, batch.Messages[4].Kind, "not an object");
            Check.Equal(McpMessageKindEnum.Invalid, batch.Messages[5].Kind, "non-string method");
            Check.True(McpEnvelope.Parse(Bytes("{nope")).ParseError, "not JSON");
            Check.True(McpEnvelope.Parse(ReadOnlyMemory<byte>.Empty).ParseError, "empty body");
            Check.Equal(0, McpEnvelope.Parse(Bytes("[]")).Messages.Count, "empty batch");
            return Task.CompletedTask;
        }

        private static Task ClassifyAsync()
        {
            // Coverage of every tool PepperX registers is WardenCoverage's job; these are the families W10.2 names.
            foreach (string tool in new string[] { "pepperx_container_create", "pepperx_object_read", "pepperx_search", "pepperx_command", "pepperx_transaction", "pepperx_stats", "pepperx_nodes", "pepperx_memory_stats", "pepperx_analytics", "pepperx_backup_list" })
            {
                OperationScope scope = OperationScopeMap.ClassifyMcp("tools/call", tool);
                Check.True(scope.IsMapped, "tool mapped: " + tool);
            }

            foreach (string method in new string[] { "initialize", "ping", "tools/list", "server/discover", "notifications/initialized", "notifications/cancelled" })
            {
                Check.True(OperationScopeMap.ClassifyMcp(method, null).IsMapped, "method mapped: " + method);
            }

            Check.False(OperationScopeMap.ClassifyMcp("tools/call", "pepperx_not_a_tool").IsMapped, "unknown tool unmapped");
            Check.False(OperationScopeMap.ClassifyMcp("tools/call", null).IsMapped, "missing tool unmapped");
            Check.False(OperationScopeMap.ClassifyMcp("resources/list", null).IsMapped, "unknown method unmapped");
            Check.Equal(OperationGateEnum.SystemOnly, OperationScopeMap.ClassifyMcp("tools/call", "pepperx_stats").Gate, "stats is system only");

            JsonObject command = (JsonObject)JsonNode.Parse("{\"container\":\"c\",\"key\":\"k\",\"command\":\"hset\",\"arguments\":[\"f\",\"v\"]}")!;
            OperationScope set = RestPayload.ClassifyCommand(command);
            Check.True(set.IsMapped, "camelCase command arguments classify");
            Check.False(set.OperationType == OperationTypeEnum.Read, "HSET writes");
            JsonObject transaction = (JsonObject)JsonNode.Parse("{\"container\":\"c\",\"commands\":[{\"key\":\"k\",\"command\":\"GET\"},{\"key\":\"k\",\"command\":\"DEL\"}]}")!;
            List<OperationScope> scopes = RestPayload.ClassifyTransaction(transaction);
            bool reads = false;
            bool writes = false;
            foreach (OperationScope s in scopes)
            {
                Check.True(s.IsMapped, "transaction scope mapped: " + s.RequestType);
                if (s.OperationType == OperationTypeEnum.Read) reads = true;
                else writes = true;
            }

            Check.True(reads && writes, "a transaction carries the scopes of each command");
            return Task.CompletedTask;
        }

        private static Task RepliesAsync()
        {
            RestJsonRewriter names = new RestJsonRewriter("wx-");
            McpResponseRewriter rewriter = new McpResponseRewriter(names);
            McpRequestState state = new McpRequestState();
            state.Touch(Container("images", "wx-0123456789abcdefghij"));
            state.Plans["1"] = McpReplyPlanEnum.Json;
            state.Plans["2"] = McpReplyPlanEnum.ErrorsOnly;
            state.Plans["3"] = McpReplyPlanEnum.ErrorsOnly;
            state.Plans["4"] = McpReplyPlanEnum.None;

            string structured = "{\"Objects\":[{\"ContainerName\":\"wx-0123456789abcdefghij\",\"Key\":\"k1\"},{\"ContainerName\":\"wx-zzzzzzzzzzzzzzzzzzzz\",\"Key\":\"k2\"}]}";
            JsonObject result = new JsonObject();
            JsonArray content = new JsonArray();
            JsonObject text = new JsonObject();
            text["type"] = "text";
            text["text"] = structured;
            content.Add(text);
            result["content"] = content;
            result["structuredContent"] = JsonNode.Parse(structured);
            result["isError"] = false;
            string json = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":" + result.ToJsonString() + "}";
            string? rewritten = rewriter.Rewrite(json, state);
            Check.NotNull(rewritten, "rewritten");
            Check.False(rewritten!.Contains("wx-", StringComparison.Ordinal), "nothing backend-shaped survives: " + rewritten);
            Check.True(rewritten.Contains("images", StringComparison.Ordinal), "mapped name kept: " + rewritten);
            Check.False(rewritten.Contains("\\u0022Key\\u0022:\\u0022k2", StringComparison.Ordinal) || rewritten.Contains("\"Key\":\"k2\"", StringComparison.Ordinal), "foreign row dropped: " + rewritten);

            string tenantData = "{\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"wx-0123456789abcdefghij is my value\"}],\"isError\":false}}";
            string? kept = rewriter.Rewrite(tenantData, state);
            Check.True(kept == null || kept.Contains("wx-0123456789abcdefghij is my value", StringComparison.Ordinal), "a successful tenant data result is untouched: " + kept);
            string failed = "{\"jsonrpc\":\"2.0\",\"id\":3,\"result\":{\"content\":[{\"type\":\"text\",\"text\":\"NotFound: container wx-0123456789abcdefghij missing\"}],\"isError\":true}}";
            string? fixedError = rewriter.Rewrite(failed, state);
            Check.True(fixedError!.Contains("container images missing", StringComparison.Ordinal), "a failed tool result is rewritten: " + fixedError);
            string error = "{\"jsonrpc\":\"2.0\",\"id\":9,\"error\":{\"code\":-32602,\"message\":\"bad container wx-zzzzzzzzzzzzzzzzzzzz\"}}";
            string? hidden = rewriter.Rewrite(error, state);
            Check.False(hidden!.Contains("wx-", StringComparison.Ordinal), "an unknown ID gets the strictest rules: " + hidden);

            McpRequestState batch = new McpRequestState();
            batch.IsBatch = true;
            batch.Plans["1"] = McpReplyPlanEnum.None;
            batch.Replies.Add(McpJsonRpc.Error(JsonValue.Create(2), McpErrorCodes.MethodNotFound, "Method not found"));
            string? merged = rewriter.Rewrite("[{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}]", batch);
            JsonArray mergedArray = (JsonArray)JsonNode.Parse(merged!)!;
            Check.Equal(2, mergedArray.Count, "Warden's reply merged: " + merged);

            McpRequestState onlyNotifications = new McpRequestState();
            onlyNotifications.IsBatch = true;
            onlyNotifications.Replies.Add(McpJsonRpc.Error(JsonValue.Create(5), McpErrorCodes.InvalidParams, "Unknown tool"));
            string? fromEmpty = rewriter.Rewrite(String.Empty, onlyNotifications);
            Check.True(fromEmpty!.StartsWith("[", StringComparison.Ordinal), "an empty node body becomes Warden's replies: " + fromEmpty);
            Check.Equal(null, rewriter.Rewrite(String.Empty, new McpRequestState()), "an empty body with nothing to add stays empty");

            McpRequestState events = new McpRequestState();
            events.Touch(Container("images", "wx-0123456789abcdefghij"));
            Check.Equal(null, rewriter.RewriteEvent("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/message\",\"params\":{\"data\":\"wx-zzzzzzzzzzzzzzzzzzzz changed\"}}", events), "an event naming a foreign container is dropped");
            Check.Equal(null, rewriter.RewriteEvent("{\"c\":\"\\u0077x-zzzzzzzzzzzzzzzzzzzz\"}", events), "an escaped foreign name is still found");
            string? mine = rewriter.RewriteEvent("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/message\",\"params\":{\"data\":\"wx-0123456789abcdefghij changed\"}}", events);
            Check.True(mine != null && mine.Contains("images changed", StringComparison.Ordinal) && !mine.Contains("wx-", StringComparison.Ordinal), "an event about the caller's container is rewritten: " + mine);
            Check.Equal("keep-alive", rewriter.RewriteEvent("keep-alive", events), "plain data without names passes");

            JsonObject tool = McpJsonRpc.ToolResult(JsonNode.Parse("{\"Name\":\"images\"}")!);
            Check.False(McpJsonRpc.IsToolError(tool), "tool result");
            Check.True(tool["structuredContent"] != null, "structured content");
            Check.True(McpJsonRpc.IsToolError(McpJsonRpc.ToolError("NotFound", "gone")), "tool error");
            return Task.CompletedTask;
        }

        private static Task ToolsListAsync()
        {
            JsonObject result = (JsonObject)JsonNode.Parse("{\"tools\":[{\"name\":\"pepperx_stats\"},{\"name\":\"pepperx_object_read\"},{\"name\":\"pepperx_object_write\"},{\"nameless\":true}]}")!;
            HashSet<string> allowed = new HashSet<string>(StringComparer.Ordinal) { "pepperx_object_read" };
            int removed = McpToolCatalog.Filter(result, allowed);
            Check.Equal(3, removed, "three removed");
            JsonArray tools = (JsonArray)result["tools"]!;
            Check.Equal(1, tools.Count, "one kept");
            Check.Equal("pepperx_object_read", tools[0]!["name"]!.GetValue<string>(), "the allowed tool");
            Check.Equal(0, McpToolCatalog.Filter(null, allowed), "no result");
            return Task.CompletedTask;
        }

        private static async Task SessionsAsync(CancellationToken ct)
        {
            DatabaseSettings settings = WardenTestDatabase.NewSettings();
            DatabaseDriverBase db = await WardenTestDatabase.OpenAsync(settings).ConfigureAwait(false);
            try
            {
                DateTime now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
                McpSessionBinder binder = new McpSessionBinder(db, TimeSpan.FromMinutes(10), null, () => now);
                RequestContext alice = Principal("ten_a", "usr_alice");
                RequestContext bob = Principal("ten_a", "usr_bob");
                RequestContext aliceElsewhere = Principal("ten_b", "usr_alice");

                Check.Equal(McpSessionCheckEnum.Unknown, await binder.CheckAsync(alice, "s1", ct).ConfigureAwait(false), "unbound");
                Check.True(await binder.BindAsync("s1", "ten_a", PrincipalTypeEnum.User, "usr_alice", null, ct).ConfigureAwait(false), "bound");
                Check.True(await binder.BindAsync("s1", "ten_a", PrincipalTypeEnum.User, "usr_alice", null, ct).ConfigureAwait(false), "binding again is idempotent");
                Check.False(await binder.BindAsync("s1", "ten_a", PrincipalTypeEnum.User, "usr_bob", null, ct).ConfigureAwait(false), "another principal cannot take it");
                Check.Equal(McpSessionCheckEnum.Valid, await binder.CheckAsync(alice, "s1", ct).ConfigureAwait(false), "owner");
                Check.Equal(McpSessionCheckEnum.Foreign, await binder.CheckAsync(bob, "s1", ct).ConfigureAwait(false), "another user");
                Check.Equal(McpSessionCheckEnum.Foreign, await binder.CheckAsync(aliceElsewhere, "s1", ct).ConfigureAwait(false), "another tenant");
                Check.Equal(McpSessionCheckEnum.Unknown, await binder.CheckAsync(alice, new string('x', 200), ct).ConfigureAwait(false), "too long");

                now = now.AddMinutes(6);
                Check.Equal(McpSessionCheckEnum.Valid, await binder.CheckAsync(alice, "s1", ct).ConfigureAwait(false), "renewed past half its lifetime");
                McpSession? renewed = await db.McpSessions.ReadAsync("s1", ct).ConfigureAwait(false);
                Check.Equal(now.AddMinutes(10), renewed!.ExpiresUtc, "expiry extended");
                now = now.AddMinutes(11);
                Check.Equal(McpSessionCheckEnum.Expired, await binder.CheckAsync(alice, "s1", ct).ConfigureAwait(false), "expired");
                Check.Equal(null, await db.McpSessions.ReadAsync("s1", ct).ConfigureAwait(false), "an expired binding is removed");

                Check.True(await binder.BindAsync("s2", null, PrincipalTypeEnum.Administrator, "adm_root", null, ct).ConfigureAwait(false), "system administrator without a tenant");
                RequestContext root = new RequestContext();
                root.Authentication.PrincipalType = PrincipalTypeEnum.Administrator;
                root.Authentication.PrincipalId = "adm_root";
                Check.Equal(McpSessionCheckEnum.Valid, await binder.CheckAsync(root, "s2", ct).ConfigureAwait(false), "the administrator's own session");
                await binder.EndAsync("s2", ct).ConfigureAwait(false);
                Check.Equal(McpSessionCheckEnum.Unknown, await binder.CheckAsync(root, "s2", ct).ConfigureAwait(false), "ended");

                Check.True(await binder.BindAsync("s3", "ten_a", PrincipalTypeEnum.User, "usr_alice", null, ct).ConfigureAwait(false), "s3");
                now = now.AddHours(1);
                await binder.PruneAsync(ct).ConfigureAwait(false);
                Check.Equal(null, await db.McpSessions.ReadAsync("s3", ct).ConfigureAwait(false), "pruned");
            }
            finally
            {
                await db.DisposeAsync().ConfigureAwait(false);
                await WardenTestDatabase.DropAsync(settings).ConfigureAwait(false);
            }
        }

        private static Task SettingsAsync()
        {
            McpProtocolSettings options = new McpProtocolSettings();
            Check.Equal(16L * 1024 * 1024, options.DecisionBodyLimitBytes, "decision body default");
            Check.Equal(32L * 1024 * 1024, options.ResponseBufferLimitBytes, "response buffer default");
            Check.Equal(3600, options.SessionTtlSeconds, "session default");
            Check.Equal(300, options.AffinityTtlSeconds, "affinity default");
            Check.Throws<ArgumentOutOfRangeException>(() => options.DecisionBodyLimitBytes = 128L * 1024 * 1024 + 1, "decision body above 128 MiB");
            options.DecisionBodyLimitBytes = 128L * 1024 * 1024;
            Check.Equal(128L * 1024 * 1024, options.DecisionBodyLimitBytes, "128 MiB bodies, which Switchboard 7.2 inspects (SB-5)");
            options.ResponseBufferLimitBytes = 128L * 1024 * 1024;
            Check.Throws<ArgumentOutOfRangeException>(() => options.ResponseBufferLimitBytes = 128L * 1024 * 1024 + 1, "response buffer above 128 MiB");
            Check.Throws<ArgumentOutOfRangeException>(() => options.ResponseBufferLimitBytes = 1024, "response buffer below 64 KiB");
            Check.Throws<ArgumentOutOfRangeException>(() => options.SessionTtlSeconds = 59, "session below a minute");
            Check.Throws<ArgumentOutOfRangeException>(() => options.AffinityTtlSeconds = 0, "affinity zero");

            WardenSettings warden = new WardenSettings();
            warden.DataPlane.McpProtocol.DecisionBodyLimitBytes = 4096;
            Check.Equal(1024L * 1024 * 1024, warden.DataPlane.HookBufferBudgetBytes, "buffer budget default");
            Check.Throws<ArgumentOutOfRangeException>(() => warden.DataPlane.HookBufferBudgetBytes = -1, "negative budget");
            warden.DataPlane.HookBufferBudgetBytes = 3L * 1024 * 1024 * 1024;
            Check.Equal(3L * 1024 * 1024 * 1024, SwitchboardSettingsBuilder.Settings(warden).HookBuffers.MaxTotalBytes, "the budget reaches Switchboard");
            warden.DataPlane.McpProtocol.AffinityTtlSeconds = 77;
            SwitchboardConfiguration config = SwitchboardSettingsBuilder.Configuration(warden);
            ApiEndpoint? endpoint = null;
            foreach (ApiEndpoint candidate in config.Endpoints)
            {
                if (candidate.Identifier == DataPlaneIds.McpHttpEndpoint) endpoint = candidate;
            }

            Check.NotNull(endpoint, "MCP endpoint");
            Check.Equal(4096L, endpoint!.Hooks.DecisionBodyLimitBytes, "decision body limit");
            Check.True(endpoint.Hooks.DecisionBodyRoutes["POST"].Contains("/mcp") && endpoint.Hooks.DecisionBodyRoutes["POST"].Contains("/rpc"), "JSON-RPC bodies buffered");
            Check.Equal("MCP-Session-Id", endpoint.Affinity.LearnFromResponseHeader, "learned affinity on the session header");
            Check.Equal(77, endpoint.Affinity.LearnedTtlSeconds, "affinity lifetime");
            return Task.CompletedTask;
        }

        private static RequestContext Principal(string tenantId, string userId)
        {
            RequestContext context = new RequestContext();
            context.TenantId = tenantId;
            context.Authentication.PrincipalType = PrincipalTypeEnum.User;
            context.Authentication.PrincipalId = userId;
            return context;
        }

        private static FrontendContainer Container(string name, string backend)
        {
            FrontendContainer container = new FrontendContainer();
            container.Id = "wct_" + name;
            container.TenantId = "ten_a";
            container.Name = name;
            container.BackendName = backend;
            container.State = ContainerStateEnum.Active;
            return container;
        }

        private static ReadOnlyMemory<byte> Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }
    }
}
