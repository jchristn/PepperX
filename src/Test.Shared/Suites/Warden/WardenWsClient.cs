namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A raw WebSocket client for the W11 suites: sends envelopes exactly as written, keeps every frame it receives (so a
    /// test can check that no frame names a backend container), correlates responses by request ID, collects
    /// notifications, and records the close status the server sent.
    /// </summary>
    public sealed class WardenWsClient : IAsyncDisposable
    {
        /// <summary>
        /// Every frame received, in order.
        /// </summary>
        public ConcurrentQueue<string> Frames { get; } = new ConcurrentQueue<string>();

        /// <summary>
        /// Every notification received, in order.
        /// </summary>
        public ConcurrentQueue<string> Notifications { get; } = new ConcurrentQueue<string>();

        /// <summary>
        /// The close status the server sent, or null while open.
        /// </summary>
        public int? CloseStatus { get; private set; } = null;

        private readonly ClientWebSocket _Socket;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _Pending = new ConcurrentDictionary<string, TaskCompletionSource<string>>(StringComparer.Ordinal);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly TaskCompletionSource<bool> _Closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly SemaphoreSlim _SendGate = new SemaphoreSlim(1, 1);
        private Task? _Loop = null;
        private long _Next = 0;

        private WardenWsClient(ClientWebSocket socket)
        {
            _Socket = socket;
        }

        /// <summary>
        /// Connect.
        /// </summary>
        /// <param name="url">WebSocket URL.</param>
        /// <param name="headers">Upgrade headers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client.</returns>
        public static async Task<WardenWsClient> ConnectAsync(string url, Dictionary<string, string>? headers, CancellationToken token)
        {
            ClientWebSocket socket = new ClientWebSocket();
            socket.Options.CollectHttpResponseDetails = true;
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> header in headers) socket.Options.SetRequestHeader(header.Key, header.Value);
            }

            try
            {
                await socket.ConnectAsync(new Uri(url), token).ConfigureAwait(false);
            }
            catch (WebSocketException e)
            {
                int status = (int)socket.HttpStatusCode;
                socket.Dispose();
                throw new WardenWsUpgradeException(status, e.Message);
            }

            WardenWsClient client = new WardenWsClient(socket);
            client._Loop = Task.Run(() => client.ReceiveLoopAsync());
            return client;
        }

        /// <summary>
        /// Try to connect and return the upgrade's HTTP status: 101 on success (the connection is closed again).
        /// </summary>
        /// <param name="url">WebSocket URL.</param>
        /// <param name="headers">Upgrade headers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The status.</returns>
        public static async Task<int> UpgradeStatusAsync(string url, Dictionary<string, string>? headers, CancellationToken token)
        {
            try
            {
                await using (WardenWsClient client = await ConnectAsync(url, headers, token).ConfigureAwait(false))
                {
                    return 101;
                }
            }
            catch (WardenWsUpgradeException e)
            {
                return e.Status;
            }
        }

        /// <summary>
        /// Send an envelope and wait for its response. The request ID is set when the JSON has the placeholder
        /// <c>"$id"</c>.
        /// </summary>
        /// <param name="json">Envelope JSON; <c>$id</c> is replaced with a fresh request ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The response JSON.</returns>
        public async Task<string> RequestAsync(string json, CancellationToken token)
        {
            string id = "t" + Interlocked.Increment(ref _Next).ToString(System.Globalization.CultureInfo.InvariantCulture);
            TaskCompletionSource<string> completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _Pending[id] = completion;
            await SendAsync(json.Replace("$id", id, StringComparison.Ordinal), token).ConfigureAwait(false);
            Task done = await Task.WhenAny(completion.Task, _Closed.Task, Task.Delay(20000, token)).ConfigureAwait(false);
            _Pending.TryRemove(id, out _);
            if (done == completion.Task) return completion.Task.Result;
            if (done == _Closed.Task) throw new Exception("Assertion failed: the connection closed (" + CloseStatus + ") before the response to " + json);
            throw new Exception("Assertion failed: no response to " + json);
        }

        /// <summary>
        /// Send a message as is.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public async Task SendAsync(string text, CancellationToken token)
        {
            await _SendGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await _Socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
            }
            finally
            {
                _SendGate.Release();
            }
        }

        /// <summary>
        /// Wait for a notification containing a text.
        /// </summary>
        /// <param name="contains">Text the notification must contain.</param>
        /// <param name="timeoutMs">Timeout.</param>
        /// <returns>The notification, or null on timeout.</returns>
        public async Task<string?> WaitNotificationAsync(string contains, int timeoutMs)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                foreach (string notification in Notifications)
                {
                    if (notification.Contains(contains, StringComparison.Ordinal)) return notification;
                }

                await Task.Delay(50).ConfigureAwait(false);
            }

            return null;
        }

        /// <summary>
        /// Wait for the server to close the connection.
        /// </summary>
        /// <param name="timeoutMs">Timeout.</param>
        /// <returns>True when closed.</returns>
        public async Task<bool> WaitClosedAsync(int timeoutMs)
        {
            Task done = await Task.WhenAny(_Closed.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            return done == _Closed.Task;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_Socket.State == WebSocketState.Open)
                {
                    using (CancellationTokenSource wait = new CancellationTokenSource(2000))
                    {
                        await _Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", wait.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception)
            {
            }

            _Stop.Cancel();
            if (_Loop != null)
            {
                try
                {
                    await _Loop.ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }

            _Socket.Dispose();
            _Stop.Dispose();
            _SendGate.Dispose();
        }

        private async Task ReceiveLoopAsync()
        {
            byte[] buffer = new byte[65536];
            try
            {
                while (!_Stop.IsCancellationRequested)
                {
                    using (MemoryStream ms = new MemoryStream())
                    {
                        WebSocketReceiveResult result;
                        do
                        {
                            result = await _Socket.ReceiveAsync(buffer, _Stop.Token).ConfigureAwait(false);
                            if (result.MessageType == WebSocketMessageType.Close)
                            {
                                CloseStatus = (int?)result.CloseStatus ?? 0;
                                _Closed.TrySetResult(true);
                                return;
                            }

                            ms.Write(buffer, 0, result.Count);
                        }
                        while (!result.EndOfMessage);

                        Route(Encoding.UTF8.GetString(ms.ToArray()));
                    }
                }
            }
            catch (Exception)
            {
                if (_Socket.CloseStatus != null) CloseStatus = (int)_Socket.CloseStatus.Value;
                _Closed.TrySetResult(true);
            }
        }

        private void Route(string text)
        {
            Frames.Enqueue(text);
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(text))
                {
                    JsonElement root = doc.RootElement;
                    JsonElement type;
                    if (root.TryGetProperty("Type", out type) && type.ValueKind == JsonValueKind.String && type.GetString() != "Response")
                    {
                        Notifications.Enqueue(text);
                        return;
                    }

                    JsonElement id;
                    if (root.TryGetProperty("RequestId", out id) && id.ValueKind == JsonValueKind.String)
                    {
                        TaskCompletionSource<string>? completion;
                        if (_Pending.TryGetValue(id.GetString() ?? String.Empty, out completion)) completion.TrySetResult(text);
                    }
                }
            }
            catch (JsonException)
            {
            }
        }
    }
}
