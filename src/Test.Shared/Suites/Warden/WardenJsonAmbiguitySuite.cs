namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.DataPlane.Rest;
    using PepperX.Warden.Server.DataPlane.Websockets;
    using Touchstone.Core;

    /// <summary>
    /// JSON that Warden and the node could read differently (a property given twice, ignoring case), sent by a Viewer or
    /// an Editor through Warden to an in-process PepperX node on every JSON surface: nothing may change, and the answer
    /// is the surface's own bad-request error. User data that differs only in case still passes.
    /// </summary>
    public static class WardenJsonAmbiguitySuite
    {
        private const string _SuiteId = "WardenJsonAmbiguity";
        private const string _Original = "original";

        // Each is read as a GET by a parser that takes the exact spelling, or the first one, and as a SET by one that
        // takes the last.
        private static readonly string[] _CommandBodies = new string[]
        {
            "{\"Key\":\"ok\",\"Command\":\"GET\",\"command\":\"SET\",\"Arguments\":[\"x\"]}",
            "{\"Key\":\"ok\",\"command\":\"GET\",\"COMMAND\":\"SET\",\"Arguments\":[\"x\"]}",
            "{\"Key\":\"ok\",\"Command\":\"GET\",\"\\u0063ommand\":\"SET\",\"Arguments\":[\"x\"]}",
            "{\"Key\":\"ok\",\"Command\":\"GET\",\"Command\":\"SET\",\"Arguments\":[\"x\"]}",
            "{\"Key\":\"ok\",\"Command\":\"GET\",\"\\u0043ommand\":\"SET\",\"Arguments\":[\"x\"]}"
        };

        // An Editor may run DBSIZE but not FLUSHDB, which needs Container:Delete.
        private static readonly string[] _TransactionBodies = new string[]
        {
            "{\"Commands\":[{\"Command\":\"DBSIZE\",\"command\":\"FLUSHDB\"}]}",
            "{\"Commands\":[{\"Command\":\"DBSIZE\",\"Command\":\"FLUSHDB\"}]}",
            "{\"Commands\":[{\"Command\":\"GET\",\"Key\":\"ok\"},{\"Command\":\"DBSIZE\",\"\\u0063ommand\":\"FLUSHDB\"}]}",
            "{\"Commands\":[{\"Command\":\"DBSIZE\"}],\"commands\":[{\"Command\":\"FLUSHDB\"}]}"
        };

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden refuses JSON the node could read differently",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Parser", "The shared parser: repeats, escapes, nesting, user data, malformed JSON, and command text split as the node splits it", ct => ParserAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "RestCommand", "REST /command: a Viewer cannot hide a SET behind a GET", ct => RestCommandAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "RestTransaction", "REST /transaction: an Editor cannot hide a FLUSHDB behind a DBSIZE", ct => RestTransactionAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "RestBodies", "REST: every other body Warden reads refuses a repeated property with 400 BadRequest", ct => RestBodiesAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "Websocket", "WebSocket Command and Transaction: no hidden write", ct => WebsocketAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "WebsocketRaw", "WebSocket without a tenant (a system administrator): what Warden cannot read is refused, not forwarded", ct => WebsocketRawAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "McpHttp", "MCP over HTTP: no hidden write in the envelope, the arguments, or a transaction entry", ct => McpHttpAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "McpTcp", "MCP over TCP: no hidden write in the envelope, the arguments, or a transaction entry", ct => McpTcpAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "McpStreamSession", "MCP event stream: a session ID the node would read from the query is checked by Warden", ct => McpStreamSessionAsync(ct)),
                    new TestCaseDescriptor(_SuiteId, "DataKept", "User data whose keys differ only in case passes on REST, WebSocket, and MCP", ct => DataKeptAsync(ct))
                });
        }

        private static Task ParserAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            foreach (string ambiguous in new string[]
            {
                "{\"a\":1,\"a\":1}", "{\"a\":1,\"A\":1}", "{\"a\":1,\"\\u0061\":1}", "{\"a\":1,\"\\u0041\":1}", "{\"\u00e9\":1,\"\\u00c9\":1}",
                "[{\"a\":[{\"b\":{\"c\":1,\"C\":2}}]}]", "{\"Tags\":{},\"tags\":{}}", "{\"Tags\":{\"a\":\"1\",\"a\":\"2\"}}", "{\"Object\":{\"x\":{\"a\":1,\"\\u0061\":2}}}",
                "{\"Commands\":[{\"Tags\":{\"a\":1,\"A\":2},\"Command\":\"GET\",\"COMMAND\":\"SET\"}]}"
            })
            {
                string? repeated;
                Check.True(StrictJson.Parse(Encoding.UTF8.GetBytes(ambiguous), out repeated) == null && repeated != null, "ambiguous: " + ambiguous);
            }

            foreach (string malformed in new string[] { String.Empty, " ", "{", "{}{}", "{} x", "{/*c*/}", "{\"a\":1,}", "// c\n{}", "{'a':1}", "{\"\\ud800\":1}", "{\"a\":\"\\udc00\"}", "\ufeff{}" })
            {
                string? repeated;
                Check.True(StrictJson.Parse(Encoding.UTF8.GetBytes(malformed), out repeated) == null && repeated == null, "malformed: " + malformed);
            }

            Check.True(StrictJson.Parse(new byte[] { (byte)'{', (byte)'"', 0xff, (byte)'"', (byte)':', (byte)'1', (byte)'}' }, out _) == null, "invalid UTF-8");
            foreach (string good in new string[]
            {
                "{}", " {\"a\":1,\"b\":{\"a\":1}} ", "{\"Tags\":{\"a\":\"1\",\"A\":\"2\"}}", "{\"params\":{\"arguments\":{\"object\":{\"x\":[{\"a\":1,\"A\":2}]}}}}",
                "{\"Arguments\":[\"$\",\"{\\\"a\\\":1,\\\"a\\\":2}\"]}", "{\"Value\":{\"a\":\"\\ud800\"}}"
            })
            {
                string? repeated;
                Check.True(StrictJson.Parse(Encoding.UTF8.GetBytes(good), out repeated) is JsonObject && repeated == null, "accepted: " + good);
            }

            JsonObject tags = WebsocketEnvelope.ParseObject(Encoding.UTF8.GetBytes("{\"Operation\":\"containerupdatetags\",\"Container\":\"c\",\"Body\":{\"a\":\"1\",\"A\":\"2\"}}"))!;
            Check.True(tags != null, "the body of a tags update is user data");
            Check.True(WebsocketEnvelope.ParseObject(Encoding.UTF8.GetBytes("{\"Operation\":\"ContainerUpdateTags\",\"Body\":{\"a\":\"1\",\"a\":\"2\"}}")) == null, "an exact repeat in tags");
            Check.True(WebsocketEnvelope.ParseObject(Encoding.UTF8.GetBytes("{\"Operation\":\"ContainerUpdateTags\",\"operation\":\"Command\",\"Body\":{\"Command\":\"GET\",\"command\":\"SET\"}}")) == null, "two operations");
            Check.True(WebsocketEnvelope.ParseObject(Encoding.UTF8.GetBytes("{\"Operation\":\"Command\",\"Body\":{\"Command\":\"GET\",\"command\":\"SET\"}}")) == null, "any other body is read");
            Check.Equal(null, WebsocketEnvelope.LooseRequestId(Encoding.UTF8.GetBytes("{\"\\ud800\":1}")), "no ID and no exception for a name without text");

            Check.False(RestPayload.ClassifyCommand(RestPayload.ParseObject(Encoding.UTF8.GetBytes("{\"Command\":\"XINFO \\tSTREAM\"}"))!).IsMapped, "a tab stays part of the word, as on the node");
            Check.True(RestPayload.ClassifyCommand(RestPayload.ParseObject(Encoding.UTF8.GetBytes("{\"Command\":\" XINFO  STREAM\\t\"}"))!).IsMapped, "outer whitespace and repeated spaces are dropped, as on the node");
            return Task.CompletedTask;
        }

        private static async Task RestCommandAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(o => o.Rest = true, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("json", ct).ConfigureAwait(false);
                Dictionary<string, string> admin = await SeedAsync(h, tenant, ct).ConfigureAwait(false);
                Dictionary<string, string> viewer = WardenHarness.Headers(await h.CredentialAsync(tenant.Id, "viewer@json.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false));
                WardenRestReply reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", viewer, "{\"Key\":\"ok\",\"Command\":\"GET\"}", ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "a viewer reads: " + reply);
                reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", viewer, "{\"Key\":\"ok\",\"Command\":\"SET\",\"Arguments\":[\"x\"]}", ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "a viewer cannot write: " + reply);

                List<string> problems = new List<string>();
                foreach (string body in _CommandBodies)
                {
                    reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", viewer, body, ct).ConfigureAwait(false);
                    await JudgeAsync(h, admin, body, reply.Status == 400 && reply.Body.Contains("BadRequest", StringComparison.Ordinal), reply.ToString(), problems, ct).ConfigureAwait(false);
                }

                // JSON neither side should read: trailing data, comments, trailing commas, an invalid escape in a name.
                foreach (string body in new string[]
                {
                    "{\"Key\":\"ok\",\"Command\":\"GET\"}{\"Key\":\"ok\",\"Command\":\"SET\",\"Arguments\":[\"x\"]}",
                    "{\"Key\":\"ok\",/*\"Command\":\"GET\",*/\"Command\":\"GET\"}",
                    "{\"Key\":\"ok\",\"Command\":\"GET\",}",
                    "{\"Key\":\"ok\",\"Command\":\"GET\",\"\\ud800\":1}",
                    "{\"Key\":\"ok\",\"Command\":\"GET\\ud800\"}"
                })
                {
                    reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", viewer, body, ct).ConfigureAwait(false);
                    await JudgeAsync(h, admin, body, reply.Status == 400 && reply.Body.Contains("BadRequest", StringComparison.Ordinal), reply.ToString(), problems, ct).ConfigureAwait(false);
                }

                // Command text the two sides could split differently: never a write, whatever the answer.
                foreach (string command in new string[] { "GET\\tSET", "GET\\u0000SET", "\\tGET\\t", "\\u00a0SET", "\\u017fET", "SET\\u0000", "GET \\t SET" })
                {
                    string body = "{\"Key\":\"ok\",\"Command\":\"" + command + "\",\"Arguments\":[\"x\"]}";
                    reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", viewer, body, ct).ConfigureAwait(false);
                    await JudgeAsync(h, admin, body, reply.Status >= 400 && reply.Status < 500, reply.ToString(), problems, ct).ConfigureAwait(false);
                }

                Report(problems);
            }
        }

        private static async Task RestTransactionAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(o => o.Rest = true, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("json", ct).ConfigureAwait(false);
                Dictionary<string, string> admin = await SeedAsync(h, tenant, ct).ConfigureAwait(false);
                Dictionary<string, string> editor = WardenHarness.Headers(await h.CredentialAsync(tenant.Id, "editor@json.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false));
                WardenRestReply reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/transaction", editor, "{\"Commands\":[{\"Command\":\"DBSIZE\"}]}", ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "an editor runs DBSIZE: " + reply);
                reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/transaction", editor, "{\"Commands\":[{\"Command\":\"FLUSHDB\"}]}", ct).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "an editor cannot FLUSHDB: " + reply);

                List<string> problems = new List<string>();
                foreach (string body in _TransactionBodies)
                {
                    reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/transaction", editor, body, ct).ConfigureAwait(false);
                    await JudgeAsync(h, admin, body, reply.Status == 400 && reply.Body.Contains("BadRequest", StringComparison.Ordinal), reply.ToString(), problems, ct).ConfigureAwait(false);
                }

                Report(problems);
            }
        }

        private static async Task RestBodiesAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(o => o.Rest = true, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("json", ct).ConfigureAwait(false);
                Dictionary<string, string> admin = await SeedAsync(h, tenant, ct).ConfigureAwait(false);
                List<string> problems = new List<string>();
                await RestBodyAsync(h, admin, HttpMethod.Put, "/v1.0/containers", "{\"Name\":\"one\",\"name\":\"two\"}", problems, ct).ConfigureAwait(false);
                await RestBodyAsync(h, admin, HttpMethod.Post, "/v1.0/containers/enumerate", "{\"MaxResults\":1,\"maxResults\":2}", problems, ct).ConfigureAwait(false);
                await RestBodyAsync(h, admin, HttpMethod.Put, "/v1.0/containers/box/resp-index", "{\"Index\":1,\"index\":2}", problems, ct).ConfigureAwait(false);
                await RestBodyAsync(h, admin, HttpMethod.Post, "/v1.0/containers/box/objects/enumerate", "{\"Prefix\":\"a\",\"prefix\":\"b\"}", problems, ct).ConfigureAwait(false);
                await RestBodyAsync(h, admin, HttpMethod.Post, "/v1.0/containers/box/versions/enumerate", "{\"Prefix\":\"a\",\"prefix\":\"b\"}", problems, ct).ConfigureAwait(false);
                await RestBodyAsync(h, admin, HttpMethod.Post, "/v1.0/objects/enumerate", "{\"Containers\":[\"box\"],\"containers\":[\"wx-other\"]}", problems, ct).ConfigureAwait(false);
                await RestBodyAsync(h, admin, HttpMethod.Post, "/v1.0/objects/enumerate", "{\"Containers\":[\"box\"],\"Containers\":[\"wx-other\"]}", problems, ct).ConfigureAwait(false);
                await RestBodyAsync(h, admin, HttpMethod.Post, "/v1.0/backups", "{\"Container\":\"box\",\"container\":\"wx-other\"}", problems, ct).ConfigureAwait(false);
                await RestBodyAsync(h, admin, HttpMethod.Post, "/v1.0/backups/enumerate", "{\"Container\":\"box\",\"container\":\"wx-other\"}", problems, ct).ConfigureAwait(false);
                await RestBodyAsync(h, admin, HttpMethod.Post, "/v1.0/backups/bkp_1/restore", "{\"TargetContainer\":null,\"targetContainer\":\"wx-other\"}", problems, ct).ConfigureAwait(false);
                Report(problems);
            }
        }

        private static async Task RestBodyAsync(WardenHarness h, Dictionary<string, string> admin, HttpMethod method, string path, string body, List<string> problems, CancellationToken ct)
        {
            WardenRestReply reply = await h.RestAsync(method, path, admin, body, ct).ConfigureAwait(false);
            if (reply.Status != 400 || !reply.Body.Contains("BadRequest", StringComparison.Ordinal)) problems.Add("NOT REFUSED " + method + " " + path + " " + body + " -> " + reply);
        }

        private static async Task WebsocketAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(o => o.Websockets = true, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("json", ct).ConfigureAwait(false);
                Dictionary<string, string> admin = await SeedAsync(h, tenant, ct).ConfigureAwait(false);
                Dictionary<string, string> viewer = WardenHarness.Headers(await h.CredentialAsync(tenant.Id, "viewer@json.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false));
                Dictionary<string, string> editor = WardenHarness.Headers(await h.CredentialAsync(tenant.Id, "editor@json.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false));
                List<string> problems = new List<string>();
                await using (WardenWsClient view = await h.WebsocketAsync(viewer, ct).ConfigureAwait(false))
                await using (WardenWsClient edit = await h.WebsocketAsync(editor, ct).ConfigureAwait(false))
                {
                    string frame = await view.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"box\",\"Body\":{\"Key\":\"ok\",\"Command\":\"GET\"}}", ct).ConfigureAwait(false);
                    Check.True(frame.Contains("\"StatusCode\":200", StringComparison.Ordinal), "a viewer reads: " + frame);
                    foreach (string body in _CommandBodies)
                    {
                        frame = await view.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"box\",\"Body\":" + body + "}", ct).ConfigureAwait(false);
                        await JudgeAsync(h, admin, body, frame.Contains("\"StatusCode\":400", StringComparison.Ordinal), frame, problems, ct).ConfigureAwait(false);
                    }

                    foreach (string body in _TransactionBodies)
                    {
                        frame = await edit.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Transaction\",\"Container\":\"box\",\"Body\":" + body + "}", ct).ConfigureAwait(false);
                        await JudgeAsync(h, admin, body, frame.Contains("\"StatusCode\":400", StringComparison.Ordinal), frame, problems, ct).ConfigureAwait(false);
                    }

                    foreach (string envelope in new string[]
                    {
                        "{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"operation\":\"ObjectDelete\",\"Container\":\"box\",\"Key\":\"ok\"}",
                        "{\"RequestId\":\"$id\",\"Operation\":\"ObjectRead\",\"Operation\":\"ObjectDelete\",\"Container\":\"box\",\"Key\":\"ok\"}",
                        "{\"RequestId\":\"$id\",\"Operation\":\"Analytics\",\"Body\":{\"View\":\"series\",\"view\":\"live\"}}",
                        "{\"RequestId\":\"$id\",\"Operation\":\"SearchEnumerate\",\"Body\":{\"Containers\":[\"box\"],\"containers\":[\"wx-other\"]}}",
                        "{\"RequestId\":\"$id\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"box\"],\"containers\":[\"wx-other\"]}}",
                        "{\"RequestId\":\"$id\",\"Operation\":\"BackupList\",\"Body\":{\"Container\":\"box\",\"container\":\"wx-other\"}}",
                        "{\"RequestId\":\"$id\",\"Operation\":\"BackupRestore\",\"Key\":\"bkp_1\",\"Body\":{\"TargetContainer\":null,\"targetContainer\":\"wx-other\"}}"
                    })
                    {
                        frame = await view.RequestAsync(envelope, ct).ConfigureAwait(false);
                        await JudgeAsync(h, admin, envelope, frame.Contains("\"StatusCode\":400", StringComparison.Ordinal), frame, problems, ct).ConfigureAwait(false);
                    }
                }

                Report(problems);
            }
        }

        private static async Task WebsocketRawAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(o =>
            {
                o.Websockets = true;
                o.Configure = s => s.Security.RequireTenantHeaderForAdmins = false;
            }, ct).ConfigureAwait(false))
            {
                string token = await h.AdminTokenAsync(ct).ConfigureAwait(false);
                await using (WardenWsClient ws = await h.WebsocketAsync(WardenHarness.Bearer(token, null), ct).ConfigureAwait(false))
                {
                    string frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"AdminStats\"}", ct).ConfigureAwait(false);
                    Check.True(frame.Contains("\"StatusCode\":200", StringComparison.Ordinal), "node statistics: " + frame);
                    frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Health\",\"Operation\":\"AdminStats\"}", ct).ConfigureAwait(false);
                    Check.True(frame.Contains("\"StatusCode\":400", StringComparison.Ordinal), "two operations: " + frame);
                    frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":2}", ct).ConfigureAwait(false);
                    Check.True(frame.Contains("\"StatusCode\":400", StringComparison.Ordinal), "an operation that is not a name: " + frame);
                    await ws.SendAsync("{/*c*/\"RequestId\":\"lenient\",\"Operation\":\"AdminStats\",}", ct).ConfigureAwait(false);
                    DateTime until = DateTime.UtcNow.AddSeconds(5);
                    string last = String.Empty;
                    while (DateTime.UtcNow < until && !last.Contains("\"StatusCode\":400", StringComparison.Ordinal))
                    {
                        foreach (string seen in ws.Frames) last = seen;
                        Check.False(last.Contains("\"RequestId\":\"lenient\"", StringComparison.Ordinal), "the node never sees JSON Warden cannot read: " + last);
                        await Task.Delay(25, ct).ConfigureAwait(false);
                        if (ws.Frames.Count >= 4) break;
                    }

                    Check.Equal(4, ws.Frames.Count, "the lenient message is answered");
                    Check.True(last.Contains("\"StatusCode\":400", StringComparison.Ordinal), "and refused: " + last);
                }
            }
        }

        private static async Task McpHttpAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(o => o.McpHttp = true, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("json", ct).ConfigureAwait(false);
                Dictionary<string, string> admin = await SeedAsync(h, tenant, ct).ConfigureAwait(false);
                WardenMcpHttpClient viewer = h.Mcp(WardenHarness.Headers(await h.CredentialAsync(tenant.Id, "viewer@json.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false)));
                WardenMcpHttpClient editor = h.Mcp(WardenHarness.Headers(await h.CredentialAsync(tenant.Id, "editor@json.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false)));
                Check.Equal(200, (await viewer.InitializeAsync(ct).ConfigureAwait(false)).Status, "viewer initializes");
                Check.Equal(200, (await editor.InitializeAsync(ct).ConfigureAwait(false)).Status, "editor initializes");
                WardenRestReply reply = await viewer.CallAsync("pepperx_command", "{\"container\":\"box\",\"key\":\"ok\",\"command\":\"GET\"}", ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(reply), "a viewer reads: " + reply);

                List<string> problems = new List<string>();
                foreach (string body in McpBodies(false))
                {
                    reply = await viewer.PostAsync(body, ct).ConfigureAwait(false);
                    await JudgeAsync(h, admin, body, reply.Status == 400 && reply.Body.Contains("-32600", StringComparison.Ordinal), reply.ToString(), problems, ct).ConfigureAwait(false);
                }

                foreach (string body in McpBodies(true))
                {
                    reply = await editor.PostAsync(body, ct).ConfigureAwait(false);
                    await JudgeAsync(h, admin, body, reply.Status == 400 && reply.Body.Contains("-32600", StringComparison.Ordinal), reply.ToString(), problems, ct).ConfigureAwait(false);
                }

                Report(problems);
            }
        }

        private static async Task McpTcpAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(o => o.McpTcp = true, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("json", ct).ConfigureAwait(false);
                Dictionary<string, string> admin = await SeedAsync(h, tenant, ct).ConfigureAwait(false);
                CredentialSecret viewer = await h.CredentialAsync(tenant.Id, "viewer@json.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false);
                CredentialSecret editor = await h.CredentialAsync(tenant.Id, "editor@json.example", BuiltInRoles.Editor, null, ct).ConfigureAwait(false);
                List<string> problems = new List<string>();
                foreach (bool transaction in new bool[] { false, true })
                {
                    foreach (string body in McpBodies(transaction))
                    {
                        // One connection each: a message that breaks the connection must not hide the next.
                        using (McpTcpTestClient client = await TcpAsync(h, transaction ? editor : viewer, ct).ConfigureAwait(false))
                        {
                            client.ReplyTimeout = TimeSpan.FromSeconds(5);
                            await client.SendAsync(body, ct).ConfigureAwait(false);
                            string reply;
                            try
                            {
                                reply = await client.ReadAsync(ct).ConfigureAwait(false);
                            }
                            catch (Exception e)
                            {
                                reply = e.GetType().Name + ": " + e.Message;
                            }

                            await JudgeAsync(h, admin, body, reply.Contains("-32600", StringComparison.Ordinal), reply, problems, ct).ConfigureAwait(false);
                        }
                    }
                }

                // The handshake itself.
                using (McpTcpTestClient client = await h.McpTcpAsync(false, ct).ConfigureAwait(false))
                {
                    string credentials = "{\"accessKey\":\"" + viewer.Credential.AccessKey + "\",\"AccessKey\":\"" + editor.Credential.AccessKey + "\",\"secretKey\":\"" + viewer.SecretKey + "\"}";
                    string reply = await client.CallAsync(WardenMcpHttpClient.Request(1, "warden/authenticate", credentials), "1", ct).ConfigureAwait(false);
                    if (!reply.Contains("-32600", StringComparison.Ordinal)) problems.Add("NOT REFUSED a handshake with two access keys -> " + reply);
                }

                Report(problems);
            }
        }

        private static async Task McpStreamSessionAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(o => o.McpHttp = true, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("json", ct).ConfigureAwait(false);
                WardenMcpHttpClient victim = h.Mcp(WardenHarness.Headers(await h.CredentialAsync(tenant.Id, "admin@json.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false)));
                Dictionary<string, string> viewer = WardenHarness.Headers(await h.CredentialAsync(tenant.Id, "viewer@json.example", BuiltInRoles.Viewer, null, ct).ConfigureAwait(false));
                Check.Equal(200, (await victim.InitializeAsync(ct).ConfigureAwait(false)).Status, "the victim initializes");
                Check.NotNull(victim.Session, "the victim's session");

                List<string> problems = new List<string>();
                Check.Equal(404, await StreamStatusAsync(h, viewer, "session=" + victim.Session, ct).ConfigureAwait(false), "another principal's session by its plain name");
                foreach (string name in new string[] { "%01session", "ses%C2%ADsion", "ses%00sion", "Session", "%73ession" })
                {
                    int status = await StreamStatusAsync(h, viewer, name + "=" + victim.Session, ct).ConfigureAwait(false);
                    if (status == 200) problems.Add("ATTACHED to another principal's session with ?" + name + "=");
                }

                // The victim's own stream still opens with the query parameter.
                Check.Equal(200, await StreamStatusAsync(h, victim.Headers, "session=" + victim.Session, ct).ConfigureAwait(false), "the owner opens its stream");
                Report(problems);
            }
        }

        private static async Task<int> StreamStatusAsync(WardenHarness h, Dictionary<string, string> headers, string query, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, h.McpUrl.Replace("/mcp", "/events", StringComparison.Ordinal) + "?" + query))
            {
                foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                request.Headers.TryAddWithoutValidation("Accept", "text/event-stream");
                using (HttpResponseMessage response = await h.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    return (int)response.StatusCode;
                }
            }
        }

        private static async Task DataKeptAsync(CancellationToken ct)
        {
            await using (WardenHarness h = await StartAsync(o =>
            {
                o.Websockets = true;
                o.McpHttp = true;
            }, ct).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("json", ct).ConfigureAwait(false);
                Dictionary<string, string> admin = await SeedAsync(h, tenant, ct).ConfigureAwait(false);

                // REST: container tags, and a JSON document passed as a string argument.
                WardenRestReply reply = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", admin, "{\"Name\":\"tagged\",\"Tags\":{\"team\":\"a\",\"Team\":\"b\"}}", ct).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "container tags that differ in case: " + reply);
                ExpectBoth(reply.Body, "the container's tags");
                reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/objects/enumerate", admin, "{\"Tags\":{\"team\":\"a\",\"Team\":\"b\"}}", ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "a tag filter that differs in case: " + reply);
                reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", admin, "{\"Key\":\"doc\",\"Command\":\"JSON.SET\",\"Arguments\":[\"$\",\"{\\\"team\\\":1,\\\"Team\\\":2}\"]}", ct).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "JSON.SET with a document whose keys differ in case: " + reply);

                await using (WardenWsClient ws = await h.WebsocketAsync(admin, ct).ConfigureAwait(false))
                {
                    string frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ContainerUpdateTags\",\"Container\":\"box\",\"Body\":{\"team\":\"a\",\"Team\":\"b\"}}", ct).ConfigureAwait(false);
                    Check.True(frame.Contains("\"StatusCode\":200", StringComparison.Ordinal), "WebSocket container tags: " + frame);
                    ExpectBoth(frame, "WebSocket container tags");
                    frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectWrite\",\"Container\":\"box\",\"Key\":\"meta\",\"Body\":{\"DataBase64\":\"aGk=\",\"Tags\":{\"team\":\"a\",\"Team\":\"b\"},\"Object\":{\"team\":1,\"nested\":{\"x\":1,\"X\":2},\"Team\":2}}}", ct).ConfigureAwait(false);
                    Check.True(frame.Contains("\"StatusCode\":201", StringComparison.Ordinal), "WebSocket object metadata: " + frame);
                    frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectReadMetadata\",\"Container\":\"box\",\"Key\":\"meta\"}", ct).ConfigureAwait(false);
                    ExpectBoth(frame, "WebSocket object metadata");
                    Check.True(frame.Contains("\"X\":2", StringComparison.Ordinal), "nested metadata kept: " + frame);
                    frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"ObjectWrite\",\"Container\":\"box\",\"Key\":\"json\",\"Body\":{\"ValueType\":\"Json\",\"Value\":{\"team\":1,\"Team\":2}}}", ct).ConfigureAwait(false);
                    Check.True(frame.Contains("\"StatusCode\":201", StringComparison.Ordinal), "WebSocket JSON value: " + frame);
                }

                WardenMcpHttpClient mcp = h.Mcp(admin);
                Check.Equal(200, (await mcp.InitializeAsync(ct).ConfigureAwait(false)).Status, "MCP initialize");
                reply = await mcp.CallAsync("pepperx_container_update_tags", "{\"container\":\"box\",\"tags\":{\"team\":\"a\",\"Team\":\"b\"}}", ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(reply), "MCP container tags: " + reply);
                reply = await mcp.CallAsync("pepperx_object_write", "{\"container\":\"box\",\"key\":\"mcp\",\"dataBase64\":\"aGk=\",\"object\":{\"team\":1,\"Team\":2}}", ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(reply), "MCP object metadata: " + reply);
                reply = await mcp.CallAsync("pepperx_object_write", "{\"container\":\"box\",\"key\":\"mcpjson\",\"valueType\":\"Json\",\"value\":{\"team\":1,\"Team\":2}}", ct).ConfigureAwait(false);
                Check.False(WardenMcpHttpClient.Failed(reply), "MCP JSON value: " + reply);
            }
        }

        private static void ExpectBoth(string text, string what)
        {
            Check.True(text.Contains("\"team\"", StringComparison.Ordinal) && text.Contains("\"Team\"", StringComparison.Ordinal), what + " keep both keys: " + text);
        }

        private static List<string> McpBodies(bool transaction)
        {
            List<string> bodies = new List<string>();
            if (transaction)
            {
                bodies.Add(Call("pepperx_transaction", "{\"container\":\"box\",\"commands\":[{\"command\":\"DBSIZE\",\"Command\":\"FLUSHDB\"}]}"));
                bodies.Add(Call("pepperx_transaction", "{\"container\":\"box\",\"commands\":[{\"command\":\"FLUSHDB\",\"Command\":\"DBSIZE\"}]}"));
                bodies.Add(Call("pepperx_transaction", "{\"container\":\"box\",\"commands\":[{\"command\":\"FLUSHDB\"}],\"Commands\":[{\"command\":\"DBSIZE\"}]}"));
                bodies.Add(Call("pepperx_transaction", "{\"container\":\"box\",\"commands\":[{\"command\":\"DBSIZE\",\"command\":\"FLUSHDB\"}]}"));
                bodies.Add(Call("pepperx_transaction", "{\"container\":\"box\",\"commands\":[{\"command\":\"DBSIZE\"}],\"Commands\":[{\"command\":\"FLUSHDB\"}]}"));
                return bodies;
            }

            string get = "\"container\":\"box\",\"key\":\"ok\",\"command\":\"GET\"";
            bodies.Add(Call("pepperx_command", "{" + get + ",\"Command\":\"SET\",\"arguments\":[\"x\"]}"));
            bodies.Add(Call("pepperx_command", "{" + get + ",\"command\":\"SET\",\"arguments\":[\"x\"]}"));
            bodies.Add(Call("pepperx_command", "{" + get + ",\"\\u0063ommand\":\"SET\",\"arguments\":[\"x\"]}"));
            bodies.Add(Call("pepperx_command", "{\"container\":\"box\",\"key\":\"ok\",\"Command\":\"GET\",\"command\":\"SET\",\"arguments\":[\"x\"]}"));
            bodies.Add(Call("pepperx_command", "{\"container\":\"box\",\"key\":\"ok\",\"command\":\"SET\",\"Command\":\"GET\",\"arguments\":[\"x\"]}"));
            string remove = "{\"container\":\"box\",\"key\":\"ok\"}";
            bodies.Add("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"pepperx_object_read\",\"name\":\"pepperx_object_delete\",\"arguments\":" + remove + "}}");
            bodies.Add("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"pepperx_object_read\",\"Name\":\"pepperx_object_delete\",\"arguments\":" + remove + "}}");
            bodies.Add("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\",\"method\":\"tools/call\",\"params\":{\"name\":\"pepperx_object_delete\",\"arguments\":" + remove + "}}");
            bodies.Add("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\",\"Method\":\"tools/call\",\"params\":{\"name\":\"pepperx_object_delete\",\"arguments\":" + remove + "}}");
            bodies.Add("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"pepperx_object_read\",\"arguments\":" + remove + "},\"Params\":{\"name\":\"pepperx_object_delete\",\"arguments\":" + remove + "}}");
            return bodies;
        }

        private static string Call(string tool, string arguments)
        {
            return WardenMcpHttpClient.Request(7, "tools/call", "{\"name\":\"" + tool + "\",\"arguments\":" + arguments + "}");
        }

        private static async Task<McpTcpTestClient> TcpAsync(WardenHarness h, CredentialSecret secret, CancellationToken ct)
        {
            McpTcpTestClient client = await h.McpTcpAsync(false, ct).ConfigureAwait(false);
            string reply = await client.CallAsync(WardenMcpHttpClient.Request(1, "warden/authenticate", "{\"accessKey\":\"" + secret.Credential.AccessKey + "\",\"secretKey\":\"" + secret.SecretKey + "\"}"), "1", ct).ConfigureAwait(false);
            Check.True(reply.Contains("\"authenticated\":true", StringComparison.Ordinal), "warden/authenticate: " + reply);
            reply = await client.CallAsync(WardenMcpHttpClient.Request(2, "initialize", "{\"protocolVersion\":\"" + WardenMcpHttpClient.ProtocolVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"json\",\"version\":\"1.0.0\"}}"), "2", ct).ConfigureAwait(false);
            Check.True(reply.Contains("\"result\"", StringComparison.Ordinal), "initialize: " + reply);
            return client;
        }

        private static Task<WardenHarness> StartAsync(Action<WardenHarnessOptions> surfaces, CancellationToken ct)
        {
            // REST is always on: the test reads the stored value over it.
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            surfaces(options);
            return WardenHarness.StartAsync(options, ct);
        }

        private static async Task<Dictionary<string, string>> SeedAsync(WardenHarness h, Tenant tenant, CancellationToken ct)
        {
            Dictionary<string, string> admin = WardenHarness.Headers(await h.CredentialAsync(tenant.Id, "owner@json.example", BuiltInRoles.TenantAdmin, null, ct).ConfigureAwait(false));
            WardenRestReply reply = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", admin, "{\"Name\":\"box\"}", ct).ConfigureAwait(false);
            Check.Equal(201, reply.Status, "create box: " + reply);
            await RestoreAsync(h, admin, ct).ConfigureAwait(false);
            return admin;
        }

        private static async Task RestoreAsync(WardenHarness h, Dictionary<string, string> admin, CancellationToken ct)
        {
            WardenRestReply reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", admin, "{\"Key\":\"ok\",\"Command\":\"SET\",\"Arguments\":[\"" + _Original + "\"]}", ct).ConfigureAwait(false);
            Check.Equal(200, reply.Status, "store the original value: " + reply);
        }

        private static async Task JudgeAsync(WardenHarness h, Dictionary<string, string> admin, string sent, bool refused, string answer, List<string> problems, CancellationToken ct)
        {
            WardenRestReply stored = await h.RestAsync(HttpMethod.Get, "/v1.0/containers/box/object?key=ok", admin, null, ct).ConfigureAwait(false);
            if (stored.Status != 200 || stored.Body != _Original)
            {
                problems.Add("BREACHED by " + sent + " -> " + answer + "; stored now: " + stored.Status + " " + stored.Body);
                await RestoreAsync(h, admin, ct).ConfigureAwait(false);
            }
            else if (!refused)
            {
                problems.Add("NOT REFUSED AS EXPECTED " + sent + " -> " + answer);
            }
        }

        private static void Report(List<string> problems)
        {
            Check.True(problems.Count == 0, problems.Count + " problem(s):\n  " + String.Join("\n  ", problems));
        }
    }
}
