namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Web;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Typed client for the PepperX native REST API. Every method returns a typed object rather than a raw
    /// response body. PepperX is unauthenticated by design, so no credentials are required against a bare node; pass
    /// <see cref="PepperXAuthOptions"/> (or a shared <see cref="PepperXAuthenticator"/>) to reach PepperX through
    /// PepperX.Warden.
    /// This type is thread-safe and intended to be created once and reused.
    /// </summary>
    public sealed partial class PepperXRestClient : IDisposable, IPepperXCommandClient
    {
        #region Public-Members

        /// <summary>
        /// Base URL of the target PepperX node.
        /// </summary>
        public string BaseUrl
        {
            get
            {
                return _BaseUrl;
            }
        }

        /// <summary>
        /// The authenticator applied to every request, or null when the client sends no credentials.
        /// </summary>
        public PepperXAuthenticator? Authenticator
        {
            get
            {
                return _Auth;
            }
        }

        #endregion

        #region Private-Members

        private readonly string _BaseUrl;
        private readonly HttpClient _Http;
        private readonly bool _OwnsHttp;
        private readonly PepperXAuthenticator? _Auth;
        private readonly bool _OwnsAuth;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a client against a PepperX node.
        /// </summary>
        /// <param name="baseUrl">Base URL, for example <c>http://localhost:8000</c>.</param>
        /// <param name="timeout">Request timeout. Default 100 seconds.</param>
        /// <exception cref="ArgumentNullException"><paramref name="baseUrl"/> is null or empty.</exception>
        public PepperXRestClient(string baseUrl, TimeSpan? timeout = null)
        {
            if (String.IsNullOrEmpty(baseUrl)) throw new ArgumentNullException(nameof(baseUrl));

            _BaseUrl = baseUrl.TrimEnd('/');
            _Http = new HttpClient { BaseAddress = new Uri(_BaseUrl), Timeout = timeout ?? TimeSpan.FromSeconds(100) };
            _OwnsHttp = true;
        }

        /// <summary>
        /// Instantiate a client over a caller-supplied <see cref="HttpClient"/>. The client is not disposed by
        /// this instance.
        /// </summary>
        /// <param name="baseUrl">Base URL.</param>
        /// <param name="httpClient">HTTP client to use.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public PepperXRestClient(string baseUrl, HttpClient httpClient)
        {
            if (String.IsNullOrEmpty(baseUrl)) throw new ArgumentNullException(nameof(baseUrl));
            _BaseUrl = baseUrl.TrimEnd('/');
            _Http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _OwnsHttp = false;
        }

        /// <summary>
        /// Instantiate a client that authenticates to PepperX.Warden. Session tokens are issued and refreshed through the
        /// token routes at <see cref="PepperXAuthOptions.TokenBaseUrl"/>, or at <paramref name="baseUrl"/> when it is null.
        /// </summary>
        /// <param name="baseUrl">Base URL, for example <c>http://127.0.0.1:8000</c>.</param>
        /// <param name="auth">Authentication options; null or <see cref="PepperXAuthModeEnum.None"/> sends no credentials.</param>
        /// <param name="timeout">Request timeout. Default 100 seconds.</param>
        /// <exception cref="ArgumentNullException"><paramref name="baseUrl"/> is null or empty.</exception>
        /// <exception cref="ArgumentException">The options are incomplete for their mode.</exception>
        public PepperXRestClient(string baseUrl, PepperXAuthOptions? auth, TimeSpan? timeout = null)
            : this(baseUrl, timeout)
        {
            if (auth != null && auth.Mode != PepperXAuthModeEnum.None)
            {
                _Auth = new PepperXAuthenticator(auth, _BaseUrl, _Http);
                _OwnsAuth = true;
            }
        }

        /// <summary>
        /// Instantiate a client that uses a shared authenticator, for example one also used by a
        /// <see cref="PepperXWebsocketClient"/>. The authenticator is not disposed by this instance.
        /// </summary>
        /// <param name="baseUrl">Base URL.</param>
        /// <param name="authenticator">Authenticator.</param>
        /// <param name="timeout">Request timeout. Default 100 seconds.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public PepperXRestClient(string baseUrl, PepperXAuthenticator authenticator, TimeSpan? timeout = null)
            : this(baseUrl, timeout)
        {
            _Auth = authenticator ?? throw new ArgumentNullException(nameof(authenticator));
            _OwnsAuth = false;
        }

        /// <summary>
        /// Instantiate an authenticating client over a caller-supplied <see cref="HttpClient"/>, which is not disposed by
        /// this instance.
        /// </summary>
        /// <param name="baseUrl">Base URL.</param>
        /// <param name="httpClient">HTTP client to use.</param>
        /// <param name="auth">Authentication options; null or <see cref="PepperXAuthModeEnum.None"/> sends no credentials.</param>
        /// <exception cref="ArgumentNullException"><paramref name="baseUrl"/> or <paramref name="httpClient"/> is null.</exception>
        /// <exception cref="ArgumentException">The options are incomplete for their mode.</exception>
        public PepperXRestClient(string baseUrl, HttpClient httpClient, PepperXAuthOptions? auth)
            : this(baseUrl, httpClient)
        {
            if (auth != null && auth.Mode != PepperXAuthModeEnum.None)
            {
                _Auth = new PepperXAuthenticator(auth, _BaseUrl, _Http);
                _OwnsAuth = true;
            }
        }

        #endregion

        #region Public-Methods-Health

        /// <summary>
        /// Check that the node is reachable and healthy.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the node responds successfully.</returns>
        public async Task<bool> HealthAsync(CancellationToken token = default)
        {
            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/api/health")))
                using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
                {
                    return response.IsSuccessStatusCode;
                }
            }
            catch (HttpRequestException)
            {
                return false;
            }
        }

        #endregion

        #region Public-Methods-Containers

        /// <summary>
        /// Create a container.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="tags">Optional container tags.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created container.</returns>
        /// <exception cref="PepperXException">The server rejected the request, for example when the name exists.</exception>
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
        /// <exception cref="PepperXException">The server rejected the request, for example when the name exists.</exception>
        public async Task<ContainerResponse> CreateContainerAsync(string name, Dictionary<string, string>? tags, long? defaultTtlSeconds, CancellationToken token = default)
        {
            object body = new { Name = name, Tags = tags, DefaultTtlSeconds = defaultTtlSeconds };
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, Path("/v1.0/containers")) { Content = JsonBody(body) })
            {
                return await SendAsync<ContainerResponse>(request, token).ConfigureAwait(false);
            }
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
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Put, Path("/v1.0/containers")) { Content = JsonBody(request) })
            {
                return await SendAsync<ContainerResponse>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a container by name.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null when it does not exist.</returns>
        public async Task<ContainerResponse?> ReadContainerAsync(string name, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/containers/" + Escape(name))))
            {
                return await SendOrNullAsync<ContainerResponse>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Determine whether a container exists.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the container exists.</returns>
        public async Task<bool> ContainerExistsAsync(string name, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Head, Path("/v1.0/containers/" + Escape(name))))
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                return response.StatusCode != HttpStatusCode.NotFound;
            }
        }

        /// <summary>
        /// Enumerate containers.
        /// </summary>
        /// <param name="query">Enumeration query. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of containers.</returns>
        public async Task<EnumerationResult<ContainerResponse>> EnumerateContainersAsync(EnumerationQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, Path("/v1.0/containers/enumerate")) { Content = JsonBody(query ?? new EnumerationQuery()) })
            {
                return await SendAsync<EnumerationResult<ContainerResponse>>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Replace a container's tags.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="tags">New tag set.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container.</returns>
        /// <exception cref="PepperXException">The container does not exist.</exception>
        public async Task<ContainerResponse> UpdateContainerTagsAsync(string name, Dictionary<string, string> tags, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, Path("/v1.0/containers/" + Escape(name) + "/tags")) { Content = JsonBody(tags ?? new Dictionary<string, string>()) })
            {
                return await SendAsync<ContainerResponse>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Set or clear a container's default time-to-live. Writes that specify no expiry expire this many
        /// seconds after they are made. The server clamps large values.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="seconds">Default time-to-live in seconds, or null or zero to clear it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container.</returns>
        /// <exception cref="PepperXException">The container does not exist.</exception>
        public async Task<ContainerResponse> SetContainerDefaultTtlAsync(string name, long? seconds, CancellationToken token = default)
        {
            Dictionary<string, object?> body = new Dictionary<string, object?> { { "Seconds", seconds } };
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, Path("/v1.0/containers/" + Escape(name) + "/default-ttl")) { Content = JsonBody(body) })
            {
                return await SendAsync<ContainerResponse>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete a container.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="force">When true, deletes the container's objects first.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="PepperXException">The container is missing, or is not empty and force was not requested.</exception>
        public async Task DeleteContainerAsync(string name, bool force = false, CancellationToken token = default)
        {
            string path = Path("/v1.0/containers/" + Escape(name)) + (force ? "?force=true" : String.Empty);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Delete, path))
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Public-Methods-Objects

        /// <summary>
        /// Write an object from a byte array. See the stream overload for how user metadata, content headers, and
        /// conditions travel.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key. May contain any characters, including slashes.</param>
        /// <param name="data">Payload bytes.</param>
        /// <param name="metadata">Optional content type, labels, tags, metadata object, overwrite behavior, expiry, user
        /// metadata, content headers, and write conditions.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="ArgumentException">The write conditions are invalid.</exception>
        /// <exception cref="PreconditionFailedException">A write condition did not hold (412); nothing was written.</exception>
        /// <exception cref="ConditionalWriteConflictException">A conditional write lost a race (409); read again and retry.</exception>
        /// <exception cref="PepperXException">The server rejected the write.</exception>
        public async Task<ObjectWriteResponse> WriteObjectAsync(string container, string key, byte[] data, WriteObjectRequest? metadata = null, CancellationToken token = default)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            using (MemoryStream stream = new MemoryStream(data, false))
            {
                return await WriteObjectAsync(container, key, stream, metadata, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Write an object by streaming a payload, without buffering it in memory (a raw <c>PUT</c>, with the metadata,
        /// user metadata, content headers, and conditions as headers). When a user metadata value or content header is not
        /// printable US-ASCII, the write is sent as JSON (<c>POST .../object</c>) instead so the value survives; the stream
        /// is then buffered in memory and sent as base64.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="payload">Payload stream, read to end.</param>
        /// <param name="metadata">Optional content type, labels, tags, metadata object, overwrite behavior, expiry, user
        /// metadata, content headers, and write conditions.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="ArgumentException"><see cref="WriteObjectRequest.IfNoneMatch"/> is not <c>*</c>, or a condition is
        /// combined with <see cref="WriteObjectRequest.NoOverwrite"/>.</exception>
        /// <exception cref="PreconditionFailedException">A write condition did not hold (412); nothing was written.</exception>
        /// <exception cref="ConditionalWriteConflictException">A conditional write lost a race (409); read again and retry.</exception>
        /// <exception cref="PepperXException">The server rejected the write, for example 404 for
        /// <see cref="WriteObjectRequest.IfMatch"/> on a key with no current value.</exception>
        public Task<ObjectWriteResponse> WriteObjectAsync(string container, string key, Stream payload, WriteObjectRequest? metadata = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return WriteObjectCoreAsync(container, PepperXKey.QueryParameter(key), payload, metadata, token);
        }

        /// <summary>
        /// Write an object from a byte array, addressing the key as bytes. Bytes that are valid UTF-8 address the
        /// same key as the text overload; other bytes travel as <c>keyBase64</c>.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes. The empty array is the empty key, which the server refuses on object routes.</param>
        /// <param name="data">Payload bytes.</param>
        /// <param name="metadata">Optional content type, labels, tags, metadata object, overwrite behavior, and expiry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="PepperXException">The server rejected the write.</exception>
        public async Task<ObjectWriteResponse> WriteObjectAsync(string container, byte[] key, byte[] data, WriteObjectRequest? metadata = null, CancellationToken token = default)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            using (MemoryStream stream = new MemoryStream(data, false))
            {
                return await WriteObjectAsync(container, key, stream, metadata, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Write an object by streaming a payload, addressing the key as bytes.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes. The empty array is the empty key, which the server refuses on object routes.</param>
        /// <param name="payload">Payload stream, read to end.</param>
        /// <param name="metadata">Optional content type, labels, tags, metadata object, overwrite behavior, and expiry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="PepperXException">The server rejected the write.</exception>
        public Task<ObjectWriteResponse> WriteObjectAsync(string container, byte[] key, Stream payload, WriteObjectRequest? metadata = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return WriteObjectCoreAsync(container, PepperXKey.QueryParameter(key), payload, metadata, token);
        }

        private async Task<ObjectWriteResponse> WriteObjectCoreAsync(string container, string keyQuery, Stream payload, WriteObjectRequest? metadata, CancellationToken token)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            ObjectWriteRules.ValidateConditions(metadata);

            // A header value must be US-ASCII; anything else travels in the JSON form so it survives.
            if (metadata != null && !ObjectWriteRules.AttributesFitInHeaders(metadata))
                return await WriteObjectJsonAsync(container, keyQuery, payload, metadata, token).ConfigureAwait(false);

            string path = ObjectPath(container, keyQuery);
            if (metadata != null && metadata.NoOverwrite) path += "&nooverwrite=true";

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, path))
            using (StreamContent content = new StreamContent(payload))
            {
                if (metadata != null)
                {
                    if (!String.IsNullOrEmpty(metadata.ContentType))
                        content.Headers.TryAddWithoutValidation("Content-Type", metadata.ContentType);
                    AddWriteHeaders(content, metadata);
                    AddAttributeHeaders(request, content, metadata);
                    AddConditionHeaders(request, metadata);
                }

                request.Content = content;
                return await SendWriteAsync(request, metadata, token).ConfigureAwait(false);
            }
        }

        private async Task<ObjectWriteResponse> WriteObjectJsonAsync(string container, string keyQuery, Stream payload, WriteObjectRequest metadata, CancellationToken token)
        {
            byte[] data;
            using (MemoryStream buffer = new MemoryStream())
            {
                await payload.CopyToAsync(buffer, token).ConfigureAwait(false);
                data = buffer.ToArray();
            }

            object body = new
            {
                metadata.ContentType,
                DataBase64 = Convert.ToBase64String(data),
                Labels = metadata.Labels != null && metadata.Labels.Count > 0 ? metadata.Labels : null,
                Tags = metadata.Tags != null && metadata.Tags.Count > 0 ? metadata.Tags : null,
                metadata.Object,
                NoOverwrite = metadata.NoOverwrite ? (bool?)true : null,
                metadata.TtlSeconds,
                ExpiresUtc = TimestampHelper.Format(metadata.ExpiresUtc),
                NoExpiry = metadata.NoExpiry ? (bool?)true : null,
                UserMetadata = ObjectWriteRules.NullIfEmpty(metadata.UserMetadata),
                ContentDisposition = ObjectWriteRules.NullIfEmpty(metadata.ContentDisposition),
                ContentEncoding = ObjectWriteRules.NullIfEmpty(metadata.ContentEncoding),
                ContentLanguage = ObjectWriteRules.NullIfEmpty(metadata.ContentLanguage),
                CacheControl = ObjectWriteRules.NullIfEmpty(metadata.CacheControl),
                ExpiresHeader = ObjectWriteRules.NullIfEmpty(metadata.ExpiresHeader)
            };

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, ObjectPath(container, keyQuery)) { Content = JsonBody(body) })
            {
                AddConditionHeaders(request, metadata);
                return await SendWriteAsync(request, metadata, token).ConfigureAwait(false);
            }
        }

        private async Task<ObjectWriteResponse> SendWriteAsync(HttpRequestMessage request, WriteObjectRequest? metadata, CancellationToken token)
        {
            try
            {
                return await SendAsync<ObjectWriteResponse>(request, token).ConfigureAwait(false);
            }
            catch (PepperXException ex) when (ex.StatusCode == 409 && ex.ErrorType == ApiErrorEnum.Conflict && ObjectWriteRules.IsConditional(metadata))
            {
                // The condition held when checked, but another write of the key committed first.
                throw new ConditionalWriteConflictException(ex.StatusCode, ex.Message, ex.Body);
            }
        }

        /// <summary>
        /// Read an object into memory.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and identifying headers, or null when the object does not exist.</returns>
        public Task<ObjectReadResult?> ReadObjectAsync(string container, string key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectCoreAsync(container, PepperXKey.QueryParameter(key), null, token);
        }

        /// <summary>
        /// Read an object into memory with options: a version ID and the conditional request headers
        /// (<c>If-Match</c>, <c>If-None-Match</c>, <c>If-Modified-Since</c>, <c>If-Unmodified-Since</c>).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="options">The version and conditions, or null for an unconditional read of the current value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and identifying headers; a result with <see cref="ObjectReadResult.NotModified"/> true and
        /// no data when the server answered <c>304 Not Modified</c>; or null when the object does not exist.</returns>
        /// <exception cref="PreconditionFailedException"><see cref="ObjectReadOptions.IfMatch"/> or
        /// <see cref="ObjectReadOptions.IfUnmodifiedSince"/> did not hold (412).</exception>
        /// <exception cref="NoSuchVersionException">The key has no version with <see cref="ObjectReadOptions.VersionId"/> (404).</exception>
        /// <exception cref="MethodNotAllowedException"><see cref="ObjectReadOptions.VersionId"/> names a delete marker (405).</exception>
        public Task<ObjectReadResult?> ReadObjectAsync(string container, string key, ObjectReadOptions? options, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectCoreAsync(container, PepperXKey.QueryParameter(key), options, token);
        }

        /// <summary>
        /// Read an object into memory with options: a version ID and the conditional request headers.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>. The empty array is the empty key, which the server refuses on object routes.</param>
        /// <param name="options">The version and conditions, or null for an unconditional read of the current value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and identifying headers; a result with <see cref="ObjectReadResult.NotModified"/> true and
        /// no data when the server answered <c>304 Not Modified</c>; or null when the object does not exist.</returns>
        /// <exception cref="PreconditionFailedException"><see cref="ObjectReadOptions.IfMatch"/> or
        /// <see cref="ObjectReadOptions.IfUnmodifiedSince"/> did not hold (412).</exception>
        /// <exception cref="NoSuchVersionException">The key has no version with <see cref="ObjectReadOptions.VersionId"/> (404).</exception>
        /// <exception cref="MethodNotAllowedException"><see cref="ObjectReadOptions.VersionId"/> names a delete marker (405).</exception>
        public Task<ObjectReadResult?> ReadObjectAsync(string container, byte[] key, ObjectReadOptions? options, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectCoreAsync(container, PepperXKey.QueryParameter(key), options, token);
        }

        /// <summary>
        /// Read an object into memory.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>. The empty array is the empty key, which the server refuses on object routes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The payload and identifying headers, or null when the object does not exist.</returns>
        public Task<ObjectReadResult?> ReadObjectAsync(string container, byte[] key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectCoreAsync(container, PepperXKey.QueryParameter(key), null, token);
        }

        private async Task<ObjectReadResult?> ReadObjectCoreAsync(string container, string keyQuery, ObjectReadOptions? options, CancellationToken token)
        {
            string? versionId = options?.VersionId;
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, ObjectPath(container, keyQuery) + VersionQuery(versionId)))
            {
                AddReadConditionHeaders(request, options);
                using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
                {
                    return await ReadResultAsync(response, token).ConfigureAwait(false);
                }
            }
        }

        private async Task<ObjectReadResult?> ReadResultAsync(HttpResponseMessage response, CancellationToken token)
        {
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                // 304: the caller's copy is current. No body; only the validators and the version ID.
                return new ObjectReadResult
                {
                    NotModified = true,
                    VersionId = Header(response, VersionIdHeader),
                    ETag = response.Headers.ETag?.Tag ?? RawHeader(response, "ETag"),
                    LastModifiedUtc = response.Content.Headers.LastModified?.UtcDateTime
                };
            }

            if (response.StatusCode == HttpStatusCode.NotFound && !await IsNoSuchVersionAsync(response, token).ConfigureAwait(false)) return null;
            await EnsureSuccessAsync(response, token).ConfigureAwait(false);

            return new ObjectReadResult
            {
                Data = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false),
                ContentType = response.Content.Headers.ContentType?.ToString(),
                ExtentId = Header(response, "x-pepperx-extent-id"),
                Sha256 = Header(response, "x-pepperx-sha256"),
                HasMetadataObject = Header(response, "x-pepperx-object-available") == "true",
                ExpiresUtc = TimestampHelper.Parse(Header(response, "x-pepperx-expires-utc")),
                ValueType = ValueTypeHeader(response),
                Version = LongHeader(response, "x-pepperx-version"),
                MemberCount = LongHeader(response, "x-pepperx-member-count"),
                VersionId = Header(response, VersionIdHeader),
                ETag = response.Headers.ETag?.Tag ?? Header(response, "ETag"),
                LastModifiedUtc = response.Content.Headers.LastModified?.UtcDateTime,
                UserMetadata = UserMetadataHeaders(response),
                ContentDisposition = RawHeader(response, "Content-Disposition"),
                ContentEncoding = RawHeader(response, "Content-Encoding"),
                ContentLanguage = RawHeader(response, "Content-Language"),
                CacheControl = RawHeader(response, "Cache-Control"),
                ExpiresHeader = RawHeader(response, "Expires")
            };
        }

        /// <summary>
        /// Open an object for streaming, without buffering it in memory. The caller disposes the returned
        /// stream.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A readable payload stream, or null when the object does not exist.</returns>
        public Task<Stream?> OpenObjectAsync(string container, string key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return OpenObjectCoreAsync(container, PepperXKey.QueryParameter(key), null, token);
        }

        /// <summary>
        /// Open an object for streaming, without buffering it in memory. The caller disposes the returned
        /// stream.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>. The empty array is the empty key, which the server refuses on object routes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A readable payload stream, or null when the object does not exist.</returns>
        public Task<Stream?> OpenObjectAsync(string container, byte[] key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return OpenObjectCoreAsync(container, PepperXKey.QueryParameter(key), null, token);
        }

        private async Task<Stream?> OpenObjectCoreAsync(string container, string keyQuery, string? versionId, CancellationToken token)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, ObjectPath(container, keyQuery) + VersionQuery(versionId));
            HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound && (versionId == null || !await IsNoSuchVersionAsync(response, token).ConfigureAwait(false)))
            {
                response.Dispose();
                request.Dispose();
                return null;
            }

            try
            {
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                return await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                response.Dispose();
                request.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Read an object's metadata, including labels, tags, and the freeform metadata object.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The metadata, or null when the object does not exist.</returns>
        public Task<ObjectMetadata?> ReadObjectMetadataAsync(string container, string key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectMetadataCoreAsync(container, PepperXKey.QueryParameter(key), null, token);
        }

        /// <summary>
        /// Read an object's metadata, including labels, tags, and the freeform metadata object.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>. The empty array is the empty key, which the server refuses on object routes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The metadata, or null when the object does not exist.</returns>
        public Task<ObjectMetadata?> ReadObjectMetadataAsync(string container, byte[] key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadObjectMetadataCoreAsync(container, PepperXKey.QueryParameter(key), null, token);
        }

        private async Task<ObjectMetadata?> ReadObjectMetadataCoreAsync(string container, string keyQuery, string? versionId, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, ObjectMetadataPath(container, keyQuery) + VersionQuery(versionId)))
            {
                return await SendOrNullAsync<ObjectMetadata>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Update an object's metadata. The payload is preserved.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="update">Metadata changes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result for the rewritten object.</returns>
        /// <exception cref="PepperXException">The object does not exist.</exception>
        public Task<ObjectWriteResponse> UpdateObjectMetadataAsync(string container, string key, UpdateMetadataRequest update, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return UpdateObjectMetadataCoreAsync(container, PepperXKey.QueryParameter(key), update, null, token);
        }

        /// <summary>
        /// Update an object's metadata. The payload is preserved.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>. The empty array is the empty key, which the server refuses on object routes.</param>
        /// <param name="update">Metadata changes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result for the rewritten object.</returns>
        /// <exception cref="PepperXException">The object does not exist.</exception>
        public Task<ObjectWriteResponse> UpdateObjectMetadataAsync(string container, byte[] key, UpdateMetadataRequest update, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return UpdateObjectMetadataCoreAsync(container, PepperXKey.QueryParameter(key), update, null, token);
        }

        private async Task<ObjectWriteResponse> UpdateObjectMetadataCoreAsync(string container, string keyQuery, UpdateMetadataRequest update, string? versionId, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, ObjectMetadataPath(container, keyQuery) + VersionQuery(versionId)) { Content = JsonBody(update ?? new UpdateMetadataRequest()) })
            {
                return await SendAsync<ObjectWriteResponse>(request, token).ConfigureAwait(false);
            }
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
            return UpdateExpiryCoreAsync(container, PepperXKey.QueryParameter(key), update, token);
        }

        /// <summary>
        /// Set, change, or clear an object's expiry. Leave both <see cref="UpdateExpiryRequest.ExpiresUtc"/>
        /// and <see cref="UpdateExpiryRequest.TtlSeconds"/> null to clear it.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>. The empty array is the empty key, which the server refuses on object routes.</param>
        /// <param name="update">Expiry change and condition.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result; <see cref="ObjectExpiryResponse.Applied"/> is false when the condition was not met.</returns>
        /// <exception cref="PepperXException">The object does not exist or has already expired, or the request is invalid.</exception>
        public Task<ObjectExpiryResponse> UpdateExpiryAsync(string container, byte[] key, UpdateExpiryRequest update, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return UpdateExpiryCoreAsync(container, PepperXKey.QueryParameter(key), update, token);
        }

        private async Task<ObjectExpiryResponse> UpdateExpiryCoreAsync(string container, string keyQuery, UpdateExpiryRequest update, CancellationToken token)
        {
            object body = ExpiryBody(update ?? new UpdateExpiryRequest());
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, Path("/v1.0/containers/" + Escape(container) + "/object/expiry?" + keyQuery)) { Content = JsonBody(body) })
            {
                return await SendAsync<ObjectExpiryResponse>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Determine whether an object exists.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the object exists.</returns>
        public Task<bool> ObjectExistsAsync(string container, string key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ObjectExistsCoreAsync(container, PepperXKey.QueryParameter(key), null, token);
        }

        /// <summary>
        /// Determine whether an object exists.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>. The empty array is the empty key, which the server refuses on object routes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the object exists.</returns>
        public Task<bool> ObjectExistsAsync(string container, byte[] key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ObjectExistsCoreAsync(container, PepperXKey.QueryParameter(key), null, token);
        }

        private async Task<bool> ObjectExistsCoreAsync(string container, string keyQuery, string? versionId, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Head, ObjectPath(container, keyQuery) + VersionQuery(versionId)))
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                // A delete marker's version ID answers 405: it is a version, but there is no object to read.
                if (versionId != null && (int)response.StatusCode == 405) return false;
                return response.StatusCode != HttpStatusCode.NotFound;
            }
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
            return DeleteObjectBoolAsync(container, PepperXKey.QueryParameter(key), token);
        }

        /// <summary>
        /// Delete an object.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="key">Key bytes; bytes that are not valid UTF-8 travel as <c>keyBase64</c>. The empty array is the empty key, which the server refuses on object routes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an object was deleted; false when it did not exist.</returns>
        public Task<bool> DeleteObjectAsync(string container, byte[] key, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return DeleteObjectBoolAsync(container, PepperXKey.QueryParameter(key), token);
        }

        private async Task<bool> DeleteObjectBoolAsync(string container, string keyQuery, CancellationToken token)
        {
            ObjectDeleteResult result = await DeleteObjectCoreAsync(container, keyQuery, null, token).ConfigureAwait(false);
            return result.Deleted;
        }

        private async Task<ObjectDeleteResult> DeleteObjectCoreAsync(string container, string keyQuery, string? versionId, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Delete, ObjectPath(container, keyQuery) + VersionQuery(versionId)))
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound && !await IsNoSuchVersionAsync(response, token).ConfigureAwait(false)) return new ObjectDeleteResult();
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                return DeleteResultFromHeaders(Header(response, VersionIdHeader), Header(response, DeleteMarkerHeader), versionId);
            }
        }

        /// <summary>
        /// Enumerate or search objects within a container by key prefix, labels, and tags.
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="query">Enumeration query. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of object metadata.</returns>
        public async Task<EnumerationResult<ObjectMetadata>> EnumerateObjectsAsync(string container, EnumerationQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, Path("/v1.0/containers/" + Escape(container) + "/objects/enumerate")) { Content = JsonBody(query ?? new EnumerationQuery()) })
            {
                return await SendAsync<EnumerationResult<ObjectMetadata>>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Search objects across containers.
        /// </summary>
        /// <param name="query">Enumeration query; set its container list to restrict the search.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of object metadata.</returns>
        public async Task<EnumerationResult<ObjectMetadata>> SearchAsync(EnumerationQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, Path("/v1.0/objects/enumerate")) { Content = JsonBody(query ?? new EnumerationQuery()) })
            {
                return await SendAsync<EnumerationResult<ObjectMetadata>>(request, token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Public-Methods-Admin

        /// <summary>
        /// Read aggregate statistics.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Statistics across containers, storage, database, and nodes.</returns>
        public async Task<StatisticsResponse> StatisticsAsync(CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/admin/stats")))
            {
                return await SendAsync<StatisticsResponse>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List cluster nodes.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Cluster nodes and their liveness.</returns>
        public async Task<List<NodeResponse>> NodesAsync(CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/admin/nodes")))
            {
                return await SendAsync<List<NodeResponse>>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read health details, including the node's mode.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Health details.</returns>
        /// <exception cref="PepperXException">The node did not answer successfully.</exception>
        public async Task<HealthInfo> HealthInfoAsync(CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/api/health")))
            {
                return await SendAsync<HealthInfo>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read the node's mode: Durable or Memory.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The mode.</returns>
        public async Task<ServerModeEnum> ServerModeAsync(CancellationToken token = default)
        {
            HealthInfo health = await HealthInfoAsync(token).ConfigureAwait(false);
            return health.Mode;
        }

        /// <summary>
        /// Read memory accounting (<c>GET /v1.0/admin/memory</c>). A Durable node answers 200 with
        /// <see cref="MemoryStatistics.Applicable"/> false and zero counters; it does not raise.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Memory statistics; check <see cref="MemoryStatistics.Applicable"/>.</returns>
        public async Task<MemoryStatistics> MemoryStatisticsAsync(CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/admin/memory")))
            {
                return await SendAsync<MemoryStatistics>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read the largest keys on a Memory-mode node (<c>GET /v1.0/admin/memory/top-keys</c>). A Durable node answers
        /// 200 with <see cref="TopKeysResponse.Applicable"/> false and no keys; it does not raise.
        /// </summary>
        /// <param name="count">Maximum keys, or null for the server default.</param>
        /// <param name="container">Only keys in this container, or null for every container.</param>
        /// <param name="valueType">Only keys of this value type, or null for every type.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The largest keys, largest first; check <see cref="TopKeysResponse.Applicable"/>.</returns>
        public async Task<TopKeysResponse> TopKeysAsync(int? count = null, string? container = null, ValueTypeEnum? valueType = null, CancellationToken token = default)
        {
            List<string> query = new List<string>();
            if (count.HasValue) query.Add("count=" + count.Value.ToString(CultureInfo.InvariantCulture));
            if (!String.IsNullOrEmpty(container)) query.Add("container=" + Escape(container));
            if (valueType.HasValue) query.Add("valueType=" + Escape(valueType.Value.ToString()));
            string path = Path("/v1.0/admin/memory/top-keys") + (query.Count > 0 ? "?" + String.Join("&", query) : String.Empty);

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, path))
            {
                JsonElement body = await SendAsync<JsonElement>(request, token).ConfigureAwait(false);
                return TopKeysResponse.Parse(body);
            }
        }

        /// <summary>
        /// Change a Memory-mode node's memory limit, eviction policy, or sampling at once (<c>PUT /v1.0/admin/memory</c>),
        /// as Redis <c>CONFIG SET</c> does; the node also saves it to its settings file. Lowering the limit evicts in the
        /// background or, under <c>noeviction</c>, refuses growth until usage falls.
        /// </summary>
        /// <param name="update">The fields to change; unset fields are left alone.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Memory statistics after the change.</returns>
        /// <exception cref="NotSupportedInModeException">The node runs in Durable mode.</exception>
        /// <exception cref="PepperXException">A value is out of range (400, naming the field).</exception>
        public async Task<MemoryStatistics> UpdateMemoryAsync(MemoryUpdateRequest update, CancellationToken token = default)
        {
            if (update == null) throw new ArgumentNullException(nameof(update));
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, Path("/v1.0/admin/memory")))
            {
                request.Content = JsonBody(update);
                return await SendAsync<MemoryStatistics>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read the node's settings (<c>GET /v1.0/admin/settings</c>), including the <c>Memory</c>, <c>StructuredValues</c>,
        /// and <c>RespDataTypes</c> blocks. <see cref="ServerSettings.Mode"/> is the mode in the settings file, which can
        /// differ from the running mode after an update.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Node settings.</returns>
        public async Task<ServerSettings> ReadSettingsAsync(CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/admin/settings")))
            {
                return await SendAsync<ServerSettings>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Apply a partial settings update (<c>PUT /v1.0/admin/settings</c>) and save it to the node's settings file.
        /// <see cref="ServerSettings.AppliedLive"/> names what took effect at once and
        /// <see cref="ServerSettings.RestartRequired"/> what waits for the next start; a mode switch adds a data-loss notice
        /// to <see cref="ServerSettings.Warnings"/>.
        /// </summary>
        /// <param name="update">The fields to change; unset fields are left alone.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Settings after the update.</returns>
        /// <exception cref="PepperXException">A value is out of range (400, naming the field), or a setting has another value for the
        /// whole cluster (409 <see cref="ApiErrorEnum.Conflict"/>): change it with <see cref="UpdateClusterSettingsAsync"/>, or
        /// release it first with <see cref="ReleaseClusterSettingAsync"/>.</exception>
        public async Task<ServerSettings> UpdateSettingsAsync(SettingsUpdateRequest update, CancellationToken token = default)
        {
            if (update == null) throw new ArgumentNullException(nameof(update));
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, Path("/v1.0/admin/settings")))
            {
                request.Content = JsonBody(update);
                return await SendAsync<ServerSettings>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Give settings one value for the whole cluster (<c>PUT /v1.0/admin/settings?scope=cluster</c>). Every running controller
        /// uses them within moments, and one that starts later uses them from its start. One controller alone cannot change them
        /// until they are released with <see cref="ReleaseClusterSettingAsync"/>. The controller waits up to 5 seconds for the others.
        /// </summary>
        /// <param name="update">The fields to set. Unset fields are left alone. <see cref="SettingsUpdateRequest.Mode"/> cannot be set for the cluster.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Settings of the controller that answers, with <see cref="ServerSettings.Cluster"/>, which says what became of the change on each controller.</returns>
        /// <exception cref="NotSupportedInModeException">The controller runs in Memory mode.</exception>
        /// <exception cref="PepperXException">A value is out of range or cannot be set for the cluster (400, naming the field).</exception>
        public async Task<ServerSettings> UpdateClusterSettingsAsync(SettingsUpdateRequest update, CancellationToken token = default)
        {
            if (update == null) throw new ArgumentNullException(nameof(update));
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, Path("/v1.0/admin/settings?scope=cluster")))
            {
                request.Content = JsonBody(update);
                return await SendAsync<ServerSettings>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read the settings that have one value for the whole cluster, and which controllers use them
        /// (<c>GET /v1.0/admin/settings/cluster</c>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Settings of the cluster. Without any, <see cref="ClusterSettings.Settings"/> is empty.</returns>
        /// <exception cref="NotSupportedInModeException">The controller runs in Memory mode.</exception>
        public async Task<ClusterSettings> ReadClusterSettingsAsync(CancellationToken token = default)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/admin/settings/cluster")))
            {
                return await SendAsync<ClusterSettings>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Let each controller have its own value of a setting again (<c>DELETE /v1.0/admin/settings/cluster/{name}</c>). Each keeps
        /// the value that it has until it is given another.
        /// </summary>
        /// <param name="name">Name of the setting, as in <see cref="ClusterSettings.Settings"/>, for example
        /// <c>nameof(SettingsUpdateRequest.DistributedRepairConcurrency)</c>. Upper and lower case matter.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What the cluster still has, or null when the setting was not set for the cluster.</returns>
        /// <exception cref="NotSupportedInModeException">The controller runs in Memory mode.</exception>
        public async Task<ClusterSettings?> ReleaseClusterSettingAsync(string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Delete, Path("/v1.0/admin/settings/cluster/" + Escape(name))))
            {
                return await SendOrNullAsync<ClusterSettings>(request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a search index's definition and statistics through the REST index route
        /// (<c>GET /v1.0/containers/{container}/indexes/{name}</c>, the FT.INFO fields as JSON).
        /// </summary>
        /// <param name="container">Container name.</param>
        /// <param name="name">Index name or alias.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The report, or null when the container or the index does not exist.</returns>
        public async Task<SearchIndexInfo?> ReadIndexInfoAsync(string container, string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(container)) throw new ArgumentNullException(nameof(container));
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/containers/" + Escape(container) + "/indexes/" + Escape(name))))
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                using (JsonDocument document = JsonDocument.Parse(body))
                {
                    return SearchIndexInfo.Parse(document.RootElement);
                }
            }
        }

        /// <summary>
        /// Ask the node to exit so its restart policy brings it back on the current settings file. A Memory-mode node
        /// loses every key on restart, so it refuses unless <paramref name="confirmDataLoss"/> is true.
        /// </summary>
        /// <param name="confirmDataLoss">Confirm that a Memory-mode node may discard its data.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="DataLossConfirmationRequiredException">Memory mode without confirmation.</exception>
        public async Task RestartAsync(bool confirmDataLoss = false, CancellationToken token = default)
        {
            string path = Path("/v1.0/admin/restart") + (confirmDataLoss ? "?confirmDataLoss=true" : String.Empty);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, path))
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Public-Methods-Data-Types

        /// <inheritdoc/>
        public Task<ValueReadResult?> ReadValueAsync(string container, string key, long? offset = null, long? count = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return ReadValueCoreAsync(container, PepperXKey.QueryParameter(key), key, null, offset, count, token);
        }

        /// <inheritdoc/>
        public Task<ValueReadResult?> ReadValueAsync(string container, byte[] key, long? offset = null, long? count = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            PepperXKey.ToWire(key, out string? keyText, out string? keyBase64);
            return ReadValueCoreAsync(container, PepperXKey.QueryParameter(key), keyText, keyBase64, offset, count, token);
        }

        private async Task<ValueReadResult?> ReadValueCoreAsync(string container, string keyQuery, string? keyText, string? keyBase64, long? offset, long? count, CancellationToken token)
        {
            if (offset.HasValue && offset.Value < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count.HasValue && count.Value < 0) throw new ArgumentOutOfRangeException(nameof(count));

            string path = ObjectPath(container, keyQuery);
            if (offset.HasValue) path += "&offset=" + offset.Value.ToString(CultureInfo.InvariantCulture);
            if (count.HasValue) path += "&count=" + count.Value.ToString(CultureInfo.InvariantCulture);

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, path))
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);

                byte[] body = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                string? contentType = response.Content.Headers.ContentType?.MediaType;
                ValueReadResult result = new ValueReadResult
                {
                    Key = keyText,
                    KeyBase64 = keyBase64,
                    ValueType = ValueTypeHeader(response),
                    Version = LongHeader(response, "x-pepperx-version"),
                    MemberCount = LongHeader(response, "x-pepperx-member-count"),
                    ExpiresUtc = TimestampHelper.Parse(Header(response, "x-pepperx-expires-utc")),
                    ExtentId = Header(response, "x-pepperx-extent-id"),
                    ContentType = response.Content.Headers.ContentType?.ToString()
                };

                if (result.ValueType == ValueTypeEnum.String && !String.Equals(contentType, ValueEnvelope.ContentType, StringComparison.OrdinalIgnoreCase))
                {
                    result.Data = body;
                    return result;
                }

                using (JsonDocument doc = JsonDocument.Parse(body))
                {
                    result.Value = ValueEnvelope.Parse(doc.RootElement);
                }
                result.ValueType = result.Value.Type;
                result.Truncated = result.Value.Truncated;
                if (result.MemberCount == 0) result.MemberCount = result.Value.Count;
                return result;
            }
        }

        /// <inheritdoc/>
        public Task<ObjectWriteResponse> WriteValueAsync(string container, string key, ValueEnvelope value, WriteObjectRequest? options = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return WriteValueCoreAsync(container, PepperXKey.QueryParameter(key), value, options, token);
        }

        /// <inheritdoc/>
        public Task<ObjectWriteResponse> WriteValueAsync(string container, byte[] key, ValueEnvelope value, WriteObjectRequest? options = null, CancellationToken token = default)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            return WriteValueCoreAsync(container, PepperXKey.QueryParameter(key), value, options, token);
        }

        private async Task<ObjectWriteResponse> WriteValueCoreAsync(string container, string keyQuery, ValueEnvelope value, WriteObjectRequest? options, CancellationToken token)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            ObjectWriteRules.RefuseAttributesForValue(options);
            ObjectWriteRules.ValidateConditions(options);

            string path = ObjectPath(container, keyQuery);
            if (options != null && options.NoOverwrite) path += "&nooverwrite=true";

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, path))
            {
                StringContent content = new StringContent(value.ToJsonString(), Encoding.UTF8);
                content.Headers.Remove("Content-Type");
                content.Headers.TryAddWithoutValidation("Content-Type", ValueEnvelope.ContentType);
                if (options != null) AddWriteHeaders(content, options);
                AddConditionHeaders(request, options);
                request.Content = content;
                return await SendWriteAsync(request, options, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc/>
        public async Task<CommandReply> ExecuteCommandAsync(string container, CommandRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (String.IsNullOrEmpty(request.Command)) throw new ArgumentException("A command is required.", nameof(request));

            // The key travels in the body, where "" is the empty key; an absent Key means a keyless command.
            string path = Path("/v1.0/containers/" + Escape(container) + "/command");
            object body = new { request.Key, request.KeyBase64, request.Command, request.Arguments, request.ArgumentEncoding };

            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonBody(body) })
            {
                JsonElement response = await SendAsync<JsonElement>(message, token).ConfigureAwait(false);
                return CommandReply.FromResponse(response);
            }
        }

        /// <inheritdoc/>
        public async Task<TransactionResult> ExecuteTransactionAsync(string container, TransactionRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path("/v1.0/containers/" + Escape(container) + "/transaction")) { Content = JsonBody(request) })
            {
                JsonElement response = await SendAsync<JsonElement>(message, token).ConfigureAwait(false);
                return TransactionResult.FromResponse(response);
            }
        }

        #endregion

        #region Public-Methods-Backups

        /// <summary>
        /// Take a backup of one container or of the whole node. No payload is copied: the backup references the
        /// extents of every object at one point in time. Durable mode only.
        /// </summary>
        /// <param name="request">What to back up; null backs up the whole node.</param>
        /// <param name="runAsync">Return at once with the backup in state <see cref="BackupStateEnum.Creating"/>
        /// instead of waiting; read it to follow progress.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The backup.</returns>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode.</exception>
        public async Task<Backup> CreateBackupAsync(BackupCreateRequest? request = null, bool runAsync = false, CancellationToken token = default)
        {
            string path = Path("/v1.0/backups") + (runAsync ? "?async=true" : String.Empty);
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonBody(request ?? new BackupCreateRequest()) })
            {
                return await SendAsync<Backup>(message, token).ConfigureAwait(false);
            }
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
            string path = Path("/v1.0/backups?maxResults=" + maxResults.ToString(CultureInfo.InvariantCulture));
            if (!String.IsNullOrEmpty(continuationToken)) path += "&continuationToken=" + Escape(continuationToken);
            if (!String.IsNullOrEmpty(container)) path += "&container=" + Escape(container);
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, path))
            {
                return await SendAsync<EnumerationResult<Backup>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a backup, with its state and progress.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The backup, or null when it does not exist.</returns>
        /// <exception cref="NotSupportedInModeException">The node runs in Memory mode.</exception>
        public async Task<Backup?> ReadBackupAsync(string id, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path("/v1.0/backups/" + Escape(id))))
            {
                return await SendOrNullAsync<Backup>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete a backup. Extents only it kept are reclaimed.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when deleted; false when it did not exist.</returns>
        /// <exception cref="PepperXException">The backup is still being taken (409), or the node runs in Memory mode.</exception>
        public async Task<bool> DeleteBackupAsync(string id, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Delete, Path("/v1.0/backups/" + Escape(id))))
            using (HttpResponseMessage response = await SendRawAsync(message, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return false;
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                return true;
            }
        }

        /// <summary>
        /// Restore a backup into its original containers or into a target container. Restored objects share the
        /// backup's extents; no payload is copied.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="request">Where to restore; null restores into the original containers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The restore result.</returns>
        /// <exception cref="PepperXException">The backup is missing (404) or not completed (409).</exception>
        public async Task<BackupRestoreResult> RestoreBackupAsync(string id, BackupRestoreRequest? request = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path("/v1.0/backups/" + Escape(id) + "/restore")) { Content = JsonBody(request ?? new BackupRestoreRequest()) })
            {
                return await SendAsync<BackupRestoreResult>(message, token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Public-Methods-Lifecycle

        /// <summary>
        /// Dispose the client, releasing the underlying HTTP client when this instance created it.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            if (_OwnsAuth) _Auth!.Dispose();
            if (_OwnsHttp) _Http.Dispose();
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        private string Path(string relative)
        {
            return _BaseUrl + relative;
        }

        private string ObjectPath(string container, string keyQuery)
        {
            return Path("/v1.0/containers/" + Escape(container) + "/object?" + keyQuery);
        }

        private string ObjectMetadataPath(string container, string keyQuery)
        {
            return Path("/v1.0/containers/" + Escape(container) + "/object/metadata?" + keyQuery);
        }

        private static string Escape(string value)
        {
            return Uri.EscapeDataString(value ?? String.Empty);
        }

        private static object ExpiryBody(UpdateExpiryRequest update)
        {
            return new
            {
                ExpiresUtc = TimestampHelper.Format(update.ExpiresUtc),
                update.TtlSeconds,
                update.Condition
            };
        }

        private static string EncodeTags(Dictionary<string, string> tags)
        {
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> tag in tags)
            {
                if (sb.Length > 0) sb.Append('&');
                sb.Append(HttpUtility.UrlEncode(tag.Key));
                sb.Append('=');
                sb.Append(HttpUtility.UrlEncode(tag.Value));
            }
            return sb.ToString();
        }

        private static StringContent JsonBody(object body)
        {
            return new StringContent(JsonSerializer.Serialize(body, SdkJson.Options), Encoding.UTF8, "application/json");
        }

        private static string? Header(HttpResponseMessage response, string name)
        {
            if (response.Headers.TryGetValues(name, out IEnumerable<string>? values))
            {
                foreach (string value in values) return value;
            }
            return null;
        }

        private static long LongHeader(HttpResponseMessage response, string name)
        {
            string? value = Header(response, name);
            return value != null && Int64.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) ? parsed : 0;
        }

        private static ValueTypeEnum ValueTypeHeader(HttpResponseMessage response)
        {
            string? value = Header(response, "x-pepperx-value-type");
            if (!String.IsNullOrEmpty(value) && !Char.IsDigit(value[0]) && Enum.TryParse(value, true, out ValueTypeEnum parsed)) return parsed;
            return ValueTypeEnum.String;
        }

        private static void AddWriteHeaders(HttpContent content, WriteObjectRequest metadata)
        {
            if (metadata.Labels != null && metadata.Labels.Count > 0)
                content.Headers.TryAddWithoutValidation("x-pepperx-labels", String.Join(",", metadata.Labels));

            if (metadata.Tags != null && metadata.Tags.Count > 0)
                content.Headers.TryAddWithoutValidation("x-pepperx-tags", EncodeTags(metadata.Tags));

            if (metadata.Object != null)
            {
                string json = JsonSerializer.Serialize(metadata.Object, SdkJson.Options);
                content.Headers.TryAddWithoutValidation("x-pepperx-object", Convert.ToBase64String(Encoding.UTF8.GetBytes(json)));
            }

            if (metadata.TtlSeconds.HasValue)
                content.Headers.TryAddWithoutValidation("x-pepperx-ttl-seconds", metadata.TtlSeconds.Value.ToString(CultureInfo.InvariantCulture));

            if (metadata.ExpiresUtc.HasValue)
                content.Headers.TryAddWithoutValidation("x-pepperx-expires-utc", TimestampHelper.Format(metadata.ExpiresUtc.Value));

            if (metadata.NoExpiry)
                content.Headers.TryAddWithoutValidation("x-pepperx-no-expiry", "true");
        }

        private static void AddAttributeHeaders(HttpRequestMessage request, HttpContent content, WriteObjectRequest metadata)
        {
            // Content-Disposition, Content-Encoding, Content-Language, and Expires are content headers to HttpClient;
            // Cache-Control and the user metadata headers belong to the request. Values were checked as US-ASCII.
            if (!String.IsNullOrEmpty(metadata.ContentDisposition)) content.Headers.TryAddWithoutValidation("Content-Disposition", metadata.ContentDisposition);
            if (!String.IsNullOrEmpty(metadata.ContentEncoding)) content.Headers.TryAddWithoutValidation("Content-Encoding", metadata.ContentEncoding);
            if (!String.IsNullOrEmpty(metadata.ContentLanguage)) content.Headers.TryAddWithoutValidation("Content-Language", metadata.ContentLanguage);
            if (!String.IsNullOrEmpty(metadata.ExpiresHeader)) content.Headers.TryAddWithoutValidation("Expires", metadata.ExpiresHeader);
            if (!String.IsNullOrEmpty(metadata.CacheControl)) request.Headers.TryAddWithoutValidation("Cache-Control", metadata.CacheControl);

            if (metadata.UserMetadata != null)
            {
                foreach (KeyValuePair<string, string> entry in metadata.UserMetadata)
                {
                    request.Headers.TryAddWithoutValidation(ObjectWriteRules.UserMetadataHeaderPrefix + entry.Key, entry.Value ?? String.Empty);
                }
            }
        }

        private static void AddConditionHeaders(HttpRequestMessage request, WriteObjectRequest? metadata)
        {
            if (metadata == null) return;
            if (!String.IsNullOrEmpty(metadata.IfMatch)) request.Headers.TryAddWithoutValidation("If-Match", metadata.IfMatch);
            if (!String.IsNullOrEmpty(metadata.IfNoneMatch)) request.Headers.TryAddWithoutValidation("If-None-Match", metadata.IfNoneMatch);
        }

        private static void AddReadConditionHeaders(HttpRequestMessage request, ObjectReadOptions? options)
        {
            if (options == null) return;
            if (!String.IsNullOrEmpty(options.IfMatch)) request.Headers.TryAddWithoutValidation("If-Match", options.IfMatch);
            if (!String.IsNullOrEmpty(options.IfNoneMatch)) request.Headers.TryAddWithoutValidation("If-None-Match", options.IfNoneMatch);
            if (options.IfModifiedSince.HasValue) request.Headers.IfModifiedSince = new DateTimeOffset(AsUtc(options.IfModifiedSince.Value));
            if (options.IfUnmodifiedSince.HasValue) request.Headers.IfUnmodifiedSince = new DateTimeOffset(AsUtc(options.IfUnmodifiedSince.Value));
        }

        private static DateTime AsUtc(DateTime value)
        {
            if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
            return DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        private static string? RawHeader(HttpResponseMessage response, string name)
        {
            // The raw text as the server sent it (a stored header is returned verbatim, valid HTTP syntax or not).
            if (response.Headers.NonValidated.TryGetValues(name, out HeaderStringValues values)) return values.ToString();
            if (response.Content != null && response.Content.Headers.NonValidated.TryGetValues(name, out values)) return values.ToString();
            return null;
        }

        private static Dictionary<string, string> UserMetadataHeaders(HttpResponseMessage response)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, HeaderStringValues> header in response.Headers.NonValidated)
            {
                if (header.Key.Length > ObjectWriteRules.UserMetadataHeaderPrefix.Length
                    && header.Key.StartsWith(ObjectWriteRules.UserMetadataHeaderPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    result[header.Key.Substring(ObjectWriteRules.UserMetadataHeaderPrefix.Length).ToLowerInvariant()] = Rfc2047.Decode(header.Value.ToString()) ?? String.Empty;
                }
            }

            return result;
        }

        private async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, HttpCompletionOption completion, CancellationToken token)
        {
            if (_Auth == null) return await _Http.SendAsync(request, completion, token).ConfigureAwait(false);

            if (request.RequestUri != null && !request.RequestUri.IsAbsoluteUri) request.RequestUri = new Uri(new Uri(_BaseUrl + "/"), request.RequestUri);
            await _Auth.ApplyAsync(request, token).ConfigureAwait(false);
            HttpResponseMessage response = await _Http.SendAsync(request, completion, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized) _Auth.Invalidate(SentToken(request));
            return response;
        }

        private static string? SentToken(HttpRequestMessage request)
        {
            IEnumerable<string>? values;
            if (request.Headers.TryGetValues("x-token", out values))
            {
                foreach (string value in values) return value;
            }

            if (request.Headers.TryGetValues("Authorization", out values))
            {
                foreach (string value in values)
                {
                    if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return value.Substring(7);
                }
            }

            return null;
        }

        private async Task<T> SendAsync<T>(HttpRequestMessage request, CancellationToken token)
        {
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (String.IsNullOrEmpty(body)) return default!;
                return JsonSerializer.Deserialize<T>(body, SdkJson.Options)!;
            }
        }

        private async Task<T?> SendOrNullAsync<T>(HttpRequestMessage request, CancellationToken token) where T : class
        {
            using (HttpResponseMessage response = await SendRawAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
            {
                if (response.StatusCode == HttpStatusCode.NotFound && !await IsNoSuchVersionAsync(response, token).ConfigureAwait(false)) return null;
                await EnsureSuccessAsync(response, token).ConfigureAwait(false);
                string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (String.IsNullOrEmpty(body)) return null;
                return JsonSerializer.Deserialize<T>(body, SdkJson.Options);
            }
        }

        internal static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken token)
        {
            if (response.IsSuccessStatusCode) return;

            string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            ApiErrorEnum errorType = PepperXErrorMap.ForStatus(status);
            string message = "Request failed with status " + status + ".";

            if (!String.IsNullOrEmpty(body))
            {
                try
                {
                    ApiErrorResponse? error = JsonSerializer.Deserialize<ApiErrorResponse>(body, SdkJson.Options);
                    if (error != null)
                    {
                        errorType = PepperXErrorMap.Classify(PepperXErrorMap.ReadCode(body), status);
                        if (!String.IsNullOrEmpty(error.Message)) message = error.Message;
                    }
                }
                catch (JsonException)
                {
                    // The body was not a typed error payload; fall back to the status-derived message.
                }
            }

            PepperXException exception = PepperXException.Create(errorType, status, message, body);
            if (exception is MethodNotAllowedException notAllowed)
            {
                notAllowed.IsDeleteMarker = String.Equals(Header(response, DeleteMarkerHeader), "true", StringComparison.OrdinalIgnoreCase);
                notAllowed.VersionId = Header(response, VersionIdHeader);
            }
            else if (exception is WriteBufferFullException bufferFull)
            {
                bufferFull.RetryAfter = RetryAfterOf(response);
            }

            throw exception;
        }

        #endregion
    }
}
