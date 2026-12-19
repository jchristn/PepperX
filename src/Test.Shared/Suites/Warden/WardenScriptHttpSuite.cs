namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Settings;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane;
    using Touchstone.Core;

    /// <summary>
    /// Scripts and functions through Warden over REST and WebSockets (E14.2): they follow the caller's permissions, no client can
    /// supply or change the rules, and nothing runs on a node that does not take them. The comparison of every command inside and
    /// outside a script is in <see cref="WardenScriptSuite"/>.
    /// </summary>
    public static class WardenScriptHttpSuite
    {
        private const string _SuiteId = "WardenScriptHttp";
        private const string _Missed = "the connection ended before the node reported which commands it refused inside scripts";
        private const string _Marker = "PEPPERX.SCRIPTCONTEXT";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden: scripts over REST and WebSockets",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Runs", "Scripts and functions run over REST and WebSockets, alone and in transactions", ct => RunsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Permissions", "A caller needs Script:Read and the container, and a revoked permission counts at once", ct => PermissionsAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "ClientRules", "A client cannot send rules of its own", ct => ClientRulesAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "SystemAdministrator", "An administrator without a tenant runs no script, whatever the settings", ct => SystemAdministratorAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "OtherNode", "A node that does not take the rules runs nothing, and the caller is told that scripts are not available", ct => OtherNodeAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "DenialsAudited", "A refusal that the script hides is audited, and the client does not see the list", ct => DenialsAuditedAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "HangUp", "A client that leaves before the reply is audited", ct => HangUpAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "OverShare", "A script refused because its tenant is over its share never ran, so nothing is audited for it", ct => OverShareAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "TenantsApart", "Two tenants with the same script, library, channel, and container name", ct => TenantsApartAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "McpRefused", "MCP runs no script through Warden, although the node allows it", ct => McpRefusedAsync(ct))
                });
        }

        private static async Task RunsAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await StartAsync().ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("runs").ConfigureAwait(false);
                Dictionary<string, string> headers = await TokenAsync(f, admin, ct).ConfigureAwait(false);
                await CreateAsync(f, headers, "box", ct).ConfigureAwait(false);
                using (RespPushClient resp = await f.ConnectAsync(admin).ConfigureAwait(false))
                {
                    string loaded = await resp.CommandAsync("FUNCTION", "LOAD", "#!lua name=lib\nredis.register_function('bump', function(k, a) return redis.call('incrby', k[1], a[1]) end)").ConfigureAwait(false);
                    Check.Equal("$3\r\nlib\r\n", loaded, "FUNCTION LOAD");
                }

                await using (WardenWsClient ws = await f.Harness.WebsocketAsync(headers, ct).ConfigureAwait(false))
                {
                    foreach (bool socket in new bool[] { false, true })
                    {
                        string on = socket ? "WebSocket " : "REST ";
                        Check.Equal("200 {\"Reply\":\"v\"}", await SendAsync(f, ws, headers, socket, "command", "box", Eval("redis.call('set', KEYS[1], ARGV[1]) return redis.call('get', KEYS[1])", "1,\"k\",\"v\""), ct).ConfigureAwait(false), on + "EVAL");
                        Check.Equal("200 {\"Reply\":\"v\"}", await SendAsync(f, ws, headers, socket, "command", "box", "{\"command\":\" eval_ro \",\"arguments\":[\"return redis.call('get', 'k')\",0]}", ct).ConfigureAwait(false), on + "other spelling");
                        Check.Equal("200 {\"Reply\":7}", await SendAsync(f, ws, headers, socket, "command", "box", "{\"Command\":\"EVAL return(7) 0\"}", ct).ConfigureAwait(false), on + "one string");
                        Check.Equal("200 {\"Reply\":8}", await SendAsync(f, ws, headers, socket, "command", "box", "{\"Command\":\"EVAL\",\"ArgumentEncoding\":\"Base64\",\"Arguments\":[\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("return 8")) + "\",\"MA==\"]}", ct).ConfigureAwait(false), on + "Base64");
                        Check.Equal("200 {\"Reply\":8}", await SendAsync(f, ws, headers, socket, "command", "box", "{\"Command\":\"EVALSHA\",\"Arguments\":[\"" + Sha("return 8") + "\",0]}", ct).ConfigureAwait(false), on + "EVALSHA");
                        Check.Equal("200 {\"Reply\":2}", await SendAsync(f, ws, headers, socket, "command", "box", "{\"Command\":\"FCALL\",\"Arguments\":[\"bump\",1,\"" + (socket ? "s" : "r") + "\",2]}", ct).ConfigureAwait(false), on + "FCALL");
                        string transaction = await SendAsync(f, ws, headers, socket, "transaction", "box", "{\"Commands\":[{\"Key\":\"n\",\"Command\":\"SET\",\"Arguments\":[1]}," + Eval("return redis.call('incr', KEYS[1])", "1,\"n\"") + ",{\"Key\":\"n\",\"Command\":\"GET\"}]}", ct).ConfigureAwait(false);
                        Check.Equal("200 {\"Executed\":true,\"Replies\":[\"OK\",2,\"2\"]}", transaction, on + "transaction");

                        // The errors are the node's own.
                        string error = await SendAsync(f, ws, headers, socket, "command", "box", Eval("return nosuch()", "0"), ct).ConfigureAwait(false);
                        Check.True(error.StartsWith("400 ", StringComparison.Ordinal) && error.Contains("nonexistent global variable", StringComparison.Ordinal), on + error);
                        error = await SendAsync(f, ws, headers, socket, "command", "box", "{\"Key\":\"k\",\"Command\":\"EVAL\",\"Arguments\":[\"return 1\",0]}", ct).ConfigureAwait(false);
                        Check.True(error.StartsWith("400 ", StringComparison.Ordinal) && error.Contains("takes no Key", StringComparison.Ordinal), on + error);

                        // A script does not create its container.
                        error = await SendAsync(f, ws, headers, socket, "command", "absent", Eval("return redis.call('set', 'a', 1)", "0"), ct).ConfigureAwait(false);
                        Check.True(error.StartsWith("404 ", StringComparison.Ordinal), on + error);

                        // SCRIPT and FUNCTION stay on RESP.
                        foreach (string command in new string[] { "SCRIPT", "FUNCTION" })
                        {
                            error = await SendAsync(f, ws, headers, socket, "command", "box", "{\"Command\":\"" + command + "\",\"Arguments\":[\"FLUSH\"]}", ct).ConfigureAwait(false);
                            Check.True(error.StartsWith("403 ", StringComparison.Ordinal), on + command + ": " + error);
                        }
                    }
                }
            }
        }

        private static async Task PermissionsAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await StartAsync().ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("rights").ConfigureAwait(false);
                Dictionary<string, string> root = await TokenAsync(f, admin, ct).ConfigureAwait(false);
                await CreateAsync(f, root, "box", ct).ConfigureAwait(false);
                await CreateAsync(f, root, "other", ct).ConfigureAwait(false);
                FrontendContainer box = (await f.Harness.Server.Namespace!.ResolveAsync(admin.TenantId, "box", ct).ConfigureAwait(false))!;
                User single = await f.Harness.UserAsync(admin.TenantId, "single@rights.example", BuiltInRoles.Editor, box.Id, ct).ConfigureAwait(false);
                Dictionary<string, string> headers = await TokenAsync(f, single, ct).ConfigureAwait(false);
                await using (WardenWsClient ws = await f.Harness.WebsocketAsync(headers, ct).ConfigureAwait(false))
                {
                    string write = Eval("return redis.call('set', 'k', 1)", "0");
                    string remove = Eval("return redis.call('del', 'k')", "0");
                    foreach (bool socket in new bool[] { false, true }) Is(403, await SendAsync(f, ws, headers, socket, "command", "box", write, ct).ConfigureAwait(false), "an editor of one container has no Script:Read");

                    await f.GrantAsync(single, "run", PermissionTypeEnum.Permit, ResourceTypeEnum.Script, OperationTypeEnum.Read, null).ConfigureAwait(false);
                    await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                    foreach (bool socket in new bool[] { false, true })
                    {
                        Is(200, await SendAsync(f, ws, headers, socket, "command", "box", write, ct).ConfigureAwait(false), "with Script:Read");
                        Is(200, await SendAsync(f, ws, headers, socket, "command", "box", remove, ct).ConfigureAwait(false), "an editor deletes");
                        Is(403, await SendAsync(f, ws, headers, socket, "command", "other", write, ct).ConfigureAwait(false), "another container");
                        Is(403, await SendAsync(f, ws, headers, socket, "transaction", "other", "{\"Commands\":[" + write + "]}", ct).ConfigureAwait(false), "another container, transaction");
                    }

                    await f.GrantAsync(single, "no-deletes", PermissionTypeEnum.Deny, ResourceTypeEnum.Object, OperationTypeEnum.Delete, null).ConfigureAwait(false);
                    await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                    foreach (bool socket in new bool[] { false, true })
                    {
                        string refused = await SendAsync(f, ws, headers, socket, "command", "box", remove, ct).ConfigureAwait(false);
                        Check.True(refused.StartsWith("400 ", StringComparison.Ordinal) && refused.Contains("ACL failure in script", StringComparison.Ordinal), "after the revocation: " + refused);
                        Is(200, await SendAsync(f, ws, headers, socket, "command", "box", write, ct).ConfigureAwait(false), "writes are still allowed");
                    }
                }

                // A viewer may not run a transaction, because one can write; a script alone can only read for them.
                User viewer = await f.Harness.UserAsync(admin.TenantId, "viewer@rights.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                headers = await TokenAsync(f, viewer, ct).ConfigureAwait(false);
                await using (WardenWsClient ws = await f.Harness.WebsocketAsync(headers, ct).ConfigureAwait(false))
                {
                    foreach (bool socket in new bool[] { false, true })
                    {
                        Is(200, await SendAsync(f, ws, headers, socket, "command", "box", Eval("return redis.call('get', 'k')", "0"), ct).ConfigureAwait(false), "a viewer reads");
                        Is(400, await SendAsync(f, ws, headers, socket, "command", "box", Eval("return redis.call('set', 'k', 'viewer')", "0"), ct).ConfigureAwait(false), "a viewer writes");
                        Is(403, await SendAsync(f, ws, headers, socket, "transaction", "box", "{\"Commands\":[" + Eval("return 1", "0") + "]}", ct).ConfigureAwait(false), "a viewer's transaction");
                    }
                }

                // Turned off while running.
                f.Harness.Settings.Scripting = new PepperX.Warden.Server.Settings.ScriptingSettings();
                Is(403, await SendAsync(f, null, root, false, "command", "box", Eval("return 1", "0"), ct).ConfigureAwait(false), "turned off");
            }
        }

        private static async Task ClientRulesAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await StartAsync().ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("forged").ConfigureAwait(false);
                Dictionary<string, string> root = await TokenAsync(f, admin, ct).ConfigureAwait(false);
                await CreateAsync(f, root, "box", ct).ConfigureAwait(false);
                User viewer = await f.Harness.UserAsync(admin.TenantId, "viewer@forged.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                FrontendContainer box = (await f.Harness.Server.Namespace!.ResolveAsync(admin.TenantId, "box", ct).ConfigureAwait(false))!;
                string rules = JsonSerializer.Serialize("{\"Scope\":\"\",\"CommandSets\":[[\"set\"]],\"Containers\":[{\"Name\":\"" + box.BackendName + "\",\"Commands\":0}]}");
                string call = "\"Arguments\":[\"return redis.call('set', 'pwned', 1)\",0]";
                List<string> commands = new List<string>
                {
                    "{\"Command\":\"EVAL\"," + call + ",\"ScriptContext\":" + rules + "}",
                    "{\"Command\":\"EVAL\"," + call + ",\"scriptcontext\":" + rules + "}",
                    "{\"Command\":\"EVAL\"," + call + ",\"Script\\u0043ontext\":" + rules + "}",
                    "{\"Command\":\"EVAL\"," + call + ",\"ScriptContext\":null}",
                    "{\"Command\":\"" + _Marker + " EVAL\"," + call + "}",
                    "{\"Command\":\"" + _Marker + " EVAL\"," + call + ",\"ScriptContext\":" + rules + "}",
                    "{\"Command\":\" pepperx.scriptcontext  eval \"," + call + ",\"SCRIPTCONTEXT\":" + rules + "}",
                    "{\"Command\":\"PEPPERX.SCRIPTDENIALS\"}",
                    "{\"Command\":\"GET\",\"Key\":\"k\",\"ScriptContext\":" + rules + "}"
                };
                foreach (User user in new User[] { viewer, admin })
                {
                    Dictionary<string, string> headers = await TokenAsync(f, user, ct).ConfigureAwait(false);
                    await using (WardenWsClient ws = await f.Harness.WebsocketAsync(headers, ct).ConfigureAwait(false))
                    {
                        foreach (bool socket in new bool[] { false, true })
                        {
                            long before = await f.Harness.FailuresAsync(user.Id, ct).ConfigureAwait(false);
                            foreach (string command in commands)
                            {
                                Is(403, await SendAsync(f, ws, headers, socket, "command", "box", command, ct).ConfigureAwait(false), command);
                                Is(403, await SendAsync(f, ws, headers, socket, "transaction", "box", "{\"Commands\":[" + command + "]}", ct).ConfigureAwait(false), "transaction " + command);
                            }

                            Is(403, await SendAsync(f, ws, headers, socket, "transaction", "box", "{\"scriptContext\":" + rules + ",\"Commands\":[{\"Command\":\"EVAL\"," + call + "}]}", ct).ConfigureAwait(false), "rules of the transaction");
                            Is(403, await SendAsync(f, ws, headers, socket, "transaction", "box", "{\"ScriptContext\":" + rules + ",\"Commands\":[{\"Command\":\"GET\",\"Key\":\"k\"}]}", ct).ConfigureAwait(false), "rules without a script");
                            await f.Harness.ExpectAuditedAsync(user.Id, before, "forged rules", ct).ConfigureAwait(false);
                        }
                    }

                    // The header that carries the refusals back means nothing in a request.
                    Dictionary<string, string> forged = new Dictionary<string, string>(headers) { { "x-pepperx-script-denials", "[]" }, { "x-pepperx-script-context", rules } };
                    Is(user == viewer ? 400 : 200, await SendAsync(f, null, forged, false, "command", "box", "{\"Command\":\"EVAL\",\"Arguments\":[\"return redis.call('set', 'header', 1)\",0]}", ct).ConfigureAwait(false), "headers change nothing");
                }

                Check.Equal("200 {\"Reply\":0}", await SendAsync(f, null, root, false, "command", "box", "{\"Command\":\"EXISTS\",\"Key\":\"pwned\"}", ct).ConfigureAwait(false), "nothing ran");
            }
        }

        private static async Task SystemAdministratorAsync(CancellationToken ct)
        {
            foreach (bool enabled in new bool[] { false, true })
            {
                // Refused many times on purpose, which would throttle the administrator.
                await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false, s =>
                {
                    s.Scripting.Enabled = enabled;
                    s.Security.RequireTenantHeaderForAdmins = false;
                    s.Audit.ThrottleRefusals = 0;
                }, true, AllowOnNode).ConfigureAwait(false))
                {
                    User tenant = await f.TenantAsync("raw").ConfigureAwait(false);
                    await CreateAsync(f, await TokenAsync(f, tenant, ct).ConfigureAwait(false), "box", ct).ConfigureAwait(false);
                    string box = (await f.Harness.Server.Namespace!.ResolveAsync(tenant.TenantId, "box", ct).ConfigureAwait(false))!.BackendName;
                    string token = await f.Harness.AdminTokenAsync(ct).ConfigureAwait(false);
                    Dictionary<string, string> headers = WardenHarness.Bearer(token, null);
                    string call = "\"Arguments\":[\"return redis.call('set', 'pwned', 1)\",0]";
                    List<string> commands = new List<string>();
                    foreach (string name in new string[] { "EVAL", " eval ", "E\\u0056AL", "EVAL_RO", "EVALSHA", "EVAL\\u017fHA", "FCALL", "FCALL_RO", "SCRIPT", "FUNCTION", _Marker, _Marker + " EVAL" }) commands.Add("{\"Command\":\"" + name + "\"," + call + "}");
                    commands.Add("{\"Command\":\"EVAL return(1) 0\"}");
                    commands.Add("{\"Command\":\"GET\",\"Key\":\"k\",\"ScriptContext\":\"{}\"}");
                    WardenMcpHttpClient mcp = f.Harness.Mcp(headers);
                    Check.Equal(200, (await mcp.InitializeAsync(ct).ConfigureAwait(false)).Status, "MCP");
                    using (McpTcpTestClient tcp = await f.Harness.McpTcpAsync(false, ct).ConfigureAwait(false))
                    await using (WardenWsClient ws = await f.Harness.WebsocketAsync(headers, ct).ConfigureAwait(false))
                    {
                        string hello = await tcp.CallAsync(WardenMcpHttpClient.Request(1, "warden/authenticate", "{\"token\":\"" + token + "\"}"), "1", ct).ConfigureAwait(false);
                        Check.False(WardenMcpHttpClient.Failed(hello), hello);
                        await tcp.CallAsync(WardenMcpHttpClient.Request(2, "initialize", "{\"protocolVersion\":\"" + WardenMcpHttpClient.ProtocolVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"t\",\"version\":\"1\"}}"), "2", ct).ConfigureAwait(false);
                        int id = 10;

                        // The same path carries other commands, so the refusals below are about the script.
                        const string plain = "{\"Command\":\"SET\",\"Key\":\"plain\",\"Arguments\":[1]}";
                        Is(200, await SendAsync(f, ws, headers, false, "command", box, plain, ct).ConfigureAwait(false), "REST SET");
                        Is(200, await SendAsync(f, ws, headers, true, "command", box, plain, ct).ConfigureAwait(false), "WebSocket SET");
                        Is(200, await SendAsync(f, ws, headers, false, "transaction", box, "{\"Commands\":[" + plain + "]}", ct).ConfigureAwait(false), "REST transaction");
                        foreach (string arguments in new string[] { Tool(box, plain, false), Tool(box, plain, true) })
                        {
                            string tool = arguments.Contains("\"commands\"", StringComparison.Ordinal) ? "pepperx_transaction" : "pepperx_command";
                            WardenRestReply good = await mcp.CallAsync(tool, arguments, ct).ConfigureAwait(false);
                            Check.False(WardenMcpHttpClient.Failed(good), "MCP " + tool + ": " + good);
                        }

                        foreach (string command in commands)
                        {
                            foreach (bool socket in new bool[] { false, true })
                            {
                                Is(403, await SendAsync(f, ws, headers, socket, "command", box, command, ct).ConfigureAwait(false), "websocket " + socket + " " + command);
                                Is(403, await SendAsync(f, ws, headers, socket, "transaction", box, "{\"Commands\":[" + plain + "," + command + "]}", ct).ConfigureAwait(false), "websocket " + socket + " transaction " + command);
                            }

                            foreach (string arguments in new string[] { Tool(box, command, false), Tool(box, command, true) })
                            {
                                string tool = arguments.Contains("\"commands\"", StringComparison.Ordinal) ? "pepperx_transaction" : "pepperx_command";
                                WardenRestReply reply = await mcp.CallAsync(tool, arguments, ct).ConfigureAwait(false);
                                Check.True(WardenMcpHttpClient.Failed(reply) && reply.Body.Contains("not permitted", StringComparison.Ordinal), "MCP " + tool + " " + command + ": " + reply);
                                id++;
                                string answer = await tcp.CallAsync(WardenMcpHttpClient.Request(id, "tools/call", "{\"name\":\"" + tool + "\",\"arguments\":" + arguments + "}"), id.ToString(System.Globalization.CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                                Check.True(answer.Contains("not permitted", StringComparison.Ordinal), "MCP over TCP " + tool + " " + command + ": " + answer);
                            }
                        }

                        // Naming the tenant is the way, when scripting is on.
                        Dictionary<string, string> named = WardenHarness.Bearer(token, tenant.TenantId);
                        Is(enabled ? 200 : 403, await SendAsync(f, null, named, false, "command", "box", Eval("return 1", "0"), ct).ConfigureAwait(false), "with a tenant");
                        Check.Equal("200 {\"Reply\":0}", await SendAsync(f, null, named, false, "command", "box", "{\"Command\":\"EXISTS\",\"Key\":\"pwned\"}", ct).ConfigureAwait(false), "nothing ran");
                    }
                }
            }
        }

        private static async Task OtherNodeAsync(CancellationToken ct)
        {
            using (FakeHttpScriptNode fake = new FakeHttpScriptNode())
            {
                await using (WardenScriptFixture f = await WardenScriptFixture.StartAsync(false, s =>
                {
                    fake.NodePort = s.Backend.RestPort;
                    s.Backend.RestPort = fake.Port;
                }, true).ConfigureAwait(false))
                {
                    User admin = await f.TenantAsync("older").ConfigureAwait(false);
                    Dictionary<string, string> headers = await TokenAsync(f, admin, ct).ConfigureAwait(false);
                    await CreateAsync(f, headers, "box", ct).ConfigureAwait(false);
                    FrontendContainer box = (await f.Harness.Server.Namespace!.ResolveAsync(admin.TenantId, "box", ct).ConfigureAwait(false))!;

                    // A node from before the rules, alone and in a transaction. It must see a command it does not know.
                    string refused = await SendAsync(f, null, headers, false, "command", "box", Eval("return 1", "0"), ct).ConfigureAwait(false);
                    Is(403, refused, "an older node");
                    Check.True(refused.Contains("not available", StringComparison.Ordinal) && !refused.Contains("SCRIPTCONTEXT", StringComparison.OrdinalIgnoreCase), refused);
                    await f.AuditAsync(admin.TenantId, AuditEventTypeEnum.AuthorizationDenied, r => (r.DenialReason ?? String.Empty).Contains("did not confirm the rules", StringComparison.Ordinal), "an older node").ConfigureAwait(false);
                    Is(403, await SendAsync(f, null, headers, false, "transaction", "box", "{\"Commands\":[{\"Command\":\"GET\",\"Key\":\"k\"}," + Eval("return 1", "0") + "]}", ct).ConfigureAwait(false), "transaction");
                    foreach (string sent in fake.Scripts)
                    {
                        using (JsonDocument document = JsonDocument.Parse(sent))
                        {
                            JsonElement command = document.RootElement;
                            if (command.TryGetProperty("Commands", out JsonElement commands))
                            {
                                Check.Equal("GET", commands[0].GetProperty("Command").GetString(), "other commands stay as they are");
                                Check.False(commands[1].TryGetProperty("ScriptContext", out JsonElement unused), "one set of rules for the transaction");
                                command = commands[1];
                            }

                            Check.Equal(_Marker + " EVAL", command.GetProperty("Command").GetString(), "every script is marked");
                            using (JsonDocument rules = JsonDocument.Parse(document.RootElement.GetProperty("ScriptContext").GetString()!))
                            {
                                JsonElement root = rules.RootElement;
                                Check.Equal("t:" + admin.TenantId, root.GetProperty("Scope").GetString(), "scope");
                                Check.Equal(1, root.GetProperty("Containers").GetArrayLength(), "only the container of the request");
                                Check.Equal(box.BackendName, root.GetProperty("Containers")[0].GetProperty("Name").GetString(), "container");
                                Check.Equal(5000, root.GetProperty("MaxDurationMs").GetInt32(), "duration");
                                Check.Equal(4, root.GetProperty("MaxConcurrent").GetInt32(), "concurrent");
                            }
                        }
                    }

                    // A property that the route does not read must not keep the mark from the script.
                    fake.Scripts.Clear();
                    foreach (string stray in new string[] { "{\"Command\":\"EVAL\",\"Arguments\":[\"return 1\",0],\"Commands\":[]}", "{\"Commands\":[{\"Command\":\"EVAL\",\"Arguments\":[\"return 1\",0]}],\"Command\":\"EVAL\",\"Arguments\":[\"return 1\",0]}" })
                    {
                        Is(403, await SendAsync(f, null, headers, false, "command", "box", stray, ct).ConfigureAwait(false), stray);
                    }

                    Check.Equal(2, fake.Scripts.Count, "both reached the node");
                    foreach (string sent in fake.Scripts)
                    {
                        using (JsonDocument document = JsonDocument.Parse(sent)) Check.Equal(_Marker + " EVAL", document.RootElement.GetProperty("Command").GetString(), "marked: " + sent);
                    }

                    // A node whose own setting is off.
                    fake.Reply = "{\"Error\":\"CommandNotAllowed\",\"StatusCode\":400,\"Message\":\"PEPPERX.SCRIPTCONTEXT is not allowed on the command interface: scripts run only over RESP (Resp.Scripting.AllowOnCommandInterface is false).\"}";
                    refused = await SendAsync(f, null, headers, false, "command", "box", Eval("return 1", "0"), ct).ConfigureAwait(false);
                    Check.True(refused.StartsWith("403 ", StringComparison.Ordinal) && refused.Contains("not available", StringComparison.Ordinal), refused);

                    // A node that answers without saying what it refused.
                    fake.Status = 200;
                    fake.Reply = "{\"Reply\":1}";
                    Is(200, await SendAsync(f, null, headers, false, "command", "box", Eval("return 1", "0"), ct).ConfigureAwait(false), "no list");
                    await f.AuditAsync(admin.TenantId, AuditEventTypeEnum.AuthorizationDenied, r => r.DenialReason == _Missed, "no list").ConfigureAwait(false);

                    // A list that is not JSON counts as none.
                    int missed = (await MissedAsync(f, admin.TenantId).ConfigureAwait(false));
                    fake.Denials = "[{";
                    await SendAsync(f, null, headers, false, "command", "box", Eval("return 1", "0"), ct).ConfigureAwait(false);
                    await WaitMissedAsync(f, admin.TenantId, missed + 1).ConfigureAwait(false);
                }
            }
        }

        private static async Task DenialsAuditedAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await StartAsync().ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("hidden").ConfigureAwait(false);
                await CreateAsync(f, await TokenAsync(f, admin, ct).ConfigureAwait(false), "box", ct).ConfigureAwait(false);
                User editor = await f.Harness.UserAsync(admin.TenantId, "editor@hidden.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                await f.GrantAsync(editor, "no-deletes", PermissionTypeEnum.Deny, ResourceTypeEnum.Object, OperationTypeEnum.Delete, null).ConfigureAwait(false);
                await f.SyncAsync(admin.TenantId).ConfigureAwait(false);
                Dictionary<string, string> headers = await TokenAsync(f, editor, ct).ConfigureAwait(false);
                await using (WardenWsClient ws = await f.Harness.WebsocketAsync(headers, ct).ConfigureAwait(false))
                {
                    foreach (bool socket in new bool[] { false, true })
                    {
                        ProtocolEnum protocol = socket ? ProtocolEnum.WebSocket : ProtocolEnum.Rest;
                        string tag = "-- " + protocol;
                        string hidden = "for i = 1, 2 do redis.pcall('del', 'k') end return 1 " + tag;
                        Is(200, await SendAsync(f, ws, headers, socket, "command", "box", Eval(hidden, "0"), ct).ConfigureAwait(false), "hidden");
                        AuditRecord record = await AuditedAsync(f, editor, hidden).ConfigureAwait(false);
                        Check.Equal("refused inside script " + Sha(hidden) + ", 2 times", record.DenialReason, "reason");
                        Check.Equal(protocol, record.Protocol, "protocol");
                        Check.Equal("Resp:DEL", record.RequestType, "the command that was refused");

                        string failing = "return redis.call('unlink', 'k') " + tag;
                        Is(400, await SendAsync(f, ws, headers, socket, "command", "box", Eval(failing, "0"), ct).ConfigureAwait(false), "failing");
                        await AuditedAsync(f, editor, failing).ConfigureAwait(false);

                        string queued = "redis.pcall('del', 'k') return 2 " + tag;
                        Is(200, await SendAsync(f, ws, headers, socket, "transaction", "box", "{\"Commands\":[" + Eval(queued, "0") + "]}", ct).ConfigureAwait(false), "transaction");
                        await AuditedAsync(f, editor, queued).ConfigureAwait(false);
                    }

                    foreach (string frame in ws.Frames) Check.False(frame.Contains("ScriptDenials", StringComparison.OrdinalIgnoreCase), "the client does not see the list: " + frame);
                }

                WardenRestReply reply = await f.Harness.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", headers, Eval("redis.pcall('del', 'k') return 3", "0"), ct).ConfigureAwait(false);
                Check.False(reply.Headers.Contains("script-denials", StringComparison.OrdinalIgnoreCase), "nor in a header: " + reply.Headers);
            }
        }

        private static async Task HangUpAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await StartAsync().ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("gone").ConfigureAwait(false);
                Dictionary<string, string> headers = await TokenAsync(f, admin, ct).ConfigureAwait(false);
                await CreateAsync(f, headers, "box", ct).ConfigureAwait(false);

                // Ends at Scripting.MaxDurationMs at the latest; both clients leave long before.
                string slow = Eval("redis.call('set', KEYS[1], 1) redis.pcall('info') while true do end", "1,\"rest\"");
                using (CancellationTokenSource leave = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Task<string> running = SendAsync(f, null, headers, false, "command", "box", slow, leave.Token);
                    await Task.Delay(700, ct).ConfigureAwait(false);
                    leave.Cancel();
                    await Check.ThrowsAsync<OperationCanceledException>(async () => await running.ConfigureAwait(false), "the client left").ConfigureAwait(false);
                }

                await WaitMissedAsync(f, admin.TenantId, 1).ConfigureAwait(false);
                await using (WardenWsClient ws = await f.Harness.WebsocketAsync(headers, ct).ConfigureAwait(false))
                {
                    await ws.SendAsync("{\"RequestId\":\"slow\",\"Operation\":\"Command\",\"Container\":\"box\",\"Body\":" + slow + "}", ct).ConfigureAwait(false);
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }

                await WaitMissedAsync(f, admin.TenantId, 2).ConfigureAwait(false);
            }
        }

        private static async Task OverShareAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await StartAsync().ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("over").ConfigureAwait(false);
                Dictionary<string, string> headers = await TokenAsync(f, admin, ct).ConfigureAwait(false);
                await CreateAsync(f, headers, "box", ct).ConfigureAwait(false);
                DataPlaneGate gate = f.Harness.Server.DataPlane!.Gate;
                gate.InFlight = null;
                gate.SlotWait = TimeSpan.FromMilliseconds(100);
                gate.Slots = new TenantSlots(1);
                gate.Slots.Begin("held", DataPlaneIds.RestListener);
                Check.True(await gate.Slots.EnterAsync(admin.TenantId, "held", TimeSpan.Zero, ct).ConfigureAwait(false), "the slot is taken");
                Is(429, await SendAsync(f, null, headers, false, "command", "box", Eval("redis.pcall('info') return 1", "0"), ct).ConfigureAwait(false), "over the share");

                // The end of the request is recorded on its own.
                await Task.Delay(1000, ct).ConfigureAwait(false);
                Check.Equal(0, await MissedAsync(f, admin.TenantId).ConfigureAwait(false), "records of refusals that were not reported");
            }
        }

        private static async Task TenantsApartAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await StartAsync().ConfigureAwait(false))
            {
                User one = await f.TenantAsync("first").ConfigureAwait(false);
                User two = await f.TenantAsync("second").ConfigureAwait(false);
                Dictionary<string, string> a = await TokenAsync(f, one, ct).ConfigureAwait(false);
                Dictionary<string, string> b = await TokenAsync(f, two, ct).ConfigureAwait(false);
                await CreateAsync(f, a, "box", ct).ConfigureAwait(false);
                await CreateAsync(f, b, "box", ct).ConfigureAwait(false);
                using (RespPushClient first = await f.ConnectAsync(one).ConfigureAwait(false))
                using (RespPushClient second = await f.ConnectAsync(two).ConfigureAwait(false))
                using (RespPushClient system = await f.ConnectAsync(await f.Harness.AdminTokenAsync(ct).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    await first.CommandAsync("FUNCTION", "LOAD", "#!lua name=lib\nredis.register_function('who', function() return 'first' end)").ConfigureAwait(false);
                    await second.CommandAsync("FUNCTION", "LOAD", "#!lua name=lib\nredis.register_function('who', function() return 'second' end)").ConfigureAwait(false);
                    await system.CommandAsync("FUNCTION", "LOAD", "#!lua name=node\nredis.register_function('ofnode', function() return 'node' end)").ConfigureAwait(false);
                    await second.CommandAsync("SUBSCRIBE", "alerts").ConfigureAwait(false);
                    await using (WardenWsClient wsA = await f.Harness.WebsocketAsync(a, ct).ConfigureAwait(false))
                    await using (WardenWsClient wsB = await f.Harness.WebsocketAsync(b, ct).ConfigureAwait(false))
                    {
                        foreach (bool socket in new bool[] { false, true })
                        {
                            const string who = "{\"Command\":\"FCALL\",\"Arguments\":[\"who\",0]}";
                            Check.Equal("200 {\"Reply\":\"first\"}", await SendAsync(f, wsA, a, socket, "command", "box", who, ct).ConfigureAwait(false), "the first tenant's library");
                            Check.Equal("200 {\"Reply\":\"second\"}", await SendAsync(f, wsB, b, socket, "command", "box", who, ct).ConfigureAwait(false), "the second tenant's library");
                            Is(400, await SendAsync(f, wsA, a, socket, "command", "box", "{\"Command\":\"FCALL\",\"Arguments\":[\"ofnode\",0]}", ct).ConfigureAwait(false), "the node's library");

                            string script = "return redis.call('set', 'k', '" + (socket ? "s" : "r") + "')";
                            Is(200, await SendAsync(f, wsA, a, socket, "command", "box", Eval(script, "0"), ct).ConfigureAwait(false), "EVAL");
                            string known = await SendAsync(f, wsB, b, socket, "command", "box", "{\"Command\":\"EVALSHA\",\"Arguments\":[\"" + Sha(script) + "\",0]}", ct).ConfigureAwait(false);
                            Check.True(known.Contains("NOSCRIPT", StringComparison.Ordinal), "another tenant's script: " + known);
                            Check.Equal("200 {\"Reply\":null}", await SendAsync(f, wsB, b, socket, "command", "box", Eval("return redis.call('get', 'k')", "0"), ct).ConfigureAwait(false), "another tenant's key");
                            Check.Equal("200 {\"Reply\":0}", await SendAsync(f, wsA, a, socket, "command", "box", Eval("return redis.call('publish', 'alerts', 'x')", "0"), ct).ConfigureAwait(false), "another tenant's channel");
                            for (int i = 0; i < 4; i++)
                            {
                                string left = await SendAsync(f, wsA, a, socket, "command", "box", Eval("redis.call('select', " + i + ") return redis.call('get', 'k')", "0"), ct).ConfigureAwait(false);
                                Check.True(left.StartsWith("400 ", StringComparison.Ordinal), "a script stays in its container: " + left);
                            }
                        }
                    }
                }
            }
        }

        private static async Task McpRefusedAsync(CancellationToken ct)
        {
            await using (WardenScriptFixture f = await StartAsync().ConfigureAwait(false))
            {
                User admin = await f.TenantAsync("agent").ConfigureAwait(false);
                Dictionary<string, string> headers = await TokenAsync(f, admin, ct).ConfigureAwait(false);
                await CreateAsync(f, headers, "box", ct).ConfigureAwait(false);
                WardenMcpHttpClient mcp = f.Harness.Mcp(headers);
                Check.Equal(200, (await mcp.InitializeAsync(ct).ConfigureAwait(false)).Status, "MCP");
                long before = await f.Harness.FailuresAsync(admin.Id, ct).ConfigureAwait(false);
                foreach (string command in new string[] { Eval("return 1", "0"), "{\"Command\":\"GET\",\"Key\":\"k\",\"ScriptContext\":\"{}\"}", "{\"Command\":\"" + _Marker + " EVAL\",\"Arguments\":[\"return 1\",0]}" })
                {
                    foreach (string arguments in new string[] { Tool("box", command, false), Tool("box", command, true) })
                    {
                        WardenRestReply reply = await mcp.CallAsync(arguments.Contains("\"commands\"", StringComparison.Ordinal) ? "pepperx_transaction" : "pepperx_command", arguments, ct).ConfigureAwait(false);
                        Check.True(reply.Body.Contains("not permitted", StringComparison.Ordinal), arguments + ": " + reply);
                    }
                }

                await f.Harness.ExpectAuditedAsync(admin.Id, before, "MCP", ct).ConfigureAwait(false);
            }
        }

        private static Task<WardenScriptFixture> StartAsync()
        {
            return WardenScriptFixture.StartAsync(false, null, true, AllowOnNode);
        }

        private static void AllowOnNode(PepperXSettings settings)
        {
            settings.Resp.Scripting.AllowOnCommandInterface = true;
            settings.Resp.Scripting.AllowOnMcp = true;
        }

        private static async Task<Dictionary<string, string>> TokenAsync(WardenScriptFixture f, User user, CancellationToken ct)
        {
            return WardenHarness.Bearer(await f.Harness.UserTokenAsync(user.TenantId, user.Email, ct).ConfigureAwait(false), user.TenantId);
        }

        private static async Task CreateAsync(WardenScriptFixture f, Dictionary<string, string> headers, string name, CancellationToken ct)
        {
            WardenRestReply reply = await f.Harness.RestAsync(HttpMethod.Put, "/v1.0/containers", headers, "{\"Name\":\"" + name + "\"}", ct).ConfigureAwait(false);
            Check.Equal(201, reply.Status, "container: " + reply);
        }

        private static string Eval(string script, string rest)
        {
            return "{\"Command\":\"EVAL\",\"Arguments\":[" + JsonSerializer.Serialize(script) + "," + rest + "]}";
        }

        // Arguments of pepperx_command, or of pepperx_transaction with the command as its only entry.
        private static string Tool(string container, string command, bool transaction)
        {
            string entry = command.Replace("\"Command\"", "\"command\"", StringComparison.Ordinal).Replace("\"Arguments\"", "\"arguments\"", StringComparison.Ordinal).Replace("\"Key\"", "\"key\"", StringComparison.Ordinal);
            return transaction ? "{\"container\":\"" + container + "\",\"commands\":[" + entry + "]}" : "{\"container\":\"" + container + "\"," + entry.Substring(1);
        }

        // "status body"; over a WebSocket, the result or the error.
        private static async Task<string> SendAsync(WardenScriptFixture f, WardenWsClient? ws, Dictionary<string, string> headers, bool socket, string route, string container, string body, CancellationToken ct)
        {
            if (!socket)
            {
                WardenRestReply reply = await f.Harness.RestAsync(HttpMethod.Post, "/v1.0/containers/" + container + "/" + route, headers, body, ct).ConfigureAwait(false);
                return reply.Status + " " + reply.Body;
            }

            string frame = await ws!.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"" + (route == "command" ? "Command" : "Transaction") + "\",\"Container\":\"" + container + "\",\"Body\":" + body + "}", ct).ConfigureAwait(false);
            using (JsonDocument document = JsonDocument.Parse(frame))
            {
                JsonElement root = document.RootElement;
                bool success = root.GetProperty("Success").GetBoolean();
                return root.GetProperty("StatusCode").GetInt32() + " " + root.GetProperty(success ? "Result" : "Error").GetRawText();
            }
        }

        private static void Is(int status, string reply, string what)
        {
            Check.True(reply.StartsWith(status + " ", StringComparison.Ordinal), what + " should answer " + status + ": " + reply);
        }

        private static Task<AuditRecord> AuditedAsync(WardenScriptFixture f, User user, string script)
        {
            string sha = Sha(script);
            return f.AuditAsync(user.TenantId, AuditEventTypeEnum.AuthorizationDenied, r => r.UserId == user.Id && (r.DenialReason ?? String.Empty).Contains(sha, StringComparison.Ordinal), "a command refused in " + script);
        }

        private static async Task<int> MissedAsync(WardenScriptFixture f, string tenantId)
        {
            int count = 0;
            foreach (AuditRecord record in await f.RecordsAsync(tenantId, AuditEventTypeEnum.AuthorizationDenied).ConfigureAwait(false))
            {
                if (record.DenialReason == _Missed) count++;
            }

            return count;
        }

        private static async Task WaitMissedAsync(WardenScriptFixture f, string tenantId, int count)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            int seen = 0;
            while (DateTime.UtcNow < deadline)
            {
                seen = await MissedAsync(f, tenantId).ConfigureAwait(false);
                if (seen == count) return;
                await Task.Delay(50).ConfigureAwait(false);
            }

            throw new Exception("Assertion failed: " + seen + " records of refusals that were not reported, expected " + count);
        }

        private static string Sha(string body)
        {
            return Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(body)));
        }
    }
}
