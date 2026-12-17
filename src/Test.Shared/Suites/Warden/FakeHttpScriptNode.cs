namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Concurrent;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Stands between Warden and a node's REST port. It answers <c>/command</c> and <c>/transaction</c> requests that call a
    /// script the way a test wants, and sends every other request to the node.
    /// </summary>
    public sealed class FakeHttpScriptNode : IDisposable
    {
        /// <summary>
        /// Port to give Warden.
        /// </summary>
        public int Port { get; }

        /// <summary>
        /// The node's REST port.
        /// </summary>
        public int NodePort { get; set; } = 0;

        /// <summary>
        /// Bodies of the script requests that arrived.
        /// </summary>
        public ConcurrentQueue<string> Scripts { get; } = new ConcurrentQueue<string>();

        /// <summary>
        /// Status of the answer to a script.
        /// </summary>
        public int Status { get; set; } = 400;

        /// <summary>
        /// Body of the answer to a script. By default, what a node answers that does not know how to take rules.
        /// </summary>
        public string Reply { get; set; } = "{\"Error\":\"CommandError\",\"StatusCode\":400,\"Message\":\"ERR unknown command 'PEPPERX.SCRIPTCONTEXT', with args beginning with: 'EVAL' \"}";

        /// <summary>
        /// Value of <c>x-pepperx-script-denials</c> in the answer to a script, or null for none.
        /// </summary>
        public string? Denials { get; set; } = null;

        private readonly HttpListener _Listener = new HttpListener();
        private readonly HttpClient _Http = new HttpClient();

        /// <summary>
        /// Start listening on a free port.
        /// </summary>
        public FakeHttpScriptNode()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _Listener.Prefixes.Add("http://127.0.0.1:" + Port + "/");
            _Listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Listener.Close();
            _Http.Dispose();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (_Listener.IsListening)
                {
                    HttpListenerContext context = await _Listener.GetContextAsync().ConfigureAwait(false);
                    _ = Task.Run(() => ServeAsync(context));
                }
            }
            catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException)
            {
            }
        }

        private async Task ServeAsync(HttpListenerContext context)
        {
            try
            {
                using (MemoryStream body = new MemoryStream())
                {
                    await context.Request.InputStream.CopyToAsync(body, CancellationToken.None).ConfigureAwait(false);
                    string text = Encoding.UTF8.GetString(body.ToArray());
                    if (text.Contains("SCRIPTCONTEXT", StringComparison.OrdinalIgnoreCase) || text.Contains("EVAL", StringComparison.OrdinalIgnoreCase))
                    {
                        Scripts.Enqueue(text);
                        if (Denials != null) context.Response.Headers["x-pepperx-script-denials"] = Denials;
                        await AnswerAsync(context, Status, "application/json", Encoding.UTF8.GetBytes(Reply)).ConfigureAwait(false);
                        return;
                    }

                    using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(context.Request.HttpMethod), "http://127.0.0.1:" + NodePort + context.Request.RawUrl))
                    {
                        if (body.Length > 0)
                        {
                            request.Content = new ByteArrayContent(body.ToArray());
                            request.Content.Headers.TryAddWithoutValidation("Content-Type", context.Request.ContentType ?? "application/json");
                        }

                        using (HttpResponseMessage response = await _Http.SendAsync(request, CancellationToken.None).ConfigureAwait(false))
                        {
                            await AnswerAsync(context, (int)response.StatusCode, response.Content.Headers.ContentType?.ToString(), await response.Content.ReadAsByteArrayAsync(CancellationToken.None).ConfigureAwait(false)).ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is HttpRequestException || e is InvalidOperationException || e is IOException)
            {
                context.Response.Abort();
            }
        }

        private static async Task AnswerAsync(HttpListenerContext context, int status, string? type, byte[] body)
        {
            context.Response.StatusCode = status;
            if (type != null) context.Response.ContentType = type;
            context.Response.ContentLength64 = body.Length;
            if (context.Request.HttpMethod != "HEAD") await context.Response.OutputStream.WriteAsync(body, CancellationToken.None).ConfigureAwait(false);
            context.Response.Close();
        }
    }
}
