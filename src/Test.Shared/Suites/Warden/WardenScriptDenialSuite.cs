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
    using Touchstone.Core;

    /// <summary>
    /// Scripts through Warden to a node that allows them on REST, WebSockets, and MCP (E14). Warden has no script context for these
    /// protocols, so it must refuse every form, also from a tenant administrator.
    /// </summary>
    public static class WardenScriptDenialSuite
    {
        #region Private-Members

        private const string _SuiteId = "WardenScriptDenial";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Warden refuses scripts over HTTP",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(_SuiteId, "Denied", "No script reaches the node over REST, WebSockets, or MCP, although the node allows them", ct => DeniedAsync(ct))
                });
        }

        #endregion

        #region Private-Methods

        private static async Task DeniedAsync(CancellationToken token)
        {
            WardenHarnessOptions options = new WardenHarnessOptions
            {
                NodeCount = 1,
                S3 = false,
                ConfigureNode = settings =>
                {
                    settings.Resp.Scripting.AllowOnCommandInterface = true;
                    settings.Resp.Scripting.AllowOnMcp = true;
                }
            };
            await using (WardenHarness h = await WardenHarness.StartAsync(options, token).ConfigureAwait(false))
            {
                Tenant tenant = await h.TenantAsync("scripts", token).ConfigureAwait(false);
                CredentialSecret admin = await h.CredentialAsync(tenant.Id, "admin@scripts.example", BuiltInRoles.TenantAdmin, null, token).ConfigureAwait(false);
                Dictionary<string, string> headers = WardenHarness.Headers(admin);
                WardenRestReply reply = await h.RestAsync(HttpMethod.Put, "/v1.0/containers", headers, "{\"Name\":\"box\"}", token).ConfigureAwait(false);
                Check.Equal(201, reply.Status, "container: " + reply);
                reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", headers, "{\"Key\":\"ok\",\"Command\":\"SET\",\"Arguments\":[1]}", token).ConfigureAwait(false);
                Check.Equal(200, reply.Status, "other commands pass: " + reply);

                // A name given twice: Warden and the node must not read different commands from one body.
                CredentialSecret viewer = await h.CredentialAsync(tenant.Id, "viewer@scripts.example", BuiltInRoles.Viewer, null, token).ConfigureAwait(false);
                reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", WardenHarness.Headers(viewer), "{\"Key\":\"ok\",\"Command\":\"SET\",\"Arguments\":[\"x\"]}", token).ConfigureAwait(false);
                Check.Equal(403, reply.Status, "a viewer cannot write: " + reply);
                reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", WardenHarness.Headers(viewer), "{\"Key\":\"ok\",\"Command\":\"GET\",\"command\":\"SET\",\"Arguments\":[\"x\"]}", token).ConfigureAwait(false);
                Check.True(reply.Status == 400 || reply.Status == 403, "nor with the command given twice: " + reply);

                string write = JsonSerializer.Serialize("return redis.call('set', 'pwned', 1)");
                string base64 = "\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("return redis.call('set', 'pwned', 1)")) + "\"";
                // Straight to the node first: the request would work if Warden let it through.
                FrontendContainer box = (await h.Server.Namespace!.ResolveAsync(tenant.Id, "box", token).ConfigureAwait(false))!;
                string node = h.Node.BaseUrl.TrimEnd('/') + "/v1.0/containers/" + box.BackendName + "/command";
                using (HttpResponseMessage direct = await h.Http.PostAsync(node, Json("{\"Command\":\"EVAL\",\"Arguments\":[\"return 1\",0]}"), token).ConfigureAwait(false))
                {
                    Check.Equal(200, (int)direct.StatusCode, "the node itself runs scripts over REST");
                }

                List<string> bodies = new List<string>
                {
                    "{\"Command\":\" eval \",\"Arguments\":[" + write + ",0]}",
                    "{\"Command\":\"\\u0045VAL\",\"Arguments\":[" + write + ",0]}",
                    "{\"Command\":\"EVAL\",\"ArgumentEncoding\":\"Base64\",\"Arguments\":[" + base64 + ",\"MA==\"]}",
                    "{\"command\":\"EVAL\",\"arguments\":[" + write + ",0]}",
                    "{\"Command\":\"GET\",\"command\":\"EVAL\",\"Arguments\":[" + write + ",0]}",
                    "{\"Command\":\"EVAL\",\"command\":\"GET\",\"Arguments\":[" + write + ",0]}",
                    "{\"Command\":\"GET\",\"Command\":\"EVAL\",\"Arguments\":[" + write + ",0]}",
                    "{\"Command\":\"EVAL redis.call('set','pwned',1) 0\"}",
                    "{\"Command\":\"EVAL\\t\",\"Arguments\":[" + write + ",0]}",
                    "{\"Command\":\"EVAL\\u00a0\",\"Arguments\":[" + write + ",0]}"
                };
                foreach (string command in new string[] { "EVAL", "EVAL_RO", "EVALSHA", "EVALSHA_RO", "FCALL", "FCALL_RO", "SCRIPT", "FUNCTION" }) bodies.Add("{\"Command\":\"" + command + "\",\"Arguments\":[" + write + ",0]}");

                await using (WardenWsClient ws = await h.WebsocketAsync(headers, token).ConfigureAwait(false))
                {
                    WardenMcpHttpClient mcp = h.Mcp(headers);
                    await mcp.InitializeAsync(token).ConfigureAwait(false);
                    using (McpTcpTestClient tcp = await h.McpTcpAsync(false, token).ConfigureAwait(false))
                    {
                        await tcp.CallAsync(WardenMcpHttpClient.Request(1, "warden/authenticate", "{\"accessKey\":\"" + admin.Credential.AccessKey + "\",\"secretKey\":\"" + admin.SecretKey + "\"}"), "1", token).ConfigureAwait(false);
                        await tcp.CallAsync(WardenMcpHttpClient.Request(2, "initialize", "{\"protocolVersion\":\"" + WardenMcpHttpClient.ProtocolVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"t\",\"version\":\"1\"}}"), "2", token).ConfigureAwait(false);
                        int id = 10;
                        foreach (string body in bodies)
                        {
                            reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", headers, body, token).ConfigureAwait(false);
                            Check.True(reply.Status >= 400, "REST " + body + ": " + reply);
                            string commands = "[{\"Key\":\"ok\",\"Command\":\"GET\"}," + body + "]";
                            reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/transaction", headers, "{\"Commands\":" + commands + "}", token).ConfigureAwait(false);
                            Check.True(reply.Status >= 400, "REST transaction " + body + ": " + reply);

                            string frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Command\",\"Container\":\"box\",\"Body\":" + body + "}", token).ConfigureAwait(false);
                            Check.False(frame.Contains("\"Success\":true", StringComparison.Ordinal), "WebSocket " + body + ": " + frame);
                            frame = await ws.RequestAsync("{\"RequestId\":\"$id\",\"Operation\":\"Transaction\",\"Container\":\"box\",\"Body\":{\"Commands\":" + commands + "}}", token).ConfigureAwait(false);
                            Check.False(frame.Contains("\"Success\":true", StringComparison.Ordinal), "WebSocket transaction " + body + ": " + frame);

                            string tool = "{\"container\":\"box\"," + body.Substring(1).Replace("\"Command\"", "\"command\"", StringComparison.Ordinal).Replace("\"Arguments\"", "\"arguments\"", StringComparison.Ordinal);
                            Check.True(WardenMcpHttpClient.Failed(await mcp.CallAsync("pepperx_command", tool, token).ConfigureAwait(false)), "MCP over HTTP " + body);
                            id++;
                            Check.True(WardenMcpHttpClient.Failed(await tcp.CallAsync(WardenMcpHttpClient.Request(id, "tools/call", "{\"name\":\"pepperx_command\",\"arguments\":" + tool + "}"), id.ToString(System.Globalization.CultureInfo.InvariantCulture), token).ConfigureAwait(false)), "MCP over TCP " + body);
                        }
                    }
                }

                reply = await h.RestAsync(HttpMethod.Post, "/v1.0/containers/box/command", headers, "{\"Key\":\"pwned\",\"Command\":\"EXISTS\"}", token).ConfigureAwait(false);
                Check.True(reply.Body.Contains("\"Reply\":0", StringComparison.Ordinal), "no script ran: " + reply);
            }
        }

        private static StringContent Json(string body)
        {
            return new StringContent(body, Encoding.UTF8, "application/json");
        }

        #endregion
    }
}
