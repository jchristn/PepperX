namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A scripted MCP over HTTP node for SB-2 tests: <c>initialize</c> is answered with JSON and a session ID; every
    /// other <c>POST</c> is answered as a long tool call is by PepperX's MCP server once it outlasts its keep-alive
    /// interval: a <c>text/event-stream</c> with a keep-alive comment, a progress notification, and then one reply event
    /// per request. Each <c>tools/call</c> result echoes the <c>container</c> argument it received (a backend name) in
    /// its structured content and text block, so a test can see that Warden rewrote it back. Thread-safe.
    /// </summary>
    public sealed class StreamingMcpOrigin : IDisposable
    {
        /// <summary>
        /// The keep-alive comment line sent first on every stream.
        /// </summary>
        public const string KeepAlive = ": keep-alive";

        /// <summary>
        /// Port on 127.0.0.1.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// Container arguments seen in forwarded tool calls, in order.
        /// </summary>
        public List<string> ContainersSeen { get; } = new List<string>();

        private readonly HttpListener _Listener = new HttpListener();
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly object _Lock = new object();

        /// <summary>
        /// Start listening on a free port.
        /// </summary>
        public StreamingMcpOrigin()
        {
            Port = WardenTestPorts.Free();
            _Listener.Prefixes.Add("http://127.0.0.1:" + Port + "/");
            _Listener.Start();
            _ = Task.Run(() => AcceptAsync(_Stop.Token));
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Stop.Cancel();
            try
            {
                _Listener.Stop();
                _Listener.Close();
            }
            catch (ObjectDisposedException)
            {
            }

            _Stop.Dispose();
        }

        private async Task AcceptAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _Listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    return;
                }

                _ = Task.Run(() => HandleAsync(context, token));
            }
        }

        private async Task HandleAsync(HttpListenerContext context, CancellationToken token)
        {
            try
            {
                string body;
                using (StreamReader reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                {
                    body = await reader.ReadToEndAsync(token).ConfigureAwait(false);
                }

                JsonNode? root = String.IsNullOrEmpty(body) ? null : JsonNode.Parse(body);
                List<JsonObject> messages = new List<JsonObject>();
                if (root is JsonArray array)
                {
                    foreach (JsonNode? item in array)
                    {
                        if (item is JsonObject obj) messages.Add(obj);
                    }
                }
                else if (root is JsonObject single)
                {
                    messages.Add(single);
                }

                if (messages.Count == 1 && String.Equals((string?)messages[0]["method"], "initialize", StringComparison.Ordinal))
                {
                    JsonObject reply = Reply(messages[0], new JsonObject { ["protocolVersion"] = "2025-03-26", ["capabilities"] = new JsonObject(), ["serverInfo"] = new JsonObject { ["name"] = "scripted", ["version"] = "1.0.0" } });
                    byte[] json = Encoding.UTF8.GetBytes(reply.ToJsonString());
                    context.Response.StatusCode = 200;
                    context.Response.ContentType = "application/json";
                    context.Response.AddHeader("MCP-Session-Id", "scripted-" + Guid.NewGuid().ToString("N"));
                    context.Response.ContentLength64 = json.Length;
                    await context.Response.OutputStream.WriteAsync(json, token).ConfigureAwait(false);
                    context.Response.Close();
                    return;
                }

                List<JsonObject> requests = new List<JsonObject>();
                foreach (JsonObject message in messages)
                {
                    if (message.ContainsKey("id")) requests.Add(message);
                }

                if (requests.Count == 0)
                {
                    context.Response.StatusCode = 202;
                    context.Response.Close();
                    return;
                }

                context.Response.StatusCode = 200;
                context.Response.ContentType = "text/event-stream";
                context.Response.SendChunked = true;
                Stream output = context.Response.OutputStream;
                await WriteAsync(output, KeepAlive + "\n\n", token).ConfigureAwait(false);
                await Task.Delay(300, token).ConfigureAwait(false);
                await WriteAsync(output, "event: message\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\",\"params\":{\"progressToken\":\"p1\",\"progress\":1,\"total\":2}}\n\n", token).ConfigureAwait(false);
                await Task.Delay(300, token).ConfigureAwait(false);
                foreach (JsonObject request in requests)
                {
                    JsonObject reply = Reply(request, Result(request));
                    await WriteAsync(output, "event: message\ndata: " + reply.ToJsonString() + "\n\n", token).ConfigureAwait(false);
                }

                context.Response.Close();
            }
            catch (Exception)
            {
                try
                {
                    context.Response.Abort();
                }
                catch (Exception)
                {
                }
            }
        }

        private JsonObject Result(JsonObject request)
        {
            string? method = (string?)request["method"];
            if (!String.Equals(method, "tools/call", StringComparison.Ordinal)) return new JsonObject();
            string container = (string?)request["params"]?["arguments"]?["container"] ?? String.Empty;
            lock (_Lock)
            {
                ContainersSeen.Add(container);
            }

            JsonObject structured = new JsonObject { ["Name"] = container };
            JsonArray content = new JsonArray();
            content.Add(new JsonObject { ["type"] = "text", ["text"] = structured.ToJsonString() });
            return new JsonObject { ["content"] = content, ["structuredContent"] = structured, ["isError"] = false };
        }

        private static JsonObject Reply(JsonObject request, JsonObject result)
        {
            return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]?.DeepClone(), ["result"] = result };
        }

        private static async Task WriteAsync(Stream output, string text, CancellationToken token)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            await output.WriteAsync(bytes, token).ConfigureAwait(false);
            await output.FlushAsync(token).ConfigureAwait(false);
        }
    }
}
