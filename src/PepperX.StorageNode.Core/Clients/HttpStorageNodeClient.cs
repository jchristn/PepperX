namespace PepperX.StorageNode.Core.Clients
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Security;

    /// <summary>
    /// Talks to a storage node over HTTP. Thread-safe.
    /// </summary>
    public sealed class HttpStorageNodeClient : IStorageNodeClient
    {
        /// <inheritdoc />
        public string Address { get; }

        /// <summary>
        /// Storage node that requests are signed for, or * before it is known.
        /// </summary>
        public string StorageNodeId { get; }

        private readonly HttpClient _Http;
        private readonly string _ClusterKey;
        private readonly string? _HostHeader;

        /// <summary>
        /// Instantiate the client.
        /// </summary>
        /// <param name="http">HTTP client, shared by all storage nodes. The caller disposes it. Its timeout is infinite; tokens limit requests.</param>
        /// <param name="address">URL without a path, such as <c>http://10.0.0.5:8010</c>.</param>
        /// <param name="storageNodeId">Storage node, or * to ask only for the status of whatever answers.</param>
        /// <param name="clusterKey">Cluster key.</param>
        /// <param name="hostHeader">Host name that the certificate is checked against when the address is an IP address. Null for none.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public HttpStorageNodeClient(HttpClient http, string address, string storageNodeId, string clusterKey, string? hostHeader = null)
        {
            _Http = http ?? throw new ArgumentNullException(nameof(http));
            Address = (address ?? throw new ArgumentNullException(nameof(address))).TrimEnd('/');
            StorageNodeId = storageNodeId ?? throw new ArgumentNullException(nameof(storageNodeId));
            _ClusterKey = clusterKey ?? throw new ArgumentNullException(nameof(clusterKey));
            _HostHeader = hostHeader;
        }

        /// <summary>
        /// Create an HTTP client as this class needs it.
        /// </summary>
        /// <param name="handler">Handler, or null for the default one.</param>
        /// <returns>HTTP client. Dispose it.</returns>
        public static HttpClient CreateHttpClient(SocketsHttpHandler? handler = null)
        {
            SocketsHttpHandler inner = handler ?? new SocketsHttpHandler();
            inner.ConnectTimeout = TimeSpan.FromSeconds(3);
            inner.PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1);
            inner.AutomaticDecompression = DecompressionMethods.None;
            inner.AllowAutoRedirect = false;
            inner.UseCookies = false;
            inner.UseProxy = false;
            inner.EnableMultipleHttp2Connections = true;
            // The trace of a controller's request continues on the storage node.
            return new HttpClient(inner, true) { Timeout = Timeout.InfiniteTimeSpan };
        }

        /// <inheritdoc />
        public Task<StorageNodeStatus> GetStatusAsync(CancellationToken token = default)
        {
            string query = StorageRequestSigner.EncodeQuery(new KeyValuePair<string, string?>[] { new KeyValuePair<string, string?>("protocolVersion", StorageNodeConstants.ProtocolVersion) });
            return SendForJsonAsync<StorageNodeStatus>(HttpMethod.Get, StorageNodeHttp.StatusPath, query, null, token);
        }

        /// <inheritdoc />
        public Task<IShardWriter> OpenWriteAsync(ShardHead head, string? volumeId, bool deferFlush, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(head);
            return Task.FromResult<IShardWriter>(new HttpShardWriter(this, head, volumeId, deferFlush, token));
        }

        /// <inheritdoc />
        public async Task<ShardContent> OpenReadAsync(ShardId id, int firstChunk, int chunkCount, bool includeTrailer, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(id);
            string query = StorageRequestSigner.EncodeQuery(new KeyValuePair<string, string?>[]
            {
                new KeyValuePair<string, string?>("chunkCount", chunkCount < 0 ? null : chunkCount.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string?>("firstChunk", firstChunk == 0 ? null : firstChunk.ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string?>("trailer", includeTrailer ? null : "false")
            });
            HttpRequestMessage request = CreateRequest(HttpMethod.Get, PathOf(id), query, StorageRequestSigner.EmptySha256);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(StorageNodeConstants.ShardMediaType));
            HttpResponseMessage response = await SendAsync(request, token).ConfigureAwait(false);
            ShardFrameReader? reader = null;
            try
            {
                reader = new ShardFrameReader(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false));
                await ReadFrameAsync(reader, token).ConfigureAwait(false);
                if (reader.Type != ShardFrameTypeEnum.Head) throw reader.Invalid("the answer does not start with a head");
                ShardHead head = StorageNodeJson.Deserialize<ShardHead>(reader.Content.Span);
                ReadOnlyMemory<byte> trailer = ReadOnlyMemory<byte>.Empty;
                if (includeTrailer)
                {
                    await ReadFrameAsync(reader, token).ConfigureAwait(false);
                    if (reader.Type != ShardFrameTypeEnum.Trailer) throw reader.Invalid("the answer has no trailer");
                    trailer = reader.Content.ToArray();
                }
                if (!Int64.TryParse(HeaderOf(response, StorageNodeHttp.ShardBytesHeader), NumberStyles.None, CultureInfo.InvariantCulture, out long bodyBytes)) throw reader.Invalid("the answer does not give the size of the shard");
                ShardDescription description = new ShardDescription(head, trailer, HeaderOf(response, StorageNodeHttp.VolumeIdHeader), bodyBytes, HeaderOf(response, StorageNodeHttp.Sha256Header));
                return new ShardContent(description, new FramedBodyStream(response, reader, id.ToString()));
            }
            catch (Exception e)
            {
                reader?.Dispose();
                response.Dispose();
                if (e is InvalidDataException) throw new StorageNodeException(StorageNodeErrorEnum.InvalidFrame, "The answer of storage node " + StorageNodeId + " is malformed: " + e.Message, e);
                throw;
            }
        }

        /// <inheritdoc />
        public async Task DeleteAsync(ShardId id, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(id);
            using (await SendAsync(CreateRequest(HttpMethod.Delete, PathOf(id), String.Empty, StorageRequestSigner.EmptySha256), token).ConfigureAwait(false))
            {
            }
        }

        /// <inheritdoc />
        public async Task<List<ShardFlushResult>> FlushAsync(IReadOnlyList<ShardId> ids, CancellationToken token = default)
        {
            ShardFlushResponse response = await SendForJsonAsync<ShardFlushResponse>(HttpMethod.Post, StorageNodeHttp.FlushPath, String.Empty, ListOf(ids), token).ConfigureAwait(false);
            if (response.Results.Count != ids.Count) throw new StorageNodeException(StorageNodeErrorEnum.InternalError, "The storage node answered for " + response.Results.Count + " of " + ids.Count + " shards.");
            return response.Results;
        }

        /// <inheritdoc />
        public async Task<List<ShardVerifyResult>> VerifyAsync(IReadOnlyList<ShardId> ids, CancellationToken token = default)
        {
            ShardVerifyResponse response = await SendForJsonAsync<ShardVerifyResponse>(HttpMethod.Post, StorageNodeHttp.VerifyPath, String.Empty, ListOf(ids), token).ConfigureAwait(false);
            if (response.Results.Count != ids.Count) throw new StorageNodeException(StorageNodeErrorEnum.InternalError, "The storage node answered for " + response.Results.Count + " of " + ids.Count + " shards.");
            return response.Results;
        }

        /// <inheritdoc />
        public Task<ShardInventoryPage> ListInventoryAsync(ShardInventoryQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            return SendForJsonAsync<ShardInventoryPage>(HttpMethod.Post, StorageNodeHttp.InventoryEnumeratePath, String.Empty, StorageNodeJson.Serialize(query), token);
        }

        /// <inheritdoc />
        public async Task<int> AcknowledgeFindingsAsync(IReadOnlyList<string> findingIds, CancellationToken token = default)
        {
            byte[] body = StorageNodeJson.Serialize(new AcknowledgeFindingsRequest { FindingIds = findingIds.ToList() });
            return (await SendForJsonAsync<AcknowledgeFindingsResponse>(HttpMethod.Post, StorageNodeHttp.AcknowledgePath, String.Empty, body, token).ConfigureAwait(false)).Acknowledged;
        }

        /// <inheritdoc />
        public Task<StorageNodeRuntimeSettings> UpdateSettingsAsync(StorageNodeRuntimeSettings settings, CancellationToken token = default)
        {
            return SendForJsonAsync<StorageNodeRuntimeSettings>(HttpMethod.Put, StorageNodeHttp.SettingsPath, String.Empty, StorageNodeJson.Serialize(settings), token);
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }

        internal static string PathOf(ShardId id)
        {
            return StorageNodeHttp.ShardsPath + id.ExtentId + "/" + id.Index.ToString(CultureInfo.InvariantCulture) + "/" + id.Generation.ToString(CultureInfo.InvariantCulture);
        }

        internal HttpRequestMessage CreateRequest(HttpMethod method, string path, string query, string contentSha256)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, Address + path + (query.Length > 0 ? "?" + query : String.Empty)) { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
            if (_HostHeader != null) request.Headers.Host = _HostHeader;
            foreach (KeyValuePair<string, string> header in StorageRequestSigner.CreateHeaders(_ClusterKey, method.Method, path, query, StorageNodeId, contentSha256)) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            return request;
        }

        /// <summary>
        /// Send a request and throw unless it succeeded. The body of the answer is left to the caller.
        /// </summary>
        internal async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            HttpResponseMessage response;
            try
            {
                response = await _Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException || e is IOException)
            {
                if (e.InnerException is StorageNodeException inner) throw inner;
                throw Unavailable(e);
            }
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                throw await ErrorOfAsync(response, token).ConfigureAwait(false);
            }
        }

        internal StorageNodeException Unavailable(Exception e)
        {
            return new StorageNodeException(StorageNodeErrorEnum.Unavailable, Where + " does not answer: " + (e.InnerException?.Message ?? e.Message), e);
        }

        internal async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken token) where T : class
        {
            try
            {
                return StorageNodeJson.Deserialize<T>(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            }
            catch (InvalidDataException e)
            {
                throw new StorageNodeException(StorageNodeErrorEnum.InternalError, "The answer of " + Address + " is not from a storage node: " + e.Message, e);
            }
            catch (Exception e) when (e is HttpRequestException || e is IOException)
            {
                throw Unavailable(e);
            }
        }

        /// <summary>
        /// Read a frame of an answer. An error frame and a broken connection throw.
        /// </summary>
        internal static async Task ReadFrameAsync(ShardFrameReader reader, CancellationToken token)
        {
            try
            {
                await reader.ReadAsync(token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException || e is HttpRequestException)
            {
                throw new StorageNodeException(StorageNodeErrorEnum.Unavailable, "The storage node stopped answering: " + e.Message, e);
            }
            if (reader.Type != ShardFrameTypeEnum.Error) return;
            StorageNodeErrorResponse error = StorageNodeJson.Deserialize<StorageNodeErrorResponse>(reader.Content.Span);
            throw new StorageNodeException(error.Error, error.Message);
        }

        private static string HeaderOf(HttpResponseMessage response, string name)
        {
            return response.Headers.TryGetValues(name, out IEnumerable<string>? values) || response.Content.Headers.TryGetValues(name, out values) ? values.First() : String.Empty;
        }

        private static byte[] ListOf(IReadOnlyList<ShardId> ids)
        {
            ArgumentNullException.ThrowIfNull(ids);
            return StorageNodeJson.Serialize(new ShardListRequest { Shards = ids.Select(i => new ShardReference { ExtentId = i.ExtentId, ShardIndex = i.Index, Generation = i.Generation }).ToList() });
        }

        private async Task<T> SendForJsonAsync<T>(HttpMethod method, string path, string query, byte[]? body, CancellationToken token) where T : class
        {
            HttpRequestMessage request = CreateRequest(method, path, query, body == null ? StorageRequestSigner.EmptySha256 : Convert.ToHexStringLower(SHA256.HashData(body)));
            if (body != null)
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }
            using (HttpResponseMessage response = await SendAsync(request, token).ConfigureAwait(false))
            {
                return await ReadJsonAsync<T>(response, token).ConfigureAwait(false);
            }
        }

        // The first contact is with whatever storage node is at the address.
        private string Where => (StorageNodeId == StorageRequestSigner.AnyStorageNode ? "The storage node" : "Storage node " + StorageNodeId) + " at " + Address;

        private async Task<StorageNodeException> ErrorOfAsync(HttpResponseMessage response, CancellationToken token)
        {
            try
            {
                byte[] body = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                if (body.Length > 0)
                {
                    StorageNodeErrorResponse error = StorageNodeJson.Deserialize<StorageNodeErrorResponse>(body);
                    if (!String.IsNullOrEmpty(error.Message)) return new StorageNodeException(error.Error, Where + ": " + error.Message);
                }
            }
            catch (Exception e) when (e is InvalidDataException || e is HttpRequestException || e is IOException)
            {
                // The status code says enough.
            }
            return new StorageNodeException(response.StatusCode == HttpStatusCode.NotFound ? StorageNodeErrorEnum.NotFound : StorageNodeErrorEnum.InternalError, Where + " answered " + (int)response.StatusCode + ".");
        }
    }
}
