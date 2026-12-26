namespace PepperX.Warden.Core.Backend
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Models;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// <see cref="IBackendContainerClient"/> over PepperX's REST container API (<c>docs/REST_API.md</c>, Containers):
    /// <c>PUT /v1.0/containers</c>, <c>DELETE /v1.0/containers/{name}</c>, <c>HEAD /v1.0/containers/{name}</c>, and
    /// <c>POST /v1.0/containers/enumerate</c> with a <c>Prefix</c>, and <c>PUT /v1.0/containers/{name}/object?key=</c> for
    /// the first-run example object. The base URL names the node service (for example
    /// <c>http://node:8000</c>); DNS spreads calls over the replicas. With a list of nodes (<c>Backend.Nodes</c>), calls
    /// go to one node and move to the next when it cannot be connected to (<see cref="NodeEndpointList"/>). Each call is
    /// counted on <c>warden_backend_calls_total</c> (surface <c>container</c>) and traced. Thread-safe.
    /// </summary>
    public sealed class RestBackendContainerClient : IBackendContainerClient, IBackendPolicyClient, IBackendOwnershipReader, IBackendFileHoldClient, IDisposable
    {
        /// <summary>
        /// Base URL, without a trailing slash: the node calls go to now.
        /// </summary>
        public string BaseUrl
        {
            get
            {
                return _Nodes != null ? _Nodes.Current.HttpBaseUrl : _BaseUrl;
            }
        }

        private const string _Surface = "container";
        private const int _PageSize = 1000;
        private const int _MaxPages = 10000;
        private static readonly JsonSerializerOptions _Json = CreateOptions();
        private readonly HttpClient _Http;
        private readonly bool _OwnsClient;
        private readonly string _BaseUrl = String.Empty;
        private readonly NodeEndpointList? _Nodes = null;
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="baseUrl">Node REST base URL, for example <c>http://127.0.0.1:8000</c>.</param>
        /// <param name="timeout">Per-call timeout, or null for 30 seconds.</param>
        /// <exception cref="ArgumentException"><paramref name="baseUrl"/> is null, empty, or not an absolute HTTP URL.</exception>
        public RestBackendContainerClient(string baseUrl, TimeSpan? timeout = null) : this(baseUrl, new HttpClient(), true)
        {
            _Http.Timeout = timeout ?? TimeSpan.FromSeconds(30);
        }

        /// <summary>
        /// Instantiate over an existing client (its timeout and handler are used as they are).
        /// </summary>
        /// <param name="baseUrl">Node REST base URL.</param>
        /// <param name="http">HTTP client; not disposed by this instance.</param>
        /// <exception cref="ArgumentNullException"><paramref name="http"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="baseUrl"/> is null, empty, or not an absolute HTTP URL.</exception>
        public RestBackendContainerClient(string baseUrl, HttpClient http) : this(baseUrl, http, false)
        {
        }

        /// <summary>
        /// Instantiate over a list of nodes: calls go to <see cref="NodeEndpointList.Current"/> and move to the next node
        /// when one cannot be connected to.
        /// </summary>
        /// <param name="nodes">The nodes' REST endpoints.</param>
        /// <param name="timeout">Per-call timeout, or null for 30 seconds.</param>
        /// <exception cref="ArgumentNullException"><paramref name="nodes"/> is null.</exception>
        public RestBackendContainerClient(NodeEndpointList nodes, TimeSpan? timeout = null)
        {
            _Nodes = nodes ?? throw new ArgumentNullException(nameof(nodes));
            _Http = new HttpClient();
            _Http.Timeout = timeout ?? TimeSpan.FromSeconds(30);
            _OwnsClient = true;
        }

        private RestBackendContainerClient(string baseUrl, HttpClient http, bool ownsClient)
        {
            ArgumentException.ThrowIfNullOrEmpty(baseUrl);
            ArgumentNullException.ThrowIfNull(http);
            Uri? uri;
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException("The base URL must be an absolute HTTP or HTTPS URL.", nameof(baseUrl));
            }

            _BaseUrl = baseUrl.TrimEnd('/');
            _Http = http;
            _OwnsClient = ownsClient;
        }

        /// <inheritdoc />
        public async Task<BackendResult> CreateAsync(string backendName, string? body, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            string json = BuildCreateBody(backendName, body);
            return await SendAsync(baseUrl =>
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, baseUrl + "/v1.0/containers");
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                return request;
            }, "create", token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<BackendResult> DeleteAsync(string backendName, bool force, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            string path = "/v1.0/containers/" + Uri.EscapeDataString(backendName) + (force ? "?force=true" : String.Empty);
            return await SendAsync(baseUrl => new HttpRequestMessage(HttpMethod.Delete, baseUrl + path), "delete", token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<BackendResult> ExistsAsync(string backendName, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            string path = "/v1.0/containers/" + Uri.EscapeDataString(backendName);
            BackendResult result = await SendAsync(baseUrl => new HttpRequestMessage(HttpMethod.Head, baseUrl + path), "exists", token).ConfigureAwait(false);
            if (result.Outcome == BackendOutcomeEnum.Success || result.Outcome == BackendOutcomeEnum.NotFound) return result;
            return new BackendResult(BackendOutcomeEnum.Unavailable, result.StatusCode, result.Body, result.Message);
        }

        /// <inheritdoc />
        public async Task<List<BackendContainer>> ListAsync(string prefix, CancellationToken token = default)
        {
            List<BackendContainer> list = new List<BackendContainer>();
            string? continuation = null;
            for (int page = 0; page < _MaxPages; page++)
            {
                JsonObject query = new JsonObject();
                query["MaxResults"] = _PageSize;
                query["Ordering"] = "KeyAscending";
                if (!String.IsNullOrEmpty(prefix)) query["Prefix"] = prefix;
                if (continuation != null) query["ContinuationToken"] = continuation;

                string queryJson = query.ToJsonString();
                BackendResult result = await SendAsync(baseUrl =>
                {
                    HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/v1.0/containers/enumerate");
                    request.Content = new StringContent(queryJson, Encoding.UTF8, "application/json");
                    return request;
                }, "list", token).ConfigureAwait(false);

                if (!result.IsSuccess || String.IsNullOrEmpty(result.Body)) throw new BackendUnavailableException("Container listing failed: " + (result.Message ?? result.ToString()));

                bool end;
                try
                {
                    using (JsonDocument doc = JsonDocument.Parse(result.Body))
                    {
                        JsonElement root = doc.RootElement;
                        JsonElement objects;
                        if (TryGet(root, "Objects", out objects) && objects.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement item in objects.EnumerateArray())
                            {
                                JsonElement name;
                                if (!TryGet(item, "Name", out name) || name.ValueKind != JsonValueKind.String) continue;
                                BackendContainer container = new BackendContainer();
                                container.Name = name.GetString() ?? String.Empty;
                                JsonElement created;
                                DateTime createdUtc;
                                if (TryGet(item, "CreatedUtc", out created) && created.ValueKind == JsonValueKind.String
                                    && DateTime.TryParse(created.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out createdUtc))
                                {
                                    container.CreatedUtc = createdUtc;
                                }

                                if (!String.IsNullOrEmpty(prefix) && !container.Name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                                list.Add(container);
                            }
                        }

                        JsonElement endElement;
                        JsonElement tokenElement;
                        end = !TryGet(root, "EndOfResults", out endElement) || endElement.ValueKind != JsonValueKind.False;
                        continuation = TryGet(root, "ContinuationToken", out tokenElement) && tokenElement.ValueKind == JsonValueKind.String ? tokenElement.GetString() : null;
                    }
                }
                catch (JsonException ex)
                {
                    throw new BackendUnavailableException("Container listing was not valid JSON.", ex);
                }

                if (end || String.IsNullOrEmpty(continuation)) return list;
            }

            throw new BackendUnavailableException("Container listing did not end after " + _MaxPages + " pages.");
        }

        /// <inheritdoc />
        public Task<List<string>> ListSnapshotIdsAsync(string backendName, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            return ListIdsAsync("/v1.0/snapshots?container=" + Uri.EscapeDataString(backendName), "snapshots", token);
        }

        /// <inheritdoc />
        public Task<List<string>> ListBackupIdsAsync(string backendName, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            return ListIdsAsync("/v1.0/backups?container=" + Uri.EscapeDataString(backendName), "backups", token);
        }

        private async Task<List<string>> ListIdsAsync(string path, string operation, CancellationToken token)
        {
            List<string> ids = new List<string>();
            string? continuation = null;
            for (int page = 0; page < _MaxPages; page++)
            {
                string url = path + "&maxResults=" + _PageSize.ToString(CultureInfo.InvariantCulture);
                if (continuation != null) url += "&continuationToken=" + Uri.EscapeDataString(continuation);
                BackendResult result = await SendAsync(baseUrl => new HttpRequestMessage(HttpMethod.Get, baseUrl + url), operation, token).ConfigureAwait(false);

                // A node that keeps no snapshots or backups (Memory mode, no metadata database) holds none.
                if (result.StatusCode == 409 || result.StatusCode == 501) return ids;
                if (!result.IsSuccess || String.IsNullOrEmpty(result.Body)) throw new BackendUnavailableException("Listing " + operation + " failed: " + (result.Message ?? result.ToString()));
                bool end;
                try
                {
                    using (JsonDocument doc = JsonDocument.Parse(result.Body))
                    {
                        JsonElement root = doc.RootElement;
                        JsonElement objects;
                        if (TryGet(root, "Objects", out objects) && objects.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement item in objects.EnumerateArray())
                            {
                                JsonElement id;
                                if (TryGet(item, "Id", out id) && id.ValueKind == JsonValueKind.String && !String.IsNullOrEmpty(id.GetString())) ids.Add(id.GetString()!);
                            }
                        }

                        JsonElement endElement;
                        JsonElement tokenElement;
                        end = !TryGet(root, "EndOfResults", out endElement) || endElement.ValueKind != JsonValueKind.False;
                        continuation = TryGet(root, "ContinuationToken", out tokenElement) && tokenElement.ValueKind == JsonValueKind.String ? tokenElement.GetString() : null;
                    }
                }
                catch (JsonException ex)
                {
                    throw new BackendUnavailableException("Listing " + operation + " was not valid JSON.", ex);
                }

                if (end || String.IsNullOrEmpty(continuation)) return ids;
            }

            throw new BackendUnavailableException("Listing " + operation + " did not end after " + _MaxPages + " pages.");
        }

        /// <inheritdoc />
        public async Task<List<ProtectionPolicy>> ListPoliciesAsync(CancellationToken token = default)
        {
            List<ProtectionPolicy> policies = new List<ProtectionPolicy>();
            for (int page = 0; page < _MaxPages; page++)
            {
                string path = "/v1.0/admin/storage/policies?maxResults=" + _PageSize + "&skip=" + policies.Count;
                BackendResult result = await SendAsync(baseUrl => new HttpRequestMessage(HttpMethod.Get, baseUrl + path), "policies", token).ConfigureAwait(false);
                if (!result.IsSuccess || String.IsNullOrEmpty(result.Body)) throw new BackendUnavailableException("Reading the protection policies failed: " + (result.Message ?? result.ToString()));
                PepperX.Core.Enumeration.EnumerationResult<ProtectionPolicy>? answer;
                try
                {
                    answer = JsonSerializer.Deserialize<PepperX.Core.Enumeration.EnumerationResult<ProtectionPolicy>>(result.Body, _Json);
                }
                catch (JsonException ex)
                {
                    throw new BackendUnavailableException("The list of protection policies was not valid JSON.", ex);
                }

                if (answer == null || answer.Objects.Count == 0) return policies;
                policies.AddRange(answer.Objects);
                if (answer.EndOfResults) return policies;
            }

            throw new BackendUnavailableException("The list of protection policies did not end after " + _MaxPages + " pages.");
        }

        /// <inheritdoc />
        public async Task<PepperX.Core.Enumeration.EnumerationResult<FileHold>> ListHoldsAsync(FileHoldQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            return await PostHoldsAsync<PepperX.Core.Enumeration.EnumerationResult<FileHold>>("/enumerate", query, "file_holds", token).ConfigureAwait(false)
                ?? throw new BackendUnavailableException("The nodes do not list open files and locks yet. Upgrade them.");
        }

        /// <inheritdoc />
        public Task<FileHoldReleaseResult?> ReleaseHoldsAsync(FileHoldReleaseRequest request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return PostHoldsAsync<FileHoldReleaseResult>("/release", request, "file_hold_release", token);
        }

        private async Task<T?> PostHoldsAsync<T>(string route, object body, string operation, CancellationToken token) where T : class
        {
            string json = JsonSerializer.Serialize(body, body.GetType(), _Json);
            BackendResult result = await SendAsync(baseUrl => new HttpRequestMessage(HttpMethod.Post, baseUrl + "/v1.0/admin/files/holds" + route) { Content = new StringContent(json, Encoding.UTF8, "application/json") }, operation, token).ConfigureAwait(false);
            if (result.Outcome == BackendOutcomeEnum.NotFound) return null;
            if (result.StatusCode == 400) throw new ArgumentException(MessageOf(result.Body) ?? "The nodes refused the request.");
            if (!result.IsSuccess || String.IsNullOrEmpty(result.Body)) throw new BackendUnavailableException("The nodes did not answer about open files and locks: " + (result.Message ?? result.ToString()));
            try
            {
                return JsonSerializer.Deserialize<T>(result.Body, _Json);
            }
            catch (JsonException ex)
            {
                throw new BackendUnavailableException("The nodes' answer about open files and locks was not valid JSON.", ex);
            }
        }

        private static string? MessageOf(string? body)
        {
            if (String.IsNullOrEmpty(body)) return null;
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(body))
                {
                    return TryGet(doc.RootElement, "Message", out JsonElement message) && message.ValueKind == JsonValueKind.String ? message.GetString() : null;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <inheritdoc />
        public async Task<BackendResult> PutObjectAsync(string backendName, string key, string contentType, byte[] data, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            ArgumentException.ThrowIfNullOrEmpty(key);
            ArgumentException.ThrowIfNullOrEmpty(contentType);
            ArgumentNullException.ThrowIfNull(data);
            string path = "/v1.0/containers/" + Uri.EscapeDataString(backendName) + "/object?key=" + Uri.EscapeDataString(key);
            return await SendAsync(baseUrl =>
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, baseUrl + path);
                ByteArrayContent content = new ByteArrayContent(data);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                request.Content = content;
                return request;
            }, "put_object", token).ConfigureAwait(false);
        }

        /// <summary>
        /// Dispose the HTTP client if this instance created it.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            if (_OwnsClient) _Http.Dispose();
        }

        /// <summary>
        /// Build the create body: the client's JSON object with <c>Name</c> replaced and <c>RespDatabaseIndex</c>
        /// removed (property names matched case-insensitively).
        /// </summary>
        /// <param name="backendName">Backend name.</param>
        /// <param name="body">Client body, or null.</param>
        /// <returns>JSON. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="body"/> is not a JSON object.</exception>
        public static string BuildCreateBody(string backendName, string? body)
        {
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            JsonObject obj;
            if (String.IsNullOrWhiteSpace(body))
            {
                obj = new JsonObject();
            }
            else
            {
                JsonNode? parsed;
                try
                {
                    parsed = JsonNode.Parse(body);
                }
                catch (JsonException ex)
                {
                    throw new ArgumentException("The create body is not valid JSON.", nameof(body), ex);
                }

                obj = parsed as JsonObject ?? throw new ArgumentException("The create body must be a JSON object.", nameof(body));
            }

            List<string> drop = new List<string>();
            foreach (KeyValuePair<string, JsonNode?> property in obj)
            {
                if (String.Equals(property.Key, "Name", StringComparison.OrdinalIgnoreCase) || String.Equals(property.Key, "RespDatabaseIndex", StringComparison.OrdinalIgnoreCase))
                {
                    drop.Add(property.Key);
                }
            }

            foreach (string key in drop) obj.Remove(key);
            obj["Name"] = backendName;
            return obj.ToJsonString();
        }

        private static JsonSerializerOptions CreateOptions()
        {
            JsonSerializerOptions options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            options.Converters.Add(new JsonStringEnumConverter());
            return options;
        }

        private async Task<BackendResult> SendAsync(Func<string, HttpRequestMessage> build, string operation, CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            using (Activity? activity = WardenTelemetry.StartBackendCall("pepperx", "container." + operation))
            {
                BackendResult result = BackendResult.Unreachable("no node");
                List<NodeEndpoint>? order = _Nodes?.InOrder();
                int attempts = order != null ? order.Count : 1;
                for (int attempt = 0; attempt < attempts; attempt++)
                {
                    NodeEndpoint? node = order != null ? order[attempt] : null;
                    bool next = false;
                    using (HttpRequestMessage request = build(node != null ? node.HttpBaseUrl : _BaseUrl))
                    {
                        try
                        {
                            using (HttpResponseMessage response = await _Http.SendAsync(request, token).ConfigureAwait(false))
                            {
                                string? body = null;
                                if (request.Method != HttpMethod.Head)
                                {
                                    body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                                    if (body.Length == 0) body = null;
                                }

                                result = BackendResult.FromStatus((int)response.StatusCode, body);
                                if (node != null) _Nodes!.Succeeded(node);
                            }
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (OperationCanceledException)
                        {
                            result = BackendResult.Unreachable("timed out");
                        }
                        catch (HttpRequestException ex)
                        {
                            result = BackendResult.Unreachable(ex.GetType().Name + ": " + ex.Message);

                            // The node never received the request, so another node can take it.
                            if (node != null && NodeEndpointList.IsConnectFailure(ex))
                            {
                                _Nodes!.Failed(node);
                                next = true;
                            }
                        }
                    }

                    if (!next) break;
                }

                activity?.SetTag("warden.outcome", result.Outcome.ToString());
                if (result.StatusCode > 0) activity?.SetTag("http.response.status_code", result.StatusCode);
                WardenTelemetry.RecordBackendCall(_Surface, operation + "_" + result.Outcome.ToString().ToLowerInvariant());
                return result;
            }
        }

        private static bool TryGet(JsonElement element, string name, out JsonElement value)
        {
            value = default;
            if (element.ValueKind != JsonValueKind.Object) return false;
            if (element.TryGetProperty(name, out value)) return true;
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (String.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            return false;
        }
    }
}
