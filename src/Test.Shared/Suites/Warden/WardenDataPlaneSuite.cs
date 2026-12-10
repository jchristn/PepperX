namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core;
    using Switchboard.Core.Models;
    using SyslogLogging;
    using Touchstone.Core;

    /// <summary>
    /// W14.1: the embedded Switchboard data plane. The configuration built from Warden settings, a full start with
    /// every surface on its own port, token routes on the REST port, and fail-closed answers from surfaces whose
    /// handlers are not built yet.
    /// </summary>
    public static class WardenDataPlaneSuite
    {
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "WardenDataPlane",
                displayName: "Warden data plane",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenDataPlane", "Configuration", "Listeners, origins, endpoints, and handler keys follow the settings", _ => ConfigurationAsync()),
                    new TestCaseDescriptor("WardenDataPlane", "Apply", "Origin and endpoint changes apply live; listener changes are restart-required", _ => ApplyAsync()),
                    new TestCaseDescriptor("WardenDataPlane", "ReadyNeedsHealthyNode", "Readiness requires Switchboard to see a healthy node, not only Warden's own probe", _ => ReadyNeedsHealthyNodeAsync()),
                    new TestCaseDescriptor("WardenDataPlane", "EndToEnd", "Every surface listens; token routes answer on REST; RESP answers pre-auth; the REST surface refuses anonymous requests; unbuilt surfaces fail closed", _ => EndToEndAsync())
                });
        }

        private static Task ConfigurationAsync()
        {
            WardenSettings settings = new WardenSettings();
            settings.Backend.NodeHostname = "node.internal";
            settings.DataPlane.Rest.TrustedProxies = new List<string> { "10.0.0.0/8" };
            settings.DataPlane.S3.TrustedProxies = new List<string> { "10.0.0.0/8", "192.168.1.1" };
            settings.DataPlane.Resp.AcceptProxyProtocol = true;
            settings.DataPlane.Resp.TrustedProxies = new List<string> { "172.16.0.1" };
            settings.DataPlane.McpTcp.Enabled = false;
            settings.Backend.ConnectTimeoutMs = 1500;

            SwitchboardSettings sb = SwitchboardSettingsBuilder.Settings(settings);
            Check.Equal(4, sb.Listeners.Http.Count, "four HTTP listeners");
            Check.Equal(1, sb.Listeners.Tcp.Count, "one TCP listener (MCP over TCP disabled)");
            Check.Equal(DataPlaneIds.RespListener, sb.Listeners.Tcp[0].Id, "RESP listener");
            Check.Equal(TcpAcceptProxyProtocolEnum.V2, sb.Listeners.Tcp[0].AcceptProxyProtocol, "inbound PROXY v2 on RESP");
            Check.Equal(2, sb.Forwarding.TrustedProxies.Count, "HTTP trusted proxies merged without duplicates");
            Check.False(sb.Management.Enable, "Switchboard management API off");
            Check.False(sb.RequestHistory.Enable || sb.TcpSessionHistory.Enable || sb.ManagementHistory.Enable || sb.Analytics.Enable, "history and analytics off");
            Check.Equal(":memory:", sb.Database.Filename, "in-memory store");

            SwitchboardConfiguration config = SwitchboardSettingsBuilder.Configuration(settings);
            Check.Equal(4, config.Endpoints.Count, "four HTTP endpoints");
            Check.Equal(1, config.TcpEndpoints.Count, "one TCP endpoint");
            Check.Equal(5, config.Origins.Count, "five origins");
            foreach (OriginServer origin in config.Origins)
            {
                Check.Equal("node.internal", origin.Hostname, origin.Identifier + " host");
                Check.True(origin.Connection.ExpandAddresses, origin.Identifier + " expands addresses");
                if (origin.Type == OriginTypeEnum.Tcp) Check.Equal(10000, origin.MaxParallelRequests, origin.Identifier + " connection limit per node");
                else Check.Equal(256, origin.MaxParallelRequests, origin.Identifier + " request limit per node");
                if (origin.Identifier == DataPlaneIds.RestOrigin) Check.Equal(null, origin.HealthFrom, "REST origin checks itself");
                else Check.Equal(DataPlaneIds.RestOrigin, origin.HealthFrom, origin.Identifier + " health from REST");
            }

            foreach (ApiEndpoint endpoint in config.Endpoints)
            {
                Check.True(endpoint.Hooks.DecisionHandler != null && endpoint.Hooks.DecisionHandler.StartsWith("warden.", StringComparison.Ordinal), endpoint.Identifier + " has a Warden handler");
                Check.Equal(1, endpoint.Listeners.Count, endpoint.Identifier + " bound to one listener");
                Check.False(endpoint.Cache.Enabled, endpoint.Identifier + " response cache off");
                Check.Equal(1500, endpoint.Timeouts.ConnectTimeoutMs, endpoint.Identifier + " connect timeout (a stopped node fails fast and is retried)");
                bool objects = endpoint.Identifier == DataPlaneIds.RestEndpoint || endpoint.Identifier == DataPlaneIds.S3Endpoint;
                if (objects) Check.Equal(0L, endpoint.MaxRequestBodySize, endpoint.Identifier + " has no body limit of its own (the node enforces Storage.MaxObjectBytes)");
            }

            Check.Equal(1500, config.TcpEndpoints[0].ConnectTimeoutMs, "TCP connect timeout");
            Check.Equal(2000, new WardenSettings().Backend.ConnectTimeoutMs, "default connect timeout");

            Check.Equal(TcpProxyProtocolEnum.V2, config.TcpEndpoints[0].ProxyProtocol, "outbound PROXY v2 to the node");
            Check.Equal(DataPlaneIds.RespHandler, config.TcpEndpoints[0].Handler, "RESP handler key");

            WardenSettings none = new WardenSettings();
            none.DataPlane.Rest.Enabled = false;
            none.DataPlane.S3.Enabled = false;
            none.DataPlane.Websockets.Enabled = false;
            none.DataPlane.McpHttp.Enabled = false;
            none.DataPlane.McpTcp.Enabled = false;
            none.DataPlane.Resp.Enabled = false;
            Check.False(SwitchboardSettingsBuilder.AnyEnabled(none), "no listener enabled");
            return Task.CompletedTask;
        }

        private static async Task EndToEndAsync()
        {
            using (FakeNode node = new FakeNode())
            using (HttpClient http = new HttpClient())
            {
                WardenSettings settings = NewSettings(node.Port);
                LoggingModule logging = new LoggingModule();
                logging.Settings.EnableConsole = false;

                using (CancellationTokenSource cts = new CancellationTokenSource())
                using (WardenServer server = new WardenServer(settings, logging))
                {
                    TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    server.Started += (s, e) => started.TrySetResult(true);
                    Task run = server.RunAsync(cts.Token);
                    await Task.WhenAny(started.Task, run, Task.Delay(20000)).ConfigureAwait(false);
                    if (run.IsFaulted) throw run.Exception!.GetBaseException();
                    Check.True(started.Task.IsCompleted, "server started");
                    Check.NotNull(server.DataPlane, "data plane started");

                    Administrator admin = new Administrator();
                    admin.FirstName = "Data";
                    admin.LastName = "Plane";
                    admin.Email = "dp@example.com";
                    await new AdministratorService(server.Database!, new IdentityOptions { PasswordIterations = 1000 }).CreateAsync(admin, "correct horse battery").ConfigureAwait(false);

                    string rest = "http://127.0.0.1:" + settings.DataPlane.Rest.Port;
                    string token;
                    using (HttpRequestMessage issue = new HttpRequestMessage(HttpMethod.Post, rest + "/v1.0/token"))
                    {
                        issue.Headers.Add("x-email", "dp@example.com");
                        issue.Headers.Add("x-password", "correct horse battery");
                        using (HttpResponseMessage response = await http.SendAsync(issue).ConfigureAwait(false))
                        {
                            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            Check.Equal(200, (int)response.StatusCode, "token issued on the REST data port: " + body);
                            using (JsonDocument doc = JsonDocument.Parse(body))
                            {
                                token = doc.RootElement.GetProperty("token").GetString() ?? String.Empty;
                            }

                            Check.True(token.StartsWith(TokenCodec.Prefix, StringComparison.Ordinal), "token shape");
                        }
                    }

                    using (HttpRequestMessage whoami = new HttpRequestMessage(HttpMethod.Get, rest + "/v1.0/whoami"))
                    {
                        whoami.Headers.Add("Authorization", "Bearer " + token);
                        using (HttpResponseMessage response = await http.SendAsync(whoami).ConfigureAwait(false))
                        {
                            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            Check.Equal(200, (int)response.StatusCode, "whoami on the data port: " + body);
                            Check.True(body.Contains("dp@example.com", StringComparison.Ordinal), "whoami names the administrator");
                            Check.True(body.Contains("\"fullAccess\":true", StringComparison.Ordinal), "whoami reports full access for an administrator");
                        }
                    }

                    string management = "http://127.0.0.1:" + settings.Management.Port;
                    using (HttpRequestMessage details = new HttpRequestMessage(HttpMethod.Get, management + "/v1.0/token/details"))
                    {
                        details.Headers.Add("x-token", token);
                        using (HttpResponseMessage response = await http.SendAsync(details).ConfigureAwait(false))
                        {
                            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            Check.Equal(200, (int)response.StatusCode, "the same token works on the management port");
                            Check.True(body.Contains("\"fullAccess\":true", StringComparison.Ordinal), "token/details agrees with whoami on full access for an administrator: " + body);
                        }
                    }

                    using (HttpRequestMessage history = new HttpRequestMessage(HttpMethod.Get, management + "/v1.0/api/request-history"))
                    {
                        history.Headers.Add("x-token", token);
                        using (HttpResponseMessage response = await http.SendAsync(history).ConfigureAwait(false))
                        {
                            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            Check.Equal(200, (int)response.StatusCode, "management routes see the authenticated caller: " + body);
                        }
                    }

                    using (HttpResponseMessage anonymous = await http.GetAsync(management + "/v1.0/api/request-history").ConfigureAwait(false))
                    {
                        Check.Equal(401, (int)anonymous.StatusCode, "anonymous management route refused");
                    }

                    using (HttpResponseMessage health = await http.GetAsync(rest + "/v1.0/api/health").ConfigureAwait(false))
                    {
                        Check.Equal(200, (int)health.StatusCode, "liveness on the REST data port");
                    }

                    using (HttpResponseMessage ready = await http.GetAsync(rest + "/v1.0/api/ready").ConfigureAwait(false))
                    {
                        string body = await ready.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Check.True(body.Contains("\"checks\"", StringComparison.OrdinalIgnoreCase), "readiness report on the REST data port: " + body);
                    }

                    using (HttpResponseMessage bad = await http.GetAsync(rest + "/v1.0/token").ConfigureAwait(false))
                    {
                        Check.Equal(401, (int)bad.StatusCode, "token validation without a token");
                    }

                    using (HttpResponseMessage anonymous = await http.GetAsync(rest + "/v1.0/containers").ConfigureAwait(false))
                    {
                        int status = (int)anonymous.StatusCode;
                        Check.True(status == 401 || status == 403, "the REST surface (W8) refuses an anonymous request: " + status);
                    }

                    // CORS on the answers Warden builds itself, from Management.CorsOrigins, like the management port.
                    Check.Equal("*", await AllowOriginAsync(http, HttpMethod.Get, rest + "/v1.0/containers", "http://127.0.0.1:5173").ConfigureAwait(false), "a refusal carries CORS (any origin by default)");
                    Check.Equal("*", await AllowOriginAsync(http, HttpMethod.Post, rest + "/v1.0/containers/enumerate", "http://127.0.0.1:5173").ConfigureAwait(false), "enumerate refusal carries CORS");
                    Check.Equal("*", await AllowOriginAsync(http, HttpMethod.Get, rest + "/v1.0/token", "http://127.0.0.1:5173").ConfigureAwait(false), "a token answer carries CORS");
                    settings.Management.CorsOrigins = new List<string> { "http://127.0.0.1:5173" };
                    Check.Equal("http://127.0.0.1:5173", await AllowOriginAsync(http, HttpMethod.Get, rest + "/v1.0/containers", "http://127.0.0.1:5173").ConfigureAwait(false), "an allowed origin is echoed");
                    Check.Equal(null, await AllowOriginAsync(http, HttpMethod.Get, rest + "/v1.0/containers", "http://127.0.0.1:6666").ConfigureAwait(false), "another origin gets no CORS header");
                    using (HttpRequestMessage preflight = new HttpRequestMessage(HttpMethod.Options, rest + "/v1.0/containers"))
                    {
                        preflight.Headers.Add("Origin", "http://127.0.0.1:5173");
                        preflight.Headers.Add("Access-Control-Request-Method", "GET");
                        using (HttpResponseMessage response = await http.SendAsync(preflight).ConfigureAwait(false))
                        {
                            Check.Equal(204, (int)response.StatusCode, "an allowed origin passes the data-plane preflight");
                            Check.Equal("http://127.0.0.1:5173", Header(response, "Access-Control-Allow-Origin"), "the preflight echoes the origin");
                        }
                    }

                    using (HttpRequestMessage preflight = new HttpRequestMessage(HttpMethod.Options, rest + "/v1.0/containers"))
                    {
                        preflight.Headers.Add("Origin", "http://127.0.0.1:6666");
                        preflight.Headers.Add("Access-Control-Request-Method", "GET");
                        using (HttpResponseMessage response = await http.SendAsync(preflight).ConfigureAwait(false))
                        {
                            Check.Equal(403, (int)response.StatusCode, "another origin fails the data-plane preflight");
                            Check.Equal(null, Header(response, "Access-Control-Allow-Origin"), "and gets no CORS header");
                        }
                    }

                    settings.Management.CorsOrigins = new List<string> { "*" };

                    using (HttpResponseMessage anonymous = await http.GetAsync("http://127.0.0.1:" + settings.DataPlane.S3.Port + "/").ConfigureAwait(false))
                    {
                        string body = await anonymous.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Check.Equal(403, (int)anonymous.StatusCode, "the S3 surface (W9, over the W7 namespace by default) refuses an anonymous request: " + body);
                        Check.True(body.Contains("<Code>AccessDenied</Code>", StringComparison.Ordinal), "S3 XML: " + body);
                    }

                    using (HttpResponseMessage plain = await http.GetAsync("http://127.0.0.1:" + settings.DataPlane.Websockets.Port + "/").ConfigureAwait(false))
                    {
                        Check.Equal(426, (int)plain.StatusCode, "the WebSocket surface (W11) takes upgrades only");
                    }

                    using (HttpResponseMessage anonymousMcp = await http.PostAsync("http://127.0.0.1:" + settings.DataPlane.McpHttp.Port + "/mcp", new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", System.Text.Encoding.UTF8, "application/json")).ConfigureAwait(false))
                    {
                        Check.Equal(401, (int)anonymousMcp.StatusCode, "the MCP over HTTP surface (W10) refuses an anonymous request");
                    }
                    await ExpectRespPreAuthAsync(settings.DataPlane.Resp.Port).ConfigureAwait(false);
                    await ExpectClosedAsync(settings.DataPlane.McpTcp.Port, "MCP over TCP").ConfigureAwait(false);

                    using (HttpResponseMessage ready = await http.GetAsync(management + "/v1.0/api/ready").ConfigureAwait(false))
                    {
                        string body = await ready.Content.ReadAsStringAsync().ConfigureAwait(false);
                        Check.True(body.Contains("\"name\":\"dataplane\"", StringComparison.Ordinal), "readiness reports the data plane: " + body);
                    }

                    cts.Cancel();
                    await Task.WhenAny(run, Task.Delay(20000)).ConfigureAwait(false);
                    Check.True(run.IsCompleted, "server stopped");
                    if (run.IsFaulted) throw run.Exception!.GetBaseException();
                    await ExpectRefusedAsync(settings.DataPlane.Rest.Port).ConfigureAwait(false);
                }
            }
        }

        private static async Task ReadyNeedsHealthyNodeAsync()
        {
            int deadPort = WardenTestPorts.Free();
            WardenSettings settings = NewSettings(deadPort);
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            using (CancellationTokenSource cts = new CancellationTokenSource())
            using (WardenServer server = new WardenServer(settings, logging))
            {
                TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                server.Started += (s, e) => started.TrySetResult(true);
                Task run = server.RunAsync(cts.Token);
                await Task.WhenAny(started.Task, Task.Delay(15000)).ConfigureAwait(false);
                Check.True(started.Task.IsCompleted, "server started");
                SwitchboardHost host = server.DataPlane!;
                ReadinessCheckResult result = await host.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                Check.False(result.Ready, "listening but no healthy node is not ready: " + result.Detail);

                using (FakeNode node = new FakeNode())
                {
                    settings.Backend.RestPort = node.Port;
                    settings.Backend.S3Port = node.Port;
                    settings.Backend.WebsocketsPort = node.Port;
                    settings.Backend.McpHttpPort = node.Port;
                    settings.Backend.McpTcpPort = node.Port;
                    settings.Backend.RespPort = node.Port;
                    await host.ApplyAsync(settings, CancellationToken.None).ConfigureAwait(false);
                    DateTime deadline = DateTime.UtcNow.AddSeconds(15);
                    do
                    {
                        result = await host.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                        if (result.Ready) break;
                        await Task.Delay(100).ConfigureAwait(false);
                    }
                    while (DateTime.UtcNow < deadline);

                    Check.True(result.Ready, "ready once Switchboard marks the node healthy: " + result.Detail);
                    Check.True((result.Detail ?? String.Empty).Contains("1 of 1", StringComparison.Ordinal), "detail counts healthy nodes: " + result.Detail);
                    foreach (OriginStatus origin in host.Daemon!.Origins.List())
                    {
                        Check.True(origin.Health.IsHealthy, "when ready, every enabled surface's origin has a healthy node (WebSocket included): " + origin.Identifier);
                    }
                }

                cts.Cancel();
                await Task.WhenAny(run, Task.Delay(20000)).ConfigureAwait(false);
            }
        }

        private static async Task ApplyAsync()
        {
            WardenSettings a = new WardenSettings();
            WardenSettings b = new WardenSettings();
            Check.Equal(0, SwitchboardHost.ListenerChanges(a, b).Count, "identical settings");
            b.DataPlane.Rest.Port = 9100;
            b.DataPlane.Resp.AcceptProxyProtocol = true;
            b.DataPlane.S3.TrustedProxies = new List<string> { "10.0.0.1" };
            b.DataPlane.Websockets.Enabled = false;
            List<string> changes = SwitchboardHost.ListenerChanges(a, b);
            Check.Equal(4, changes.Count, "four listener changes: " + String.Join(", ", changes));
            Check.True(changes.Contains("DataPlane.Rest.Port") && changes.Contains("DataPlane.Resp.AcceptProxyProtocol") && changes.Contains("DataPlane.S3.TrustedProxies") && changes.Contains("DataPlane.Websockets.Enabled"), "named changes");

            using (FakeNode node = new FakeNode())
            using (FakeNode other = new FakeNode())
            using (HttpClient http = new HttpClient())
            {
                WardenSettings settings = NewSettings(node.Port);
                LoggingModule logging = new LoggingModule();
                logging.Settings.EnableConsole = false;
                using (CancellationTokenSource cts = new CancellationTokenSource())
                using (WardenServer server = new WardenServer(settings, logging))
                {
                    TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    server.Started += (s, e) => started.TrySetResult(true);
                    Task run = server.RunAsync(cts.Token);
                    await Task.WhenAny(started.Task, run, Task.Delay(20000)).ConfigureAwait(false);
                    if (run.IsFaulted) throw run.Exception!.GetBaseException();
                    SwitchboardHost host = server.DataPlane!;

                    WardenSettings moved = NewSettings(other.Port);
                    moved.DataPlane = settings.DataPlane;
                    DataPlaneApplyResult live = await host.ApplyAsync(moved).ConfigureAwait(false);
                    Check.Equal(0, live.RestartRequired.Count, "a backend change needs no restart");
                    bool found = false;
                    foreach (OriginStatus status in host.Daemon!.Origins.List())
                    {
                        if (status.Identifier == DataPlaneIds.RestOrigin) found = status.Health.Port == other.Port;
                    }

                    Check.True(found, "the REST origin now points at the other node");

                    WardenSettings relisten = NewSettings(other.Port);
                    relisten.DataPlane = new DataPlaneSettings();
                    relisten.DataPlane.Rest = new ListenerSettings(WardenTestPorts.Free());
                    relisten.DataPlane.S3 = settings.DataPlane.S3;
                    relisten.DataPlane.Websockets = settings.DataPlane.Websockets;
                    relisten.DataPlane.McpHttp = settings.DataPlane.McpHttp;
                    relisten.DataPlane.McpTcp = settings.DataPlane.McpTcp;
                    relisten.DataPlane.Resp = settings.DataPlane.Resp;
                    DataPlaneApplyResult flagged = await host.ApplyAsync(relisten).ConfigureAwait(false);
                    Check.True(flagged.RestartRequired.Contains("DataPlane.Rest.Port"), "a port change is restart-required");
                    using (HttpResponseMessage response = await http.GetAsync("http://127.0.0.1:" + settings.DataPlane.Rest.Port + "/v1.0/token").ConfigureAwait(false))
                    {
                        Check.Equal(401, (int)response.StatusCode, "the original REST port still serves");
                    }

                    cts.Cancel();
                    await Task.WhenAny(run, Task.Delay(20000)).ConfigureAwait(false);
                }
            }
        }

        private static async Task ExpectUnavailableAsync(HttpClient http, string url)
        {
            using (HttpResponseMessage response = await http.GetAsync(url).ConfigureAwait(false))
            {
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                Check.Equal(503, (int)response.StatusCode, url + " fails closed: " + body);
                Check.True(body.Contains("SurfaceUnavailable", StringComparison.Ordinal), url + " says why");
            }
        }

        private static async Task ExpectClosedAsync(int port, string name)
        {
            using (TcpClient client = new TcpClient())
            {
                await client.ConnectAsync("127.0.0.1", port).ConfigureAwait(false);
                NetworkStream stream = client.GetStream();
                byte[] ping = System.Text.Encoding.ASCII.GetBytes("*1\r\n$4\r\nPING\r\n");
                try
                {
                    await stream.WriteAsync(ping).ConfigureAwait(false);
                    byte[] buffer = new byte[64];
                    using (CancellationTokenSource limit = new CancellationTokenSource(5000))
                    {
                        int read = await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
                        Check.Equal(0, read, name + " connection closed without an answer");
                    }
                }
                catch (System.IO.IOException)
                {
                }
            }
        }

        private static async Task ExpectRespPreAuthAsync(int port)
        {
            using (RespPushClient client = await RespPushClient.ConnectAsync(port, CancellationToken.None).ConfigureAwait(false))
            {
                Check.Equal("+PONG\r\n", await client.CommandAsync("PING").ConfigureAwait(false), "RESP answers PING before authentication");
                Check.True((await client.CommandAsync("GET", "k").ConfigureAwait(false)).StartsWith("-NOAUTH", StringComparison.Ordinal), "RESP refuses other commands before authentication");
            }
        }

        private static async Task ExpectRefusedAsync(int port)
        {
            using (TcpClient client = new TcpClient())
            {
                try
                {
                    await client.ConnectAsync("127.0.0.1", port).ConfigureAwait(false);
                }
                catch (SocketException)
                {
                    return;
                }
            }

            throw new Exception("Assertion failed: the REST data port still accepts after shutdown");
        }

        private static WardenSettings NewSettings(int nodePort)
        {
            WardenSettings settings = new WardenSettings();
            settings.Management.Port = WardenTestPorts.Free();
            settings.Backend.NodeHostname = "127.0.0.1";
            settings.Backend.RestPort = nodePort;
            settings.Backend.S3Port = nodePort;
            settings.Backend.WebsocketsPort = nodePort;
            settings.Backend.McpHttpPort = nodePort;
            settings.Backend.McpTcpPort = nodePort;
            settings.Backend.RespPort = nodePort;
            settings.Backend.HealthCheckTimeoutMs = 500;
            settings.DataPlane.Rest.Port = WardenTestPorts.Free();
            settings.DataPlane.S3.Port = WardenTestPorts.Free();
            settings.DataPlane.Websockets.Port = WardenTestPorts.Free();
            settings.DataPlane.McpHttp.Port = WardenTestPorts.Free();
            settings.DataPlane.McpTcp.Port = WardenTestPorts.Free();
            settings.DataPlane.Resp.Port = WardenTestPorts.Free();
            settings.Shutdown.ReadinessGraceMs = 0;
            settings.Security.AllowSecretsWithoutTls = true;
            settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
            settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
            settings.Logging.FileLogging = false;
            settings.SharedState.Enabled = false;
            settings.Logging.ConsoleLogging = false;
            settings.Database.Filename = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "warden-test", "dp-" + Guid.NewGuid().ToString("N") + ".db");
            return settings;
        }

        private static async Task<string?> AllowOriginAsync(HttpClient http, HttpMethod method, string url, string origin)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                request.Headers.Add("Origin", origin);
                using (HttpResponseMessage response = await http.SendAsync(request).ConfigureAwait(false))
                {
                    return Header(response, "Access-Control-Allow-Origin");
                }
            }
        }

        private static string? Header(HttpResponseMessage response, string name)
        {
            IEnumerable<string>? values;
            if (response.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            if (response.Content.Headers.TryGetValues(name, out values)) return String.Join(",", values);
            return null;
        }
    }
}
