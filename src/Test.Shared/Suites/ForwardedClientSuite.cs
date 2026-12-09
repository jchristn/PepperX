namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Serialization;
    using PepperX.Core.Settings;
    using PepperX.Server.Api;
    using Touchstone.Core;

    /// <summary>
    /// Trusted forwarded client addresses on the HTTP listeners (REST, S3, WebSocket, MCP over HTTP): settings,
    /// validation, environment overrides, the <c>X-Forwarded-For</c> algorithm, request history, and analytics.
    /// </summary>
    public static class ForwardedClientSuite
    {
        private const string Suite = "ForwardedClient";
        private const string Header = "X-Forwarded-For";
        private static readonly List<string> _Loopback = new List<string> { "127.0.0.0/8", "::1" };

        /// <summary>
        /// Build the forwarded client suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: Suite,
                displayName: "Trusted forwarded client address (REST, S3, WebSocket, MCP over HTTP)",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(Suite, "SettingsDefaults", "No listener trusts a proxy by default, and the defaults validate", ct =>
                    {
                        PepperXSettings settings = new PepperXSettings();
                        Check.Equal(0, settings.Rest.TrustedProxies.Count, "Rest.TrustedProxies");
                        Check.Equal(0, settings.S3.TrustedProxies.Count, "S3.TrustedProxies");
                        Check.Equal(0, settings.Websocket.TrustedProxies.Count, "Websocket.TrustedProxies");
                        Check.Equal(0, settings.Mcp.HttpTrustedProxies.Count, "Mcp.HttpTrustedProxies");
                        settings.Rest.TrustedProxies = null!;
                        Check.NotNull(settings.Rest.TrustedProxies, "null becomes empty");
                        string? error;
                        Check.True(settings.Validate(out error), "defaults validate: " + error);
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "SettingsValidation", "A malformed entry on any HTTP listener is refused naming the field", ct =>
                    {
                        string? error;
                        PepperXSettings settings = new PepperXSettings();
                        settings.Rest.TrustedProxies = new List<string> { "172.16.0.0/12", "10.0.0.5", "fd00::/8", "::1" };
                        settings.S3.TrustedProxies = new List<string> { "192.168.0.0/16" };
                        settings.Websocket.TrustedProxies = new List<string> { "2001:db8::/32" };
                        settings.Mcp.HttpTrustedProxies = new List<string> { "127.0.0.1" };
                        Check.True(settings.Validate(out error), "valid entries: " + error);

                        Dictionary<string, Action<PepperXSettings>> bad = new Dictionary<string, Action<PepperXSettings>>
                        {
                            { "Rest.TrustedProxies", s => s.Rest.TrustedProxies.Add("switchboard") },
                            { "S3.TrustedProxies", s => s.S3.TrustedProxies.Add("10.0.0.0/33") },
                            { "Websocket.TrustedProxies", s => s.Websocket.TrustedProxies.Add("fd00::/129") },
                            { "Mcp.HttpTrustedProxies", s => s.Mcp.HttpTrustedProxies.Add("10.0.0.0/x") }
                        };
                        foreach (KeyValuePair<string, Action<PepperXSettings>> entry in bad)
                        {
                            PepperXSettings broken = new PepperXSettings();
                            entry.Value(broken);
                            Check.False(broken.Validate(out error), entry.Key + " refused");
                            Check.True(error!.Contains(entry.Key, StringComparison.Ordinal), "names " + entry.Key + ": " + error);
                        }

                        settings = new PepperXSettings();
                        settings.Resp.ProxyProtocol.TrustedProxies = new List<string> { "switchboard" };
                        Check.False(settings.Validate(out error), "the shared check still guards PROXY protocol entries");
                        Check.True(error!.Contains("Resp.ProxyProtocol.TrustedProxies", StringComparison.Ordinal), error);
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "SettingsJson", "The settings file round-trips every TrustedProxies list", ct =>
                    {
                        PepperXSettings settings = new PepperXSettings();
                        settings.Rest.TrustedProxies = new List<string> { "172.16.0.0/12" };
                        settings.S3.TrustedProxies = new List<string> { "10.0.0.0/8" };
                        settings.Websocket.TrustedProxies = new List<string> { "fd00::/8" };
                        settings.Mcp.HttpTrustedProxies = new List<string> { "192.168.1.10" };
                        PepperXSerializer serializer = new PepperXSerializer();
                        string json = serializer.SerializeJson(settings, true) ?? "{}";
                        PepperXSettings back = serializer.DeserializeJson<PepperXSettings>(json)!;
                        Check.Equal("172.16.0.0/12", back.Rest.TrustedProxies.Single(), "Rest");
                        Check.Equal("10.0.0.0/8", back.S3.TrustedProxies.Single(), "S3");
                        Check.Equal("fd00::/8", back.Websocket.TrustedProxies.Single(), "Websocket");
                        Check.Equal("192.168.1.10", back.Mcp.HttpTrustedProxies.Single(), "Mcp");

                        PepperXSettings fromOld = serializer.DeserializeJson<PepperXSettings>("{\"Rest\":{\"Port\":8000}}")!;
                        Check.Equal(0, fromOld.Rest.TrustedProxies.Count, "a file without the setting trusts no one");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "EnvironmentOverrides", "PEPPERX_*_TRUSTED_PROXIES set each list from a comma-separated value", ct =>
                    {
                        string[] names = new string[] { "PEPPERX_REST_TRUSTED_PROXIES", "PEPPERX_S3_TRUSTED_PROXIES", "PEPPERX_WS_TRUSTED_PROXIES", "PEPPERX_MCP_HTTP_TRUSTED_PROXIES" };
                        Dictionary<string, string?> prior = new Dictionary<string, string?>();
                        foreach (string name in names) prior[name] = Environment.GetEnvironmentVariable(name);
                        try
                        {
                            foreach (string name in names) Environment.SetEnvironmentVariable(name, null);
                            PepperXSettings untouched = new PepperXSettings();
                            untouched.Rest.TrustedProxies = new List<string> { "10.0.0.1" };
                            SettingsManager.ApplyEnvironmentOverrides(untouched);
                            Check.Equal("10.0.0.1", untouched.Rest.TrustedProxies.Single(), "unset leaves the file value");

                            Environment.SetEnvironmentVariable("PEPPERX_REST_TRUSTED_PROXIES", "172.16.0.0/12, 10.0.0.0/8");
                            Environment.SetEnvironmentVariable("PEPPERX_S3_TRUSTED_PROXIES", "192.168.0.0/16");
                            Environment.SetEnvironmentVariable("PEPPERX_WS_TRUSTED_PROXIES", "fd00::/8");
                            Environment.SetEnvironmentVariable("PEPPERX_MCP_HTTP_TRUSTED_PROXIES", "127.0.0.1,::1");
                            PepperXSettings settings = new PepperXSettings();
                            SettingsManager.ApplyEnvironmentOverrides(settings);
                            Check.Equal("172.16.0.0/12,10.0.0.0/8", String.Join(",", settings.Rest.TrustedProxies), "Rest");
                            Check.Equal("192.168.0.0/16", String.Join(",", settings.S3.TrustedProxies), "S3");
                            Check.Equal("fd00::/8", String.Join(",", settings.Websocket.TrustedProxies), "Websocket");
                            Check.Equal("127.0.0.1,::1", String.Join(",", settings.Mcp.HttpTrustedProxies), "Mcp");
                            Check.Equal(0, settings.Resp.ProxyProtocol.TrustedProxies.Count, "RESP untouched");
                        }
                        finally
                        {
                            foreach (string name in names) Environment.SetEnvironmentVariable(name, prior[name]);
                        }

                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "ResolverDefault", "With no trusted proxies the header is never read", ct =>
                    {
                        string? client;
                        Check.False(ForwardedClientResolver.None.Enabled, "None is off");
                        Check.False(ForwardedClientResolver.None.TryResolve("127.0.0.1", "203.0.113.7", out client), "None ignores the header");
                        Check.Equal("127.0.0.1", ForwardedClientResolver.None.Resolve("127.0.0.1", "203.0.113.7"), "peer kept");
                        ForwardedClientResolver empty = new ForwardedClientResolver(new List<string> { " ", "" });
                        Check.False(empty.Enabled, "blank entries trust no one");
                        Check.False(empty.TryResolve("127.0.0.1", "203.0.113.7", out client), "blank list ignores the header");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "ResolverAlgorithm", "Right-most untrusted entry from a trusted peer; the header is ignored from anyone else", ct =>
                    {
                        ForwardedClientResolver resolver = new ForwardedClientResolver(new List<string> { "127.0.0.1", "10.0.0.0/8", "fd00::/8" });
                        Check.True(resolver.Enabled, "enabled");
                        Check.Equal("127.0.0.1", resolver.Resolve("127.0.0.1", null), "no header keeps the peer");
                        Check.Equal("127.0.0.1", resolver.Resolve("127.0.0.1", "  "), "blank header keeps the peer");
                        Check.Equal("192.0.2.1", resolver.Resolve("192.0.2.1", "203.0.113.7"), "untrusted peer: header ignored");
                        Check.Equal("127.0.0.2", resolver.Resolve("127.0.0.2", "203.0.113.7"), "a single trusted address is not a range");
                        Check.Equal("203.0.113.7", resolver.Resolve("127.0.0.1", "203.0.113.7"), "one hop");
                        Check.Equal("203.0.113.7", resolver.Resolve("127.0.0.1", "198.51.100.9, 203.0.113.7, 10.1.2.3"), "right-most untrusted, spoofed left part ignored");
                        Check.Equal("10.0.0.1", resolver.Resolve("127.0.0.1", "10.0.0.1, 10.0.0.2"), "every hop trusted: the left-most");
                        Check.Equal("10.0.0.2", resolver.Resolve("127.0.0.1", "203.0.113.7, unknown, 10.0.0.2"), "reading stops at a malformed hop");
                        Check.Equal("127.0.0.1", resolver.Resolve("127.0.0.1", "203.0.113.7, unknown"), "a malformed right-most hop keeps the peer");
                        Check.Equal("203.0.113.7", resolver.Resolve("127.0.0.1", "203.0.113.7:4567"), "IPv4 with a port");
                        Check.Equal("2001:db8::7", resolver.Resolve("127.0.0.1", "[2001:db8::7]:443"), "bracketed IPv6 with a port");
                        Check.Equal("2001:db8::7", resolver.Resolve("fd00::1", "2001:db8::7"), "IPv6 peer in an IPv6 range");
                        Check.Equal("203.0.113.7", resolver.Resolve("::ffff:127.0.0.1", "203.0.113.7"), "IPv4-mapped peer matches the IPv4 entry");
                        Check.Equal("203.0.113.7", resolver.Resolve("127.0.0.1", "::ffff:203.0.113.7"), "IPv4-mapped hop reported as IPv4");
                        Check.Equal("not-an-address", resolver.Resolve("not-an-address", "203.0.113.7"), "unparseable peer: header ignored");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(Suite, "RestHistoryTrusted", "Request history records the forwarded client of a request from a trusted proxy", async ct =>
                    {
                        await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, false, s =>
                        {
                            s.Rest.TrustedProxies = new List<string>(_Loopback);
                        }, ct))
                        {
                            string one = await SendRestAsync(server, "203.0.113.7", ct);
                            string chain = await SendRestAsync(server, "198.51.100.9, 203.0.113.8, 127.0.0.5", ct);
                            string none = await SendRestAsync(server, null, ct);
                            Check.Equal("203.0.113.7", await SourceIpAsync(server, one, ct), "one hop");
                            Check.Equal("203.0.113.8", await SourceIpAsync(server, chain, ct), "right-most untrusted hop");
                            string direct = await SourceIpAsync(server, none, ct);
                            Check.True(direct == "127.0.0.1" || direct == "::1", "no header keeps the peer: " + direct);
                        }
                    }),

                    new TestCaseDescriptor(Suite, "RestHistoryDefault", "With no TrustedProxies request history ignores X-Forwarded-For, as before", async ct =>
                    {
                        await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, false, null, ct))
                        {
                            string marker = await SendRestAsync(server, "203.0.113.7", ct);
                            string source = await SourceIpAsync(server, marker, ct);
                            Check.True(source == "127.0.0.1" || source == "::1", "the peer address: " + source);
                        }
                    }),

                    new TestCaseDescriptor(Suite, "RestHistoryUntrustedPeer", "A peer outside TrustedProxies cannot claim another address", async ct =>
                    {
                        await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, false, s =>
                        {
                            s.Rest.TrustedProxies = new List<string> { "10.0.0.0/8" };
                        }, ct))
                        {
                            string marker = await SendRestAsync(server, "203.0.113.7", ct);
                            string source = await SourceIpAsync(server, marker, ct);
                            Check.True(source == "127.0.0.1" || source == "::1", "the peer address: " + source);
                        }
                    }),

                    new TestCaseDescriptor(Suite, "AnalyticsSlowRequests", "Slow requests on REST, S3, WebSocket, and MCP over HTTP carry the forwarded client", async ct =>
                    {
                        await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, true, false, true, true, s =>
                        {
                            s.Analytics.Enabled = true;
                            s.Analytics.CaptureClients = true;
                            s.Analytics.SlowRequestThresholdMs = 1;
                            s.Analytics.SlowRequestMaxPerMinute = 10000;
                            s.Rest.TrustedProxies = new List<string>(_Loopback);
                            s.S3.TrustedProxies = new List<string>(_Loopback);
                            s.Websocket.TrustedProxies = new List<string>(_Loopback);
                            s.Mcp.HttpTrustedProxies = new List<string>(_Loopback);
                        }, ct))
                        {
                            string container = DbTest.NewContainerName();
                            using (HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + container + "\"}"), ct))
                            {
                                Check.True(created.IsSuccessStatusCode, "container created: " + (int)created.StatusCode);
                            }

                            byte[] payload = new byte[1024 * 1024];
                            Random.Shared.NextBytes(payload);
                            string payloadBase64 = Convert.ToBase64String(payload);
                            Dictionary<string, string> expected = new Dictionary<string, string>
                            {
                                { "Rest", "198.51.100.2" },
                                { "S3", "198.51.100.3" },
                                { "Websocket", "198.51.100.4" },
                                { "McpHttp", "198.51.100.5" }
                            };

                            using (HttpClient s3 = new HttpClient { BaseAddress = new Uri(server.S3ServiceUrl!) })
                            using (HttpClient mcp = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + server.McpHttpPort) })
                            using (ClientWebSocket ws = new ClientWebSocket())
                            {
                                ws.Options.SetRequestHeader(Header, expected["Websocket"] + ", 127.0.0.1");
                                await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct);

                                HashSet<string> seen = new HashSet<string>();
                                for (int round = 0; round < 40 && seen.Count < expected.Count; round++)
                                {
                                    string key = "fwd-" + round;
                                    using (HttpRequestMessage rest = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + container + "/object?key=" + key))
                                    {
                                        rest.Headers.TryAddWithoutValidation(Header, expected["Rest"]);
                                        rest.Content = new ByteArrayContent(payload);
                                        using (HttpResponseMessage response = await server.Client.SendAsync(rest, ct)) { }
                                    }

                                    using (HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, "/" + container + "/s3-" + key))
                                    {
                                        put.Headers.TryAddWithoutValidation(Header, expected["S3"]);
                                        put.Content = new ByteArrayContent(payload);
                                        using (HttpResponseMessage response = await s3.SendAsync(put, ct)) { }
                                    }

                                    string wsRequest = "{\"RequestId\":\"" + key + "\",\"Operation\":\"ObjectWrite\",\"Container\":\"" + container + "\",\"Key\":\"ws-" + key
                                        + "\",\"Body\":{\"ContentType\":\"application/octet-stream\",\"DataBase64\":\"" + payloadBase64 + "\"}}";
                                    await ws.SendAsync(Encoding.UTF8.GetBytes(wsRequest), WebSocketMessageType.Text, true, ct);
                                    await ReceiveAsync(ws, ct);

                                    await CallMcpAsync(mcp, expected["McpHttp"], "pepperx_object_write",
                                        "{\"container\":\"" + container + "\",\"key\":\"mcp-" + key + "\",\"dataBase64\":\"" + payloadBase64 + "\"}", ct);

                                    JsonElement slow = await AnalyticsTestApi.ViewAsync(server, "slow-requests?range=hour&limit=1000", ct);
                                    foreach (JsonElement e in slow.GetProperty("Entries").EnumerateArray())
                                    {
                                        string? protocol = e.GetProperty("Protocol").GetString();
                                        JsonElement client;
                                        if (protocol == null || !expected.ContainsKey(protocol)) continue;
                                        if (!e.TryGetProperty("Client", out client) || client.ValueKind != JsonValueKind.String) continue;
                                        string? text = client.GetString();
                                        Check.False(text != null && text.StartsWith("198.51.100.", StringComparison.Ordinal) && text != expected[protocol],
                                            protocol + " never shows another surface's address: " + text);
                                        if (text == expected[protocol]) seen.Add(protocol);
                                    }
                                }

                                foreach (string protocol in expected.Keys)
                                {
                                    Check.True(seen.Contains(protocol), protocol + " slow request shows " + expected[protocol] + "; seen: " + String.Join(", ", seen));
                                }
                            }
                        }
                    }),
                });
        }

        private static StringContent Json(string json)
        {
            return new StringContent(json, Encoding.UTF8, "application/json");
        }

        private static async Task<string> SendRestAsync(RestTestServer server, string? forwardedFor, CancellationToken ct)
        {
            string marker = "fwd-" + Guid.NewGuid().ToString("N");
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "/v1.0/containers/" + marker))
            {
                if (forwardedFor != null) request.Headers.TryAddWithoutValidation(Header, forwardedFor);
                using (HttpResponseMessage response = await server.Client.SendAsync(request, ct)) { }
            }

            return marker;
        }

        private static async Task<string> SourceIpAsync(RestTestServer server, string marker, CancellationToken ct)
        {
            string? source = null;
            bool found = await TestWait.UntilAsync(async () =>
            {
                JsonElement page = await AnalyticsTestApi.GetJsonAsync(server, "/v1.0/api/request-history?pathContains=" + marker, 200, ct);
                foreach (JsonElement entry in Entries(page))
                {
                    JsonElement ip;
                    if (entry.TryGetProperty("SourceIp", out ip) && ip.ValueKind == JsonValueKind.String)
                    {
                        source = ip.GetString();
                        return true;
                    }
                }

                return false;
            }, ct);
            Check.True(found, "request history has the request " + marker);
            return source ?? String.Empty;
        }

        private static IEnumerable<JsonElement> Entries(JsonElement page)
        {
            JsonElement objects;
            if (page.ValueKind == JsonValueKind.Array) return page.EnumerateArray().ToList();
            if (page.TryGetProperty("Objects", out objects) && objects.ValueKind == JsonValueKind.Array) return objects.EnumerateArray().ToList();
            if (page.TryGetProperty("Entries", out objects) && objects.ValueKind == JsonValueKind.Array) return objects.EnumerateArray().ToList();
            return new List<JsonElement>();
        }

        private static async Task ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
        {
            byte[] buffer = new byte[65536];
            WebSocketReceiveResult result;
            do
            {
                result = await ws.ReceiveAsync(buffer, ct);
            }
            while (!result.EndOfMessage);
        }

        private static async Task CallMcpAsync(HttpClient http, string forwardedFor, string tool, string argumentsJson, CancellationToken ct)
        {
            // A stateless (2026-07-28) call: no session, its revision and client in params._meta.
            string version = "2026-07-28";
            string payload = "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + argumentsJson
                + ",\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"" + version + "\",\"io.modelcontextprotocol/clientCapabilities\":{},"
                + "\"io.modelcontextprotocol/clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}}";
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/mcp"))
            {
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", version);
                request.Headers.TryAddWithoutValidation("Mcp-Method", "tools/call");
                request.Headers.TryAddWithoutValidation("Mcp-Name", tool);
                request.Headers.TryAddWithoutValidation(Header, forwardedFor);
                using (HttpResponseMessage response = await http.SendAsync(request, ct))
                {
                    string text = await response.Content.ReadAsStringAsync(ct);
                    Check.True(response.IsSuccessStatusCode, "MCP " + tool + ": " + (int)response.StatusCode + " " + (text.Length > 300 ? text.Substring(0, 300) : text));
                }
            }
        }
    }
}
