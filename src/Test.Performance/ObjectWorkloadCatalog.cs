namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Whole-object reads and writes on every object protocol, and metadata search, for the comparison of two builds
    /// (archive/FILE_PROTOCOLS_PLAN.md FP17, H-F0). <c>bench/files.sh regression</c> runs them. They are not part of
    /// <see cref="WorkloadCatalog.All"/>, because the WebSocket and MCP ones need endpoints that only an arm names.
    /// Every reply is checked: a read that does not return the whole object is an error.
    /// </summary>
    public static class ObjectWorkloadCatalog
    {
        #region Private-Members

        private const string _Container = "resp0";
        private const int _Keys = 1000;
        private const int _LargeKeys = 4;
        private const int _LargeConnections = 4;
        private const int _McpRate = 80;
        private const int _SearchObjects = 5000;
        private const int _SearchLabels = 50;
        private static readonly byte[] _Small = Filled(1024);
        private static readonly byte[] _Large = Filled(16 * 1024 * 1024);
        private static readonly string _SmallBase64 = Convert.ToBase64String(_Small);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Every whole-object workload.
        /// </summary>
        /// <returns>Workloads.</returns>
        public static List<Workload> All()
        {
            List<Workload> list = new List<Workload>();
            // The 1 KiB writes, rest-put-1k and s3-put-1k, are in WorkloadCatalog.
            foreach (bool s3 in new[] { false, true })
            {
                list.Add(Http(s3, false, "1k", _Small, _Keys, 0));
                list.Add(Http(s3, true, "16m", _Large, _LargeKeys, _LargeConnections));
                list.Add(Http(s3, false, "16m", _Large, _LargeKeys, _LargeConnections));
            }
            list.Add(WebSocket(true));
            list.Add(WebSocket(false));
            list.Add(Mcp(true));
            list.Add(Mcp(false));
            list.Add(Search());
            return list;
        }

        #endregion

        #region Private-Methods

        private static byte[] Filled(int length)
        {
            byte[] data = new byte[length];
            new Random(17).NextBytes(data);
            return data;
        }

        private static string Url(WorkloadContext ctx, bool s3, string key)
        {
            return s3
                ? ctx.Target.S3BaseUrl + "/" + _Container + "/" + Uri.EscapeDataString(key)
                : "/v1.0/containers/" + _Container + "/object?key=" + Uri.EscapeDataString(key);
        }

        private static async Task CreateContainerAsync(WorkloadContext ctx, CancellationToken token)
        {
            // The first write over RESP creates the container.
            await using (RespBenchConnection c = await ctx.ConnectAsync(token).ConfigureAwait(false))
            {
                await c.CommandAsync("SET", ctx.KeyText("first", 0), "x").ConfigureAwait(false);
            }
        }

        private static async Task LoadAsync(WorkloadContext ctx, byte[] value, int keys, CancellationToken token)
        {
            await CreateContainerAsync(ctx, token).ConfigureAwait(false);
            await Parallel.ForEachAsync(Range(keys), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token }, async (id, t) =>
            {
                using (ByteArrayContent content = new ByteArrayContent(value))
                using (HttpResponseMessage response = await ctx.Http!.PutAsync(Url(ctx, false, ctx.KeyText("ob", id)), content, t).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                }
            }).ConfigureAwait(false);
        }

        // The runner counts an exception as an error and keeps its text.
        private static void Require(bool condition, string reply)
        {
            if (!condition) throw new InvalidDataException("wrong reply: " + reply.Substring(0, Math.Min(300, reply.Length)));
        }

        private static IEnumerable<int> Range(int count)
        {
            for (int i = 0; i < count; i++) yield return i;
        }

        private static Workload Http(bool s3, bool write, string size, byte[] value, int keys, int connections)
        {
            return new Workload
            {
                Name = (s3 ? "s3" : "rest") + (write ? "-put-" : "-get-") + size,
                Description = (s3 ? "S3 " : "REST ") + (write ? "write" : "read") + " of whole " + size + " objects over " + keys.ToString(CultureInfo.InvariantCulture) + " keys",
                Connections = connections,
                RedisComparable = false,
                UsesRest = true,
                UsesS3 = s3,
                RestOnly = true,
                SetupAsync = (ctx, t) => write ? CreateContainerAsync(ctx, t) : LoadAsync(ctx, value, keys, t),
                OperationAsync = async (ctx, w, t) =>
                {
                    string url = Url(ctx, s3, ctx.KeyText("ob", w.Uniform(keys)));
                    if (write)
                    {
                        using (ByteArrayContent content = new ByteArrayContent(value))
                        using (HttpResponseMessage response = await ctx.Http!.PutAsync(url, content, t).ConfigureAwait(false))
                        {
                            Require(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(t).ConfigureAwait(false));
                        }
                        return 1;
                    }

                    if (w.Scratch.Length < 131072) w.Scratch = new byte[131072];
                    long total = 0;
                    using (HttpResponseMessage response = await ctx.Http!.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, t).ConfigureAwait(false))
                    using (Stream body = await response.Content.ReadAsStreamAsync(t).ConfigureAwait(false))
                    {
                        int read;
                        while ((read = await body.ReadAsync(w.Scratch, t).ConfigureAwait(false)) > 0) total += read;
                        Require(response.IsSuccessStatusCode && total == value.Length, "HTTP " + (int)response.StatusCode + ", " + total + " bytes");
                    }
                    return 1;
                }
            };
        }

        private static Workload WebSocket(bool write)
        {
            return new Workload
            {
                Name = write ? "ws-put-1k" : "ws-get-1k",
                Description = "WebSocket " + (write ? "ObjectWrite" : "ObjectRead") + " of whole 1 KiB objects, one connection per worker",
                RedisComparable = false,
                UsesRest = true,
                RestOnly = true,
                SetupAsync = (ctx, t) => write ? CreateContainerAsync(ctx, t) : LoadAsync(ctx, _Small, _Keys, t),
                OperationAsync = async (ctx, w, t) =>
                {
                    ClientWebSocket socket = (ClientWebSocket)await SessionAsync(ctx, w, async () =>
                    {
                        ClientWebSocket created = new ClientWebSocket();
                        await created.ConnectAsync(new Uri(ctx.Target.WebSocketUrl ?? throw new InvalidOperationException("the arm has no ws=")), t).ConfigureAwait(false);
                        return created;
                    }).ConfigureAwait(false);
                    string request = "{\"RequestId\":\"1\",\"Operation\":\"" + (write ? "ObjectWrite" : "ObjectRead") + "\",\"Container\":\"" + _Container
                        + "\",\"Key\":\"" + ctx.KeyText("ob", w.Uniform(_Keys)) + "\""
                        + (write ? ",\"Body\":{\"ContentType\":\"application/octet-stream\",\"DataBase64\":\"" + _SmallBase64 + "\"}" : String.Empty) + "}";
                    await socket.SendAsync(Encoding.UTF8.GetBytes(request), WebSocketMessageType.Text, true, t).ConfigureAwait(false);
                    using (MemoryStream reply = new MemoryStream())
                    {
                        ValueWebSocketReceiveResult part;
                        do
                        {
                            part = await socket.ReceiveAsync(w.Scratch.AsMemory(), t).ConfigureAwait(false);
                            if (part.MessageType == WebSocketMessageType.Close) throw new IOException("the server closed the WebSocket");
                            reply.Write(w.Scratch, 0, part.Count);
                        }
                        while (!part.EndOfMessage);
                        string text = Encoding.UTF8.GetString(reply.GetBuffer(), 0, (int)reply.Length);
                        Require(text.Contains("\"Success\":true", StringComparison.Ordinal) && (write || HoldsSmall(text)), text);
                    }
                    return 1;
                },
                CleanupAsync = CloseSessionsAsync
            };
        }

        private static Workload Mcp(bool write)
        {
            return new Workload
            {
                Name = write ? "mcp-put-1k" : "mcp-get-1k",
                Description = "MCP over HTTP: " + (write ? "pepperx_object_write" : "pepperx_object_read") + " of whole 1 KiB objects, " + _McpRate.ToString(CultureInfo.InvariantCulture) + " calls a second",
                // The node refuses more than 100 tool calls a second, and no setting changes that. So latency is compared, not throughput.
                Rate = _ => _McpRate,
                RedisComparable = false,
                UsesRest = true,
                RestOnly = true,
                SetupAsync = (ctx, t) => write ? CreateContainerAsync(ctx, t) : LoadAsync(ctx, _Small, _Keys, t),
                OperationAsync = async (ctx, w, t) =>
                {
                    string session = (string)await SessionAsync(ctx, w, async () =>
                    {
                        const string initialize = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"capabilities\":{},\"clientInfo\":{\"name\":\"bench\",\"version\":\"1.0\"}}}";
                        string id;
                        using (HttpResponseMessage response = await McpAsync(ctx, null, initialize, t).ConfigureAwait(false))
                        {
                            response.EnsureSuccessStatusCode();
                            id = String.Join(String.Empty, response.Headers.GetValues("MCP-Session-Id"));
                        }
                        using (HttpResponseMessage response = await McpAsync(ctx, id, "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", t).ConfigureAwait(false))
                        {
                            response.EnsureSuccessStatusCode();
                        }
                        return id;
                    }).ConfigureAwait(false);
                    string call = "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"" + (write ? "pepperx_object_write" : "pepperx_object_read")
                        + "\",\"arguments\":{\"container\":\"" + _Container + "\",\"key\":\"" + ctx.KeyText("ob", w.Uniform(_Keys)) + "\""
                        + (write ? ",\"contentType\":\"application/octet-stream\",\"dataBase64\":\"" + _SmallBase64 + "\"" : String.Empty) + "}}}";
                    using (HttpResponseMessage response = await McpAsync(ctx, session, call, t).ConfigureAwait(false))
                    {
                        string text = await response.Content.ReadAsStringAsync(t).ConfigureAwait(false);
                        Require(response.IsSuccessStatusCode && !text.Contains("\"isError\":true", StringComparison.Ordinal) && text.Contains("\"result\"", StringComparison.Ordinal)
                            && (write || HoldsSmall(text)), text);
                    }
                    return 1;
                },
                CleanupAsync = CloseSessionsAsync
            };
        }

        private static async Task<HttpResponseMessage> McpAsync(WorkloadContext ctx, string? session, string body, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, ctx.Target.McpUrl ?? throw new InvalidOperationException("the arm has no mcp=")))
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                if (session != null) request.Headers.TryAddWithoutValidation("MCP-Session-Id", session);
                return await ctx.Http!.SendAsync(request, token).ConfigureAwait(false);
            }
        }

        // JSON writers may escape "+" as \u002B, so only a stretch of the base64 text without one is looked for.
        private static bool HoldsSmall(string text)
        {
            string[] parts = _SmallBase64.Split('+', '/', '=');
            string longest = String.Empty;
            foreach (string part in parts) if (part.Length > longest.Length) longest = part;
            return text.Length >= _SmallBase64.Length && text.Contains(longest, StringComparison.Ordinal);
        }

        private static async Task<object> SessionAsync(WorkloadContext ctx, WorkerState w, Func<Task<object>> open)
        {
            string name = "session:" + w.Index.ToString(CultureInfo.InvariantCulture);
            if (ctx.State.TryGetValue(name, out object? existing)) return existing;
            object created = await open().ConfigureAwait(false);
            ctx.State[name] = created;
            return created;
        }

        private static async Task CloseSessionsAsync(WorkloadContext ctx, CancellationToken token)
        {
            foreach (object session in ctx.State.Values) (session as IDisposable)?.Dispose();
            await ctx.DeletePrefixAsync(token).ConfigureAwait(false);
        }

        private static Workload Search()
        {
            return new Workload
            {
                Name = "rest-search",
                Description = "Metadata search: POST objects/enumerate by one label, 100 of " + _SearchObjects.ToString(CultureInfo.InvariantCulture) + " objects match",
                Connections = _LargeConnections,
                RedisComparable = false,
                UsesRest = true,
                RestOnly = true,
                SetupAsync = async (ctx, t) =>
                {
                    await CreateContainerAsync(ctx, t).ConfigureAwait(false);
                    await Parallel.ForEachAsync(Range(_SearchObjects), new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = t }, async (id, inner) =>
                    {
                        using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, Url(ctx, false, ctx.KeyText("se", id))))
                        {
                            request.Content = new ByteArrayContent(_Small, 0, 64);
                            request.Headers.TryAddWithoutValidation("x-pepperx-labels", "bench,l" + (id % _SearchLabels).ToString(CultureInfo.InvariantCulture));
                            using (HttpResponseMessage response = await ctx.Http!.SendAsync(request, inner).ConfigureAwait(false)) response.EnsureSuccessStatusCode();
                        }
                    }).ConfigureAwait(false);
                    // PostgreSQL plans this query badly until it has analyzed the new rows. bench/files/compose.yaml lets it look every 5 s.
                    if (ctx.Target.Mode == "durable") await Task.Delay(TimeSpan.FromSeconds(12), t).ConfigureAwait(false);
                },
                OperationAsync = async (ctx, w, t) =>
                {
                    string query = "{\"MaxResults\":10,\"Labels\":[\"bench\",\"l" + w.Uniform(_SearchLabels).ToString(CultureInfo.InvariantCulture) + "\"]}";
                    using (StringContent content = new StringContent(query, Encoding.UTF8, "application/json"))
                    using (HttpResponseMessage response = await ctx.Http!.PostAsync("/v1.0/containers/" + _Container + "/objects/enumerate", content, t).ConfigureAwait(false))
                    {
                        string text = await response.Content.ReadAsStringAsync(t).ConfigureAwait(false);
                        Require(response.IsSuccessStatusCode && text.Replace(" ", String.Empty, StringComparison.Ordinal).Contains("\"TotalRecords\":100,", StringComparison.Ordinal), text);
                    }
                    return 1;
                }
            };
        }

        #endregion
    }
}
