namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Settings;
    using Test.Shared.Suites;
    using Touchstone.Core;

    /// <summary>
    /// Helpers of the analytics suites (M25-16): a server of the test's own with every protocol, REST, RESP,
    /// WebSocket, and MCP calls against it, and readers of the analytics responses.
    /// </summary>
    public static class AnalyticsTestApi
    {
        #region Public-Members

        /// <summary>
        /// The analytics routes' prefix.
        /// </summary>
        public const string Prefix = "/v1.0/admin/analytics/";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start a server with every protocol on the current target, every key sampled.
        /// </summary>
        /// <param name="configure">Optional settings change.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Server.</returns>
        public static Task<RestTestServer> StartAsync(Action<PepperXSettings>? configure, CancellationToken ct)
        {
            return StartAsync(TestTarget.Current, configure, ct);
        }

        /// <summary>
        /// Start a server with every protocol on a target, every key sampled.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="configure">Optional settings change.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Server.</returns>
        public static Task<RestTestServer> StartAsync(TestTargetEnum target, Action<PepperXSettings>? configure, CancellationToken ct)
        {
            return RestTestServer.StartAsync(target, true, true, true, true, s =>
            {
                s.Analytics.KeySampleRate = 1;
                configure?.Invoke(s);
            }, ct);
        }

        /// <summary>
        /// GET a path and parse the JSON body, checking the status.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="path">Path and query.</param>
        /// <param name="status">Expected status.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Body.</returns>
        public static async Task<JsonElement> GetJsonAsync(RestTestServer server, string path, int status, CancellationToken ct)
        {
            using (HttpResponseMessage response = await server.Client.GetAsync(path, ct).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, "GET " + path + ": " + Trim(text));
                using (JsonDocument doc = JsonDocument.Parse(text.Length == 0 ? "{}" : text))
                {
                    return doc.RootElement.Clone();
                }
            }
        }

        /// <summary>
        /// GET an analytics view (a path relative to <see cref="Prefix"/>), expecting 200.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="view">View and query, for example <c>series?range=hour</c>.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Body.</returns>
        public static Task<JsonElement> ViewAsync(RestTestServer server, string view, CancellationToken ct)
        {
            return GetJsonAsync(server, Prefix + view, 200, ct);
        }

        /// <summary>
        /// Send a request and return the status and body.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="method">Method.</param>
        /// <param name="path">Path and query.</param>
        /// <param name="body">Body, or null.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <param name="userAgent">User-Agent, or null.</param>
        /// <returns>Status and body.</returns>
        public static async Task<KeyValuePair<int, string>> SendAsync(RestTestServer server, HttpMethod method, string path, byte[]? body, CancellationToken ct, string? userAgent = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, path))
            {
                if (body != null) request.Content = new ByteArrayContent(body);
                if (userAgent != null) request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                using (HttpResponseMessage response = await server.Client.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    return new KeyValuePair<int, string>((int)response.StatusCode, text);
                }
            }
        }

        /// <summary>
        /// Create a container.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="name">Name.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task CreateContainerAsync(RestTestServer server, string name, CancellationToken ct)
        {
            using (HttpResponseMessage response = await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + name + "\"}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false))
            {
                Check.True(response.IsSuccessStatusCode, "container " + name + " created: " + (int)response.StatusCode);
            }
        }

        /// <summary>
        /// Write an object over REST.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="data">Data.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Status.</returns>
        public static async Task<int> PutObjectAsync(RestTestServer server, string container, string key, byte[] data, CancellationToken ct)
        {
            KeyValuePair<int, string> r = await SendAsync(server, HttpMethod.Put, "/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), data, ct).ConfigureAwait(false);
            return r.Key;
        }

        /// <summary>
        /// Read an object over REST.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Status.</returns>
        public static async Task<int> GetObjectAsync(RestTestServer server, string container, string key, CancellationToken ct)
        {
            KeyValuePair<int, string> r = await SendAsync(server, HttpMethod.Get, "/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key), null, ct).ConfigureAwait(false);
            return r.Key;
        }

        /// <summary>
        /// Delete every analytics row (and the minute in progress).
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task ResetAsync(RestTestServer server, CancellationToken ct)
        {
            KeyValuePair<int, string> r = await SendAsync(server, HttpMethod.Delete, "/v1.0/admin/analytics?confirm=true", null, ct).ConfigureAwait(false);
            Check.Equal(200, r.Key, "reset: " + Trim(r.Value));
        }

        /// <summary>
        /// Connect a raw RESP client.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Client.</returns>
        public static Task<RawResp> RespAsync(RestTestServer server, CancellationToken ct)
        {
            return RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct);
        }

        /// <summary>
        /// Connect a WebSocket client.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Socket.</returns>
        public static async Task<ClientWebSocket> WebsocketAsync(RestTestServer server, CancellationToken ct)
        {
            ClientWebSocket ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct).ConfigureAwait(false);
            return ws;
        }

        /// <summary>
        /// Send a WebSocket request (JSON text) and parse the next message.
        /// </summary>
        /// <param name="ws">Socket.</param>
        /// <param name="json">Request JSON.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>Response envelope.</returns>
        public static async Task<JsonElement> WsCallAsync(ClientWebSocket ws, string json, CancellationToken ct)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            byte[] buffer = new byte[65536];
            using (System.IO.MemoryStream ms = new System.IO.MemoryStream())
            {
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);
                using (JsonDocument doc = JsonDocument.Parse(ms.ToArray()))
                {
                    return doc.RootElement.Clone();
                }
            }
        }

        /// <summary>
        /// Call an MCP tool over HTTP on a server of the test's own (stateless, 2026-07-28).
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="tool">Tool.</param>
        /// <param name="argumentsJson">Arguments JSON.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The raw JSON-RPC response.</returns>
        public static async Task<string> McpHttpAsync(RestTestServer server, string tool, string argumentsJson, CancellationToken ct)
        {
            const string version = "2026-07-28";
            JsonObject parameters = new JsonObject
            {
                ["name"] = tool,
                ["arguments"] = JsonNode.Parse(argumentsJson),
                ["_meta"] = new JsonObject
                {
                    ["io.modelcontextprotocol/protocolVersion"] = version,
                    ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject(),
                    ["io.modelcontextprotocol/clientInfo"] = new JsonObject { ["name"] = "touchstone", ["version"] = "1" }
                }
            };
            string payload = "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":" + parameters.ToJsonString() + "}";
            using (HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + server.McpHttpPort), Timeout = TimeSpan.FromSeconds(30) })
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/mcp"))
            {
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", version);
                request.Headers.TryAddWithoutValidation("Mcp-Method", "tools/call");
                request.Headers.TryAddWithoutValidation("Mcp-Name", tool);
                using (HttpResponseMessage response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Call an MCP tool over TCP on a server of the test's own.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="tool">Tool.</param>
        /// <param name="argumentsJson">Arguments JSON.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The raw JSON-RPC response.</returns>
        public static Task<string> McpTcpAsync(RestTestServer server, string tool, string argumentsJson, CancellationToken ct)
        {
            return McpProtocolSuite.CallToolTcpAsync(server.McpTcpPort, tool, argumentsJson, ct);
        }

        /// <summary>
        /// The JSON result of a tool call: <c>structuredContent</c>, else the first text content parsed.
        /// </summary>
        /// <param name="rpc">Raw JSON-RPC response (an SSE body is unwrapped).</param>
        /// <returns>Result.</returns>
        public static JsonElement McpResult(string rpc)
        {
            string json = rpc;
            int data = rpc.IndexOf("data:", StringComparison.Ordinal);
            if (!rpc.TrimStart().StartsWith("{", StringComparison.Ordinal) && data >= 0)
            {
                json = rpc.Substring(data + 5);
                int end = json.IndexOf('\n');
                if (end >= 0) json = json.Substring(0, end);
            }
            using (JsonDocument doc = JsonDocument.Parse(json))
            {
                JsonElement result = doc.RootElement.GetProperty("result");
                JsonElement structured;
                if (result.TryGetProperty("structuredContent", out structured) && structured.ValueKind == JsonValueKind.Object) return structured.Clone();
                string text = result.GetProperty("content")[0].GetProperty("text").GetString() ?? "{}";
                using (JsonDocument inner = JsonDocument.Parse(text))
                {
                    return inner.RootElement.Clone();
                }
            }
        }

        /// <summary>
        /// Totals.Count of a series response.
        /// </summary>
        /// <param name="series">Series response.</param>
        /// <returns>Count.</returns>
        public static long TotalCount(JsonElement series)
        {
            return series.GetProperty("Totals").GetProperty("Count").GetInt64();
        }

        /// <summary>
        /// The breakdown row with a value, or null.
        /// </summary>
        /// <param name="breakdown">Breakdown response.</param>
        /// <param name="value">Value.</param>
        /// <returns>Row.</returns>
        public static JsonElement? Row(JsonElement breakdown, string value)
        {
            foreach (JsonElement row in breakdown.GetProperty("Rows").EnumerateArray())
            {
                if (String.Equals(row.GetProperty("Value").GetString(), value, StringComparison.Ordinal)) return row;
            }
            return null;
        }

        /// <summary>
        /// Count of a breakdown row, zero when absent.
        /// </summary>
        /// <param name="breakdown">Breakdown response.</param>
        /// <param name="value">Value.</param>
        /// <returns>Count.</returns>
        public static long RowCount(JsonElement breakdown, string value)
        {
            JsonElement? row = Row(breakdown, value);
            return row.HasValue ? row.Value.GetProperty("Count").GetInt64() : 0;
        }

        /// <summary>
        /// A unique container name.
        /// </summary>
        /// <param name="prefix">Prefix.</param>
        /// <returns>Name.</returns>
        public static string NewName(string prefix)
        {
            return prefix + "-" + Guid.NewGuid().ToString("N").Substring(0, 10);
        }

        #endregion

        #region Private-Methods

        private static string Trim(string text)
        {
            return text.Length > 400 ? text.Substring(0, 400) : text;
        }

        #endregion
    }
}
