namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Warden's NFS frontend's client of a node's filesystem API (<c>/v1.0/containers/{container}/fs</c>, FP6; FP9.5). Calls
    /// go over a pool of kept-alive connections to one node (<see cref="StickyNodeEndpoints"/>), and move to the next
    /// node only when that one cannot be connected to, so a file's unstable writes and its commit reach the same node. Node errors
    /// become the exceptions OpenNFS maps to NFS status codes: a stale or missing object is <see cref="FileNotFoundException"/>,
    /// a malformed request <see cref="ArgumentException"/>, a name that is too long <see cref="PathTooLongException"/>, a body
    /// that is too large <see cref="OverflowException"/>, a mode the node does not support <see cref="NotSupportedException"/>,
    /// and every other refusal or failure <see cref="IOException"/>. Thread-safe.
    /// </summary>
    public sealed partial class NfsNodeClient : IDisposable
    {
        /// <summary>
        /// The write verifier of the node writes go to: a hash of the verifier the node last answered, which changes when the
        /// node restarts (and with it, uncommitted writes are lost) or when calls move to another node. Eight bytes.
        /// </summary>
        public byte[] WriteVerifier
        {
            get
            {
                return (byte[])Volatile.Read(ref _WriteVerifier).Clone();
            }
        }

        private const string _JsonType = "application/json";
        private const string _OctetType = "application/octet-stream";
        private const string _Root = "root";
        private const int _VerifierBytes = 8;
        private const int _NotFound = 404;
        private const int _BadRequest = 400;
        private const int _Conflict = 409;
        private const int _TooLarge = 413;
        private const int _ServerError = 500;
        private const int _Unavailable = 503;
        private static readonly PepperXSerializer _Json = new PepperXSerializer();
        private readonly StickyNodeEndpoints _Nodes;
        private readonly HttpClient _Http;
        private readonly string _Surface;
        private readonly ProtocolEnum _Protocol;
        private readonly bool _KeepErrors;
        private byte[] _WriteVerifier = new byte[_VerifierBytes];
        private string _LastVerifier = String.Empty;
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="nodes">The nodes' REST endpoints.</param>
        /// <param name="maxConnections">Connections kept to a node, 1 or more.</param>
        /// <param name="timeout">Per-call timeout.</param>
        /// <param name="surface">Name of the calls in telemetry: <c>nfs</c> or <c>smb</c>.</param>
        /// <param name="keepErrors">Throw a node's refusal as <see cref="PepperXException"/> with the node's error code instead of
        /// the exceptions OpenNFS maps. No answer is then <c>StorageUnavailable</c>.</param>
        /// <param name="connectTimeoutMs">Timeout of one connection attempt, in milliseconds. A node that takes longer is passed over.</param>
        /// <param name="resolve">Resolves a node host name to its addresses. Default DNS.</param>
        /// <exception cref="ArgumentNullException"><paramref name="nodes"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxConnections"/> or <paramref name="connectTimeoutMs"/> is below 1.</exception>
        public NfsNodeClient(NodeEndpointList nodes, int maxConnections, TimeSpan timeout, string surface = "nfs", bool keepErrors = false, int connectTimeoutMs = 2000, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(surface);
            _Surface = surface;
            _Protocol = surface == "smb" ? ProtocolEnum.Smb : ProtocolEnum.Nfs;
            _KeepErrors = keepErrors;
            _Nodes = new StickyNodeEndpoints(nodes, resolve);
            if (maxConnections < 1) throw new ArgumentOutOfRangeException(nameof(maxConnections));
            if (connectTimeoutMs < 1) throw new ArgumentOutOfRangeException(nameof(connectTimeoutMs));
            SocketsHttpHandler handler = new SocketsHttpHandler
            {
                MaxConnectionsPerServer = maxConnections,
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                AutomaticDecompression = DecompressionMethods.None,
                UseCookies = false,
                ConnectCallback = (context, token) => ConnectAsync(context.DnsEndPoint, connectTimeoutMs, token)
            };
            _Http = new HttpClient(handler, true);
            _Http.Timeout = timeout;
        }

        /// <summary>
        /// The container's record (<c>GET /v1.0/containers/{container}</c>), for how it compares names.
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container. Never null.</returns>
        public async Task<Container> ReadContainerAsync(string container, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrEmpty(container);
            NodeAnswer answer = await SendAsync(HttpMethod.Get, "/v1.0/containers/" + Uri.EscapeDataString(container), null, null, "container_read", token).ConfigureAwait(false);
            Check(answer);
            return Parse<Container>(answer);
        }

        /// <summary>
        /// An object by ID (<c>GET .../fs/objects/{id}</c>), or null when the ID names nothing in the container any more.
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="objectId">Object ID; 0 for the root folder.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The object, or null.</returns>
        public async Task<FileObject?> ReadObjectAsync(string container, long objectId, CancellationToken token)
        {
            NodeAnswer answer = await SendAsync(HttpMethod.Get, Base(container) + "/objects/" + Ref(objectId), null, null, "object_read", token).ConfigureAwait(false);
            if (answer.Status == _NotFound && !IsContainerMissing(answer)) return null;
            Check(answer);
            return Parse<FileObject>(answer);
        }

        /// <summary>
        /// Resolve a path (<c>GET .../fs/resolve</c>) without following links, or null when a part is missing or a file.
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="path">Path from the root, without a leading '/'.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The resolution, or null.</returns>
        public async Task<FileResolution?> ResolveAsync(string container, string path, CancellationToken token)
        {
            NodeAnswer answer = await SendAsync(HttpMethod.Get, Base(container) + "/resolve?path=" + Uri.EscapeDataString(path ?? String.Empty), null, null, "resolve", token).ConfigureAwait(false);
            if (answer.Status == _NotFound && !IsContainerMissing(answer)) return null;
            if (answer.Status == _Conflict && String.Equals(answer.Error, ApiErrorEnum.NotADirectory.ToString(), StringComparison.Ordinal)) return null;
            Check(answer);
            return Parse<FileResolution>(answer);
        }

        /// <summary>
        /// One page of a folder with each entry's attributes (<c>POST .../entries/enumerate</c>).
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="folderId">Folder object ID; 0 for the root folder.</param>
        /// <param name="continuationToken">Token of the previous page, or null for the first.</param>
        /// <param name="maxResults">Names per page, 1 to 1000.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page. Never null.</returns>
        public async Task<EnumerationResult<FileEntry>> ListAsync(string container, long folderId, string? continuationToken, int maxResults, CancellationToken token)
        {
            Dictionary<string, object?> query = new Dictionary<string, object?>
            {
                { "MaxResults", maxResults },
                { "IncludeAttributes", true }
            };
            if (!String.IsNullOrEmpty(continuationToken)) query["ContinuationToken"] = continuationToken;
            NodeAnswer answer = await SendAsync(HttpMethod.Post, Base(container) + "/objects/" + Ref(folderId) + "/entries/enumerate", Json(query), _JsonType, "list", token).ConfigureAwait(false);
            Check(answer);
            return Parse<EnumerationResult<FileEntry>>(answer);
        }

        /// <summary>
        /// Create a name in a folder (<c>POST .../entries</c>).
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="folderId">Folder object ID; 0 for the root folder.</param>
        /// <param name="request">What to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry and whether it is new. Never null.</returns>
        public async Task<NfsNodeCreated> CreateAsync(string container, long folderId, FileEntryCreateRequest request, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);
            NodeAnswer answer = await SendAsync(HttpMethod.Post, Base(container) + "/objects/" + Ref(folderId) + "/entries", Json(request), _JsonType, "create", token).ConfigureAwait(false);
            Check(answer);
            return new NfsNodeCreated(Parse<FileEntry>(answer), answer.Status == (int)HttpStatusCode.Created);
        }

        /// <summary>
        /// Remove a name from a folder (<c>DELETE .../entries</c>).
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="folderId">Folder object ID; 0 for the root folder.</param>
        /// <param name="name">The name.</param>
        /// <param name="expect">File or Directory to refuse the other kind, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RemoveAsync(string container, long folderId, string name, FileKindEnum? expect, CancellationToken token)
        {
            string url = Base(container) + "/objects/" + Ref(folderId) + "/entries?name=" + Uri.EscapeDataString(name ?? String.Empty);
            if (expect.HasValue) url += "&expectKind=" + expect.Value.ToString();
            NodeAnswer answer = await SendAsync(HttpMethod.Delete, url, null, null, "remove", token).ConfigureAwait(false);
            Check(answer);
        }

        /// <summary>
        /// Rename or move a name (<c>POST .../fs/rename</c>).
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="request">The rename.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Where the object is now. Never null.</returns>
        public async Task<FileRenameResult> RenameAsync(string container, FileRenameRequest request, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);
            NodeAnswer answer = await SendAsync(HttpMethod.Post, Base(container) + "/rename", Json(request), _JsonType, "rename", token).ConfigureAwait(false);
            Check(answer);
            return Parse<FileRenameResult>(answer);
        }

        /// <summary>
        /// Give a file another name (<c>POST .../fs/link</c>).
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="request">The link.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new entry. Never null.</returns>
        public async Task<FileEntry> LinkAsync(string container, FileLinkRequest request, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(request);
            NodeAnswer answer = await SendAsync(HttpMethod.Post, Base(container) + "/link", Json(request), _JsonType, "link", token).ConfigureAwait(false);
            Check(answer);
            return Parse<FileEntry>(answer);
        }

        /// <summary>
        /// Change attributes, truncate, or extend (<c>PATCH .../fs/objects/{id}</c>).
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="update">What to change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The object after the change. Never null.</returns>
        public async Task<FileObject> UpdateAsync(string container, long objectId, FileAttributesUpdate update, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(update);
            Dictionary<string, object?> body = new Dictionary<string, object?>();
            if (update.Mode != null) body["Mode"] = update.Mode;
            if (update.Uid.HasValue) body["Uid"] = update.Uid.Value;
            if (update.Gid.HasValue) body["Gid"] = update.Gid.Value;
            if (update.SizeBytes.HasValue) body["SizeBytes"] = update.SizeBytes.Value;
            if (update.AccessedUtc.HasValue) body["AccessedUtc"] = update.AccessedUtc.Value;
            if (update.ModifiedUtc.HasValue) body["ModifiedUtc"] = update.ModifiedUtc.Value;
            if (update.ModifiedToServerTime) body["ModifiedToServerTime"] = true;
            if (update.DosAttributes != null) body["DosAttributes"] = update.DosAttributes;
            NodeAnswer answer = await SendAsync(HttpMethod.Patch, Base(container) + "/objects/" + Ref(objectId), Json(body), _JsonType, "update", token).ConfigureAwait(false);
            Check(answer);
            return Parse<FileObject>(answer);
        }

        /// <summary>
        /// Read a range of a file (<c>GET .../data?offset=&amp;count=</c>).
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">First byte.</param>
        /// <param name="count">Bytes to read.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes. Never null.</returns>
        public async Task<NfsNodeRead> ReadAsync(string container, long objectId, long offset, int count, CancellationToken token)
        {
            string url = Base(container) + "/objects/" + Ref(objectId) + "/data?offset=" + offset.ToString(CultureInfo.InvariantCulture) + "&count=" + count.ToString(CultureInfo.InvariantCulture);
            NodeAnswer answer = await SendAsync(HttpMethod.Get, url, null, null, "read", token, true).ConfigureAwait(false);
            Check(answer);
            return new NfsNodeRead(answer.Bytes, String.Equals(answer.Eof, "true", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Write bytes at an offset (<c>PUT .../data?offset=&amp;stable=</c>).
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">First byte.</param>
        /// <param name="data">Bytes.</param>
        /// <param name="stable">Commit before answering; false buffers on the node until a commit.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was written. Never null.</returns>
        public async Task<FileWriteResult> WriteAsync(string container, long objectId, long offset, ReadOnlyMemory<byte> data, bool stable, CancellationToken token)
        {
            string url = Base(container) + "/objects/" + Ref(objectId) + "/data?offset=" + offset.ToString(CultureInfo.InvariantCulture) + "&stable=" + (stable ? "true" : "false");
            NodeAnswer answer = await SendAsync(HttpMethod.Put, url, data, _OctetType, "write", token).ConfigureAwait(false);
            Check(answer);
            FileWriteResult result = Parse<FileWriteResult>(answer);
            NoteVerifier(result.WriteVerifier);
            return result;
        }

        /// <summary>
        /// Commit a file's buffered writes (<c>POST .../commit</c>).
        /// </summary>
        /// <param name="container">Backend container name.</param>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The commit. Never null.</returns>
        public async Task<FileCommitResponse> CommitAsync(string container, long objectId, CancellationToken token)
        {
            NodeAnswer answer = await SendAsync(HttpMethod.Post, Base(container) + "/objects/" + Ref(objectId) + "/commit", null, null, "commit", token).ConfigureAwait(false);
            Check(answer);
            FileCommitResponse result = Parse<FileCommitResponse>(answer);
            NoteVerifier(result.WriteVerifier);
            return result;
        }

        /// <summary>
        /// A call to the nodes' file state routes (<c>/v1.0/fs/state/instances</c>). The answer is returned as it is: status 0 when
        /// no node answered, in which case a change may or may not have been made.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="pathAndQuery">Path and query.</param>
        /// <param name="body">Body, or null.</param>
        /// <param name="stateToken">The instance's token, or null.</param>
        /// <param name="operation">Name of the call in telemetry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="timed">Whether a client may be waiting for it, so that its time counts as time spent at the nodes.</param>
        /// <returns>The answer. Never null.</returns>
        public Task<NodeAnswer> StateAsync(HttpMethod method, string pathAndQuery, object? body, string? stateToken, string operation, CancellationToken token, bool timed = true)
        {
            ArgumentNullException.ThrowIfNull(method);
            ArgumentException.ThrowIfNullOrEmpty(pathAndQuery);
            return SendAsync(method, pathAndQuery, body == null ? null : Json(body), body == null ? null : _JsonType, operation, token, false, stateToken, timed);
        }

        /// <summary>
        /// Release the connections.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Http.Dispose();
        }

        private static string Base(string container)
        {
            ArgumentException.ThrowIfNullOrEmpty(container);
            return "/v1.0/containers/" + Uri.EscapeDataString(container) + "/fs";
        }

        private static string Ref(long objectId)
        {
            return objectId <= 0 ? _Root : objectId.ToString(CultureInfo.InvariantCulture);
        }

        private static ReadOnlyMemory<byte>? Json(object body)
        {
            string text = _Json.SerializeJson(body) ?? "{}";
            return Encoding.UTF8.GetBytes(text);
        }

        private static T Parse<T>(NodeAnswer answer)
        {
            if (answer.Bytes == null || answer.Bytes.Length == 0) throw new IOException("The node answered " + answer.Status + " without a body.");
            try
            {
                return _Json.DeserializeJson<T>(answer.Bytes);
            }
            catch (JsonException ex)
            {
                throw new IOException("The node's answer could not be read: " + ex.Message, ex);
            }
        }

        private void NoteVerifier(string? verifier)
        {
            if (String.IsNullOrEmpty(verifier) || String.Equals(verifier, Volatile.Read(ref _LastVerifier), StringComparison.Ordinal)) return;
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(verifier));
            byte[] next = new byte[_VerifierBytes];
            Array.Copy(hash, next, _VerifierBytes);
            Volatile.Write(ref _WriteVerifier, next);
            Volatile.Write(ref _LastVerifier, verifier);
        }

        private static bool IsContainerMissing(NodeAnswer answer)
        {
            // A missing part of a path or a stale object ID answers NotFound or StaleObject with context; a missing
            // container answers NotFound without it, and is not an ordinary miss.
            return String.Equals(answer.Error, ApiErrorEnum.NotFound.ToString(), StringComparison.Ordinal) && !answer.HasContext;
        }

        private void Check(NodeAnswer answer)
        {
            if (answer.Status >= 200 && answer.Status < 300) return;
            string message = "The node refused the request (" + answer.Status.ToString(CultureInfo.InvariantCulture) + (answer.Error != null ? " " + answer.Error : String.Empty) + ")"
                + (answer.Message != null ? ": " + answer.Message : ".");
            if (_KeepErrors)
            {
                if (answer.Status == 0) throw new PepperXException(ApiErrorEnum.StorageUnavailable, _Unavailable, message);
                if (answer.Status == _NotFound && IsContainerMissing(answer)) throw new ContainerNotFoundException(message);
                ApiErrorEnum code;
                if (!Enum.TryParse(answer.Error, false, out code)) code = answer.Status >= _ServerError ? ApiErrorEnum.InternalError : ApiErrorEnum.BadRequest;
                throw new PepperXException(code, answer.Status, message);
            }

            if (answer.Status == 0) throw new NodeRefusedException(0, message);
            if (String.Equals(answer.Error, ApiErrorEnum.WriteBufferFull.ToString(), StringComparison.Ordinal)) throw new PepperXException(ApiErrorEnum.WriteBufferFull, answer.Status, message);
            if (answer.Status == _NotFound) throw new FileNotFoundException(message);
            if (answer.Status == _TooLarge) throw new OverflowException(message);
            string error = answer.Error ?? String.Empty;
            if (String.Equals(error, ApiErrorEnum.NotSupportedInMode.ToString(), StringComparison.Ordinal)) throw new NotSupportedException(message);
            if (String.Equals(error, ApiErrorEnum.RenameCycle.ToString(), StringComparison.Ordinal)) throw new ArgumentException(message);
            if (answer.Status == _BadRequest)
            {
                if (String.Equals(error, ApiErrorEnum.InvalidKey.ToString(), StringComparison.Ordinal) && answer.LongName) throw new PathTooLongException(message);
                throw new ArgumentException(message);
            }

            throw new NodeRefusedException(answer.Status, message);
        }

        // The names other surfaces use (BackendOutcomeEnum): a missing name and a conflict are answers, not failures.
        private static string OutcomeOf(int status)
        {
            if (status == 0) return "unavailable";
            if (status < _BadRequest) return "success";
            if (status == _NotFound) return "notfound";
            return status == _Conflict ? "conflict" : "rejected";
        }

        // The nodes to try, or with those already tried the ones a new lookup adds. None when the host name does not resolve.
        private async Task<List<NodeEndpoint>> NodesAsync(List<NodeEndpoint>? tried, CancellationToken token)
        {
            try
            {
                return tried == null ? await _Nodes.InOrderAsync(token).ConfigureAwait(false) : await _Nodes.RefreshAsync(tried, token).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                return new List<NodeEndpoint>();
            }
        }

        // An address nothing answers on must fail as a connection that could not be made, so that the call moves to another node.
        private static async ValueTask<Stream> ConnectAsync(DnsEndPoint node, int timeoutMs, CancellationToken token)
        {
            Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                using (CancellationTokenSource limited = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    limited.CancelAfter(timeoutMs);
                    await socket.ConnectAsync(node, limited.Token).ConfigureAwait(false);
                }

                return new NetworkStream(socket, true);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                socket.Dispose();
                throw new SocketException((int)SocketError.TimedOut);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private async Task<NodeAnswer> SendAsync(HttpMethod method, string pathAndQuery, ReadOnlyMemory<byte>? body, string? contentType, string operation, CancellationToken token, bool rawBody = false, string? stateToken = null, bool timed = true)
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            long started = Stopwatch.GetTimestamp();
            using (Activity? activity = WardenTelemetry.StartBackendCall("pepperx", _Surface + "." + operation))
            {
                NodeAnswer result = new NodeAnswer { Status = 0, Message = "no node answered" };
                List<NodeEndpoint> order = await NodesAsync(null, token).ConfigureAwait(false);
                bool refreshed = false;
                for (int attempt = 0; attempt < order.Count; attempt++)
                {
                    NodeEndpoint node = order[attempt];
                    bool next = false;
                    using (HttpRequestMessage request = new HttpRequestMessage(method, node.HttpBaseUrl + pathAndQuery))
                    {
                        if (_Nodes.HostHeader != null) request.Headers.Host = _Nodes.HostHeader;

                        // The NFS server here checks share modes when a client opens a file.
                        request.Headers.TryAddWithoutValidation(Constants.FileClientHeader, Constants.FileClientEnforced);
                        if (stateToken != null) request.Headers.TryAddWithoutValidation(Constants.FileStateTokenHeader, stateToken);
                        if (body.HasValue)
                        {
                            request.Content = new ReadOnlyMemoryContent(body.Value);
                            if (contentType != null) request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                        }

                        try
                        {
                            using (HttpResponseMessage response = await _Http.SendAsync(request, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false))
                            {
                                byte[] bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                                result = NodeAnswer.From((int)response.StatusCode, bytes, rawBody && response.IsSuccessStatusCode);
                                IEnumerable<string>? eof;
                                if (response.Headers.TryGetValues(Constants.FileEofHeader, out eof)) result.Eof = String.Join(",", eof);
                                _Nodes.Succeeded(node);
                            }
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (OperationCanceledException)
                        {
                            result = new NodeAnswer { Status = 0, Message = "the node did not answer in time" };
                        }
                        catch (HttpRequestException ex)
                        {
                            result = new NodeAnswer { Status = 0, Message = ex.Message };
                            if (NodeEndpointList.IsConnectFailure(ex))
                            {
                                _Nodes.Failed(node);
                                next = true;
                            }
                        }
                    }

                    if (!next) break;
                    if (attempt == order.Count - 1 && !refreshed)
                    {
                        refreshed = true;
                        order.AddRange(await NodesAsync(order, token).ConfigureAwait(false));
                    }
                }

                activity?.SetTag("http.response.status_code", result.Status);
                if (timed) WardenFileCall.Stage(_Protocol, RequestStageEnum.Backend, started);
                WardenTelemetry.RecordBackendCall(_Surface, operation + "_" + OutcomeOf(result.Status));
                return result;
            }
        }
    }
}
