namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.IO;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Events;
    using PepperX.Core.Serialization;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The nodes' object events (FP12.2), for what a frontend of Warden caches or has promised its clients: one WebSocket to
    /// one node, subscribed to every event. The nodes share their events, so one node reports the changes of all of them,
    /// whichever protocol made them and whether or not they went through Warden. Events come at most once: whoever keeps state
    /// from them must drop it at <see cref="Interrupted"/>, and must not rely on events alone. The feed connects again by itself,
    /// to the next node when one cannot be reached. Both events are raised on the feed's task, one at a time, in order.
    /// </summary>
    public sealed class NodeEventFeed : IAsyncDisposable
    {
        /// <summary>
        /// A change. Handlers must be fast.
        /// </summary>
        public event EventHandler<ObjectEvent>? Changed;

        /// <summary>
        /// Changes may have been missed: the feed has connected (again), or the node dropped events for this subscriber.
        /// </summary>
        public event EventHandler? Interrupted;

        /// <summary>
        /// Whether the feed is subscribed now.
        /// </summary>
        public bool IsConnected
        {
            get
            {
                return Volatile.Read(ref _Connected);
            }
        }

        private const string _Header = "[NodeEventFeed] ";
        private const string _Surface = "node_events";
        private const string _SubscribeId = "warden-events";
        private const int _BufferBytes = 16384;
        private const int _MaxMessageBytes = 1048576;
        private static readonly byte[] _Subscribe = Encoding.UTF8.GetBytes("{\"RequestId\":\"" + _SubscribeId + "\",\"Operation\":\"Subscribe\",\"Body\":{}}");
        private static readonly TimeSpan _ConnectTimeout = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan _KeepAlive = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan _FirstRetry = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan _LastRetry = TimeSpan.FromSeconds(30);
        private static readonly PepperXSerializer _Json = new PepperXSerializer();
        private readonly NodeEndpointList _Nodes;
        private readonly LoggingModule? _Logging;
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private Task _Pump = Task.CompletedTask;
        private bool _Connected = false;
        private int _Started = 0;
        private int _Disposed = 0;

        /// <summary>
        /// Instantiate. Nothing connects before <see cref="Start"/>.
        /// </summary>
        /// <param name="nodes">The nodes' WebSocket endpoints.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="nodes"/> is null.</exception>
        public NodeEventFeed(NodeEndpointList nodes, LoggingModule? logging = null)
        {
            _Nodes = nodes ?? throw new ArgumentNullException(nameof(nodes));
            _Logging = logging;
        }

        /// <summary>
        /// Connect in the background and stay connected.
        /// </summary>
        public void Start()
        {
            if (Interlocked.Exchange(ref _Started, 1) == 0) _Pump = Task.Run(() => PumpAsync(_Stop.Token));
        }

        /// <summary>
        /// Disconnect.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;
            await _Stop.CancelAsync().ConfigureAwait(false);
            await _Pump.ConfigureAwait(false);
            _Stop.Dispose();
        }

        private async Task PumpAsync(CancellationToken token)
        {
            TimeSpan retry = _FirstRetry;
            bool warned = false;
            while (!token.IsCancellationRequested)
            {
                NodeEndpoint node = _Nodes.Current;
                bool subscribed = false;
                try
                {
                    using (ClientWebSocket socket = new ClientWebSocket())
                    {
                        // A node that vanished answers no ping, so the socket fails instead of waiting for ever.
                        socket.Options.KeepAliveInterval = _KeepAlive;
                        socket.Options.KeepAliveTimeout = _KeepAlive;
                        await SubscribeAsync(socket, node, token).ConfigureAwait(false);
                        subscribed = true;
                        retry = _FirstRetry;
                        if (warned) _Logging?.Info(_Header + "receiving object events from node " + node.Host + ":" + node.Port + " again");
                        warned = false;
                        Volatile.Write(ref _Connected, true);
                        WardenTelemetry.RecordBackendCall(_Surface, "connected");
                        Interrupted?.Invoke(this, EventArgs.Empty);
                        await ReceiveAsync(socket, token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (ex is WebSocketException || ex is IOException || ex is JsonException || ex is OperationCanceledException || ex is InvalidOperationException)
                {
                    WardenTelemetry.RecordBackendCall(_Surface, subscribed ? "lost" : "failed");
                    if (!warned) _Logging?.Warn(_Header + "no object events from node " + node.Host + ":" + node.Port + "; cached attributes last their full age until it is back: " + ex.Message);
                    warned = true;
                }
                finally
                {
                    Volatile.Write(ref _Connected, false);
                }

                if (!subscribed) _Nodes.Failed(node);
                try
                {
                    await Task.Delay(retry, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                retry = retry * 2 < _LastRetry ? retry * 2 : _LastRetry;
            }
        }

        private static async Task SubscribeAsync(ClientWebSocket socket, NodeEndpoint node, CancellationToken token)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                limit.CancelAfter(_ConnectTimeout);
                await socket.ConnectAsync(new UriBuilder("ws", node.Host, node.Port, "/").Uri, limit.Token).ConfigureAwait(false);
                await socket.SendAsync(_Subscribe, WebSocketMessageType.Text, true, limit.Token).ConfigureAwait(false);
                // The node answers before it sends the first event.
                using (JsonDocument answer = JsonDocument.Parse(await ReadMessageAsync(socket, limit.Token).ConfigureAwait(false)))
                {
                    if (!answer.RootElement.TryGetProperty("Success", out JsonElement success) || success.ValueKind != JsonValueKind.True)
                        throw new IOException("The node refused the subscription (Notifications.Enabled may be off).");
                }
            }
        }

        private async Task ReceiveAsync(ClientWebSocket socket, CancellationToken token)
        {
            while (true)
            {
                byte[] message = await ReadMessageAsync(socket, token).ConfigureAwait(false);
                ObjectEvent? changed = null;
                using (JsonDocument document = JsonDocument.Parse(message))
                {
                    if (document.RootElement.TryGetProperty("Event", out JsonElement body) && body.ValueKind == JsonValueKind.Object)
                    {
                        try
                        {
                            changed = _Json.DeserializeJson<ObjectEvent>(body.GetRawText());
                        }
                        catch (JsonException)
                        {
                            // A newer node's event this version does not know: treated as a missed one.
                        }
                    }
                }

                if (changed != null)
                {
                    Changed?.Invoke(this, changed);
                }
                else
                {
                    WardenTelemetry.RecordBackendCall(_Surface, "missed");
                    Interrupted?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        private static async Task<byte[]> ReadMessageAsync(ClientWebSocket socket, CancellationToken token)
        {
            byte[] buffer = new byte[_BufferBytes];
            using (MemoryStream message = new MemoryStream())
            {
                while (true)
                {
                    ValueWebSocketReceiveResult read = await socket.ReceiveAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                    if (read.MessageType == WebSocketMessageType.Close) throw new IOException("The node closed the connection.");
                    message.Write(buffer, 0, read.Count);
                    if (message.Length > _MaxMessageBytes) throw new IOException("The node sent a message larger than " + _MaxMessageBytes + " bytes.");
                    if (read.EndOfMessage) return message.ToArray();
                }
            }
        }
    }
}
