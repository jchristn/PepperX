namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Settings;
    using PepperX.Server.Services;
    using Touchstone.Core;

    /// <summary>
    /// Scripts over REST, WebSockets, and MCP (E14): the same reply as over RESP, the two switches, the limits of the interface,
    /// and what request history stores.
    /// </summary>
    public static class ScriptInterfaceSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that Memory mode skips.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-EVALHTTP-08", "Covers both modes by itself" },
            { "T-EVALHTTP-12", "No server" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "ScriptInterface";
        private const string DenialsHeader = "x-pepperx-script-denials";
        private const string Library = "#!lua name=counters\nredis.register_function{function_name='bump', callback=function(k, a) return redis.call('incrby', k[1], a[1]) end, description='Add to a counter'}\nredis.register_function{function_name='peek', callback=function(k) return redis.call('get', k[1]) end, flags={'no-writes'}}";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-01", "T-EVALHTTP-01 One script has one result over RESP, REST, WebSockets, and MCP", SameResultAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-02", "T-EVALHTTP-02 Errors have the same text over RESP, REST, and WebSockets", SameErrorsAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-03", "T-EVALHTTP-03 Both switches are off by default, and each opens only its own protocols at once", SwitchesAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-04", "T-EVALHTTP-04 A script takes no key, and SCRIPT and FUNCTION stay on RESP", RefusedAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-05", "T-EVALHTTP-05 A script reaches only the container of its request", OneContainerAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-06", "T-EVALHTTP-06 EVALSHA and FCALL use what RESP loaded", SharedWithRespAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-07", "T-EVALHTTP-07 Scripts in a transaction", TransactionAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-08", "T-EVALHTTP-08 A limit in a transaction undoes it in Durable mode", TransactionLimitAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-09", "T-EVALHTTP-09 A caller that leaves stops its script", DisconnectAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-10", "T-EVALHTTP-10 The list of function libraries", FunctionListAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-11", "T-EVALHTTP-11 Request history stores the SHA-1 and length, not the script and its arguments", HistoryAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-12", "T-EVALHTTP-12 What the history keeps of each kind of body", RedactAsync),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-13", "T-EVALHTTP-13 The settings API shows and changes the scripting settings", SettingsAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-14", "T-EVALHTTP-14 A node without scripts refuses them everywhere", TurnedOffAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-15", "T-EVALHTTP-15 A script follows the rules that came with it, and the reply lists what they refused", RulesAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-16", "T-EVALHTTP-16 The rules in a transaction", RulesInTransactionAsync, skipReason: skip),
                new TestCaseDescriptor(SuiteId, "T-EVALHTTP-17", "T-EVALHTTP-17 A request with half of the rules, or wrong ones, runs nothing", BrokenRulesAsync, skipReason: skip)
            };
            return new TestSuiteDescriptor(SuiteId, "Scripts over REST, WebSockets, and MCP", cases);
        }

        #endregion

        #region Private-Methods

        private static async Task SameResultAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, true, token).ConfigureAwait(false);
            using RespPushClient resp = await Resp3Async(server, "scripts", token).ConfigureAwait(false);
            using ClientWebSocket ws = await WebsocketAsync(server, token).ConfigureAwait(false);
            await ContainerAsync(server, "scripts", token).ConfigureAwait(false);

            // Script, keys and arguments, RESP3 reply, JSON reply.
            string[][] scripts = new string[][]
            {
                new string[] { "return 1", "[0]", ":1\r\n", "1" },
                new string[] { "return 3.99", "[0]", ":3\r\n", "3" },
                new string[] { "return 'h\u00e9llo'", "[0]", "$6\r\nh\u00c3\u00a9llo\r\n", "\"h\u00e9llo\"" },
                new string[] { "return nil", "[0]", "_\r\n", "null" },
                new string[] { "return true", "[0]", ":1\r\n", "1" },
                new string[] { "redis.setresp(3) return true", "[0]", "#t\r\n", "true" },
                new string[] { "return {KEYS[1], ARGV[1], {1, 'x'}}", "[1,\"k\",7]", "*3\r\n$1\r\nk\r\n$1\r\n7\r\n*2\r\n:1\r\n$1\r\nx\r\n", "[\"k\",\"7\",[1,\"x\"]]" },
                new string[] { "return {double=2.5}", "[0]", ",2.5\r\n", "2.5" },
                new string[] { "return {map={a=1}}", "[0]", "%1\r\n$1\r\na\r\n:1\r\n", "{\"a\":1}" },
                new string[] { "return redis.status_reply('FINE')", "[0]", "+FINE\r\n", "\"FINE\"" },
                new string[] { "redis.call('set', KEYS[1], ARGV[1]) return redis.call('get', KEYS[1])", "[1,\"v\",\"one\"]", "$3\r\none\r\n", "\"one\"" },
                new string[] { "redis.call('del', KEYS[1]) redis.call('hset', KEYS[1], 'f', '1') return redis.call('hgetall', KEYS[1])", "[1,\"h\"]", "*2\r\n$1\r\nf\r\n$1\r\n1\r\n", "[\"f\",\"1\"]" },
                new string[] { "return redis.pcall('nosuch')['err']", "[0]", "$45\r\nERR Unknown Redis command called from script\r\n", "\"ERR Unknown Redis command called from script\"" }
            };
            foreach (string[] one in scripts)
            {
                string arguments = "[" + JsonSerializer.Serialize(one[0]) + "," + one[1].Substring(1);
                List<string> command = new List<string> { "EVAL", one[0] };
                foreach (JsonElement argument in DataTypeApi.Parse(one[1]).EnumerateArray()) command.Add(argument.ValueKind == JsonValueKind.String ? argument.GetString()! : argument.GetRawText());
                string wire = await resp.CommandAsync(command.ToArray()).ConfigureAwait(false);
                if (one[0].Contains("nosuch", StringComparison.Ordinal)) wire = wire.Substring(wire.IndexOf('\n') + 1);
                Check.Equal(one[0].Contains("nosuch", StringComparison.Ordinal) ? one[2].Substring(one[2].IndexOf('\n') + 1) : one[2], wire, "RESP: " + one[0]);

                string body = "{\"Command\":\"EVAL\",\"Arguments\":" + arguments + "}";
                Check.Equal("{\"Reply\":" + one[3] + "}", await PostAsync(server, "scripts/command", body, 200, token).ConfigureAwait(false), "REST: " + one[0]);
                JsonElement framed = await WsAsync(ws, "Command", "scripts", body, token).ConfigureAwait(false);
                Check.Equal(one[3], Normal(framed.GetProperty("Result").GetProperty("Reply")), "WebSocket: " + one[0]);
                string mcp = await McpProtocolSuite.CallToolTcpAsync(server.McpTcpPort, "pepperx_command", "{\"container\":\"scripts\",\"command\":\"EVAL\",\"arguments\":" + arguments + "}", token).ConfigureAwait(false);
                Check.Equal(one[3], Normal(CommandInterfaceSuite.Structured(mcp).GetProperty("Reply")), "MCP: " + one[0]);
            }

            // Bytes that are not text.
            string binary = "{\"Command\":\"EVAL\",\"ArgumentEncoding\":\"Base64\",\"Arguments\":[\"" + Base64("return ARGV[1]") + "\",\"" + Base64("0") + "\",\"/wBB\"]}";
            Check.Equal("{\"Reply\":\"/wBB\",\"ReplyEncoding\":\"Base64\"}", await PostAsync(server, "scripts/command", binary, 200, token).ConfigureAwait(false), "binary argument and reply");
        }

        private static async Task SameErrorsAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, false, token).ConfigureAwait(false);
            using RespPushClient resp = await Resp3Async(server, "errors", token).ConfigureAwait(false);
            using ClientWebSocket ws = await WebsocketAsync(server, token).ConfigureAwait(false);
            await ContainerAsync(server, "errors", token).ConfigureAwait(false);
            await resp.CommandAsync("SET", "s", "v").ConfigureAwait(false);

            string[][] commands = new string[][]
            {
                new string[] { "EVAL", "return 1" },
                new string[] { "EVAL", "return 1", "x" },
                new string[] { "EVAL", "return 1", "2", "a" },
                new string[] { "EVAL", "return 1", "-1" },
                new string[] { "EVAL", "bad syntax here", "0" },
                new string[] { "EVAL", "return redis.error_reply('MYCODE custom')", "0" },
                new string[] { "EVAL", "return redis.call('lpush', KEYS[1], 1)", "1", "s" },
                new string[] { "EVAL", "error('thrown')", "0" },
                new string[] { "EVAL", "return redis.call('subscribe', 'c')", "0" },
                new string[] { "EVAL_RO", "return redis.call('set', KEYS[1], 1)", "1", "s" },
                new string[] { "EVALSHA", "ffffffffffffffffffffffffffffffffffffffff", "0" },
                new string[] { "EVALSHA", "nope", "0" },
                new string[] { "FCALL", "nosuch", "0" },
                new string[] { "FCALL", "nosuch", "x" }
            };
            foreach (string[] command in commands)
            {
                string expected = await resp.CommandAsync(command).ConfigureAwait(false);
                Check.True(expected.StartsWith('-'), "RESP fails: " + expected);
                expected = expected.Substring(1).TrimEnd();
                string body = "{\"Command\":\"" + command[0] + "\",\"Arguments\":" + JsonSerializer.Serialize(command[1..]) + "}";
                JsonElement rest = DataTypeApi.Parse(await PostAsync(server, "errors/command", body, 400, token).ConfigureAwait(false));
                Check.Equal("CommandError", DataTypeApi.ErrorOf(rest), String.Join(' ', command));
                Check.Equal(expected, DataTypeApi.MessageOf(rest), "REST: " + String.Join(' ', command));
                JsonElement frame = await WsAsync(ws, "Command", "errors", body, token).ConfigureAwait(false);
                Check.Equal(400, frame.GetProperty("StatusCode").GetInt32(), "WebSocket status");
                Check.Equal(expected, frame.GetProperty("Error").GetProperty("Message").GetString(), "WebSocket: " + String.Join(' ', command));
            }
        }

        private static async Task SwitchesAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, true, true, null, token).ConfigureAwait(false);
            using ClientWebSocket ws = await WebsocketAsync(server, token).ConfigureAwait(false);
            await ContainerAsync(server, "switch", token).ConfigureAwait(false);
            ScriptingSettings settings = server.Settings!.Resp.Scripting;
            Check.False(settings.AllowOnCommandInterface, "REST and WebSockets are off by default");
            Check.False(settings.AllowOnMcp, "MCP is off by default");

            await ExpectAsync(server, ws, false, false, token).ConfigureAwait(false);
            settings.AllowOnCommandInterface = true;
            await ExpectAsync(server, ws, true, false, token).ConfigureAwait(false);
            settings.AllowOnCommandInterface = false;
            settings.AllowOnMcp = true;
            await ExpectAsync(server, ws, false, true, token).ConfigureAwait(false);
        }

        private static async Task ExpectAsync(RestTestServer server, ClientWebSocket ws, bool http, bool mcp, CancellationToken token)
        {
            string state = " with the interface " + (http ? "on" : "off") + " and MCP " + (mcp ? "on" : "off");
            foreach (string command in new string[] { "EVAL", "EVAL_RO", "EVALSHA", "EVALSHA_RO", "FCALL", "FCALL_RO" })
            {
                bool source = command.StartsWith("EVAL", StringComparison.Ordinal) && !command.StartsWith("EVALSHA", StringComparison.Ordinal);
                string entry = "{\"Command\":\"" + command + "\",\"Arguments\":[\"" + (source ? "return 5" : "x") + "\",0]}";
                int status = http && source ? 200 : 400;
                string rest = await PostAsync(server, "switch/command", entry, status, token).ConfigureAwait(false);
                Check.Equal(!http, rest.Contains("CommandNotAllowed", StringComparison.Ordinal), "REST " + command + state + ": " + rest);
                string transaction = await PostAsync(server, "switch/transaction", "{\"Commands\":[" + entry + "]}", http ? 200 : 400, token).ConfigureAwait(false);
                Check.Equal(!http, transaction.Contains("CommandNotAllowed", StringComparison.Ordinal), "REST transaction " + command + state + ": " + transaction);
                string frame = (await WsAsync(ws, "Command", "switch", entry, token).ConfigureAwait(false)).GetRawText();
                Check.Equal(!http, frame.Contains("CommandNotAllowed", StringComparison.Ordinal), "WebSocket " + command + state + ": " + frame);

                string lower = entry.Replace("Command", "command", StringComparison.Ordinal).Replace("Arguments", "arguments", StringComparison.Ordinal);
                string tool = await McpProtocolSuite.CallToolTcpAsync(server.McpTcpPort, "pepperx_command", lower.Replace("{", "{\"container\":\"switch\",", StringComparison.Ordinal), token).ConfigureAwait(false);
                Check.Equal(!mcp, tool.Contains("is not allowed on the command interface", StringComparison.Ordinal), "MCP " + command + state + ": " + tool);
                if (!mcp) Check.True(tool.Contains("\"isError\":true", StringComparison.Ordinal), "a tool error: " + tool);
                tool = await McpProtocolSuite.CallToolTcpAsync(server.McpTcpPort, "pepperx_transaction", "{\"container\":\"switch\",\"commands\":[" + lower + "]}", token).ConfigureAwait(false);
                Check.Equal(!mcp, tool.Contains("is not allowed on the command interface", StringComparison.Ordinal), "MCP transaction " + command + state + ": " + tool);
            }
        }

        private static async Task RefusedAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, false, token).ConfigureAwait(false);
            await ContainerAsync(server, "refused", token).ConfigureAwait(false);
            foreach (string command in new string[] { "SCRIPT", "FUNCTION" })
            {
                string reply = await PostAsync(server, "refused/command", "{\"Command\":\"" + command + "\",\"Arguments\":[\"FLUSH\"]}", 400, token).ConfigureAwait(false);
                Check.True(reply.Contains("CommandNotAllowed", StringComparison.Ordinal) && reply.Contains("run only over RESP", StringComparison.Ordinal), reply);
            }
            foreach (string key in new string[] { "\"Key\":\"k\",", "\"Key\":\"\",", "\"KeyBase64\":\"/w==\"," })
            {
                string reply = await PostAsync(server, "refused/command", "{" + key + "\"Command\":\"EVAL\",\"Arguments\":[\"return 1\",0]}", 400, token).ConfigureAwait(false);
                Check.True(reply.Contains("BadRequest", StringComparison.Ordinal) && reply.Contains("takes no Key", StringComparison.Ordinal), reply);
            }
            using ClientWebSocket ws = await WebsocketAsync(server, token).ConfigureAwait(false);
            foreach (string twice in new string[] { "{\"Command\":\"DBSIZE\",\"command\":\"EVAL\",\"Arguments\":[\"return 1\",0]}", "{\"Command\":\"DBSIZE\",\"Command\":\"EVAL\",\"Arguments\":[\"return 1\",0]}" })
            {
                string reply = await PostAsync(server, "refused/command", twice, 400, token).ConfigureAwait(false);
                Check.True(reply.Contains("BadRequest", StringComparison.Ordinal), "a name given twice: " + reply);
                await PostAsync(server, "refused/transaction", "{\"Commands\":[" + twice + "]}", 400, token).ConfigureAwait(false);
                await PostAsync(server, "refused/transaction", "{\"commands\":[],\"Commands\":[{\"Command\":\"DBSIZE\"}]}", 400, token).ConfigureAwait(false);
                Check.Equal(400, (await WsAsync(ws, "Command", "refused", twice, token).ConfigureAwait(false)).GetProperty("StatusCode").GetInt32(), "WebSocket");
                Check.Equal(400, (await WsAsync(ws, "Command", "refused\",\"operation\":\"Transaction", "{\"Command\":\"DBSIZE\"}", token).ConfigureAwait(false)).GetProperty("StatusCode").GetInt32(), "WebSocket envelope");
            }
            string twiceMcp = await McpProtocolSuite.CallToolTcpAsync(server.McpTcpPort, "pepperx_command", "{\"container\":\"refused\",\"command\":\"DBSIZE\",\"Command\":\"EVAL\",\"arguments\":[\"return 1\",0]}", token).ConfigureAwait(false);
            Check.False(twiceMcp.Contains("structuredContent", StringComparison.Ordinal) && !twiceMcp.Contains("\"isError\":true", StringComparison.Ordinal), "MCP: " + twiceMcp);
            string tags = await McpProtocolSuite.CallToolTcpAsync(server.McpTcpPort, "pepperx_object_write", "{\"container\":\"refused\",\"key\":\"t\",\"valueType\":\"Hash\",\"value\":{\"f\":\"1\",\"F\":\"2\"},\"tags\":{\"a\":\"1\",\"A\":\"2\"}}", token).ConfigureAwait(false);
            Check.True(tags.Contains("structuredContent", StringComparison.Ordinal) && !tags.Contains("\"isError\":true", StringComparison.Ordinal), "names that differ only in case stay allowed inside values: " + tags);
            string query = await PostAsync(server, "refused/command?key=k", "{\"Command\":\"EVAL\",\"Arguments\":[\"return 1\",0]}", 400, token).ConfigureAwait(false);
            Check.True(query.Contains("takes no Key", StringComparison.Ordinal), query);
        }

        private static async Task OneContainerAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, false, token).ConfigureAwait(false);
            using RespPushClient resp = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await resp.CommandAsync("SET", "victim", "v").ConfigureAwait(false);
            await ContainerAsync(server, "only", token).ConfigureAwait(false);
            await EvalAsync(server, "only", "return redis.call('set', 'a', 1)", 200, token).ConfigureAwait(false);

            foreach (string call in new string[] { "'select', 0", "'flushall'", "'move', 'a', 0", "'copy', 'a', 'b', 'db', 0" })
            {
                string refused = await EvalAsync(server, "only", "return redis.call(" + call + ")", 400, token).ConfigureAwait(false);
                Check.True(refused.Contains("CommandError", StringComparison.Ordinal), call + ": " + refused);
                Check.Equal("{\"Reply\":\"caught\"}", await EvalAsync(server, "only", "local ok = pcall(redis.call, " + call + ") return ok and 'ran' or 'caught'", 200, token).ConfigureAwait(false), "pcall: " + call);
            }
            Check.Equal("{\"Reply\":\"1\"}", await EvalAsync(server, "only", "return redis.call('get', 'a')", 200, token).ConfigureAwait(false), "the key is still there");
            Check.Equal("$1\r\nv\r\n", await resp.CommandAsync("GET", "victim").ConfigureAwait(false), "the other container is untouched");
        }

        private static async Task SharedWithRespAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, false, token).ConfigureAwait(false);
            using RespPushClient resp = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await ContainerAsync(server, "shared", token).ConfigureAwait(false);
            string sha = (await resp.CommandAsync("SCRIPT", "LOAD", "return ARGV[1] .. '!'").ConfigureAwait(false)).Split("\r\n")[1];
            Check.Equal("{\"Reply\":\"hey!\"}", await PostAsync(server, "shared/command", "{\"Command\":\"EVALSHA\",\"Arguments\":[\"" + sha + "\",0,\"hey\"]}", 200, token).ConfigureAwait(false), "EVALSHA");

            await resp.CommandAsync("FUNCTION", "LOAD", "REPLACE", Library).ConfigureAwait(false);
            Check.Equal("{\"Reply\":5}", await PostAsync(server, "shared/command", "{\"Command\":\"FCALL\",\"Arguments\":[\"bump\",1,\"n\",5]}", 200, token).ConfigureAwait(false), "FCALL");
            Check.Equal("{\"Reply\":\"5\"}", await PostAsync(server, "shared/command", "{\"Command\":\"fcall_ro\",\"Arguments\":[\"peek\",1,\"n\"]}", 200, token).ConfigureAwait(false), "FCALL_RO");
            string writes = await PostAsync(server, "shared/command", "{\"Command\":\"FCALL_RO\",\"Arguments\":[\"bump\",1,\"n\",5]}", 400, token).ConfigureAwait(false);
            Check.True(writes.Contains("Can not execute a script with write flag using *_ro command", StringComparison.Ordinal), writes);

            // A script that came over REST is cached for RESP clients too.
            await EvalAsync(server, "shared", "return 'from rest'", 200, token).ConfigureAwait(false);
            string rest = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes("return 'from rest'"))).ToLowerInvariant();
            Check.Equal("$9\r\nfrom rest\r\n", await resp.CommandAsync("EVALSHA", rest, "0").ConfigureAwait(false), "EVALSHA over RESP");
            string stats = await resp.CommandAsync("INFO", "commandstats").ConfigureAwait(false);
            Check.False(stats.Contains("cmdstat_incrby", StringComparison.Ordinal), "commandstats counts RESP only: " + stats);
        }

        private static async Task TransactionAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, false, token).ConfigureAwait(false);
            using ClientWebSocket ws = await WebsocketAsync(server, token).ConfigureAwait(false);
            await ContainerAsync(server, "txs", token).ConfigureAwait(false);
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes("return redis.call('incr', KEYS[1])"))).ToLowerInvariant();
            string body = "{\"Commands\":["
                + "{\"Key\":\"n\",\"Command\":\"SET\",\"Arguments\":[10]},"
                + "{\"Command\":\"EVAL\",\"Arguments\":[\"return redis.call('incr', KEYS[1])\",1,\"n\"]},"
                + "{\"Command\":\"EVALSHA\",\"Arguments\":[\"" + sha + "\",1,\"n\"]},"
                + "{\"Command\":\"EVAL\",\"Arguments\":[\"return redis.call('lpush', KEYS[1], 1)\",1,\"n\"]},"
                + "{\"Command\":\"EVAL\",\"Arguments\":[\"bad syntax here\",0]},"
                + "{\"Command\":\"EVALSHA\",\"Arguments\":[\"ffffffffffffffffffffffffffffffffffffffff\",0]},"
                + "{\"Key\":\"n\",\"Command\":\"GET\"}]}";
            foreach (bool websocket in new bool[] { false, true })
            {
                JsonElement reply = websocket
                    ? (await WsAsync(ws, "Transaction", "txs", body, token).ConfigureAwait(false)).GetProperty("Result")
                    : DataTypeApi.Parse(await PostAsync(server, "txs/transaction", body, 200, token).ConfigureAwait(false));
                JsonElement replies = reply.GetProperty("Replies");
                Check.Equal("OK", replies[0].GetString(), "SET");
                Check.Equal(11, replies[1].GetInt32(), "EVAL sees the SET");
                Check.Equal(12, replies[2].GetInt32(), "EVALSHA of a script in the same transaction");
                Check.True(replies[3].GetProperty("Error").GetString()!.StartsWith("WRONGTYPE", StringComparison.Ordinal), "a failed script: " + replies[3].GetRawText());
                Check.True(replies[4].GetProperty("Error").GetString()!.StartsWith("ERR Error compiling script", StringComparison.Ordinal), "a script that does not compile: " + replies[4].GetRawText());
                Check.True(replies[5].GetProperty("Error").GetString()!.StartsWith("NOSCRIPT", StringComparison.Ordinal), "an unknown script");
                Check.Equal("12", replies[6].GetString(), "the commands after it ran");
            }
            string arity = await PostAsync(server, "txs/transaction", "{\"Commands\":[{\"Command\":\"EVAL\",\"Arguments\":[\"return 1\"]}]}", 400, token).ConfigureAwait(false);
            Check.True(arity.Contains("EXECABORT", StringComparison.Ordinal), arity);
        }

        private static async Task TransactionLimitAsync(CancellationToken token)
        {
            foreach (TestTargetEnum target in new TestTargetEnum[] { TestTargetEnum.Durable, TestTargetEnum.Memory })
            {
                await using RestTestServer server = await RestTestServer.StartAsync(target, false, true, false, false, settings =>
                {
                    settings.Resp.Scripting.AllowOnCommandInterface = true;
                    settings.Resp.Scripting.MaxCommandsPerScript = 10;
                }, token).ConfigureAwait(false);
                await ContainerAsync(server, "txl", token).ConfigureAwait(false);
                string body = "{\"Commands\":[{\"Key\":\"a\",\"Command\":\"SET\",\"Arguments\":[1]},{\"Command\":\"EVAL\",\"Arguments\":[\"while true do redis.call('incr', KEYS[1]) end\",1,\"b\"]},{\"Key\":\"c\",\"Command\":\"SET\",\"Arguments\":[1]}]}";
                bool durable = target == TestTargetEnum.Durable;
                string reply = await PostAsync(server, "txl/transaction", body, durable ? 400 : 200, token).ConfigureAwait(false);
                Check.True(reply.Contains("it called more than 10 commands", StringComparison.Ordinal), reply);
                Check.Equal(durable, reply.Contains("EXECABORT Transaction discarded because of", StringComparison.Ordinal), reply);
                string left = await PostAsync(server, "txl/command", "{\"Command\":\"DBSIZE\"}", 200, token).ConfigureAwait(false);
                Check.Equal(durable ? "{\"Reply\":0}" : "{\"Reply\":3}", left, "keys in " + target + " mode");
            }
        }

        private static async Task DisconnectAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, false, token).ConfigureAwait(false);
            using RespPushClient resp = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await ContainerAsync(server, "gone", token).ConfigureAwait(false);
            using (CancellationTokenSource leave = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                Task<string> running = EvalAsync(server, "gone", "while true do end", 200, leave.Token);
                await Task.Delay(700, token).ConfigureAwait(false);
                Check.False(running.IsCompleted, "the script runs");
                leave.Cancel();
                try
                {
                    await running.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
            // The script holds its container until it ends; the limit that would end it otherwise is 30 seconds.
            Stopwatch watch = Stopwatch.StartNew();
            await PostAsync(server, "gone/command", "{\"Key\":\"k\",\"Command\":\"SET\",\"Arguments\":[1]}", 200, token).ConfigureAwait(false);
            Check.True(watch.ElapsedMilliseconds < 4000, "the container was free after " + watch.ElapsedMilliseconds + " ms");
            string memory = await resp.CommandAsync("INFO", "memory").ConfigureAwait(false);
            while (!memory.Contains("used_memory_vm_total:0", StringComparison.Ordinal) && watch.ElapsedMilliseconds < 8000)
            {
                await Task.Delay(50, token).ConfigureAwait(false);
                memory = await resp.CommandAsync("INFO", "memory").ConfigureAwait(false);
            }
            Check.True(memory.Contains("used_memory_vm_total:0", StringComparison.Ordinal), "script memory is free again: " + memory);
        }

        private static async Task FunctionListAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(false, false, token).ConfigureAwait(false);
            using RespPushClient resp = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await resp.CommandAsync("FUNCTION", "FLUSH").ConfigureAwait(false);
            Check.Equal("{\"Enabled\":true,\"Libraries\":[]}", Compact(await GetAsync(server, "/v1.0/admin/functions", token).ConfigureAwait(false)), "no library");
            await resp.CommandAsync("FUNCTION", "LOAD", Library).ConfigureAwait(false);
            JsonElement library = DataTypeApi.Parse(await GetAsync(server, "/v1.0/admin/functions", token).ConfigureAwait(false)).GetProperty("Libraries")[0];
            Check.Equal("counters", library.GetProperty("Name").GetString(), "name");
            Check.Equal((long)Library.Length, library.GetProperty("SizeBytes").GetInt64(), "size");
            Check.True(!library.TryGetProperty("Code", out JsonElement code) || code.ValueKind == JsonValueKind.Null, "no code unless asked");
            Check.Equal("bump", library.GetProperty("Functions")[0].GetProperty("Name").GetString(), "functions by name");
            Check.Equal("Add to a counter", library.GetProperty("Functions")[0].GetProperty("Description").GetString(), "description");
            Check.Equal("no-writes", library.GetProperty("Functions")[1].GetProperty("Flags")[0].GetString(), "flags");
            library = DataTypeApi.Parse(await GetAsync(server, "/v1.0/admin/functions?withCode=true", token).ConfigureAwait(false)).GetProperty("Libraries")[0];
            Check.Equal(Library, library.GetProperty("Code").GetString(), "code");
            await resp.CommandAsync("FUNCTION", "FLUSH").ConfigureAwait(false);
        }

        private static async Task HistoryAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, false, token).ConfigureAwait(false);
            await ContainerAsync(server, "hist", token).ConfigureAwait(false);
            await PostAsync(server, "hist/command", "{\"Command\":\"EVAL\",\"Arguments\":[\"return 1 -- my-source\",1,\"my-key\",\"my-secret\"]}", 200, token).ConfigureAwait(false);
            await PostAsync(server, "hist/transaction", "{\"Commands\":[{\"Key\":\"kept\",\"Command\":\"INCR\"},{\"Command\":\"eval\",\"Arguments\":[\"return 1 -- my-source\",1,\"my-key\",\"my-secret\"]}]}", 200, token).ConfigureAwait(false);
            string list = String.Empty;
            Stopwatch watch = Stopwatch.StartNew();
            List<string> ids = new List<string>();
            while (ids.Count < 3 && watch.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(200, token).ConfigureAwait(false);
                ids.Clear();
                list = await GetAsync(server, "/v1.0/api/request-history?maxResults=100&pathContains=hist/", token).ConfigureAwait(false);
                foreach (JsonElement entry in DataTypeApi.Parse(list).GetProperty("Entries").EnumerateArray())
                {
                    if (entry.GetProperty("Path").GetString()!.Contains("/hist/", StringComparison.Ordinal)) ids.Add(entry.GetProperty("Id").GetString()!);
                }
            }
            Check.Equal(3, ids.Count, "FLUSHDB and both scripts: " + list);
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes("return 1 -- my-source"))).ToLowerInvariant();
            foreach (string id in ids)
            {
                string body = await GetAsync(server, "/v1.0/api/request-history/" + id, token).ConfigureAwait(false);
                if (body.Contains("FLUSHDB", StringComparison.Ordinal)) continue;
                Check.True(body.Contains(sha, StringComparison.Ordinal), "the SHA-1 is stored: " + body);
                Check.False(body.Contains("my-", StringComparison.Ordinal), "no source, key, or argument: " + body);
                if (body.Contains("/transaction", StringComparison.Ordinal)) Check.True(body.Contains("kept", StringComparison.Ordinal), "other commands are stored: " + body);
            }
        }

        private static Task RedactAsync(CancellationToken token)
        {
            const string path = "/v1.0/containers/c/command";
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes("return 1"))).ToLowerInvariant();
            string eval = "{\"Command\":\"EVAL\",\"ArgumentCount\":3,\"ScriptSha1\":\"" + sha + "\",\"ScriptBytes\":8}";
            Check.Equal(eval, ScriptBodyRedactor.Redact(path, "{\"Command\":\"EVAL\",\"Arguments\":[\"return 1\",0,\"x\"]}"), "EVAL");
            Check.Equal(eval, ScriptBodyRedactor.Redact(path + "/", "{\"Command\":\"\\u0045VAL\",\"Arguments\":[\"return 1\",0,\"x\"]}"), "an escaped name");
            string base64 = ScriptBodyRedactor.Redact(path, "{\"Command\":\" eval \",\"ArgumentEncoding\":\"base64\",\"Arguments\":[\"" + Base64("return 1") + "\",\"MA==\"]}")!;
            Check.True(base64.Contains(sha, StringComparison.Ordinal) && !base64.Contains("MA==", StringComparison.Ordinal), base64);
            string single = ScriptBodyRedactor.Redact(path, "{\"command\":\"eval secret 0\"}")!;
            Check.False(single.Contains("secret", StringComparison.Ordinal), single);
            Check.Equal("{\"Command\":\"FCALL\",\"ArgumentCount\":3,\"Script\":\"bump\"}", ScriptBodyRedactor.Redact(path, "{\"Command\":\"FCALL\",\"Arguments\":[\"bump\",1,\"k\"]}"), "FCALL keeps the function name");
            Check.False(ScriptBodyRedactor.Redact(path, "{\"Command\":\"EVAL\",\"Arguments\":[\"secret\"")!.Contains("secret", StringComparison.Ordinal), "a body that is not JSON");
            Check.False(ScriptBodyRedactor.Redact(path, "{\"Command\":\"GET\",\"command\":\"EVAL\",\"Arguments\":[\"secret\",0]}")!.Contains("secret", StringComparison.Ordinal), "a name given twice");
            string ruled = "{\"Command\":\"PEPPERX.SCRIPTCONTEXT EVAL\",\"ArgumentCount\":3,\"ScriptSha1\":\"" + sha + "\",\"ScriptBytes\":8}";
            Check.Equal(ruled, ScriptBodyRedactor.Redact(path, "{\"Command\":\"pepperx.scriptcontext  eval\",\"Arguments\":[\"return 1\",0,\"x\"],\"scriptContext\":\"rules\"}"), "a script with rules");
            Check.Equal("{\"Commands\":[" + ruled + "]}", ScriptBodyRedactor.Redact("/v1.0/containers/c/transaction", "{\"ScriptContext\":\"rules\",\"Commands\":[{\"Command\":\"PEPPERX.SCRIPTCONTEXT EVAL\",\"Arguments\":[\"return 1\",0,\"x\"]}]}"), "a transaction with rules");
            foreach (string same in new string[] { "{\"Key\":\"eval\",\"Command\":\"GET\"}", "{ \"Command\": \"SET\", \"Key\": \"k\", \"Arguments\": [\"v\"] }", "[\"EVAL\"]", "" })
            {
                Check.Equal(same, ScriptBodyRedactor.Redact(path, same), "unchanged: " + same);
            }
            Check.Equal("{\"Command\":\"EVAL\"}", ScriptBodyRedactor.Redact("/v1.0/containers/c/object", "{\"Command\":\"EVAL\"}"), "another route");
            return Task.CompletedTask;
        }

        private static async Task SettingsAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(false, false, token).ConfigureAwait(false);
            server.Server.SettingsUpdates!.Persist = false;
            await ContainerAsync(server, "set", token).ConfigureAwait(false);
            JsonElement before = DataTypeApi.Parse(await GetAsync(server, "/v1.0/admin/settings", token).ConfigureAwait(false)).GetProperty("Scripting");
            Check.Equal(15, System.Linq.Enumerable.Count(before.EnumerateObject()), "every setting: " + before.GetRawText());
            Check.False(before.GetProperty("AllowOnMcp").GetBoolean(), "MCP is off");
            Check.False(before.GetProperty("SharedPathEnabled").GetBoolean(), "the shared path is off");
            await PutAsync(server, "{\"ScriptingSharedPathEnabled\":true}", 200, token).ConfigureAwait(false);
            JsonElement shared = DataTypeApi.Parse(await GetAsync(server, "/v1.0/admin/settings", token).ConfigureAwait(false)).GetProperty("Scripting");
            Check.True(shared.GetProperty("SharedPathEnabled").GetBoolean() && server.Settings!.Resp.Scripting.SharedPathEnabled, "until it is turned on");

            await EvalAsync(server, "set", "return 1", 400, token).ConfigureAwait(false);
            string changed = await PutAsync(server, "{\"ScriptingAllowOnCommandInterface\":true,\"ScriptingMaxCommandsPerScript\":7,\"ScriptingMaxTotalMemoryBytes\":1073741824,\"ScriptingEnabled\":true}", 200, token).ConfigureAwait(false);
            JsonElement after = DataTypeApi.Parse(changed);
            Check.Equal("Resp.Scripting.MaxCommandsPerScript,Resp.Scripting.AllowOnCommandInterface", String.Join(",", Strings(after.GetProperty("AppliedLive"))), "live");
            Check.Equal("Resp.Scripting.Enabled,Resp.Scripting.MaxTotalMemoryBytes", String.Join(",", Strings(after.GetProperty("RestartRequired"))), "at the next start");
            Check.Equal("{\"Reply\":1}", await EvalAsync(server, "set", "return 1", 200, token).ConfigureAwait(false), "scripts run at once");
            string limited = await EvalAsync(server, "set", "for i = 1, 8 do redis.call('ping') end", 400, token).ConfigureAwait(false);
            Check.True(limited.Contains("more than 7 commands", StringComparison.Ordinal), limited);

            foreach (string invalid in new string[]
            {
                "{\"ScriptingMaxReplyDepth\":0}", "{\"ScriptingMaxConcurrent\":4097}", "{\"ScriptingMaxDurationMs\":-1}", "{\"ScriptingMaxScriptBytes\":100}", "{\"ScriptingMaxCachedScripts\":0}",
                "{\"ScriptingMaxMemoryBytes\":2147483648}", "{\"ScriptingMaxTotalMemoryBytes\":1048576}", "{\"ScriptingMaxCacheBytes\":1048576,\"ScriptingMaxScriptBytes\":2097152}"
            })
            {
                string field = DataTypeApi.Parse(invalid).EnumerateObject().GetEnumerator() is var e && e.MoveNext() ? e.Current.Name : String.Empty;
                string refused = await PutAsync(server, invalid, 400, token).ConfigureAwait(false);
                Check.True(refused.Contains(field, StringComparison.Ordinal), "names " + field + ": " + refused);
            }
        }

        private static async Task TurnedOffAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, settings =>
            {
                settings.Resp.Scripting.Enabled = false;
                settings.Resp.Scripting.AllowOnCommandInterface = true;
            }, token).ConfigureAwait(false);
            await ContainerAsync(server, "off", token).ConfigureAwait(false);
            string reply = await EvalAsync(server, "off", "return 1", 400, token).ConfigureAwait(false);
            Check.True(reply.Contains("CommandNotAllowed", StringComparison.Ordinal) && reply.Contains("runs no scripts", StringComparison.Ordinal), reply);
            Check.Equal("{\"Enabled\":false,\"Libraries\":[]}", Compact(await GetAsync(server, "/v1.0/admin/functions", token).ConfigureAwait(false)), "function list");
        }

        private static async Task RulesAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, false, token).ConfigureAwait(false);
            using ClientWebSocket ws = await WebsocketAsync(server, token).ConfigureAwait(false);
            using RespPushClient resp = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await ContainerAsync(server, "ruled", token).ConfigureAwait(false);
            string rules = Rules("ruled", "\"get\",\"set\",\"select\",\"flushall\",\"move\"");
            foreach (bool websocket in new bool[] { false, true })
            {
                string on = websocket ? "WebSocket: " : "REST: ";
                Check.Equal("200 \"1\" []", await RuledAsync(server, ws, websocket, "redis.call('set', 'a', 1) return redis.call('get', 'a')", rules, token).ConfigureAwait(false), on + "allowed commands");
                string refused = await RuledAsync(server, ws, websocket, "return redis.call('del', 'a')", rules, token).ConfigureAwait(false);
                Check.True(refused.StartsWith("400 ", StringComparison.Ordinal) && refused.Contains("ACL failure in script", StringComparison.Ordinal), on + refused);
                Check.True(refused.EndsWith(" [{\"Command\":\"del\",\"Script\":\"" + Sha("return redis.call('del', 'a')") + "\",\"Count\":1}]", StringComparison.Ordinal), on + "an error lists the refusal: " + refused);

                const string hiding = "for i = 1, 3 do redis.pcall('del', 'a') end return 'fine'";
                Check.Equal("200 \"fine\" [{\"Command\":\"del\",\"Script\":\"" + Sha(hiding) + "\",\"Count\":3}]", await RuledAsync(server, ws, websocket, hiding, rules, token).ConfigureAwait(false), on + "a script cannot hide a refusal");

                // The rules do not widen what the interface allows.
                foreach (string call in new string[] { "'select', 0", "'flushall'", "'move', 'a', 0" })
                {
                    string left = await RuledAsync(server, ws, websocket, "return redis.call(" + call + ")", rules, token).ConfigureAwait(false);
                    Check.True(left.StartsWith("400 ", StringComparison.Ordinal), on + call + " left the container: " + left);
                }
                string missing = await RuledAsync(server, ws, websocket, "return redis.call('get', 'a')", Rules("another", "\"get\""), token).ConfigureAwait(false);
                Check.True(missing.StartsWith("400 ", StringComparison.Ordinal), on + "rules that do not name the container: " + missing);
            }

            // A scope has its own scripts.
            string sha = (await resp.CommandAsync("SCRIPT", "LOAD", "return 'of the server'").ConfigureAwait(false)).Split("\r\n")[1];
            string other = await PostAsync(server, "ruled/command", "{\"Command\":\"PEPPERX.SCRIPTCONTEXT EVALSHA\",\"Arguments\":[\"" + sha + "\",0],\"ScriptContext\":" + JsonSerializer.Serialize(rules) + "}", 400, token).ConfigureAwait(false);
            Check.True(other.Contains("NOSCRIPT", StringComparison.Ordinal), other);

            // Without rules there is no list.
            using (StringContent content = new StringContent("{\"Command\":\"EVAL\",\"Arguments\":[\"return 1\",0]}", Encoding.UTF8, "application/json"))
            using (HttpResponseMessage plain = await server.Client.PostAsync("/v1.0/containers/ruled/command", content, token).ConfigureAwait(false))
            {
                Check.False(plain.Headers.Contains(DenialsHeader), "a plain script has no list");
            }
        }

        private static async Task RulesInTransactionAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, false, token).ConfigureAwait(false);
            using ClientWebSocket ws = await WebsocketAsync(server, token).ConfigureAwait(false);
            await ContainerAsync(server, "rtx", token).ConfigureAwait(false);
            string rules = JsonSerializer.Serialize(Rules("rtx", "\"incr\""));
            string body = "{\"ScriptContext\":" + rules + ",\"Commands\":["
                + "{\"Key\":\"n\",\"Command\":\"SET\",\"Arguments\":[10]},"
                + "{\"Command\":\"PEPPERX.SCRIPTCONTEXT EVAL\",\"Arguments\":[\"return redis.call('incr', KEYS[1])\",1,\"n\"]},"
                + "{\"Command\":\"PEPPERX.SCRIPTCONTEXT EVAL\",\"Arguments\":[\"redis.pcall('del', KEYS[1]) return 1\",1,\"n\"]},"
                + "{\"Key\":\"n\",\"Command\":\"GET\"}]}";
            string denied = "[{\"Command\":\"del\",\"Script\":\"" + Sha("redis.pcall('del', KEYS[1]) return 1") + "\",\"Count\":1}]";
            foreach (bool websocket in new bool[] { false, true })
            {
                Check.Equal("200 {\"Executed\":true,\"Replies\":[\"OK\",11,1,\"11\"]} " + denied, await SendAsync(server, ws, websocket, "Transaction", "rtx", body, token).ConfigureAwait(false), "websocket " + websocket);
            }
        }

        private static async Task BrokenRulesAsync(CancellationToken token)
        {
            await using RestTestServer server = await StartAsync(true, true, token).ConfigureAwait(false);
            await ContainerAsync(server, "broken", token).ConfigureAwait(false);
            string rules = JsonSerializer.Serialize(Rules("broken", "\"set\""));
            const string call = "\"Arguments\":[\"return redis.call('set', 'ran', 1)\",0]";
            string marked = "\"Command\":\"PEPPERX.SCRIPTCONTEXT EVAL\"," + call;
            foreach (string body in new string[]
            {
                "{" + marked + "}",
                "{" + marked + ",\"ScriptContext\":null}",
                "{" + marked + ",\"ScriptContext\":\"\"}",
                "{" + marked + ",\"ScriptContext\":\"{}\"}",
                "{" + marked + ",\"ScriptContext\":" + JsonSerializer.Serialize("{\"Scope\":\"a\",\"CommandSets\":[[\"set\"]],\"AnyDatabase\":0,\"ReadOnly\":true}") + "}",
                "{\"Command\":\"EVAL\"," + call + ",\"ScriptContext\":" + rules + "}",
                "{\"Command\":\"SET\",\"Key\":\"ran\",\"Arguments\":[1],\"ScriptContext\":" + rules + "}",
                "{\"Command\":\"PEPPERX.SCRIPTCONTEXT\"," + call + ",\"ScriptContext\":" + rules + "}",
                "{\"Command\":\"PEPPERX.SCRIPTCONTEXT SET\",\"Key\":\"ran\",\"Arguments\":[1],\"ScriptContext\":" + rules + "}",
                "{\"Command\":\"PEPPERX.SCRIPTCONTEXT PEPPERX.SCRIPTCONTEXT EVAL\"," + call + ",\"ScriptContext\":" + rules + "}"
            })
            {
                await PostAsync(server, "broken/command", body, 400, token).ConfigureAwait(false);
            }
            foreach (string body in new string[]
            {
                "{\"Commands\":[{" + marked + "}]}",
                "{\"Commands\":[{" + marked + ",\"ScriptContext\":" + rules + "}]}",
                "{\"ScriptContext\":" + rules + ",\"Commands\":[{" + marked + ",\"ScriptContext\":" + rules + "}]}",
                "{\"ScriptContext\":" + rules + ",\"Commands\":[{\"Command\":\"EVAL\"," + call + "}]}",
                "{\"ScriptContext\":" + rules + ",\"Commands\":[{\"Command\":\"SET\",\"Key\":\"ran\",\"Arguments\":[1]}]}",
                "{\"ScriptContext\":\"{}\",\"Commands\":[{" + marked + "}]}"
            })
            {
                await PostAsync(server, "broken/transaction", body, 400, token).ConfigureAwait(false);
            }

            // MCP replies have no place for the list of refusals.
            await McpProtocolSuite.CallToolTcpAsync(server.McpTcpPort, "pepperx_command", "{\"container\":\"broken\",\"command\":\"PEPPERX.SCRIPTCONTEXT EVAL\",\"arguments\":[\"return redis.call('set', 'ran', 1)\",0]}", token).ConfigureAwait(false);
            await McpProtocolSuite.CallToolTcpAsync(server.McpTcpPort, "pepperx_transaction", "{\"container\":\"broken\",\"commands\":[{" + marked + ",\"ScriptContext\":" + rules + "}]}", token).ConfigureAwait(false);
            Check.Equal("{\"Reply\":0}", await PostAsync(server, "broken/command", "{\"Command\":\"DBSIZE\"}", 200, token).ConfigureAwait(false), "nothing ran");
        }

        private static string Rules(string container, string commands)
        {
            return "{\"Scope\":\"t:" + container + "\",\"CommandSets\":[[" + commands + "]],\"Containers\":[{\"Name\":\"" + container + "\",\"Commands\":0}]}";
        }

        private static string Sha(string script)
        {
            return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(script))).ToLowerInvariant();
        }

        private static Task<string> RuledAsync(RestTestServer server, ClientWebSocket ws, bool websocket, string script, string rules, CancellationToken token)
        {
            string body = "{\"Command\":\"PEPPERX.SCRIPTCONTEXT EVAL\",\"Arguments\":[" + JsonSerializer.Serialize(script) + ",0],\"ScriptContext\":" + JsonSerializer.Serialize(rules) + "}";
            return SendAsync(server, ws, websocket, "Command", "ruled", body, token);
        }

        // "status reply refusals"; the reply is the error message when there is none.
        private static async Task<string> SendAsync(RestTestServer server, ClientWebSocket ws, bool websocket, string operation, string container, string body, CancellationToken token)
        {
            if (websocket)
            {
                JsonElement answer = await WsAsync(ws, operation, container, body, token).ConfigureAwait(false);
                string list = answer.TryGetProperty("ScriptDenials", out JsonElement denials) ? denials.GetRawText() : "(none)";
                return answer.GetProperty("StatusCode").GetInt32() + " " + Reply(answer.GetProperty("Success").GetBoolean() ? answer.GetProperty("Result") : answer.GetProperty("Error")) + " " + list;
            }

            using (StringContent content = new StringContent(body, Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await server.Client.PostAsync("/v1.0/containers/" + container + "/" + operation.ToLowerInvariant(), content, token).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                string list = response.Headers.TryGetValues(DenialsHeader, out IEnumerable<string>? values) ? String.Concat(values) : "(none)";
                return (int)response.StatusCode + " " + Reply(DataTypeApi.Parse(text)) + " " + list;
            }
        }

        private static string Reply(JsonElement body)
        {
            if (body.TryGetProperty("Reply", out JsonElement reply)) return Normal(reply);
            return body.TryGetProperty("Message", out JsonElement message) ? Normal(message) : Normal(body);
        }

        private static async Task<RestTestServer> StartAsync(bool http, bool mcp, CancellationToken token)
        {
            return await RestTestServer.StartAsync(TestTarget.Current, false, true, true, true, settings =>
            {
                settings.Resp.Scripting.AllowOnCommandInterface = http;
                settings.Resp.Scripting.AllowOnMcp = mcp;
            }, token).ConfigureAwait(false);
        }

        private static async Task<RespPushClient> Resp3Async(RestTestServer server, string container, CancellationToken token)
        {
            RespPushClient client = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("HELLO", "3").ConfigureAwait(false);
            await client.CommandAsync("PEPPERX.SELECT", container).ConfigureAwait(false);
            return client;
        }

        private static async Task<ClientWebSocket> WebsocketAsync(RestTestServer server, CancellationToken token)
        {
            ClientWebSocket ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), token).ConfigureAwait(false);
            return ws;
        }

        private static async Task<JsonElement> WsAsync(ClientWebSocket ws, string operation, string container, string body, CancellationToken token)
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes("{\"RequestId\":\"r\",\"Operation\":\"" + operation + "\",\"Container\":\"" + container + "\",\"Body\":" + body + "}"), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
            StringBuilder text = new StringBuilder();
            byte[] buffer = new byte[65536];
            while (true)
            {
                WebSocketReceiveResult part = await ws.ReceiveAsync(buffer, token).ConfigureAwait(false);
                text.Append(Encoding.UTF8.GetString(buffer, 0, part.Count));
                if (part.EndOfMessage) return DataTypeApi.Parse(text.ToString());
            }
        }

        private static Task<string> EvalAsync(RestTestServer server, string container, string script, int status, CancellationToken token)
        {
            return PostAsync(server, container + "/command", "{\"Command\":\"EVAL\",\"Arguments\":[" + JsonSerializer.Serialize(script) + ",0]}", status, token);
        }

        private static async Task<string> PostAsync(RestTestServer server, string path, string body, int status, CancellationToken token)
        {
            using (StringContent content = new StringContent(body, Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await server.Client.PostAsync("/v1.0/containers/" + path, content, token).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, body + " answers " + text);
                return text;
            }
        }

        private static async Task<string> PutAsync(RestTestServer server, string body, int status, CancellationToken token)
        {
            using (StringContent content = new StringContent(body, Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await server.Client.PutAsync("/v1.0/admin/settings", content, token).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, body + " answers " + text);
                return text;
            }
        }

        private static async Task<string> GetAsync(RestTestServer server, string path, CancellationToken token)
        {
            using (HttpResponseMessage response = await server.Client.GetAsync(path, token).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                Check.Equal(200, (int)response.StatusCode, path + " answers " + text);
                return text;
            }
        }

        private static async Task ContainerAsync(RestTestServer server, string name, CancellationToken token)
        {
            await PostAsync(server, name + "/command", "{\"Command\":\"FLUSHDB\"}", 200, token).ConfigureAwait(false);
        }

        private static List<string> Strings(JsonElement array)
        {
            List<string> items = new List<string>();
            foreach (JsonElement item in array.EnumerateArray()) items.Add(item.GetString()!);
            return items;
        }

        private static string Compact(string json)
        {
            return JsonSerializer.Serialize(DataTypeApi.Parse(json));
        }

        private static string Normal(JsonElement element)
        {
            return JsonSerializer.Serialize(element, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }

        private static string Base64(string text)
        {
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
        }

        #endregion
    }
}
