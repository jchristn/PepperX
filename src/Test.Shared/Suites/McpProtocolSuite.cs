namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using Touchstone.Core;

    /// <summary>
    /// Verifies the MCP surface over Streamable HTTP and TCP: lifecycle, tool discovery, tool invocation,
    /// argument validation, and both the handshake-era and stateless (2026-07-28) protocol revisions.
    /// </summary>
    public static class McpProtocolSuite
    {
        private const string StatelessVersion = "2026-07-28";
        private const string HandshakeVersion = "2025-11-25";

        private static readonly string[] _PepperXTools = new[]
        {
            "pepperx_container_create", "pepperx_container_read", "pepperx_container_list",
            "pepperx_container_enumerate", "pepperx_container_update_tags", "pepperx_container_set_default_ttl", "pepperx_container_delete",
            "pepperx_object_write", "pepperx_object_read", "pepperx_object_read_metadata",
            "pepperx_object_update_metadata", "pepperx_object_delete", "pepperx_object_exists",
            "pepperx_object_set_expiry", "pepperx_object_enumerate", "pepperx_search", "pepperx_stats", "pepperx_nodes",
            "pepperx_command", "pepperx_transaction",
            "pepperx_backup_create", "pepperx_backup_list", "pepperx_backup_read", "pepperx_backup_delete", "pepperx_backup_restore",
            "pepperx_snapshot_create", "pepperx_snapshot_list", "pepperx_snapshot_read", "pepperx_snapshot_object_list", "pepperx_snapshot_object_read",
            "pepperx_snapshot_delete", "pepperx_snapshot_restore", "pepperx_snapshot_space", "pepperx_snapshot_schedule_list", "pepperx_snapshot_schedule_read",
            "pepperx_clone_create", "pepperx_clone_read", "pepperx_container_lineage",
            "pepperx_memory_stats", "pepperx_memory_top_keys", "pepperx_memory_update", "pepperx_analytics",
            "pepperx_container_set_versioning", "pepperx_container_set_retention", "pepperx_object_versions", "pepperx_object_restore_version",
            "pepperx_cluster", "pepperx_storage_health", "pepperx_storage_policy_list", "pepperx_storage_job_list",
            "pepperx_job_cancel", "pepperx_job_get", "pepperx_job_kinds", "pepperx_job_list", "pepperx_job_retry",
            "pepperx_job_schedule_list", "pepperx_job_schedule_run", "pepperx_job_schedule_update", "pepperx_job_summary", "pepperx_liveness_list",
            "pepperx_file_list", "pepperx_file_stat", "pepperx_file_read", "pepperx_file_write", "pepperx_file_delete", "pepperx_file_delete_read", "pepperx_file_delete_cancel", "pepperx_file_hold_list", "pepperx_file_hold_release", "pepperx_key_renames"
        };

        // Published by Voltaic 1.x on every MCP server; Voltaic 2.x publishes none of them by default.
        private static readonly string[] _VoltaicDemoTools = new[] { "ping", "echo", "getTime", "getSessions", "getClients" };

        private static readonly SemaphoreSlim _McpGate = new SemaphoreSlim(1, 1);
        private static readonly HttpClient?[] _HttpByTarget = new HttpClient?[2];

        private static HttpClient? CachedHttp
        {
            get
            {
                return _HttpByTarget[(int)TestTarget.Current];
            }
            set
            {
                _HttpByTarget[(int)TestTarget.Current] = value;
            }
        }

        private static readonly string?[] _SessionIdByTarget = new string?[2];

        private static string? CachedSessionId
        {
            get
            {
                return _SessionIdByTarget[(int)TestTarget.Current];
            }
            set
            {
                _SessionIdByTarget[(int)TestTarget.Current] = value;
            }
        }

        /// <summary>
        /// Build the MCP protocol suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestSuiteDescriptor("McpProtocol", "MCP protocol", new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("McpProtocol", "Unavailable", "MCP protocol (database unavailable)", _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable")
                });
            }

            return new TestSuiteDescriptor(
                suiteId: "McpProtocol",
                displayName: "MCP protocol",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("McpProtocol", "ToolsList", "tools/list advertises every PepperX tool", async ct =>
                    {
                        string body = await RpcAsync("tools/list", "{}", ct);
                        foreach (string expected in _PepperXTools)
                        {
                            Check.True(body.Contains(expected, StringComparison.Ordinal), "tool advertised: " + expected);
                        }
                    }),

                    new TestCaseDescriptor("McpProtocol", "ToolsListExact", "tools/list carries exactly the PepperX tools and no Voltaic demo tools", async ct =>
                    {
                        // Voltaic 1.x also published ping, echo, getTime, and getSessions/getClients;
                        // getSessions disclosed every client's session id. 2.x publishes only what
                        // the application registers.
                        string handshake = await RpcAsync("tools/list", "{}", ct);
                        HashSet<string> names = ToolNames(handshake);
                        Check.True(names.SetEquals(_PepperXTools), "handshake tools/list is exactly the PepperX set (got " + string.Join(", ", names) + ")");
                        foreach (string demo in _VoltaicDemoTools)
                        {
                            Check.False(names.Contains(demo), "demo tool not advertised: " + demo);
                        }

                        string stateless = await StatelessAsync("tools/list", "{}", null, ct);
                        Check.True(ToolNames(stateless).SetEquals(_PepperXTools), "stateless tools/list is exactly the PepperX set (got " + string.Join(", ", ToolNames(stateless)) + ")");
                    }),

                    new TestCaseDescriptor("McpProtocol", "Ping", "ping is a protocol method returning an empty result", async ct =>
                    {
                        string handshake = await RpcAsync("ping", "{}", ct);
                        Check.True(handshake.Contains("\"result\":{}", StringComparison.Ordinal), "handshake ping returns {} (got " + handshake + ")");
                        Check.False(handshake.Contains("pong", StringComparison.Ordinal), "ping no longer returns the v1 \"pong\"");

                        // 2026-07-28 removed ping; Voltaic 2.1+ answers a stateless ping as an unknown method.
                        string stateless = await StatelessAsync("ping", "{}", null, ct);
                        Check.True(stateless.Contains("-32601", StringComparison.Ordinal), "stateless ping is method-not-found (got " + stateless + ")");
                    }),

                    new TestCaseDescriptor("McpProtocol", "BareToolCallRefused", "Tools are reachable only through tools/call", async ct =>
                    {
                        // Voltaic 1.x also registered each tool as a bare JSON-RPC method, which skipped
                        // tools/call and its schema validation.
                        string bare = await RpcAsync("pepperx_stats", "{}", ct);
                        Check.True(bare.Contains("-32601", StringComparison.Ordinal), "bare tool name is method-not-found");
                        Check.False(bare.Contains("ContainerCount", StringComparison.Ordinal), "bare call did not run the tool");

                        string bareUnvalidated = await RpcAsync("pepperx_object_exists", "{\"color\":\"blue\"}", ct);
                        Check.True(bareUnvalidated.Contains("-32601", StringComparison.Ordinal), "bare call cannot bypass schema validation");

                        string viaToolsCall = await CallToolAsync("pepperx_stats", "{}", ct);
                        Check.True(viaToolsCall.Contains("ContainerCount", StringComparison.Ordinal), "the same tool succeeds through tools/call");
                    }),

                    new TestCaseDescriptor("McpProtocol", "DemoToolsAbsent", "Voltaic demo tools and methods cannot be invoked", async ct =>
                    {
                        foreach (string demo in _VoltaicDemoTools)
                        {
                            string viaToolsCall = await CallToolAsync(demo, "{}", ct);
                            Check.True(viaToolsCall.Contains("\"error\"", StringComparison.Ordinal) || viaToolsCall.Contains("\"isError\":true", StringComparison.Ordinal), "tools/call " + demo + " fails");
                            Check.False(viaToolsCall.Contains(CachedSessionId ?? "\u0000", StringComparison.Ordinal), "tools/call " + demo + " discloses no session id");
                        }

                        string sessions = await RpcAsync("getSessions", "{}", ct);
                        Check.True(sessions.Contains("-32601", StringComparison.Ordinal), "bare getSessions is method-not-found");
                        Check.False(sessions.Contains(CachedSessionId ?? "\u0000", StringComparison.Ordinal), "getSessions discloses no session id");
                    }),

                    new TestCaseDescriptor("McpProtocol", "ToolCallLifecycle", "Create a container and write/read an object via tools", async ct =>
                    {
                        string container = DbTest.NewContainerName();

                        string create = await CallToolAsync("pepperx_container_create", "{\"name\":\"" + container + "\"}", ct);
                        Check.True(create.Contains(container, StringComparison.Ordinal), "container created via MCP");

                        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("mcp-payload"));
                        string write = await CallToolAsync("pepperx_object_write", "{\"container\":\"" + container + "\",\"key\":\"k1\",\"dataBase64\":\"" + payload + "\"}", ct);
                        Check.True(write.Contains("ExtentId", StringComparison.Ordinal), "object written via MCP");

                        string read = await CallToolAsync("pepperx_object_read", "{\"container\":\"" + container + "\",\"key\":\"k1\"}", ct);
                        Check.True(read.Contains(payload, StringComparison.Ordinal), "payload returned via MCP");
                    }),

                    new TestCaseDescriptor("McpProtocol", "ToolCallError", "A missing object returns a tool error", async ct =>
                    {
                        string container = DbTest.NewContainerName();
                        await CallToolAsync("pepperx_container_create", "{\"name\":\"" + container + "\"}", ct);
                        string read = await CallToolAsync("pepperx_object_read", "{\"container\":\"" + container + "\",\"key\":\"missing\"}", ct);
                        Check.True(read.Contains("not found", StringComparison.OrdinalIgnoreCase), "error surfaced for missing object");
                    }),

                    new TestCaseDescriptor("McpProtocol", "ToolSchemas", "Tools publish argument schemas", async ct =>
                    {
                        // A tool whose schema is an open object tells a client nothing about what to
                        // pass. These assertions are what keep the surface usable by an agent that has
                        // only tools/list to go on.
                        string body = await RpcAsync("tools/list", "{}", ct);

                        Check.True(body.Contains("dataBase64", StringComparison.Ordinal), "write payload argument described");
                        Check.True(body.Contains("labelsFilter", StringComparison.Ordinal), "search filter argument described");
                        Check.True(body.Contains("Container name.", StringComparison.Ordinal), "arguments carry descriptions");
                        Check.True(body.Contains("required", StringComparison.Ordinal), "required arguments declared");
                        Check.True(body.Contains("continuationToken", StringComparison.Ordinal), "paging argument described");

                        // Container enumeration filters by name only, so its schema must not offer the
                        // object filters. It once did, and an agent used them and got unfiltered results.
                        string containerEnumerate = ToolEntry(body, "pepperx_container_enumerate");
                        Check.True(containerEnumerate.Contains("prefix", StringComparison.Ordinal), "container enumerate declares prefix");
                        Check.False(containerEnumerate.Contains("labelsFilter", StringComparison.Ordinal), "container enumerate does not offer labelsFilter");
                        Check.False(containerEnumerate.Contains("tagsFilter", StringComparison.Ordinal), "container enumerate does not offer tagsFilter");
                    }),

                    new TestCaseDescriptor("McpProtocol", "ArgumentCasing", "camelCase arguments bind and off-schema names are refused", async ct =>
                    {
                        // MCP clients send the camelCase names the schema declares, while the argument
                        // type is PascalCase like the rest of the codebase. Case-sensitive binding left
                        // every property null, so a call arrived with no container and no key and then
                        // failed deep inside a service -- and this suite missed it entirely because it
                        // spoke the server's internal casing rather than the protocol's.
                        string container = DbTest.NewContainerName();
                        await CallToolAsync("pepperx_container_create", "{\"name\":\"" + container + "\"}", ct);

                        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("casing"));
                        await CallToolAsync("pepperx_object_write", "{\"container\":\"" + container + "\",\"key\":\"camel\",\"dataBase64\":\"" + payload + "\"}", ct);

                        string camel = await CallToolAsync("pepperx_object_read_metadata", "{\"container\":\"" + container + "\",\"key\":\"camel\"}", ct);
                        Check.True(camel.Contains("camel", StringComparison.Ordinal), "camelCase arguments bind");

                        // Names outside the published schema are rejected before reaching the handler.
                        // That is the desired outcome: the client gets a precise error instead of an
                        // obscure failure from inside a service that received nulls.
                        string offSchema = await CallToolAsync("pepperx_object_exists", "{\"Container\":\"" + container + "\",\"Key\":\"camel\"}", ct);
                        Check.True(offSchema.Contains("container", StringComparison.OrdinalIgnoreCase), "off-schema argument names named in the error");
                        Check.True(Refused(offSchema), "off-schema arguments rejected rather than silently ignored (got " + offSchema + ")");
                    }),

                    new TestCaseDescriptor("McpProtocol", "UndeclaredArgument", "Arguments the schema does not declare are refused", async ct =>
                    {
                        // Every schema sets "additionalProperties": false. Voltaic 1.x ignored it, so these
                        // used to be dropped silently and the call succeeded as if they had applied;
                        // Voltaic 2.x refuses them before the handler runs, and 2.1+ reports the refusal as
                        // a tool error (isError) rather than -32602, as the MCP specification asks.
                        string extra = await CallToolAsync("pepperx_object_exists", "{\"container\":\"any\",\"key\":\"k\",\"color\":\"blue\"}", ct);
                        Check.True(Refused(extra), "refused as an input validation error (got " + extra + ")");
                        Check.True(Unexpected(extra, "color"), "error names the undeclared argument");
                        Check.False(extra.Contains("Exists", StringComparison.Ordinal), "the tool did not run");

                        string filter = await CallToolAsync("pepperx_container_enumerate", "{\"labelsFilter\":[\"x\"]}", ct);
                        Check.True(Unexpected(filter, "labelsFilter") && Refused(filter), "unsupported filter refused");

                        string noArgs = await CallToolAsync("pepperx_stats", "{\"verbose\":true}", ct);
                        Check.True(Unexpected(noArgs, "verbose"), "argument-free tool refuses arguments");
                        Check.False(noArgs.Contains("ContainerCount", StringComparison.Ordinal), "argument-free tool did not run");

                        string pascal = await CallToolAsync("pepperx_object_exists", "{\"container\":\"any\",\"key\":\"k\",\"Key\":\"k\"}", ct);
                        Check.True(Unexpected(pascal, "Key"), "off-casing duplicates refused");
                    }),

                    new TestCaseDescriptor("McpProtocol", "TagValueTypes", "Tag maps accept only string values", async ct =>
                    {
                        // Tag maps declare "additionalProperties": { "type": "string" }. Voltaic 2.x
                        // validates each undeclared member against that schema.
                        string container = DbTest.NewContainerName();
                        string bad = await CallToolAsync("pepperx_container_create", "{\"name\":\"" + container + "\",\"tags\":{\"env\":true}}", ct);
                        Check.True(Refused(bad) && bad.Contains("tags.env", StringComparison.Ordinal), "non-string tag value refused and named (got " + bad + ")");

                        string read = await CallToolAsync("pepperx_container_read", "{\"container\":\"" + container + "\"}", ct);
                        Check.True(read.Contains("not found", StringComparison.OrdinalIgnoreCase), "the refused create did not run");

                        string badFilter = await CallToolAsync("pepperx_search", "{\"tagsFilter\":{\"t\":1}}", ct);
                        Check.True(Refused(badFilter) && badFilter.Contains("tagsFilter.t", StringComparison.Ordinal), "non-string tag filter value refused");

                        string good = await CallToolAsync("pepperx_container_create", "{\"name\":\"" + container + "\",\"tags\":{\"env\":\"true\"}}", ct);
                        Check.False(good.Contains("\"error\"", StringComparison.Ordinal), "string tag value accepted");
                        Check.True(good.Contains(container, StringComparison.Ordinal), "container created with string tags");
                    }),

                    new TestCaseDescriptor("McpProtocol", "DeclaredArgumentsAccepted", "Every declared optional argument is accepted", async ct =>
                    {
                        // The positive side of UndeclaredArgument: the check must not refuse anything the
                        // schema publishes, including "object", which is a C# keyword on the schema type.
                        string container = DbTest.NewContainerName();
                        await CallToolAsync("pepperx_container_create", "{\"name\":\"" + container + "\",\"tags\":{\"env\":\"test\"}}", ct);

                        string write = await CallToolAsync(
                            "pepperx_object_write",
                            "{\"container\":\"" + container + "\",\"key\":\"all\",\"dataBase64\":\"\",\"contentType\":\"text/plain\",\"labels\":[\"a\"],\"tags\":{\"t\":\"1\"},\"object\":{\"n\":1},\"noOverwrite\":true}",
                            ct);
                        Check.True(write.Contains("ExtentId", StringComparison.Ordinal), "write with every argument succeeds");

                        string search = await CallToolAsync("pepperx_search", "{\"containers\":[\"" + container + "\"],\"prefix\":\"a\",\"labelsFilter\":[\"a\"],\"tagsFilter\":{\"t\":\"1\"},\"maxResults\":5}", ct);
                        Check.True(search.Contains("\"TotalRecords\":1", StringComparison.Ordinal), "search with every argument matches");

                        string stats = await CallToolAsync("pepperx_stats", "{}", ct);
                        Check.True(stats.Contains("ContainerCount", StringComparison.Ordinal), "argument-free tool accepts an empty object");
                    }),

                    new TestCaseDescriptor("McpProtocol", "Paging", "Enumeration pages through continuation tokens", async ct =>
                    {
                        string container = DbTest.NewContainerName();
                        await CallToolAsync("pepperx_container_create", "{\"name\":\"" + container + "\"}", ct);
                        for (int i = 0; i < 3; i++)
                        {
                            await WriteObjectAsync(container, "page/" + i, "p" + i, ct);
                        }

                        string first = await CallToolAsync("pepperx_object_enumerate", "{\"container\":\"" + container + "\",\"maxResults\":2}", ct);
                        Check.True(first.Contains("\"EndOfResults\":false", StringComparison.Ordinal), "first page is not the end");
                        Check.True(first.Contains("\"RecordsRemaining\":1", StringComparison.Ordinal), "one record remains");
                        string token = JsonStringField(first, "ContinuationToken");
                        Check.True(token.Length > 0, "first page carries a token");

                        string second = await CallToolAsync("pepperx_object_enumerate", "{\"container\":\"" + container + "\",\"maxResults\":2,\"continuationToken\":\"" + token + "\"}", ct);
                        Check.True(second.Contains("page/0", StringComparison.Ordinal), "second page holds the oldest record");
                        Check.False(second.Contains("page/2", StringComparison.Ordinal), "second page does not repeat the first");
                        Check.True(second.Contains("\"EndOfResults\":true", StringComparison.Ordinal), "second page is the end");
                        Check.True(second.Contains("\"RecordsRemaining\":0", StringComparison.Ordinal), "nothing remains");
                    }),

                    new TestCaseDescriptor("McpProtocol", "StatelessDiscover", "server/discover serves the stateless revision", async ct =>
                    {
                        string body = await StatelessAsync("server/discover", "{}", null, ct);
                        Check.True(body.Contains("\"resultType\":\"complete\"", StringComparison.Ordinal), "discover carries resultType");
                        Check.True(body.Contains(StatelessVersion, StringComparison.Ordinal), "stateless revision advertised");
                        Check.True(body.Contains("\"version\":\"" + Constants.ProductVersion + "\"", StringComparison.Ordinal), "server reports the PepperX version");
                        Check.True(body.Contains("\"name\":\"" + Constants.ProductName + "\"", StringComparison.Ordinal), "server reports the PepperX name");
                    }),

                    new TestCaseDescriptor("McpProtocol", "StatelessToolsList", "A stateless client sees every tool without a session", async ct =>
                    {
                        // Claude Code 2.1.x opens with server/discover, picks 2026-07-28, never calls
                        // initialize, and rejects any result lacking resultType. Before Voltaic 1.1 that
                        // left it with zero tools.
                        string body = await StatelessAsync("tools/list", "{}", null, ct);
                        Check.True(body.Contains("\"resultType\":\"complete\"", StringComparison.Ordinal), "tools/list carries resultType");
                        Check.True(body.Contains("\"ttlMs\"", StringComparison.Ordinal) && body.Contains("\"cacheScope\"", StringComparison.Ordinal), "tools/list carries cache hints");
                        foreach (string expected in _PepperXTools)
                        {
                            Check.True(body.Contains(expected, StringComparison.Ordinal), "tool advertised statelessly: " + expected);
                        }
                    }),

                    new TestCaseDescriptor("McpProtocol", "StatelessToolCall", "A stateless client can write and read an object", async ct =>
                    {
                        string container = DbTest.NewContainerName();
                        string create = await StatelessAsync("tools/call", "{\"name\":\"pepperx_container_create\",\"arguments\":{\"name\":\"" + container + "\"}}", "pepperx_container_create", ct);
                        Check.True(create.Contains("\"resultType\":\"complete\"", StringComparison.Ordinal), "tool result carries resultType");

                        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("stateless"));
                        await StatelessAsync("tools/call", "{\"name\":\"pepperx_object_write\",\"arguments\":{\"container\":\"" + container + "\",\"key\":\"s\",\"dataBase64\":\"" + payload + "\"}}", "pepperx_object_write", ct);
                        string read = await StatelessAsync("tools/call", "{\"name\":\"pepperx_object_read\",\"arguments\":{\"container\":\"" + container + "\",\"key\":\"s\"}}", "pepperx_object_read", ct);
                        Check.True(read.Contains(payload, StringComparison.Ordinal), "payload read back statelessly");

                        string missing = await StatelessAsync("tools/call", "{\"name\":\"pepperx_object_read\",\"arguments\":{\"container\":\"" + container + "\",\"key\":\"none\"}}", "pepperx_object_read", ct);
                        Check.True(missing.Contains("\"isError\":true", StringComparison.Ordinal) && missing.Contains("\"resultType\":\"complete\"", StringComparison.Ordinal), "tool errors are complete results");
                    }),

                    new TestCaseDescriptor("McpProtocol", "StatelessRejections", "Malformed stateless requests are refused with protocol errors", async ct =>
                    {
                        using (HttpResponseMessage mismatch = await SendStatelessAsync("tools/list", "{}", "tools/call", null, StatelessVersion, ct))
                        {
                            Check.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode, "Mcp-Method mismatch is a 400");
                            Check.True((await mismatch.Content.ReadAsStringAsync(ct)).Contains("-32020", StringComparison.Ordinal), "header mismatch code");
                        }

                        using (HttpResponseMessage noMethod = await SendStatelessAsync("tools/list", "{}", string.Empty, null, StatelessVersion, ct))
                        {
                            Check.Equal(HttpStatusCode.BadRequest, noMethod.StatusCode, "missing Mcp-Method is a 400");
                        }

                        using (HttpResponseMessage wrongName = await SendStatelessAsync("tools/call", "{\"name\":\"pepperx_nodes\",\"arguments\":{}}", "tools/call", "pepperx_stats", StatelessVersion, ct))
                        {
                            Check.Equal(HttpStatusCode.BadRequest, wrongName.StatusCode, "Mcp-Name mismatch is a 400");
                        }

                        using (HttpResponseMessage unsupported = await SendStatelessAsync("tools/list", "{}", "tools/list", null, "2099-01-01", ct))
                        {
                            string body = await unsupported.Content.ReadAsStringAsync(ct);
                            Check.Equal(HttpStatusCode.BadRequest, unsupported.StatusCode, "unknown revision is a 400");
                            Check.True(body.Contains("-32022", StringComparison.Ordinal) && body.Contains(StatelessVersion, StringComparison.Ordinal), "unsupported-version error lists supported revisions");
                        }

                        string undeclared = await StatelessAsync("tools/call", "{\"name\":\"pepperx_stats\",\"arguments\":{\"x\":1}}", "pepperx_stats", ct);
                        Check.True(Unexpected(undeclared, "x"), "undeclared arguments refused statelessly");
                    }),

                    new TestCaseDescriptor("McpProtocol", "InitializeNegotiation", "initialize never agrees to the stateless revision", async ct =>
                    {
                        // 2026-07-28 defines no initialize and no sessions, so a client asking for it
                        // through initialize must be answered with the newest handshake revision.
                        string init = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + StatelessVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}";
                        HttpClient http = await HttpAsync(ct);
                        using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/mcp"))
                        {
                            request.Content = new StringContent(init, Encoding.UTF8, "application/json");
                            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                            using (HttpResponseMessage response = await http.SendAsync(request, ct))
                            {
                                string body = await response.Content.ReadAsStringAsync(ct);
                                Check.True(body.Contains("\"protocolVersion\":\"" + HandshakeVersion + "\"", StringComparison.Ordinal), "negotiated down to the handshake revision");
                                Check.True(response.Headers.Contains("MCP-Session-Id"), "handshake issues a session");
                            }
                        }
                    }),

                    new TestCaseDescriptor("McpProtocol", "AdvertisedCapabilities", "initialize and server/discover advertise only tools; prompts, resources, completions, and logging methods are not served", async ct =>
                    {
                        string init = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + HandshakeVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}";
                        HttpClient http = await HttpAsync(ct);
                        using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/mcp"))
                        {
                            request.Content = new StringContent(init, Encoding.UTF8, "application/json");
                            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                            using (HttpResponseMessage response = await http.SendAsync(request, ct))
                            {
                                JsonObject capabilities = CapabilitiesOf(await response.Content.ReadAsStringAsync(ct), "result");
                                Check.Equal("tools", String.Join(",", capabilities.Select(p => p.Key)), "HTTP initialize advertises only tools");
                            }
                        }

                        string discover = await StatelessAsync("server/discover", "{}", null, ct);
                        Check.Equal("tools", String.Join(",", CapabilitiesOf(discover, "result").Select(p => p.Key)), "server/discover advertises only tools");

                        foreach (string method in new string[] { "prompts/list", "resources/list", "resources/templates/list", "completion/complete", "logging/setLevel" })
                        {
                            string reply = await RpcAsync(method, "{}", ct);
                            Check.True(reply.Contains("-32601", StringComparison.Ordinal), method + " is method-not-found: " + reply);
                        }

                        RestTestServer server = await SharedServer.GetAsync(ct);
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, server.McpTcpPort, ct);
                            NetworkStream stream = tcp.GetStream();
                            string tcpInit = await TcpRpcAsync(stream, init, ct);
                            Check.Equal("tools", String.Join(",", CapabilitiesOf(tcpInit, "result").Select(p => p.Key)), "TCP initialize advertises only tools");
                            string prompts = await TcpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"prompts/list\",\"params\":{}}", ct);
                            Check.True(prompts.Contains("-32601", StringComparison.Ordinal), "TCP prompts/list is method-not-found");
                        }
                    }),

                    new TestCaseDescriptor("McpProtocol", "TcpTransport", "The TCP transport serves and validates the same tools", async ct =>
                    {
                        RestTestServer server = await SharedServer.GetAsync(ct);
                        using (TcpClient tcp = new TcpClient())
                        {
                            await tcp.ConnectAsync(IPAddress.Loopback, server.McpTcpPort, ct);
                            NetworkStream stream = tcp.GetStream();

                            string init = await TcpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + HandshakeVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}", ct);
                            Check.True(init.Contains("\"version\":\"" + Constants.ProductVersion + "\"", StringComparison.Ordinal), "TCP reports the PepperX version");

                            string list = await TcpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\",\"params\":{}}", ct);
                            foreach (string expected in _PepperXTools)
                            {
                                Check.True(list.Contains(expected, StringComparison.Ordinal), "tool advertised over TCP: " + expected);
                            }

                            string exists = await TcpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"pepperx_object_exists\",\"arguments\":{\"container\":\"any\",\"key\":\"k\"}}}", ct);
                            Check.True(exists.Contains("Exists", StringComparison.Ordinal), "tool call succeeds over TCP");

                            string extra = await TcpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"tools/call\",\"params\":{\"name\":\"pepperx_container_enumerate\",\"arguments\":{\"tagsFilter\":{\"a\":\"b\"}}}}", ct);
                            Check.True(Unexpected(extra, "tagsFilter"), "undeclared arguments refused over TCP");

                            // Voltaic 2.x: ping is a protocol method answering {}, tools/list carries no
                            // demo tools, and a tool is not reachable as a bare JSON-RPC method.
                            string ping = await TcpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"ping\"}", ct);
                            Check.True(ping.Contains("\"result\":{}", StringComparison.Ordinal), "TCP ping returns an empty result");
                            Check.False(ping.Contains("pong", StringComparison.Ordinal), "TCP ping is not the v1 demo tool");

                            Check.True(ToolNames(list).SetEquals(_PepperXTools), "TCP tools/list carries exactly the PepperX tools");

                            string bare = await TcpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"pepperx_stats\",\"params\":{}}", ct);
                            Check.True(bare.Contains("-32601", StringComparison.Ordinal), "bare tool call over TCP is method-not-found");

                            string clients = await TcpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"getClients\",\"params\":{}}", ct);
                            Check.True(clients.Contains("-32601", StringComparison.Ordinal), "getClients is gone over TCP");
                        }
                    }),

                    new TestCaseDescriptor("McpProtocol", "CrossProtocol", "MCP-written object readable via REST", async ct =>
                    {
                        string container = DbTest.NewContainerName();
                        await CallToolAsync("pepperx_container_create", "{\"name\":\"" + container + "\"}", ct);
                        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("mcp-cross"));
                        await CallToolAsync("pepperx_object_write", "{\"container\":\"" + container + "\",\"key\":\"shared\",\"dataBase64\":\"" + payload + "\"}", ct);

                        HttpResponseMessage read = await (await SharedServer.GetAsync(ct)).Client.GetAsync("/v1.0/containers/" + container + "/object?key=shared", ct);
                        Check.Equal("mcp-cross", await read.Content.ReadAsStringAsync(ct), "MCP value read via REST");
                    })
                });
        }

        /// <summary>
        /// Write an object through the MCP tool surface (used by the protocol parity suite).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="payload">Payload text.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The raw tool-call response.</returns>
        public static Task<string> WriteObjectAsync(string container, string key, string payload, CancellationToken ct)
        {
            string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload));
            return CallToolAsync("pepperx_object_write", "{\"container\":\"" + container + "\",\"key\":\"" + key + "\",\"contentType\":\"text/plain\",\"dataBase64\":\"" + base64 + "\"}", ct);
        }

        /// <summary>
        /// Read an object through the MCP tool surface (used by the protocol parity suite).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The raw tool-call response.</returns>
        public static Task<string> ReadObjectAsync(string container, string key, CancellationToken ct)
        {
            return CallToolAsync("pepperx_object_read", "{\"container\":\"" + container + "\",\"key\":\"" + key + "\"}", ct);
        }

        private static async Task<HttpClient> HttpAsync(CancellationToken ct)
        {
            if (CachedHttp != null) return CachedHttp;

            await _McpGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (CachedHttp == null)
                {
                    RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                    HttpClient client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + server.McpHttpPort), Timeout = TimeSpan.FromSeconds(30) };
                    CachedHttp = client;
                    await InitializeAsync(ct).ConfigureAwait(false);
                }
            }
            finally
            {
                _McpGate.Release();
            }

            return CachedHttp;
        }

        private static JsonObject CapabilitiesOf(string body, string member)
        {
            // A Streamable HTTP reply can be an SSE stream; take its data line.
            string json = body.Trim();
            int data = json.IndexOf("data:", StringComparison.Ordinal);
            if (!json.StartsWith("{", StringComparison.Ordinal) && data >= 0)
            {
                json = json.Substring(data + 5);
                int end = json.IndexOf('\n');
                if (end >= 0) json = json.Substring(0, end);
            }

            JsonObject root = JsonNode.Parse(json)!.AsObject();
            return root[member]!["capabilities"]!.AsObject();
        }

        private static async Task InitializeAsync(CancellationToken ct)
        {
            string init = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + HandshakeVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}";
            using (HttpRequestMessage request = NewRequest(init))
            using (HttpResponseMessage response = await CachedHttp!.SendAsync(request, ct).ConfigureAwait(false))
            {
                if (response.Headers.TryGetValues("MCP-Session-Id", out IEnumerable<string>? values)) CachedSessionId = values.FirstOrDefault();
            }

            string initialized = "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}";
            using (HttpRequestMessage request = NewRequest(initialized))
            using (await CachedHttp!.SendAsync(request, ct).ConfigureAwait(false)) { }
        }

        private static async Task<string> RpcAsync(string method, string paramsJson, CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct).ConfigureAwait(false);
            string payload = "{\"jsonrpc\":\"2.0\",\"id\":" + Random.Shared.Next(2, 100000) + ",\"method\":\"" + method + "\",\"params\":" + paramsJson + "}";
            for (int attempt = 0; ; attempt++)
            {
                string text;
                using (HttpRequestMessage request = NewRequest(payload))
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                }
                // The cached session can expire while a long run does other work; start a new one once.
                if (attempt > 0 || !(text.Contains("\"code\":-32001", StringComparison.Ordinal) || text.Contains("Session not found", StringComparison.Ordinal))) return text;
                await _McpGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    // initialize must go without the expired MCP-Session-Id header.
                    CachedSessionId = null;
                    await InitializeAsync(ct).ConfigureAwait(false);
                }
                finally
                {
                    _McpGate.Release();
                }
            }
        }

        /// <summary>
        /// Call a tool over the HTTP transport (session handshake) on the current target.
        /// </summary>
        /// <param name="tool">Tool name.</param>
        /// <param name="argumentsJson">Arguments JSON.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The raw JSON-RPC response.</returns>
        internal static Task<string> CallToolAsync(string tool, string argumentsJson, CancellationToken ct)
        {
            return RpcAsync("tools/call", "{\"name\":\"" + tool + "\",\"arguments\":" + argumentsJson + "}", ct);
        }

        private static async Task<HttpResponseMessage> SendStatelessAsync(string method, string paramsJson, string methodHeader, string? nameHeader, string version, CancellationToken ct)
        {
            HttpClient http = await HttpAsync(ct).ConfigureAwait(false);
            // 2026-07-28 requires every request to carry its revision and the client's capabilities in
            // params._meta, alongside the MCP-Protocol-Version header. Voltaic 2.1+ refuses a stateless
            // request without them (-32602), as Claude Code and other conforming clients always send them.
            JsonObject parameters = JsonNode.Parse(paramsJson)!.AsObject();
            parameters["_meta"] = new JsonObject
            {
                ["io.modelcontextprotocol/protocolVersion"] = version,
                ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
                ["io.modelcontextprotocol/clientInfo"] = new JsonObject { ["name"] = "touchstone", ["version"] = "1" }
            };
            string payload = "{\"jsonrpc\":\"2.0\",\"id\":" + Random.Shared.Next(2, 100000) + ",\"method\":\"" + method + "\",\"params\":" + parameters.ToJsonString() + "}";

            // No session header: a stateless client never has one.
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/mcp"))
            {
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", version);
                if (!string.IsNullOrEmpty(methodHeader)) request.Headers.TryAddWithoutValidation("Mcp-Method", methodHeader);
                if (!string.IsNullOrEmpty(nameHeader)) request.Headers.TryAddWithoutValidation("Mcp-Name", nameHeader);
                return await http.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task<string> StatelessAsync(string method, string paramsJson, string? name, CancellationToken ct)
        {
            using (HttpResponseMessage response = await SendStatelessAsync(method, paramsJson, method, name, StatelessVersion, ct).ConfigureAwait(false))
            {
                return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Call a tool over a fresh TCP transport connection on the current target.
        /// </summary>
        /// <param name="tool">Tool name.</param>
        /// <param name="argumentsJson">Arguments JSON.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The raw JSON-RPC response.</returns>
        internal static async Task<string> CallToolTcpAsync(string tool, string argumentsJson, CancellationToken ct)
        {
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            return await CallToolTcpAsync(server.McpTcpPort, tool, argumentsJson, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Call a tool over a fresh TCP transport connection to a given MCP TCP port (a server of the test's own).
        /// </summary>
        /// <param name="port">MCP TCP port.</param>
        /// <param name="tool">Tool name.</param>
        /// <param name="argumentsJson">Arguments JSON.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The raw JSON-RPC response.</returns>
        internal static async Task<string> CallToolTcpAsync(int port, string tool, string argumentsJson, CancellationToken ct)
        {
            using (TcpClient tcp = new TcpClient())
            {
                await tcp.ConnectAsync(IPAddress.Loopback, port, ct).ConfigureAwait(false);
                NetworkStream stream = tcp.GetStream();
                await TcpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + HandshakeVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}", ct).ConfigureAwait(false);
                return await TcpRpcAsync(stream, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + argumentsJson + "}}", ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The tools/list response over HTTP on the current target.
        /// </summary>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The raw JSON-RPC response.</returns>
        internal static Task<string> ToolsListAsync(CancellationToken ct)
        {
            return RpcAsync("tools/list", "{}", ct);
        }

        private static async Task<string> TcpRpcAsync(NetworkStream stream, string json, CancellationToken ct)
        {
            // The TCP transport frames each message with a Content-Length header, as LSP does.
            byte[] body = Encoding.UTF8.GetBytes(json);
            byte[] header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length + "\r\n\r\n");
            await stream.WriteAsync(header, ct).ConfigureAwait(false);
            await stream.WriteAsync(body, ct).ConfigureAwait(false);

            int length = 0;
            while (true)
            {
                string line = await ReadHeaderLineAsync(stream, ct).ConfigureAwait(false);
                if (line.Length == 0) break;
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line.Substring(15).Trim());
            }

            byte[] response = new byte[length];
            int read = 0;
            while (read < length)
            {
                int n = await stream.ReadAsync(response.AsMemory(read, length - read), ct).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException("MCP TCP connection closed mid-message.");
                read += n;
            }

            return Encoding.UTF8.GetString(response);
        }

        private static async Task<string> ReadHeaderLineAsync(NetworkStream stream, CancellationToken ct)
        {
            StringBuilder line = new StringBuilder();
            byte[] one = new byte[1];
            while (true)
            {
                int n = await stream.ReadAsync(one.AsMemory(0, 1), ct).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException("MCP TCP connection closed mid-header.");
                if (one[0] == (byte)'\n') return line.ToString().TrimEnd('\r');
                line.Append((char)one[0]);
            }
        }

        private static string ToolEntry(string toolsList, string tool)
        {
            int start = toolsList.IndexOf("\"name\":\"" + tool + "\"", StringComparison.Ordinal);
            if (start < 0) return string.Empty;
            int next = toolsList.IndexOf("{\"name\":\"", start + 1, StringComparison.Ordinal);
            return next < 0 ? toolsList.Substring(start) : toolsList.Substring(start, next - start);
        }

        private static bool Refused(string response)
        {
            // Input validation failures are tool execution errors (isError) so the model can correct
            // the call; Voltaic 2.0 answered them with the JSON-RPC -32602 instead.
            return response.Contains("\"isError\":true", StringComparison.Ordinal) || response.Contains("-32602", StringComparison.Ordinal);
        }

        private static bool Unexpected(string response, string property)
        {
            // Voltaic's schema error reads "... has unexpected property '<name>' ...", and
            // System.Text.Json escapes the apostrophes as ' on the wire.
            string escaped = "unexpected property \\u0027" + property + "\\u0027";
            string plain = "unexpected property '" + property + "'";
            return response.Contains(escaped, StringComparison.Ordinal) || response.Contains(plain, StringComparison.Ordinal);
        }

        private static HashSet<string> ToolNames(string toolsList)
        {
            // Read result.tools[].name from the JSON-RPC response (the data line when it arrives as SSE).
            // Scanning the text for {"name":"..." also caught the serverInfo that stateless results
            // carry in _meta since Voltaic 2.1.
            string json = toolsList;
            foreach (string line in toolsList.Split('\n'))
            {
                if (line.StartsWith("data:", StringComparison.Ordinal)) json = line.Substring(5).Trim();
            }

            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            JsonArray? tools = JsonNode.Parse(json)?["result"]?["tools"]?.AsArray();
            if (tools == null) return names;
            foreach (JsonNode? tool in tools)
            {
                string? name = tool?["name"]?.GetValue<string>();
                if (name != null) names.Add(name);
            }

            return names;
        }

        private static string JsonStringField(string json, string field)
        {
            string marker = "\"" + field + "\":\"";
            int start = json.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0) return string.Empty;
            start += marker.Length;
            int end = json.IndexOf('"', start);
            return end < 0 ? string.Empty : json.Substring(start, end - start);
        }

        private static HttpRequestMessage NewRequest(string json)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/mcp");
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            if (!string.IsNullOrEmpty(CachedSessionId))
            {
                request.Headers.TryAddWithoutValidation("MCP-Session-Id", CachedSessionId);
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", HandshakeVersion);
            }
            return request;
        }
    }
}
