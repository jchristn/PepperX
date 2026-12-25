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
    public sealed partial class PepperXWebsocketClient : IAsyncDisposable, IPepperXCommandClient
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

        private readonly string _Url;
        private readonly PepperXAuthenticator? _Auth;
        private readonly bool _OwnsAuth;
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

        /// <summary>
        /// Instantiate a client that authenticates to PepperX.Warden's WebSocket port. The credentials travel as headers
        /// on the HTTP upgrade request. A <see cref="PepperXAuthModeEnum.SessionToken"/> session needs
        /// <see cref="PepperXAuthOptions.TokenBaseUrl"/> (Warden's REST data port), since the WebSocket port does not serve
        /// token routes. A connection keeps the credentials it opened with; when its session ends the server closes it,
        /// and <see cref="ConnectAsync"/> opens a new one with a fresh token.
        /// </summary>
        /// <param name="url">WebSocket URL, for example <c>ws://127.0.0.1:8002/</c>.</param>
        /// <param name="auth">Authentication options; null or <see cref="PepperXAuthModeEnum.None"/> sends no credentials.</param>
        /// <exception cref="ArgumentNullException"><paramref name="url"/> is null or empty.</exception>
        /// <exception cref="ArgumentException">The options are incomplete for their mode.</exception>
        public PepperXWebsocketClient(string url, PepperXAuthOptions? auth)
            : this(url)
        {
            if (auth != null && auth.Mode != PepperXAuthModeEnum.None)
            {
                _Auth = new PepperXAuthenticator(auth);
                _OwnsAuth = true;
            }
        }

        /// <summary>
        /// Instantiate a client that uses a shared authenticator, for example the one a <see cref="PepperXRestClient"/>
        /// created (<see cref="PepperXRestClient.Authenticator"/>), so both use one session. The authenticator is not
        /// disposed by this instance.
        /// </summary>
        /// <param name="url">WebSocket URL.</param>
        /// <param name="authenticator">Authenticator.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public PepperXWebsocketClient(string url, PepperXAuthenticator authenticator)
            : this(url)
        {
            _Auth = authenticator ?? throw new ArgumentNullException(nameof(authenticator));
            _OwnsAuth = false;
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

            Uri uri = new Uri(_Url);
            _Socket = new ClientWebSocket();
            if (_Auth != null)
            {
                // The upgrade is an HTTP GET without a body for the same path, query, and host; signing it covers those.
                Dictionary<string, string> headers = await _Auth.HeadersAsync("GET", uri, PepperXRequestSigner.EmptySha256, token).ConfigureAwait(false);
                foreach (KeyValuePair<string, string> header in headers) _Socket.Options.SetRequestHeader(header.Key, header.Value);
            }

            await _Socket.ConnectAsync(uri, token).ConfigureAwait(false);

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
        /// Create a container with a protection policy of its own.
        /// </summary>
        /// <param name="request">Name, tags, default time-to-live, and protection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created container.</returns>
        /// <exception cref="PolicyUnsatisfiableException">The storage nodes cannot hold the policy (409).</exception>
        /// <exception cref="NotSupportedInModeException">A policy was given and the node runs in Memory mode (409).</exception>
        /// <exception cref="PepperXException">The name exists (409), or there is no such policy (404).</exception>
        public async Task<ContainerResponse> CreateContainerAsync(ContainerCreateRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ContainerCreate, null, null, request, token).ConfigureAwait(false);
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
        /// <param name="metadata">Optional content type, labels, tags, metadata object, overwrite behavior, expiry, user
        /// metadata, and content headers (any value, including non-ASCII, travels exactly in the JSON body). Write
        /// conditions are REST only.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="NotSupportedException"><see cref="WriteObjectRequest.IfMatch"/> or
        /// <see cref="WriteObjectRequest.IfNoneMatch"/> is set: WebSocket writes take no conditions.</exception>
        /// <exception cref="PepperXException">The server rejected the write.</exception>
        public Task<ObjectWriteResponse> WriteObjectAsync(string container, string key, byte[] data, WriteObjectRequest? metadata = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return WriteObjectCoreAsync(container, key, null, data, metadata, token);
        }

        /// <summary>
        /// Write an object.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>. The empty array is the empty key, which the server refuses on object operations.</param>
        /// <param name="data">Payload bytes.</param>
        /// <param name="metadata">Optional content type, labels, tags, metadata object, overwrite behavior, expiry, user
        /// metadata, and content headers (any value, including non-ASCII, travels exactly in the JSON body). Write
        /// conditions are REST only.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="NotSupportedException"><see cref="WriteObjectRequest.IfMatch"/> or
        /// <see cref="WriteObjectRequest.IfNoneMatch"/> is set: WebSocket writes take no conditions.</exception>
        /// <exception cref="PepperXException">The server rejected the write.</exception>
        public Task<ObjectWriteResponse> WriteObjectAsync(string container, byte[] key, byte[] data, WriteObjectRequest? metadata = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return WriteObjectCoreAsync(container, keyText, keyBase64, data, metadata, token);
        }

        private async Task<ObjectWriteResponse> WriteObjectCoreAsync(string container, string? keyText, string? keyBase64, byte[] data, WriteObjectRequest? metadata, CancellationToken token)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            ObjectWriteRules.RefuseConditionsOverWebsocket(metadata);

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
                UserMetadata = ObjectWriteRules.NullIfEmpty(request.UserMetadata),
                ContentDisposition = ObjectWriteRules.NullIfEmpty(request.ContentDisposition),
                ContentEncoding = ObjectWriteRules.NullIfEmpty(request.ContentEncoding),
                ContentLanguage = ObjectWriteRules.NullIfEmpty(request.ContentLanguage),
                CacheControl = ObjectWriteRules.NullIfEmpty(request.CacheControl),
                ExpiresHeader = ObjectWriteRules.NullIfEmpty(request.ExpiresHeader),
                DataBase64 = Convert.ToBase64String(data)
            };

            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectWrite, container, keyText, keyBase64, body, token).ConfigureAwait(false);
            return Require<ObjectWriteResponse>(response);
        }

        /// <summary>
        /// Read an object's payload.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload bytes, or null when the object does not exist.</returns>
        public Task<byte[]?> ReadObjectAsync(string container, string key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectCoreAsync(container, key, null, null, token);
        }

        /// <summary>
        /// Read an object's payload.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>. The empty array is the empty key, which the server refuses on object operations.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload bytes, or null when the object does not exist.</returns>
        public Task<byte[]?> ReadObjectAsync(string container, byte[] key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return ReadObjectCoreAsync(container, keyText, keyBase64, null, token);
        }

        private async Task<byte[]?> ReadObjectCoreAsync(string container, string? keyText, string? keyBase64, string? versionId, CancellationToken token)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectRead, container, keyText, keyBase64, versionId, null, token).ConfigureAwait(false);
            if (IsAbsent(response)) return null;
            Throw(response);
            return String.IsNullOrEmpty(response.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(response.DataBase64);
        }

        /// <summary>
        /// Read an object's payload together with its extent identifier, checksum, expiry, user metadata, and content headers.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and its details, or null when the object does not exist.</returns>
        public Task<ObjectReadResult?> ReadObjectResultAsync(string container, string key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectResultCoreAsync(container, key, null, null, token);
        }

        /// <summary>
        /// Read an object's payload together with its extent identifier, checksum, expiry, user metadata, and content headers.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>. The empty array is the empty key, which the server refuses on object operations.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and its details, or null when the object does not exist.</returns>
        public Task<ObjectReadResult?> ReadObjectResultAsync(string container, byte[] key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return ReadObjectResultCoreAsync(container, keyText, keyBase64, null, token);
        }

        private async Task<ObjectReadResult?> ReadObjectResultCoreAsync(string container, string? keyText, string? keyBase64, string? versionId, CancellationToken token)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectRead, container, keyText, keyBase64, versionId, null, token).ConfigureAwait(false);
            if (IsAbsent(response)) return null;
            Throw(response);

            ObjectReadResult result = response.Result == null
                ? new ObjectReadResult()
                : JsonSerializer.Deserialize<ObjectReadResult>(response.Result.Value.GetRawText(), SdkJson.Options) ?? new ObjectReadResult();
            result.Data = String.IsNullOrEmpty(response.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(response.DataBase64);
            // The server sends the ETag bare; quote it as REST does, so one value compares on both surfaces.
            if (!String.IsNullOrEmpty(result.ETag) && !result.ETag.StartsWith("\"", StringComparison.Ordinal)) result.ETag = "\"" + result.ETag + "\"";
            return result;
        }

        /// <summary>
        /// Read an object's metadata.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The metadata, or null when the object does not exist.</returns>
        public Task<ObjectMetadata?> ReadObjectMetadataAsync(string container, string key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectMetadataCoreAsync(container, key, null, null, token);
        }

        /// <summary>
        /// Read an object's metadata.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>. The empty array is the empty key, which the server refuses on object operations.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The metadata, or null when the object does not exist.</returns>
        public Task<ObjectMetadata?> ReadObjectMetadataAsync(string container, byte[] key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return ReadObjectMetadataCoreAsync(container, keyText, keyBase64, null, token);
        }

        private async Task<ObjectMetadata?> ReadObjectMetadataCoreAsync(string container, string? keyText, string? keyBase64, string? versionId, CancellationToken token)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectReadMetadata, container, keyText, keyBase64, versionId, null, token).ConfigureAwait(false);
            if (IsAbsent(response)) return null;
            return Require<ObjectMetadata>(response);
        }

        /// <summary>
        /// Update an object's metadata (<c>ObjectUpdateMetadata</c>). The payload is preserved; a null collection in
        /// <paramref name="update"/> leaves that field unchanged.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="update">Metadata changes: labels, tags, the metadata object, <see cref="UpdateMetadataRequest.ClearObject"/>, and file attributes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result for the rewritten object.</returns>
        /// <exception cref="PepperXException">The object does not exist, or the change is invalid.</exception>
        public Task<ObjectWriteResponse> UpdateObjectMetadataAsync(string container, string key, UpdateMetadataRequest update, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return UpdateObjectMetadataCoreAsync(container, key, null, update, null, token);
        }

        /// <summary>
        /// Update an object's metadata (<c>ObjectUpdateMetadata</c>). The payload is preserved; a null collection in
        /// <paramref name="update"/> leaves that field unchanged.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>. The empty array is the empty key, which the server refuses on object operations.</param>
        /// <param name="update">Metadata changes: labels, tags, the metadata object, <see cref="UpdateMetadataRequest.ClearObject"/>, and file attributes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result for the rewritten object.</returns>
        /// <exception cref="PepperXException">The object does not exist, or the change is invalid.</exception>
        public Task<ObjectWriteResponse> UpdateObjectMetadataAsync(string container, byte[] key, UpdateMetadataRequest update, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return UpdateObjectMetadataCoreAsync(container, keyText, keyBase64, update, null, token);
        }

        private async Task<ObjectWriteResponse> UpdateObjectMetadataCoreAsync(string container, string? keyText, string? keyBase64, UpdateMetadataRequest update, string? versionId, CancellationToken token)
        {
            UpdateMetadataRequest body = update ?? new UpdateMetadataRequest();
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectUpdateMetadata, container, keyText, keyBase64, versionId, body, token).ConfigureAwait(false);
            return Require<ObjectWriteResponse>(response);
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
        public Task<ObjectExpiryResponse> UpdateExpiryAsync(string container, string key, UpdateExpiryRequest update, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return UpdateExpiryCoreAsync(container, key, null, update, token);
        }

        /// <summary>
        /// Set, change, or clear an object's expiry. Leave both <see cref="UpdateExpiryRequest.ExpiresUtc"/>
        /// and <see cref="UpdateExpiryRequest.TtlSeconds"/> null to clear it.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>. The empty array is the empty key, which the server refuses on object operations.</param>
        /// <param name="update">Expiry change and condition.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; <see cref="ObjectExpiryResponse.Applied"/> is false when the condition was not met.</returns>
        /// <exception cref="PepperXException">The object does not exist or has already expired, or the request is invalid.</exception>
        public Task<ObjectExpiryResponse> UpdateExpiryAsync(string container, byte[] key, UpdateExpiryRequest update, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return UpdateExpiryCoreAsync(container, keyText, keyBase64, update, token);
        }

        private async Task<ObjectExpiryResponse> UpdateExpiryCoreAsync(string container, string? keyText, string? keyBase64, UpdateExpiryRequest update, CancellationToken token)
        {
            UpdateExpiryRequest request = update ?? new UpdateExpiryRequest();
            object body = new
            {
                ExpiresUtc = TimestampHelper.Format(request.ExpiresUtc),
                request.TtlSeconds,
                request.Condition
            };

            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectUpdateExpiry, container, keyText, keyBase64, body, token).ConfigureAwait(false);
            return Require<ObjectExpiryResponse>(response);
        }

        /// <summary>
        /// Delete an object.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an object was deleted; false when it did not exist.</returns>
        public Task<bool> DeleteObjectAsync(string container, string key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return DeleteObjectBoolAsync(container, key, null, token);
        }

        /// <summary>
        /// Delete an object.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as the envelope <c>KeyBase64</c>. The empty array is the empty key, which the server refuses on object operations.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an object was deleted; false when it did not exist.</returns>
        public Task<bool> DeleteObjectAsync(string container, byte[] key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return DeleteObjectBoolAsync(container, keyText, keyBase64, token);
        }

        private async Task<bool> DeleteObjectBoolAsync(string container, string? keyText, string? keyBase64, CancellationToken token)
        {
            ObjectDeleteResult result = await DeleteObjectCoreAsync(container, keyText, keyBase64, null, token).ConfigureAwait(false);
            return result.Deleted;
        }

        private async Task<ObjectDeleteResult> DeleteObjectCoreAsync(string container, string? keyText, string? keyBase64, string? versionId, CancellationToken token)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectDelete, container, keyText, keyBase64, versionId, null, token).ConfigureAwait(false);
            if (IsAbsent(response)) return new ObjectDeleteResult();
            Throw(response);
            if (response.Result == null) return new ObjectDeleteResult { Deleted = true };
            return JsonSerializer.Deserialize<ObjectDeleteResult>(response.Result.Value.GetRawText(), SdkJson.Options) ?? new ObjectDeleteResult { Deleted = true };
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
        /// Read health details. The WebSocket health operation reports the product and version; the mode comes
        /// from the statistics operation.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Health details.</returns>
        public async Task<HealthInfo> HealthInfoAsync(CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.Health, null, null, null, token).ConfigureAwait(false);
            Throw(response);
            HealthInfo info = new HealthInfo { Status = "Healthy" };
            if (response.Result != null && response.Result.Value.ValueKind == JsonValueKind.Object)
            {
                JsonElement result = response.Result.Value;
                if (result.TryGetProperty("Name", out JsonElement name) && name.ValueKind == JsonValueKind.String) info.Product = name.GetString() ?? String.Empty;
                if (result.TryGetProperty("Version", out JsonElement version) && version.ValueKind == JsonValueKind.String) info.Version = version.GetString() ?? String.Empty;
                if (result.TryGetProperty("Mode", out JsonElement mode) && mode.ValueKind == JsonValueKind.String && Enum.TryParse(mode.GetString(), true, out ServerModeEnum parsed))
                {
                    info.Mode = parsed;
                    return info;
                }
            }

            StatisticsResponse stats = await StatisticsAsync(token).ConfigureAwait(false);
            info.Mode = stats.Mode;
            return info;
        }

        /// <summary>
        /// Read the node's mode: Durable or Memory.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mode.</returns>
        public async Task<ServerModeEnum> ServerModeAsync(CancellationToken token = default)
        {
            StatisticsResponse stats = await StatisticsAsync(token).ConfigureAwait(false);
            return stats.Mode;
        }

        /// <summary>
        /// Read memory accounting (the <c>Memory</c> operation). A Durable node answers with
        /// <see cref="MemoryStatistics.Applicable"/> false and zero counters; it does not raise.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Memory statistics; check <see cref="MemoryStatistics.Applicable"/>.</returns>
        public async Task<MemoryStatistics> MemoryStatisticsAsync(CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.Memory, null, null, null, token).ConfigureAwait(false);
            return Require<MemoryStatistics>(response);
        }

        /// <summary>
        /// Read the largest keys on a Memory-mode node (the <c>MemoryTopKeys</c> operation). A Durable node answers with
        /// <see cref="TopKeysResponse.Applicable"/> false and no keys; it does not raise.
        /// </summary>
        /// <param name="count">Maximum keys, or null for the server default.</param>
        /// <param name="container">Only keys in this container, or null for every container.</param>
        /// <param name="valueType">Only keys of this value type, or null for every type.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The largest keys, largest first; check <see cref="TopKeysResponse.Applicable"/>.</returns>
        public async Task<TopKeysResponse> TopKeysAsync(int? count = null, string? container = null, ValueTypeEnum? valueType = null, CancellationToken token = default)
        {
            object body = new { Count = count, Container = container, ValueType = valueType };
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.MemoryTopKeys, null, null, body, token).ConfigureAwait(false);
            Throw(response);
            if (response.Result == null) return new TopKeysResponse();
            return TopKeysResponse.Parse(response.Result.Value);
        }

        /// <summary>
        /// Change a Memory-mode node's memory limit, eviction policy, or sampling at once (the <c>MemoryUpdate</c>
        /// operation); the node also saves it to its settings file.
        /// </summary>
        /// <param name="update">The fields to change; unset fields are left alone.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Memory statistics after the change.</returns>
        /// <exception cref="NotSupportedInModeException">The node runs in Durable mode.</exception>
        /// <exception cref="PepperXException">A value is out of range (400, naming the field).</exception>
        public async Task<MemoryStatistics> UpdateMemoryAsync(MemoryUpdateRequest update, CancellationToken token = default)
        {
            if (update == null) throw new ArgumentNullException(nameof(update));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.MemoryUpdate, null, null, update, token).ConfigureAwait(false);
            return Require<MemoryStatistics>(response);
        }

        /// <inheritdoc/>
        public Task<ValueReadResult?> ReadValueAsync(string container, string key, long? offset = null, long? count = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadValueCoreAsync(container, key, null, offset, count, token);
        }

        /// <inheritdoc/>
        public Task<ValueReadResult?> ReadValueAsync(string container, byte[] key, long? offset = null, long? count = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return ReadValueCoreAsync(container, keyText, keyBase64, offset, count, token);
        }

        private async Task<ValueReadResult?> ReadValueCoreAsync(string container, string? keyText, string? keyBase64, long? offset, long? count, CancellationToken token)
        {
            if (offset.HasValue && offset.Value < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count.HasValue && count.Value < 0) throw new ArgumentOutOfRangeException(nameof(count));

            object? body = offset.HasValue || count.HasValue ? new { Offset = offset, Count = count } : null;
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectRead, container, keyText, keyBase64, body, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            Throw(response);

            ValueReadResult result = new ValueReadResult { Key = keyText, KeyBase64 = keyBase64 };
            if (response.Result != null && response.Result.Value.ValueKind == JsonValueKind.Object)
            {
                JsonElement r = response.Result.Value;
                if (r.TryGetProperty("ValueType", out JsonElement vt) && vt.ValueKind == JsonValueKind.String && Enum.TryParse(vt.GetString(), true, out ValueTypeEnum type)) result.ValueType = type;
                if (r.TryGetProperty("Version", out JsonElement v) && v.TryGetInt64(out long version)) result.Version = version;
                if (r.TryGetProperty("MemberCount", out JsonElement mc) && mc.TryGetInt64(out long members)) result.MemberCount = members;
                if (r.TryGetProperty("Truncated", out JsonElement tr)) result.Truncated = tr.ValueKind == JsonValueKind.True;
                if (r.TryGetProperty("ExtentId", out JsonElement ext) && ext.ValueKind == JsonValueKind.String) result.ExtentId = ext.GetString();
                if (r.TryGetProperty("ContentType", out JsonElement ct) && ct.ValueKind == JsonValueKind.String) result.ContentType = ct.GetString();
                if (r.TryGetProperty("ExpiresUtc", out JsonElement exp) && exp.ValueKind == JsonValueKind.String) result.ExpiresUtc = TimestampHelper.Parse(exp.GetString());
                if (result.ValueType != ValueTypeEnum.String && r.TryGetProperty("Value", out JsonElement value) && value.ValueKind == JsonValueKind.Object)
                {
                    result.Value = ValueEnvelope.Parse(value);
                    if (result.MemberCount == 0) result.MemberCount = result.Value.Count;
                    if (!result.Truncated) result.Truncated = result.Value.Truncated;
                    return result;
                }
            }

            result.Data = String.IsNullOrEmpty(response.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(response.DataBase64);
            return result;
        }

        /// <inheritdoc/>
        public Task<ObjectWriteResponse> WriteValueAsync(string container, string key, ValueEnvelope value, WriteObjectRequest? options = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return WriteValueCoreAsync(container, key, null, value, options, token);
        }

        /// <inheritdoc/>
        public Task<ObjectWriteResponse> WriteValueAsync(string container, byte[] key, ValueEnvelope value, WriteObjectRequest? options = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return WriteValueCoreAsync(container, keyText, keyBase64, value, options, token);
        }

        private async Task<ObjectWriteResponse> WriteValueCoreAsync(string container, string? keyText, string? keyBase64, ValueEnvelope value, WriteObjectRequest? options, CancellationToken token)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ObjectWriteRules.RefuseAttributesForValue(options);
            ObjectWriteRules.RefuseConditionsOverWebsocket(options);

            WriteObjectRequest request = options ?? new WriteObjectRequest();
            object body = new
            {
                ValueType = value.Type.ToString(),
                Value = value.ToJson(),
                request.Labels,
                request.Tags,
                request.Object,
                request.NoOverwrite,
                request.TtlSeconds,
                ExpiresUtc = TimestampHelper.Format(request.ExpiresUtc),
                NoExpiry = request.NoExpiry ? (bool?)true : null
            };

            WsResponseEnvelope response = await SendAsync(WsOperationEnum.ObjectWrite, container, keyText, keyBase64, body, token).ConfigureAwait(false);
            return Require<ObjectWriteResponse>(response);
        }

        /// <inheritdoc/>
        public async Task<CommandReply> ExecuteCommandAsync(string container, CommandRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (String.IsNullOrEmpty(request.Command)) throw new ArgumentException("A command is required.", nameof(request));

            // "" is the empty key and is sent as is; a null Key (and no KeyBase64) is a keyless command.
            object body = new { request.Key, request.KeyBase64, request.Command, request.Arguments, request.ArgumentEncoding };
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.Command, container, request.Key, request.KeyBase64, body, token).ConfigureAwait(false);
            Throw(response);
            return response.Result == null ? new CommandReply(CommandReply.NullElement()) : CommandReply.FromResponse(response.Result.Value);
        }

        /// <inheritdoc/>
        public async Task<TransactionResult> ExecuteTransactionAsync(string container, TransactionRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            WsResponseEnvelope response = await SendAsync(WsOperationEnum.Transaction, container, null, request, token).ConfigureAwait(false);
            Throw(response);
            return response.Result == null ? new TransactionResult() : TransactionResult.FromResponse(response.Result.Value);
        }

        /// <summary>
        /// Take a backup of one container or of the whole node, waiting for it to complete. Durable mode only.
        /// </summary>
        /// <param name="request">What to back up; null backs up the whole node.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The backup.</returns>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode.</exception>
        public async Task<Backup> CreateBackupAsync(BackupCreateRequest? request = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.BackupCreate, null, null, request ?? new BackupCreateRequest(), token).ConfigureAwait(false);
            return Require<Backup>(response);
        }

        /// <summary>
        /// List backups, newest first.
        /// </summary>
        /// <param name="maxResults">Page size, 1 to 1000.</param>
        /// <param name="continuationToken">Token from the previous page, or null.</param>
        /// <param name="container">Only backups of this container, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of backups.</returns>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode.</exception>
        public async Task<EnumerationResult<Backup>> ListBackupsAsync(int maxResults = 100, string? continuationToken = null, string? container = null, CancellationToken token = default)
        {
            object body = new { MaxResults = maxResults, ContinuationToken = continuationToken, Container = container };
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.BackupList, null, null, body, token).ConfigureAwait(false);
            return Require<EnumerationResult<Backup>>(response);
        }

        /// <summary>
        /// Read a backup.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The backup, or null when it does not exist.</returns>
        public async Task<Backup?> ReadBackupAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.BackupRead, null, id, null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return null;
            return Require<Backup>(response);
        }

        /// <summary>
        /// Delete a backup.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted; false when it did not exist.</returns>
        public async Task<bool> DeleteBackupAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.BackupDelete, null, id, null, token).ConfigureAwait(false);
            if (response.StatusCode == 404) return false;
            Throw(response);
            return true;
        }

        /// <summary>
        /// Restore a backup.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="request">Where to restore; null restores into the original containers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The restore result.</returns>
        public async Task<BackupRestoreResult> RestoreBackupAsync(string id, BackupRestoreRequest? request = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.BackupRestore, null, id, request ?? new BackupRestoreRequest(), token).ConfigureAwait(false);
            return Require<BackupRestoreResult>(response);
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
            if (_OwnsAuth) _Auth!.Dispose();

            foreach (KeyValuePair<string, TaskCompletionSource<WsResponseEnvelope>> pending in _Pending)
            {
                pending.Value.TrySetException(new PepperXException(ApiErrorEnum.InternalError, 499, "The client was disposed before a response arrived."));
            }
            _Pending.Clear();
        }

        #endregion

        #region Private-Methods

        private Task<WsResponseEnvelope> SendAsync(WsOperationEnum operation, string? container, string? key, object? body, CancellationToken token)
        {
            return SendAsync(operation, container, key, null, null, body, token);
        }

        private Task<WsResponseEnvelope> SendAsync(WsOperationEnum operation, string? container, string? key, string? keyBase64, object? body, CancellationToken token)
        {
            return SendAsync(operation, container, key, keyBase64, null, body, token);
        }

        private Task<WsResponseEnvelope> SendAsync(WsOperationEnum operation, string? container, string? key, string? keyBase64, string? versionId, object? body, CancellationToken token)
        {
            return SendAsync(operation, container, null, key, keyBase64, versionId, body, token);
        }

        private Task<WsResponseEnvelope> SendAsync(WsOperationEnum operation, string? container, string? snapshot, string? key, string? keyBase64, string? versionId, object? body, CancellationToken token)
        {
            return SendAsync(operation, container, snapshot, key, keyBase64, versionId, body, null, token);
        }

        private async Task<WsResponseEnvelope> SendAsync(WsOperationEnum operation, string? container, string? snapshot, string? key, string? keyBase64, string? versionId, object? body, string? dataBase64, CancellationToken token)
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
                Snapshot = snapshot,
                Key = key,
                KeyBase64 = keyBase64,
                VersionId = versionId,
                Body = body,
                DataBase64 = dataBase64
            };

            byte[] payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope, SdkJson.Options));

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
                envelope = JsonSerializer.Deserialize<WsResponseEnvelope>(json, SdkJson.Options);
            }
            catch (JsonException)
            {
                // An unparseable message cannot be correlated to a request; skip it and keep receiving.
                return;
            }

            if (envelope == null) return;
            if (envelope.Error != null) envelope.Error.Code = PepperXErrorMap.ReadCode(json, true);

            bool isPush = String.Equals(envelope.Type, "Notification", StringComparison.Ordinal)
                || String.Equals(envelope.Type, "Overflow", StringComparison.Ordinal);

            if (isPush)
            {
                try
                {
                    WsNotificationEnvelope? notification = JsonSerializer.Deserialize<WsNotificationEnvelope>(json, SdkJson.Options);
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

        private static bool IsAbsent(WsResponseEnvelope response)
        {
            // A 404 is an absent object, except NoSuchVersion: the key exists but not the version asked for.
            if (response.StatusCode != 404) return false;
            string? code = response.Error == null ? null : (response.Error.Code ?? response.Error.Error.ToString());
            return !String.Equals(code, nameof(ApiErrorEnum.NoSuchVersion), StringComparison.Ordinal);
        }

        private static T Require<T>(WsResponseEnvelope response) where T : class
        {
            Throw(response);
            if (response.Result == null) throw new PepperXException(ApiErrorEnum.InternalError, response.StatusCode, "The server returned no result payload.");
            return JsonSerializer.Deserialize<T>(response.Result.Value.GetRawText(), SdkJson.Options)!;
        }

        private static void Throw(WsResponseEnvelope response)
        {
            if (response.Success) return;
            string? code = response.Error == null ? null : (response.Error.Code ?? response.Error.Error.ToString());
            ApiErrorEnum errorType = PepperXErrorMap.Classify(code, response.StatusCode);
            string message = response.Error?.Message ?? "The operation failed with status " + response.StatusCode + ".";
            string? body = response.Error == null ? null : JsonSerializer.Serialize(new { Error = code, Message = message, StatusCode = response.StatusCode, Context = response.Error.Context }, SdkJson.Options);
            throw PepperXException.Create(errorType, response.StatusCode, message, body);
        }

        #endregion
    }
}
