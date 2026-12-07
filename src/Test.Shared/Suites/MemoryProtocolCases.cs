namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Settings;
    using StackExchange.Redis;

    /// <summary>
    /// Protocol-level checks against a Memory-mode server, shared by the Memory expiry (T-EXP) and eviction (T-EVI)
    /// suites: an expired object on each read path, and a refused write at the memory limit on each protocol.
    /// </summary>
    public static class MemoryProtocolCases
    {
        #region Public-Methods

        /// <summary>
        /// Write an object with a one-second TTL to a fresh container on the shared Memory server and wait until it
        /// has expired (nothing has read it, so only lazy expiry or the active loop can remove it).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The server, container, and key.</returns>
        public static async Task<ExpiredObject> ExpiredObjectAsync(CancellationToken token)
        {
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, token).ConfigureAwait(false);
            string container = DbTest.NewContainerName();
            HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + container + "\"}"), token).ConfigureAwait(false);
            Check.True(created.IsSuccessStatusCode, "container created");
            string key = "expiring-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            HttpRequestMessage put = new HttpRequestMessage(HttpMethod.Put, "/v1.0/containers/" + container + "/object?key=" + key);
            put.Content = new StringContent("soon gone", Encoding.UTF8, "text/plain");
            put.Headers.TryAddWithoutValidation(PepperX.Core.Constants.TtlSecondsHeader, "1");
            HttpResponseMessage written = await server.Client.SendAsync(put, token).ConfigureAwait(false);
            Check.True(written.IsSuccessStatusCode, "write with TTL");
            await Task.Delay(1200, token).ConfigureAwait(false);
            return new ExpiredObject(server, container, key);
        }

        /// <summary>
        /// Start a 16 MiB noeviction Memory server and fill it over REST until a write is refused.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The full server and the container used.</returns>
        public static async Task<FullServer> FullServerAsync(CancellationToken token)
        {
            RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Memory, true, true, true, true, s =>
            {
                s.Storage.Memory.MaxMemoryBytes = 16L * 1024 * 1024;
                s.Storage.Memory.EvictionPolicy = "noeviction";
            }, token).ConfigureAwait(false);

            string container = DbTest.NewContainerName();
            HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + container + "\"}"), token).ConfigureAwait(false);
            Check.True(created.IsSuccessStatusCode, "container created");
            string payload = new string('x', 512 * 1024);
            int status = 200;
            for (int i = 0; i < 80 && status < 300; i++)
            {
                HttpResponseMessage response = await server.Client.PutAsync("/v1.0/containers/" + container + "/object?key=fill" + i, new StringContent(payload, Encoding.UTF8, "text/plain"), token).ConfigureAwait(false);
                status = (int)response.StatusCode;
            }

            Check.Equal(507, status, "REST refuses the write that crosses the limit");
            return new FullServer(server, container);
        }

        /// <summary>
        /// An S3 client for a server.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <returns>Client.</returns>
        public static AmazonS3Client S3(RestTestServer server)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = server.S3ServiceUrl,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = "us-west-1"
            };
            return new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config);
        }

        /// <summary>
        /// Send one WebSocket request and return the response document.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="json">Request JSON.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public static async Task<JsonDocument> WebsocketAsync(RestTestServer server, string json, CancellationToken token)
        {
            using (ClientWebSocket ws = new ClientWebSocket())
            {
                await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), token).ConfigureAwait(false);
                await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buffer = new byte[65536];
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await ws.ReceiveAsync(buffer, token).ConfigureAwait(false);
                        ms.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);
                    return JsonDocument.Parse(ms.ToArray());
                }
            }
        }

        /// <summary>
        /// Call one MCP tool over HTTP (a fresh session) and return the raw response body.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <param name="tool">Tool name.</param>
        /// <param name="argumentsJson">Arguments object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Body.</returns>
        public static async Task<string> McpAsync(RestTestServer server, string tool, string argumentsJson, CancellationToken token)
        {
            using (HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + server.McpHttpPort), Timeout = TimeSpan.FromSeconds(30) })
            {
                string? session = null;
                string init = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-11-25\",\"capabilities\":{},\"clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}";
                using (HttpRequestMessage request = McpRequest(init, null))
                using (HttpResponseMessage response = await http.SendAsync(request, token).ConfigureAwait(false))
                {
                    IEnumerable<string>? values;
                    if (response.Headers.TryGetValues("MCP-Session-Id", out values)) foreach (string v in values) session = v;
                }

                using (HttpRequestMessage request = McpRequest("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", session))
                using (await http.SendAsync(request, token).ConfigureAwait(false)) { }

                string call = "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + argumentsJson + "}}";
                using (HttpRequestMessage request = McpRequest(call, session))
                using (HttpResponseMessage response = await http.SendAsync(request, token).ConfigureAwait(false))
                {
                    return await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Connect a Redis client to a server's RESP port.
        /// </summary>
        /// <param name="server">Server.</param>
        /// <returns>Connection.</returns>
        public static async Task<ConnectionMultiplexer> RedisAsync(RestTestServer server)
        {
            ConfigurationOptions options = ConfigurationOptions.Parse("127.0.0.1:" + server.RespPort);
            options.AbortOnConnectFail = false;
            options.ConnectTimeout = 15000;
            return await ConnectionMultiplexer.ConnectAsync(options).ConfigureAwait(false);
        }

        /// <summary>
        /// JSON request content.
        /// </summary>
        /// <param name="json">JSON.</param>
        /// <returns>Content.</returns>
        public static StringContent Json(string json)
        {
            return new StringContent(json, Encoding.UTF8, "application/json");
        }

        /// <summary>
        /// The status of an S3 call (200 when it succeeds).
        /// </summary>
        /// <param name="action">Call.</param>
        /// <returns>Status and error code.</returns>
        public static async Task<KeyValuePair<HttpStatusCode, string>> S3StatusAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                return new KeyValuePair<HttpStatusCode, string>(HttpStatusCode.OK, String.Empty);
            }
            catch (AmazonS3Exception ex)
            {
                return new KeyValuePair<HttpStatusCode, string>(ex.StatusCode, ex.ErrorCode ?? String.Empty);
            }
        }

        #endregion

        #region Private-Methods

        private static HttpRequestMessage McpRequest(string json, string? session)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/mcp");
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            if (!String.IsNullOrEmpty(session)) request.Headers.TryAddWithoutValidation("MCP-Session-Id", session);
            return request;
        }

        #endregion
    }
}
