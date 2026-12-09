namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A minimal MCP (Streamable HTTP, JSON responses) client for Warden's MCP over HTTP port: credential headers on
    /// every request, <c>initialize</c> to obtain an <c>MCP-Session-Id</c>, then JSON-RPC requests carrying it. Not
    /// thread-safe.
    /// </summary>
    public sealed class WardenMcpHttpClient
    {
        /// <summary>
        /// The MCP protocol revision sent in <c>initialize</c> and <c>MCP-Protocol-Version</c>.
        /// </summary>
        public const string ProtocolVersion = "2025-03-26";

        /// <summary>
        /// The session issued by <see cref="InitializeAsync"/>, or null before then. Settable to present another
        /// session ID.
        /// </summary>
        public string? Session { get; set; } = null;

        /// <summary>
        /// The credential headers sent with every request. Never null.
        /// </summary>
        public Dictionary<string, string> Headers { get; }

        private readonly HttpClient _Http;
        private readonly string _Url;
        private int _NextId = 1;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="http">HTTP client (not disposed by this class).</param>
        /// <param name="url">The MCP endpoint, for example <c>http://127.0.0.1:8203/mcp</c>.</param>
        /// <param name="headers">Credential headers.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public WardenMcpHttpClient(HttpClient http, string url, Dictionary<string, string> headers)
        {
            _Http = http ?? throw new ArgumentNullException(nameof(http));
            _Url = url ?? throw new ArgumentNullException(nameof(url));
            Headers = new Dictionary<string, string>(headers ?? throw new ArgumentNullException(nameof(headers)), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Send <c>initialize</c> and keep the session it issues.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        public async Task<WardenRestReply> InitializeAsync(CancellationToken token)
        {
            string parameters = "{\"protocolVersion\":\"" + ProtocolVersion + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"warden-harness\",\"version\":\"1.0.0\"}}";
            Session = null;
            WardenRestReply reply = await PostAsync(Request(_NextId++, "initialize", parameters), token).ConfigureAwait(false);
            foreach (string line in reply.Headers.Split('\n'))
            {
                if (line.StartsWith("MCP-Session-Id:", StringComparison.OrdinalIgnoreCase)) Session = line.Substring(line.IndexOf(':') + 1).Trim();
            }

            return reply;
        }

        /// <summary>
        /// Call a tool.
        /// </summary>
        /// <param name="tool">Tool name.</param>
        /// <param name="arguments">Arguments as a JSON object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        public Task<WardenRestReply> CallAsync(string tool, string arguments, CancellationToken token)
        {
            return PostAsync(Request(_NextId++, "tools/call", "{\"name\":\"" + tool + "\",\"arguments\":" + arguments + "}"), token);
        }

        /// <summary>
        /// Send a JSON-RPC request by method name.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="parameters">Parameters as JSON, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        public Task<WardenRestReply> RequestAsync(string method, string? parameters, CancellationToken token)
        {
            return PostAsync(Request(_NextId++, method, parameters), token);
        }

        /// <summary>
        /// POST a JSON body with the credential headers and the current session.
        /// </summary>
        /// <param name="body">JSON body.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        public Task<WardenRestReply> PostAsync(string body, CancellationToken token)
        {
            return SendAsync(HttpMethod.Post, body, token);
        }

        /// <summary>
        /// Send a request with the credential headers and the current session.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="body">JSON body, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        public async Task<WardenRestReply> SendAsync(HttpMethod method, string? body, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, _Url))
            {
                foreach (KeyValuePair<string, string> header in Headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                if (Session != null) request.Headers.TryAddWithoutValidation("MCP-Session-Id", Session);
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", ProtocolVersion);
                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await _Http.SendAsync(request, token).ConfigureAwait(false))
                {
                    WardenRestReply reply = new WardenRestReply();
                    reply.Status = (int)response.StatusCode;
                    reply.Bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                    reply.Body = Encoding.UTF8.GetString(reply.Bytes);
                    StringBuilder sb = new StringBuilder();
                    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers) sb.Append(header.Key).Append(": ").Append(String.Join(",", header.Value)).Append('\n');
                    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Content.Headers) sb.Append(header.Key).Append(": ").Append(String.Join(",", header.Value)).Append('\n');
                    reply.Headers = sb.ToString();
                    return reply;
                }
            }
        }

        /// <summary>
        /// A JSON-RPC request.
        /// </summary>
        /// <param name="id">Request ID.</param>
        /// <param name="method">Method.</param>
        /// <param name="parameters">Parameters as JSON, or null.</param>
        /// <returns>The JSON.</returns>
        public static string Request(int id, string method, string? parameters)
        {
            return "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\"" + (parameters == null ? String.Empty : ",\"params\":" + parameters) + "}";
        }

        /// <summary>
        /// Whether a reply is a JSON-RPC error or a tool result flagged <c>isError</c>, or not a 200 at all.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <returns>True when the call failed.</returns>
        public static bool Failed(WardenRestReply reply)
        {
            ArgumentNullException.ThrowIfNull(reply);
            if (reply.Status != 200) return true;
            return Failed(reply.Body);
        }

        /// <summary>
        /// Whether a JSON-RPC reply is an error or a tool result flagged <c>isError</c>.
        /// </summary>
        /// <param name="json">Reply JSON.</param>
        /// <returns>True when the call failed (or the reply is not JSON).</returns>
        public static bool Failed(string json)
        {
            ArgumentNullException.ThrowIfNull(json);
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(json))
                {
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return false;
                    if (root.TryGetProperty("error", out _)) return true;
                    JsonElement result;
                    if (!root.TryGetProperty("result", out result)) return false;
                    JsonElement flag;
                    return result.ValueKind == JsonValueKind.Object && result.TryGetProperty("isError", out flag) && flag.ValueKind == JsonValueKind.True;
                }
            }
            catch (JsonException)
            {
                return true;
            }
        }
    }
}
