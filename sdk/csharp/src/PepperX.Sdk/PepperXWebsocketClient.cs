namespace PepperX.Sdk
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Channels;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Typed client for the PepperX WebSocket surface. Requests are correlated to responses by identifier, so
    /// many operations may be in flight on one connection. Call <see cref="ConnectAsync"/> before issuing
    /// operations. This type is thread-safe for concurrent operations on a connected client.
    /// Server-pushed object events for subscriptions created with <see cref="SubscribeAsync"/> are raised
    /// through <see cref="NotificationReceived"/> and <see cref="OverflowReceived"/>.
    /// </summary>
    public sealed class PepperXWebsocketClient : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// WebSocket URL of the target PepperX node.
        /// </summary>
        public string Url
        {
            get
            {
                return _Url;
            }
        }

        /// <summary>
        /// Whether the client is currently connected.
        /// </summary>
        public bool IsConnected
        {
            get
            {
                return _Socket != null && _Socket.State == WebSocketState.Open;
            }
        }

        /// <summary>
        /// How long an operation waits for its correlated response. Clamped to 1 second to 30 minutes.
        /// Default 100 seconds.
        /// </summary>
        public TimeSpan Timeout
        {
            get
            {
                return _Timeout;
            }
            set
            {
                if (value < TimeSpan.FromSeconds(1)) value = TimeSpan.FromSeconds(1);
                if (value > TimeSpan.FromMinutes(30)) value = TimeSpan.FromMinutes(30);
                _Timeout = value;
            }
        }

        /// <summary>
        /// Raised for each object event delivered to a subscription on this connection. Handlers run one at a
        /// time, in arrival order, on a background task separate from the receive loop, so a handler may
        /// await other operations on this client. Exceptions thrown by a handler are caught and discarded.
        /// </summary>
        public event EventHandler<ObjectEventNotification>? NotificationReceived;

        /// <summary>
        /// Raised when the server dropped events for a subscription because this client fell behind.
        /// Delivery has no replay, so resynchronize, for example by listing the affected objects again.
        /// Handlers run like those of <see cref="NotificationReceived"/>.
        /// </summary>
        public event EventHandler<ObjectEventOverflow>? OverflowReceived;

        #endregion

        #region Private-Members

        private static readonly JsonSerializerOptions _Json = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly string _Url;
        private readonly ConcurrentDictionary<string, TaskCompletionSource<WsResponseEnvelope>> _Pending =
            new ConcurrentDictionary<string, TaskCompletionSource<WsResponseEnvelope>>();
        private readonly SemaphoreSlim _SendGate = new SemaphoreSlim(1, 1);
        private readonly Channel<WsNotificationEnvelope> _Notifications = Channel.CreateUnbounded<WsNotificationEnvelope>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

        private ClientWebSocket? _Socket;
        private CancellationTokenSource? _Cts;
        private Task? _ReceiveLoop;
        private Task? _DispatchLoop;
        private TimeSpan _Timeout = TimeSpan.FromSeconds(100);
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a client for a PepperX WebSocket endpoint.
        /// </summary>
        /// <param name="url">WebSocket URL, for example <c>ws://localhost:8002/</c>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="url"/> is null or empty.</exception>
        public PepperXWebsocketClient(string url)
        {
            if (String.IsNullOrEmpty(url)) throw new ArgumentNullException(nameof(url));
            _Url = url;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Connect to the server and start the receive loop.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task ConnectAsync(CancellationToken token = default)
        {
            if (IsConnected) return;

            _Socket = new ClientWebSocket();
            await _Socket.ConnectAsync(new Uri(_Url), token).ConfigureAwait(false);

            _Cts = new CancellationTokenSource();
            _ReceiveLoop = Task.Run(() => ReceiveLoopAsync(_Cts.Token));
            if (_DispatchLoop == null) _DispatchLoop = Task.Run(() => DispatchLoopAsync(_Cts.Token));
        }

        /// <summary>
        /// Check that the node responds.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the health operation succeeds.</returns>
        public async Task<bool> HealthAsync(CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.Health, null, null, null, token).ConfigureAwait(false);
            return response.Success;
        }

        /// <summary>
        /// Create a container.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="tags">Optional container tags.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created container.</returns>
        /// <exception cref="PepperXException">The server rejected the request.</exception>
        public async Task<ContainerResponse> CreateContainerAsync(string name, Dictionary<string, string>? tags = null, CancellationToken token = default)
        {
            return await CreateContainerAsync(name, tags, null, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Create a container with a default time-to-live for its objects.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="tags">Optional container tags.</param>
        /// <param name="defaultTtlSeconds">Default time-to-live in seconds applied to writes that specify no
        /// expiry, or null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created container.</returns>
        /// <exception cref="PepperXException">The server rejected the request.</exception>
        public async Task<ContainerResponse> CreateContainerAsync(string name, Dictionary<string, string>? tags, long? defaultTtlSeconds, CancellationToken token = default)
        {
            object body = new { Name = name, Tags = tags, DefaultTtlSeconds = defaultTtlSeconds };
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ContainerCreate, null, null, body, token).ConfigureAwait(false);
            return Require<ContainerResponse>(response);
        }

        /// <summary>
        /// Read a container by name.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null when it does not exist.</returns>
        public async Task<ContainerResponse?> ReadContainerAsync(string name, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ContainerRead, name, null, null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<ContainerResponse>(response);
        }

        /// <summary>
        /// Enumerate containers.
        /// </summary>
        /// <param name="query">Enumeration query. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of containers.</returns>
        public async Task<EnumerationResult<ContainerResponse>> EnumerateContainersAsync(EnumerationQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ContainerEnumerate, null, null, query ?? new EnumerationQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<ContainerResponse>>(response);
        }

        /// <summary>
        /// Delete a container.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="PepperXException">The container is missing or not empty.</exception>
        public async Task DeleteContainerAsync(string name, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ContainerDelete, name, null, null, token).ConfigureAwait(false);
            Throw(response);
        }

        /// <summary>
        /// Write an object.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="data">Payload bytes.</param>
        /// <param name="metadata">Optional content type, labels, tags, metadata object, overwrite behavior, and expiry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="PepperXException">The server rejected the write.</exception>
        public async Task<ObjectWriteResponse> WriteObjectAsync(string container, string key, byte[] data, WriteObjectRequest? metadata = null, CancellationToken token = default)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            WriteObjectRequest request = metadata ?? new WriteObjectRequest();
            object body = new
            {
                request.ContentType,
                request.Labels,
                request.Tags,
                request.Object,
                request.NoOverwrite,
                request.TtlSeconds,
                ExpiresUtc = TimestampHelper.Format(request.ExpiresUtc),
                NoExpiry = request.NoExpiry ? (bool?)true : null,
                DataBase64 = Convert.ToBase64String(data)
            };

            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectWrite, container, key, body, token).ConfigureAwait(false);
            return Require<ObjectWriteResponse>(response);
        }

        /// <summary>
        /// Read an object's payload.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload bytes, or null when the object does not exist.</returns>
        public async Task<byte[]?> ReadObjectAsync(string container, string key, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectRead, container, key, null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            Throw(response);
            return String.IsNullOrEmpty(response.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(response.DataBase64);
        }

        /// <summary>
        /// Read an object's payload together with its extent identifier, checksum, and expiry.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and its details, or null when the object does not exist.</returns>
        public async Task<ObjectReadResult?> ReadObjectResultAsync(string container, string key, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectRead, container, key, null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            Throw(response);

            ObjectReadResult result = response.Result == null
                ? new ObjectReadResult()
                : JsonSerializer.Deserialize<ObjectReadResult>(response.Result.Value.GetRawText(), _Json) ?? new ObjectReadResult();
            result.Data = String.IsNullOrEmpty(response.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(response.DataBase64);
            return result;
        }

        /// <summary>
        /// Read an object's metadata.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The metadata, or null when the object does not exist.</returns>
        public async Task<ObjectMetadata?> ReadObjectMetadataAsync(string container, string key, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectReadMetadata, container, key, null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<ObjectMetadata>(response);
        }

        /// <summary>
        /// Set, change, or clear an object's expiry. Leave both <see cref="UpdateExpiryRequest.ExpiresUtc"/>
        /// and <see cref="UpdateExpiryRequest.TtlSeconds"/> null to clear it.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="update">Expiry change and condition.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; <see cref="ObjectExpiryResponse.Applied"/> is false when the condition was not met.</returns>
        /// <exception cref="PepperXException">The object does not exist or has already expired, or the request is invalid.</exception>
        public async Task<ObjectExpiryResponse> UpdateExpiryAsync(string container, string key, UpdateExpiryRequest update, CancellationToken token = default)
        {
            UpdateExpiryRequest request = update ?? new UpdateExpiryRequest();
            object body = new
            {
                ExpiresUtc = TimestampHelper.Format(request.ExpiresUtc),
                request.TtlSeconds,
                request.Condition
            };

            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectUpdateExpiry, container, key, body, token).ConfigureAwait(false);
            return Require<ObjectExpiryResponse>(response);
        }

        /// <summary>
        /// Delete an object.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an object was deleted; false when it did not exist.</returns>
        public async Task<bool> DeleteObjectAsync(string container, string key, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectDelete, container, key, null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return false;
            Throw(response);
            return true;
        }

        /// <summary>
        /// Enumerate or search objects within a container.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="query">Enumeration query. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of object metadata.</returns>
        public async Task<EnumerationResult<ObjectMetadata>> EnumerateObjectsAsync(string container, EnumerationQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectEnumerate, container, null, query ?? new EnumerationQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<ObjectMetadata>>(response);
        }

        /// <summary>
        /// Search objects across containers.
        /// </summary>
        /// <param name="query">Enumeration query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of object metadata.</returns>
        public async Task<EnumerationResult<ObjectMetadata>> SearchAsync(EnumerationQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.SearchEnumerate, null, null, query ?? new EnumerationQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<ObjectMetadata>>(response);
        }

        /// <summary>
        /// Read aggregate statistics.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Statistics across containers, storage, database, and nodes.</returns>
        public async Task<StatisticsResponse> StatisticsAsync(CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.AdminStats, null, null, null, token).ConfigureAwait(false);
            return Require<StatisticsResponse>(response);
        }

        /// <summary>
        /// Subscribe to object events. Matching events are raised through <see cref="NotificationReceived"/>
        /// until the subscription is ended with <see cref="UnsubscribeAsync"/> or the connection closes.
        /// Delivery is at-most-once with no replay. The reply always arrives before the subscription's first
        /// notification.
        /// </summary>
        /// <param name="filter">Event filter. Null receives every event.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The subscription identifier.</returns>
        /// <exception cref="PepperXException">Notifications are disabled on the node, or the connection already
        /// holds the maximum number of subscriptions.</exception>
        public async Task<string> SubscribeAsync(ObjectEventFilter? filter = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.Subscribe, null, null, filter ?? new ObjectEventFilter(), token).ConfigureAwait(false);
            return Require<SubscriptionResponse>(response).SubscriptionId;
        }

        /// <summary>
        /// End a subscription, or every subscription on this connection.
        /// </summary>
        /// <param name="subscriptionId">Subscription identifier, or null to end every subscription.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of subscriptions ended; zero when the identifier is unknown.</returns>
        public async Task<int> UnsubscribeAsync(string? subscriptionId = null, CancellationToken token = default)
        {
            object? body = String.IsNullOrEmpty(subscriptionId) ? null : new { SubscriptionId = subscriptionId };
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.Unsubscribe, null, null, body, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return 0;
            Throw(response);

            if (response.Result != null
                && response.Result.Value.ValueKind == JsonValueKind.Object
                && response.Result.Value.TryGetProperty("Unsubscribed", out JsonElement count)
                && count.TryGetInt32(out int unsubscribed))
            {
                return unsubscribed;
            }

            return 0;
        }

        /// <summary>
        /// Close the connection and release resources.
        /// </summary>
        /// <returns>Value task.</returns>
        public async ValueTask DisposeAsync()
        {
            if (_Disposed) return;
            _Disposed = true;

            try { _Cts?.Cancel(); } catch (Exception) { }

            if (_Socket != null && _Socket.State == WebSocketState.Open)
            {
                try
                {
                    await _Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "closing", CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The peer may already be gone; closing is best-effort.
                }
            }

            _Notifications.Writer.TryComplete();
            if (_DispatchLoop != null)
            {
                try
                {
                    await _DispatchLoop.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The dispatch loop ends on cancellation; nothing to report.
                }
            }

            _Socket?.Dispose();
            _SendGate.Dispose();
            _Cts?.Dispose();

            foreach (KeyValuePair<string, TaskCompletionSource<WsResponseEnvelope>> pending in _Pending)
            {
                pending.Value.TrySetException(new PepperXException(ApiErrorEnum.InternalError, 499, "The client was disposed before a response arrived."));
            }
            _Pending.Clear();
        }

        #endregion

        #region Private-Methods

        private async Task<WsResponseEnvelope> SendAsync(WsOperationEnum operation, string? container, string? key, object? body, CancellationToken token)
        {
            if (!IsConnected) throw new InvalidOperationException("The client is not connected; call ConnectAsync first.");

            string requestId = Guid.NewGuid().ToString("N");
            TaskCompletionSource<WsResponseEnvelope> completion = new TaskCompletionSource<WsResponseEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
            _Pending[requestId] = completion;

            object envelope = new
            {
                RequestId = requestId,
                Operation = operation.ToString(),
                Container = container,
                Key = key,
                Body = body
            };

            byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, _Json));

            await _SendGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await _Socket!.SendAsync(payload, WebSocketMessageType.Text, true, token).ConfigureAwait(false);
            }
            finally
            {
                _SendGate.Release();
            }

            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(_Timeout);
                using (timeout.Token.Register(() => completion.TrySetException(new PepperXException(ApiErrorEnum.InternalError, 504, "Timed out waiting for a WebSocket response."))))
                {
                    try
                    {
                        return await completion.Task.ConfigureAwait(false);
                    }
                    finally
                    {
                        _Pending.TryRemove(requestId, out _);
                    }
                }
            }
        }

        private async Task ReceiveLoopAsync(CancellationToken token)
        {
            byte[] buffer = new byte[65536];

            try
            {
                while (!token.IsCancellationRequested && _Socket != null && _Socket.State == WebSocketState.Open)
                {
                    using (MemoryStream ms = new MemoryStream())
                    {
                        WebSocketReceiveResult result;
                        do
                        {
                            result = await _Socket.ReceiveAsync(buffer, token).ConfigureAwait(false);
                            if (result.MessageType == WebSocketMessageType.Close) return;
                            ms.Write(buffer, 0, result.Count);
                        }
                        while (!result.EndOfMessage);

                        Route(Encoding.UTF8.GetString(ms.ToArray()));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Expected on dispose.
            }
            catch (Exception ex)
            {
                foreach (KeyValuePair<string, TaskCompletionSource<WsResponseEnvelope>> pending in _Pending)
                {
                    pending.Value.TrySetException(new PepperXException(ApiErrorEnum.InternalError, 500, "The WebSocket connection failed: " + ex.Message));
                }
                _Pending.Clear();
            }
        }

        private void Route(string json)
        {
            WsResponseEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize<WsResponseEnvelope>(json, _Json);
            }
            catch (JsonException)
            {
                // An unparseable message cannot be correlated to a request; skip it and keep receiving.
                return;
            }

            if (envelope == null) return;

            bool isPush = String.Equals(envelope.Type, "Notification", StringComparison.Ordinal)
                || String.Equals(envelope.Type, "Overflow", StringComparison.Ordinal);

            if (isPush)
            {
                try
                {
                    WsNotificationEnvelope? notification = JsonSerializer.Deserialize<WsNotificationEnvelope>(json, _Json);
                    if (notification != null) _Notifications.Writer.TryWrite(notification);
                }
                catch (JsonException)
                {
                    // A push message this client cannot parse, for example a newer event type; skip it.
                }

                return;
            }

            if (envelope.RequestId == null) return;

            if (_Pending.TryGetValue(envelope.RequestId, out TaskCompletionSource<WsResponseEnvelope>? completion))
            {
                completion.TrySetResult(envelope);
            }
        }

        private async Task DispatchLoopAsync(CancellationToken token)
        {
            try
            {
                while (await _Notifications.Reader.WaitToReadAsync(token).ConfigureAwait(false))
                {
                    while (_Notifications.Reader.TryRead(out WsNotificationEnvelope? notification))
                    {
                        if (String.Equals(notification.Type, "Overflow", StringComparison.Ordinal))
                        {
                            ObjectEventOverflow args = new ObjectEventOverflow
                            {
                                SubscriptionId = notification.SubscriptionId ?? String.Empty,
                                DroppedEvents = notification.DroppedEvents ?? 0
                            };
                            Raise(OverflowReceived, args);
                        }
                        else if (notification.Event != null)
                        {
                            ObjectEventNotification args = new ObjectEventNotification
                            {
                                SubscriptionId = notification.SubscriptionId ?? String.Empty,
                                Event = notification.Event
                            };
                            Raise(NotificationReceived, args);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Expected on dispose.
            }
        }

        private void Raise<TArgs>(EventHandler<TArgs>? handler, TArgs args)
        {
            if (handler == null) return;

            foreach (Delegate subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((EventHandler<TArgs>)subscriber).Invoke(this, args);
                }
                catch (Exception)
                {
                    // A failing handler must not stop delivery to other handlers or end the dispatch loop.
                }
            }
        }

        private static T Require<T>(WsResponseEnvelope response) where T : class
        {
            Throw(response);
            if (response.Result == null) throw new PepperXException(ApiErrorEnum.InternalError, response.StatusCode, "The server returned no result payload.");
            return JsonSerializer.Deserialize<T>(response.Result.Value.GetRawText(), _Json)!;
        }

        private static void Throw(WsResponseEnvelope response)
        {
            if (response.Success) return;
            ApiErrorEnum errorType = response.Error?.Error ?? ApiErrorEnum.InternalError;
            string message = response.Error?.Message ?? "The operation failed with status " + response.StatusCode + ".";
            throw new PepperXException(errorType, response.StatusCode, message);
        }

        #endregion
    }
}
