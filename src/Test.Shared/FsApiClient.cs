namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A thin HTTP client for the node filesystem API (archive/FILE_PROTOCOLS_PLAN.md FP6) used by <c>FsApiSuite</c>: each call
    /// answers the status and the parsed JSON body, so a case can check both.
    /// </summary>
    public sealed class FsApiClient
    {
        #region Public-Members

        /// <summary>
        /// The container the client addresses.
        /// </summary>
        public string Container { get; }

        /// <summary>
        /// The HTTP client.
        /// </summary>
        public HttpClient Http { get; }

        #endregion

        #region Private-Members

        private const string _Json = "application/json";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="http">HTTP client with the server's base address.</param>
        /// <param name="container">Container name.</param>
        public FsApiClient(HttpClient http, string container)
        {
            Http = http ?? throw new ArgumentNullException(nameof(http));
            Container = container ?? throw new ArgumentNullException(nameof(container));
        }

        /// <summary>
        /// Create a container and a client for it.
        /// </summary>
        /// <param name="http">HTTP client.</param>
        /// <param name="extra">Extra JSON properties for the create request (without braces), or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Client.</returns>
        public static async Task<FsApiClient> CreateAsync(HttpClient http, string? extra, CancellationToken token)
        {
            string name = "fsapi-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            string body = "{\"Name\":\"" + name + "\"" + (extra != null ? "," + extra : String.Empty) + "}";
            using (HttpContent content = new StringContent(body, Encoding.UTF8, _Json))
            {
                HttpResponseMessage response = await http.PutAsync("/v1.0/containers", content, token).ConfigureAwait(false);
                if ((int)response.StatusCode >= 300) throw new InvalidOperationException("Container create answered " + (int)response.StatusCode + ": " + await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
            }
            return new FsApiClient(http, name);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The base path of the container's filesystem routes.
        /// </summary>
        /// <returns>Path.</returns>
        public string Base()
        {
            return "/v1.0/containers/" + Container + "/fs";
        }

        /// <summary>
        /// Send a request with an optional JSON body.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="path">Path relative to <see cref="Base"/>, starting with '/'.</param>
        /// <param name="json">JSON body, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="headers">Extra headers, or null.</param>
        /// <returns>Status and JSON.</returns>
        public async Task<FsApiReply> SendAsync(HttpMethod method, string path, string? json, CancellationToken token, Dictionary<string, string>? headers = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, Base() + path))
            {
                if (json != null) request.Content = new StringContent(json, Encoding.UTF8, _Json);
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> h in headers) request.Headers.TryAddWithoutValidation(h.Key, h.Value);
                }
                return await FsApiReply.FromAsync(await Http.SendAsync(request, token).ConfigureAwait(false), token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// GET a path.
        /// </summary>
        /// <param name="path">Path relative to <see cref="Base"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        public Task<FsApiReply> GetAsync(string path, CancellationToken token)
        {
            return SendAsync(HttpMethod.Get, path, null, token);
        }

        /// <summary>
        /// POST JSON.
        /// </summary>
        /// <param name="path">Path relative to <see cref="Base"/>.</param>
        /// <param name="json">Body.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        public Task<FsApiReply> PostAsync(string path, string json, CancellationToken token)
        {
            return SendAsync(HttpMethod.Post, path, json, token);
        }

        /// <summary>
        /// Create an entry below a folder and answer it.
        /// </summary>
        /// <param name="folder">Folder ID or "root".</param>
        /// <param name="json">Create request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Reply.</returns>
        public Task<FsApiReply> CreateAsync(string folder, string json, CancellationToken token)
        {
            return PostAsync("/objects/" + folder + "/entries", json, token);
        }

        /// <summary>
        /// Create a file at a path below the root (parents included) and answer its object ID.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Object ID.</returns>
        public async Task<long> NewFileAsync(string path, CancellationToken token)
        {
            FsApiReply reply = await CreateAsync("root", "{\"Path\":" + JsonSerializer.Serialize(path) + ",\"Kind\":\"File\",\"CreateParents\":true}", token).ConfigureAwait(false);
            reply.Expect(201, "create file " + path);
            return reply.Json.GetProperty("ObjectId").GetInt64();
        }

        /// <summary>
        /// Create a folder at a path below the root (parents included) and answer its object ID.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Object ID.</returns>
        public async Task<long> NewFolderAsync(string path, CancellationToken token)
        {
            FsApiReply reply = await CreateAsync("root", "{\"Path\":" + JsonSerializer.Serialize(path) + ",\"Kind\":\"Directory\",\"CreateParents\":true}", token).ConfigureAwait(false);
            reply.Expect(201, "create folder " + path);
            return reply.Json.GetProperty("ObjectId").GetInt64();
        }

        /// <summary>
        /// Write bytes at an offset.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">Offset.</param>
        /// <param name="data">Bytes.</param>
        /// <param name="stable">Commit before answering.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="ifMatch">If-Match, or null.</param>
        /// <returns>Reply.</returns>
        public async Task<FsApiReply> WriteAsync(long objectId, long offset, byte[] data, bool stable, CancellationToken token, string? ifMatch = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, Base() + "/objects/" + objectId + "/data?offset=" + offset + "&stable=" + (stable ? "true" : "false")))
            {
                request.Content = new ByteArrayContent(data);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                if (ifMatch != null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
                return await FsApiReply.FromAsync(await Http.SendAsync(request, token).ConfigureAwait(false), token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read bytes.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="query">Query string without '?', or null.</param>
        /// <param name="range">Range header, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The raw response; the caller disposes it.</returns>
        public async Task<HttpResponseMessage> ReadAsync(long objectId, string? query, string? range, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, Base() + "/objects/" + objectId + "/data" + (query != null ? "?" + query : String.Empty)))
            {
                if (range != null) request.Headers.TryAddWithoutValidation("Range", range);
                return await Http.SendAsync(request, token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
