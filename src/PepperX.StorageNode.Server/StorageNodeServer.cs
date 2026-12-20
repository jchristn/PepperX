namespace PepperX.StorageNode.Server
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http.Headers;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.StorageNode.Core;
    using PepperX.StorageNode.Core.Clients;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Format;
    using PepperX.StorageNode.Core.Models;
    using PepperX.StorageNode.Core.Security;
    using PepperX.StorageNode.Core.Services;
    using PepperX.StorageNode.Core.Settings;
    using PepperX.StorageNode.Core.Telemetry;
    using PepperX.StorageNode.Server.Api;
    using SyslogLogging;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// Serves one storage node over HTTP. Every request but the liveness check is signed with the cluster key. See
    /// docs/STORAGE_NODE_API.md for the routes.
    /// </summary>
    public sealed class StorageNodeServer : IDisposable
    {
        /// <summary>
        /// The storage node.
        /// </summary>
        public StorageNodeService Service { get; }

        private const string _Header = "[StorageNodeServer] ";
        private const string _JsonType = "application/json";
        private const string _RawType = "application/octet-stream";
        private const int _SmallAnswerBytes = 1048576;
        private const int _SmallBodyBytes = 1048576;
        private readonly StorageNodeSettings _Settings;
        private readonly LoggingModule _Logging;
        private readonly StorageRequestVerifier _Verifier;
        private readonly Webserver _Server;
        private int _Active = 0;

        /// <summary>
        /// Open the volumes and prepare the listener.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="logging">Logging.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="InvalidOperationException">The volumes cannot be used together.</exception>
        public StorageNodeServer(StorageNodeSettings settings, LoggingModule logging)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging ?? throw new ArgumentNullException(nameof(logging));
            WebserverSettings web = new WebserverSettings(settings.Rest.Hostname, settings.Rest.Port, settings.Rest.Ssl);
            web.IO.EnableKeepAlive = true;
            // A shard arrives as fast as the client of the controller sends its object, which can be slow. Controllers give up by themselves.
            web.IO.ReadTimeoutMs = 600000;
            // One more than the limit of this class, which answers 429 instead of letting requests wait.
            web.IO.MaxRequests = settings.Rest.MaxConcurrentRequests + 64;
            web.Headers.DefaultHeaders.Clear();
            if (settings.Rest.Ssl)
            {
                web.Ssl.PfxCertificateFile = settings.Rest.PfxCertificateFile;
                web.Ssl.PfxCertificatePassword = settings.Rest.PfxCertificatePassword;
            }
            Service = new StorageNodeService(settings, logging);
            _Verifier = new StorageRequestVerifier(settings.Auth, Service.StorageNodeId);
            _Server = new Webserver(web, HandleAsync);
        }

        /// <summary>
        /// Start to listen.
        /// </summary>
        public void Start()
        {
            _Server.Start();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Server.Dispose();
            Service.Dispose();
        }

        private async Task HandleAsync(HttpContextBase context)
        {
            long start = Stopwatch.GetTimestamp();
            string path = context.Request.Url.RawWithoutQuery;
            string method = context.Request.Method.ToString().ToUpperInvariant();
            string route = RouteOf(path);
            ActivityContext.TryParse(context.Request.RetrieveHeaderValue("traceparent"), null, true, out ActivityContext parent);
            using (Activity? activity = StorageNodeTelemetry.ActivitySource.StartActivity(method + " " + route, ActivityKind.Server, parent))
            {
                int active = Interlocked.Increment(ref _Active);
                try
                {
                    if (path == StorageNodeHttp.HealthPath)
                    {
                        await SendTextAsync(context, "{\"Status\":\"Healthy\",\"Product\":\"PepperX.StorageNode\",\"Version\":\"" + Service.GetType().Assembly.GetName().Version?.ToString(3) + "\"}").ConfigureAwait(false);
                        return;
                    }
                    if (active > _Settings.Rest.MaxConcurrentRequests)
                        throw new StorageNodeException(StorageNodeErrorEnum.TooManyRequests, active + " requests are in progress, the limit (Rest.MaxConcurrentRequests). Retry after 1 second.");
                    await DispatchAsync(context, method, path).ConfigureAwait(false);
                }
                catch (StorageNodeException e)
                {
                    activity?.SetStatus(ActivityStatusCode.Error, e.Message);
                    if (e.Error == StorageNodeErrorEnum.NotAuthorized)
                    {
                        StorageNodeTelemetry.RefusedSignatures.Add(1);
                        _Logging.Warn(_Header + method + " " + path + " from " + context.Request.Source.IpAddress + " refused: " + e.Message);
                    }
                    await SendErrorAsync(context, e.Error, e.Message).ConfigureAwait(false);
                }
                catch (Exception e) when (e is OperationCanceledException || (e is IOException && (e.InnerException is SocketException || context.Token.IsCancellationRequested)))
                {
                    // The controller has gone away. There is nobody to answer.
                    _Logging.Debug(_Header + method + " " + path + " ended early: " + e.Message);
                }
                catch (Exception e)
                {
                    activity?.SetStatus(ActivityStatusCode.Error, e.Message);
                    _Logging.Error(_Header + method + " " + path + " failed: " + e);
                    await SendErrorAsync(context, StorageNodeErrorEnum.InternalError, e.GetType().Name + ": " + e.Message).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Decrement(ref _Active);
                    KeyValuePair<string, object?> routeTag = new KeyValuePair<string, object?>("route", method + " " + route);
                    StorageNodeTelemetry.Requests.Add(1, routeTag, new KeyValuePair<string, object?>("status", context.Response.StatusCode));
                    StorageNodeTelemetry.RequestDuration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds, routeTag);
                }
            }
        }

        private static string RouteOf(string path)
        {
            if (path.StartsWith(StorageNodeHttp.ShardsPath, StringComparison.Ordinal)) return StorageNodeHttp.ShardsPath + "{extentId}/{shardIndex}/{generation}";
            switch (path)
            {
                case StorageNodeHttp.HealthPath:
                case StorageNodeHttp.StatusPath:
                case StorageNodeHttp.FlushPath:
                case StorageNodeHttp.VerifyPath:
                case StorageNodeHttp.InventoryPath:
                case StorageNodeHttp.InventoryEnumeratePath:
                case StorageNodeHttp.AcknowledgePath:
                case StorageNodeHttp.SettingsPath:
                    return path;
                default:
                    return "other";
            }
        }

        private async Task DispatchAsync(HttpContextBase context, string method, string path)
        {
            bool isShard = path.StartsWith(StorageNodeHttp.ShardsPath, StringComparison.Ordinal);
            string? rawQuery = context.Request.Query?.Querystring;
            ClusterKeyMatchEnum match = _Verifier.Verify(method, path, rawQuery, context.Request.RetrieveHeaderValue, path == StorageNodeHttp.StatusPath, isShard && method == "PUT");
            Dictionary<string, string> query = ParseQuery(rawQuery);

            if (isShard)
            {
                ShardId id = ParseShard(path);
                switch (method)
                {
                    case "PUT":
                        await WriteAsync(context, id, query).ConfigureAwait(false);
                        return;
                    case "GET":
                    case "HEAD":
                        await ReadAsync(context, id, query, method == "HEAD").ConfigureAwait(false);
                        return;
                    case "DELETE":
                        Service.Delete(id);
                        context.Response.StatusCode = 204;
                        await context.Response.Send(context.Token).ConfigureAwait(false);
                        return;
                }
            }
            switch (method + " " + path)
            {
                case "GET " + StorageNodeHttp.StatusPath:
                    CheckProtocol(query.GetValueOrDefault("protocolVersion"));
                    StorageNodeStatus status = Service.GetStatus();
                    status.ClusterKeyMatch = match;
                    await SendJsonAsync(context, status).ConfigureAwait(false);
                    return;
                case "POST " + StorageNodeHttp.FlushPath:
                    await SendJsonAsync(context, new ShardFlushResponse { Results = await Service.FlushAsync(await ReadShardsAsync(context).ConfigureAwait(false), context.Token).ConfigureAwait(false) }).ConfigureAwait(false);
                    return;
                case "POST " + StorageNodeHttp.VerifyPath:
                    await SendJsonAsync(context, new ShardVerifyResponse { Results = await Service.VerifyAsync(await ReadShardsAsync(context).ConfigureAwait(false), context.Token).ConfigureAwait(false) }).ConfigureAwait(false);
                    return;
                case "GET " + StorageNodeHttp.InventoryPath:
                    await SendJsonAsync(context, Service.ListInventory(InventoryQueryOf(query))).ConfigureAwait(false);
                    return;
                case "POST " + StorageNodeHttp.InventoryEnumeratePath:
                    await SendJsonAsync(context, Service.ListInventory(await ReadJsonAsync<ShardInventoryQuery>(context).ConfigureAwait(false))).ConfigureAwait(false);
                    return;
                case "POST " + StorageNodeHttp.AcknowledgePath:
                    AcknowledgeFindingsRequest findings = await ReadJsonAsync<AcknowledgeFindingsRequest>(context).ConfigureAwait(false);
                    if (findings.FindingIds.Count > StorageNodeConstants.MaxShardsPerRequest) throw Bad("FindingIds has more than " + StorageNodeConstants.MaxShardsPerRequest + " entries; send fewer");
                    await SendJsonAsync(context, new AcknowledgeFindingsResponse { Acknowledged = Service.AcknowledgeFindings(findings.FindingIds) }).ConfigureAwait(false);
                    return;
                case "PUT " + StorageNodeHttp.SettingsPath:
                    await SendJsonAsync(context, Service.UpdateSettings(await ReadJsonAsync<StorageNodeRuntimeSettings>(context).ConfigureAwait(false))).ConfigureAwait(false);
                    return;
                default:
                    throw new StorageNodeException(StorageNodeErrorEnum.NotFound, method + " " + path + " is not a route of a storage node.");
            }
        }

        private async Task WriteAsync(HttpContextBase context, ShardId id, Dictionary<string, string> query)
        {
            if (context.Request.ContentType == null || !context.Request.ContentType.StartsWith(StorageNodeConstants.ShardMediaType, StringComparison.OrdinalIgnoreCase))
                throw new StorageNodeException(StorageNodeErrorEnum.UnsupportedMediaType, "Send the shard as " + StorageNodeConstants.ShardMediaType + ".");
            CancellationToken token = context.Token;
            bool defer = FlagOf(query, "deferFlush", false);
            Stream raw;
            if (context.Request.ChunkedTransfer) raw = new ChunkedRequestStream(context.Request);
            // Watson closes the connection after a body that was read as a stream. Small shards come by the thousand, and each would need a new one.
            else if (context.Request.ContentLength <= _SmallBodyBytes) raw = new MemoryStream(await context.Request.ReadBodyAsync(token).ConfigureAwait(false) ?? Array.Empty<byte>(), false);
            else raw = context.Request.Data;
            string? digest = context.Request.RetrieveHeaderValue(StorageRequestSigner.ContentHeader);
            using (SHA256? hash = digest == StorageRequestSigner.UnsignedPayload ? null : SHA256.Create())
            using (Stream body = hash == null ? raw : new CryptoStream(raw, hash, CryptoStreamMode.Read, true))
            using (ShardFrameReader frames = new ShardFrameReader(body))
            {
                await frames.ReadAsync(ShardFrameTypeEnum.Head, token).ConfigureAwait(false);
                ShardHead head;
                try
                {
                    head = StorageNodeJson.Deserialize<ShardHead>(frames.Content.Span);
                    head.Validate();
                }
                catch (InvalidDataException e)
                {
                    throw frames.Invalid(e.Message);
                }
                if (!head.ToId().Equals(id)) throw Bad("The head names shard " + head.ToId() + " and the path " + id + "; send the same in both");
                await using (IShardWriter writer = Service.OpenWrite(head, query.GetValueOrDefault("volumeId"), defer))
                {
                    await frames.ReadAsync(token).ConfigureAwait(false);
                    while (frames.Type == ShardFrameTypeEnum.Data)
                    {
                        await writer.WriteChunkAsync(frames.Content, frames.Crc, token).ConfigureAwait(false);
                        await frames.ReadAsync(token).ConfigureAwait(false);
                    }
                    if (frames.Type != ShardFrameTypeEnum.Trailer) throw frames.Invalid("it is of type " + frames.Type + " instead of Trailer");
                    byte[] trailer = frames.Content.ToArray();
                    await frames.ReadAsync(ShardFrameTypeEnum.End, token).ConfigureAwait(false);
                    // The end of the HTTP message, so that the connection can be used again.
                    int more = await body.ReadAsync(new byte[1], token).ConfigureAwait(false);
                    if (hash != null && (more > 0 || !String.Equals(Convert.ToHexStringLower(hash.Hash!), digest, StringComparison.Ordinal)))
                        throw new StorageNodeException(StorageNodeErrorEnum.NotAuthorized, StorageRequestSigner.ContentHeader + " does not match the body.");
                    ShardWriteResult result = await writer.CompleteAsync(trailer, CancellationToken.None).ConfigureAwait(false);
                    context.Response.StatusCode = 201;
                    await SendJsonAsync(context, result).ConfigureAwait(false);
                }
            }
        }

        private async Task ReadAsync(HttpContextBase context, ShardId id, Dictionary<string, string> query, bool isHead)
        {
            bool isFramed = (context.Request.RetrieveHeaderValue("Accept") ?? String.Empty).Contains(StorageNodeConstants.ShardMediaType, StringComparison.OrdinalIgnoreCase);
            if (isFramed && !isHead)
            {
                await ReadFramedAsync(context, id, query).ConfigureAwait(false);
                return;
            }

            long offset = 0;
            long count = -1;
            long total;
            ShardDescription description;
            using (ShardContent content = Service.OpenRead(id, 0, 0)) description = content.Description;
            total = description.BodyBytes;
            string? range = context.Request.RetrieveHeaderValue("Range");
            bool isPartial = false;
            if (range != null && RangeHeaderValue.TryParse(range, out RangeHeaderValue? parsed) && parsed.Unit == "bytes" && parsed.Ranges.Count == 1)
            {
                RangeItemHeaderValue item = parsed.Ranges.First();
                if (item.From == null)
                {
                    offset = Math.Max(0, total - item.To!.Value);
                    count = total - offset;
                }
                else
                {
                    offset = item.From.Value;
                    count = Math.Min(item.To ?? Int64.MaxValue - 1, total - 1) - offset + 1;
                }
                if (offset >= total || count <= 0) throw new StorageNodeException(StorageNodeErrorEnum.RangeNotSatisfiable, "The range starts after the end of the shard (" + total + " bytes).");
                isPartial = true;
            }
            if (count < 0) count = total;
            ShardContent body = Service.OpenRead(id, offset, isHead ? 0 : count);
            AddHeaders(context, description);
            context.Response.Headers.Set("Accept-Ranges", "bytes");
            context.Response.ContentType = _RawType;
            context.Response.StatusCode = isPartial ? 206 : 200;
            if (isPartial) context.Response.Headers.Set("Content-Range", "bytes " + offset + "-" + (offset + count - 1) + "/" + total);
            if (isHead)
            {
                body.Dispose();
                await context.Response.Send(count, context.Token).ConfigureAwait(false);
                return;
            }
            // Watson disposes the stream.
            await context.Response.Send(count, body.Body, context.Token).ConfigureAwait(false);
        }

        private async Task ReadFramedAsync(HttpContextBase context, ShardId id, Dictionary<string, string> query)
        {
            int firstChunk = NumberOf(query, "firstChunk", 0);
            int chunkCount = NumberOf(query, "chunkCount", -1);
            bool withTrailer = FlagOf(query, "trailer", true);
            using (ShardContent content = Service.OpenReadChunks(id, firstChunk, chunkCount))
            {
                VerifiedBodyStream body = (VerifiedBodyStream)content.Body;
                MemoryStream answer = new MemoryStream();
                answer.Write(ShardFrame.Create(ShardFrameTypeEnum.Head, StorageNodeJson.Serialize(content.Description.Head)));
                if (withTrailer) answer.Write(ShardFrame.Create(ShardFrameTypeEnum.Trailer, content.Description.TrailerJson.Span));
                byte[] end = ShardFrame.Create(ShardFrameTypeEnum.End, ReadOnlySpan<byte>.Empty);

                bool isSmall = body.Length <= _SmallAnswerBytes;
                if (isSmall)
                {
                    // Damage in here still gets a status code of its own.
                    ReadOnlyMemory<byte> piece;
                    while ((piece = body.ReadPiece()).Length > 0) WriteData(answer, piece.Span);
                    answer.Write(end);
                }
                AddHeaders(context, content.Description);
                context.Response.ContentType = StorageNodeConstants.ShardMediaType;
                if (isSmall)
                {
                    await context.Response.Send(answer.ToArray(), context.Token).ConfigureAwait(false);
                    return;
                }

                context.Response.ChunkedTransfer = true;
                try
                {
                    ReadOnlyMemory<byte> piece;
                    while ((piece = body.ReadPiece()).Length > 0)
                    {
                        WriteData(answer, piece.Span);
                        if (!await context.Response.SendChunk(answer.ToArray(), false, context.Token).ConfigureAwait(false)) return;
                        answer.SetLength(0);
                    }
                    await context.Response.SendChunk(end, true, context.Token).ConfigureAwait(false);
                }
                catch (StorageNodeException e) when (context.Response.ResponseStarted)
                {
                    byte[] error = ShardFrame.Create(ShardFrameTypeEnum.Error, StorageNodeJson.Serialize(new StorageNodeErrorResponse { Error = e.Error, Message = e.Message, StatusCode = StatusOf(e.Error) }));
                    await context.Response.SendChunk(error, true, context.Token).ConfigureAwait(false);
                }
            }
        }

        private static void WriteData(MemoryStream target, ReadOnlySpan<byte> chunk)
        {
            Span<byte> prefix = stackalloc byte[ShardFrame.PrefixLength];
            ShardFrame.WritePrefix(prefix, ShardFrameTypeEnum.Data, chunk.Length, Crc32C.Compute(chunk));
            target.Write(prefix);
            target.Write(chunk);
        }

        private static void AddHeaders(HttpContextBase context, ShardDescription description)
        {
            context.Response.Headers.Set(StorageNodeHttp.ExtentIdHeader, description.Head.ExtentId);
            context.Response.Headers.Set(StorageNodeHttp.Sha256Header, description.BodySha256);
            context.Response.Headers.Set(StorageNodeHttp.ShardIndexHeader, description.Head.ShardIndex.ToString(CultureInfo.InvariantCulture));
            context.Response.Headers.Set(StorageNodeHttp.GenerationHeader, description.Head.Generation.ToString(CultureInfo.InvariantCulture));
            context.Response.Headers.Set(StorageNodeHttp.VolumeIdHeader, description.VolumeId);
            context.Response.Headers.Set(StorageNodeHttp.ShardBytesHeader, description.BodyBytes.ToString(CultureInfo.InvariantCulture));
        }

        private static ShardId ParseShard(string path)
        {
            string[] parts = path.Substring(StorageNodeHttp.ShardsPath.Length).Split('/');
            ShardId? id = parts.Length == 3 ? ShardId.TryParse(String.Join('.', parts)) : null;
            return id ?? throw Bad("The path names no shard; send " + StorageNodeHttp.ShardsPath + "{extentId}/{shardIndex}/{generation}");
        }

        private static void CheckProtocol(string? version)
        {
            if (version == null) return;
            string[] theirs = version.Split('.');
            string[] ours = StorageNodeConstants.ProtocolVersion.Split('.');
            if (theirs.Length == 2 && Int32.TryParse(theirs[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor) && theirs[0] == ours[0]
                && Math.Abs(minor - Int32.Parse(ours[1], CultureInfo.InvariantCulture)) <= 1) return;
            throw new StorageNodeException(StorageNodeErrorEnum.ProtocolMismatch, "This storage node speaks protocol " + StorageNodeConstants.ProtocolVersion + " and the controller " + version + ". Upgrade the older one; they may differ by one minor version.");
        }

        private static Dictionary<string, string> ParseQuery(string? rawQuery)
        {
            Dictionary<string, string> query = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string pair in (rawQuery ?? String.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = pair.IndexOf('=');
                query[Uri.UnescapeDataString(equals < 0 ? pair : pair.Substring(0, equals))] = equals < 0 ? String.Empty : Uri.UnescapeDataString(pair.Substring(equals + 1));
            }
            return query;
        }

        private static bool FlagOf(Dictionary<string, string> query, string name, bool fallback)
        {
            if (!query.TryGetValue(name, out string? value)) return fallback;
            return Boolean.TryParse(value, out bool flag) ? flag : throw Bad(name + " is '" + value + "'; send true or false");
        }

        private static int NumberOf(Dictionary<string, string> query, string name, int fallback)
        {
            if (!query.TryGetValue(name, out string? value)) return fallback;
            return Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : throw Bad(name + " is '" + value + "'; send a whole number from 0");
        }

        private static ShardInventoryQuery InventoryQueryOf(Dictionary<string, string> query)
        {
            foreach (string name in query.Keys)
            {
                if (name != "maxResults" && name != "continuationToken" && name != "volumeId" && name != "createdBeforeUtc") throw Bad(name + " does not apply to the inventory; remove it");
            }
            ShardInventoryQuery result = new ShardInventoryQuery { MaxResults = NumberOf(query, "maxResults", 1000), ContinuationToken = query.GetValueOrDefault("continuationToken"), VolumeId = query.GetValueOrDefault("volumeId") };
            if (query.TryGetValue("createdBeforeUtc", out string? before))
            {
                if (!DateTime.TryParse(before, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime parsed)) throw Bad("createdBeforeUtc is '" + before + "'; send a time such as 2026-12-19T15:04:05Z");
                result.CreatedBeforeUtc = parsed;
            }
            return result;
        }

        private static async Task<T> ReadJsonAsync<T>(HttpContextBase context) where T : class
        {
            byte[] body = await context.Request.ReadBodyAsync(context.Token).ConfigureAwait(false) ?? Array.Empty<byte>();
            StorageRequestVerifier.VerifyBody(body, context.Request.RetrieveHeaderValue(StorageRequestSigner.ContentHeader));
            try
            {
                return StorageNodeJson.Deserialize<T>(body);
            }
            catch (InvalidDataException e)
            {
                throw Bad(e.Message);
            }
        }

        private static async Task<List<ShardId>> ReadShardsAsync(HttpContextBase context)
        {
            ShardListRequest request = await ReadJsonAsync<ShardListRequest>(context).ConfigureAwait(false);
            if (request.Shards.Count < 1 || request.Shards.Count > StorageNodeConstants.MaxShardsPerRequest) throw Bad("Shards has " + request.Shards.Count + " entries; send 1 to " + StorageNodeConstants.MaxShardsPerRequest);
            try
            {
                return request.Shards.Select(s => new ShardId(s.ExtentId, s.ShardIndex, s.Generation)).ToList();
            }
            catch (ArgumentException e)
            {
                throw Bad(e.Message);
            }
        }

        private static StorageNodeException Bad(string message)
        {
            return new StorageNodeException(StorageNodeErrorEnum.BadRequest, message.EndsWith('.') ? message : message + ".");
        }

        private static Task SendTextAsync(HttpContextBase context, string json)
        {
            context.Response.ContentType = _JsonType;
            return context.Response.Send(json, context.Token);
        }

        private static Task SendJsonAsync<T>(HttpContextBase context, T value)
        {
            context.Response.ContentType = _JsonType;
            return context.Response.Send(StorageNodeJson.Serialize(value), context.Token);
        }

        private static int StatusOf(StorageNodeErrorEnum error)
        {
            switch (error)
            {
                case StorageNodeErrorEnum.BadRequest:
                case StorageNodeErrorEnum.InvalidFrame:
                case StorageNodeErrorEnum.ChecksumMismatch:
                    return 400;
                case StorageNodeErrorEnum.NotAuthorized:
                    return 401;
                case StorageNodeErrorEnum.NotFound:
                    return 404;
                case StorageNodeErrorEnum.Conflict:
                case StorageNodeErrorEnum.WrongStorageNode:
                case StorageNodeErrorEnum.ProtocolMismatch:
                    return 409;
                case StorageNodeErrorEnum.UnsupportedMediaType:
                    return 415;
                case StorageNodeErrorEnum.RangeNotSatisfiable:
                    return 416;
                case StorageNodeErrorEnum.TooManyRequests:
                    return 429;
                case StorageNodeErrorEnum.VolumeReadOnly:
                case StorageNodeErrorEnum.InventoryNotReady:
                    return 503;
                case StorageNodeErrorEnum.InsufficientStorage:
                    return 507;
                default:
                    return 500;
            }
        }

        private async Task SendErrorAsync(HttpContextBase context, StorageNodeErrorEnum error, string message)
        {
            if (context.Response.ResponseStarted) return;
            int status = StatusOf(error);
            context.Response.StatusCode = status;
            if (error == StorageNodeErrorEnum.TooManyRequests) context.Response.Headers.Set("Retry-After", "1");
            if (error == StorageNodeErrorEnum.InventoryNotReady) context.Response.Headers.Set("Retry-After", "5");
            try
            {
                await SendJsonAsync(context, new StorageNodeErrorResponse { Error = error, Message = message, StatusCode = status }).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException || e is OperationCanceledException)
            {
                _Logging.Debug(_Header + "an error could not be sent: " + e.Message);
            }
        }
    }
}
