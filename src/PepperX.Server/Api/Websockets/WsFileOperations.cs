namespace PepperX.Server.Api.Websockets
{
    using System;
    using System.Globalization;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;

    /// <summary>
    /// The node filesystem API over WebSockets (archive/FILE_PROTOCOLS_PLAN.md FP6.6, design/files/DX.md "WebSocket operations"):
    /// the envelope's <c>Container</c> names the container, object IDs and names go in <c>Body</c>, and bytes travel in
    /// <c>DataBase64</c> (the request envelope's for a write, the response's for a read). <c>Result</c> is the REST body.
    /// Stateless apart from its dependencies; safe for concurrent use.
    /// </summary>
    public sealed class WsFileOperations
    {
        #region Private-Members

        private const string _ObjectIdField = "ObjectId";
        private readonly FileSystemApiService _Files;
        private readonly PepperXSerializer _Serializer;
        private readonly long _MaxMessageBytes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="files">Filesystem API service.</param>
        /// <param name="serializer">Serializer the handler uses.</param>
        /// <param name="maxMessageBytes">Websocket.MaxMessageBytes: a read answers at most three quarters of it in bytes, so its base64 fits.</param>
        /// <exception cref="ArgumentNullException">A dependency is null.</exception>
        public WsFileOperations(FileSystemApiService files, PepperXSerializer serializer, long maxMessageBytes)
        {
            _Files = files ?? throw new ArgumentNullException(nameof(files));
            _Serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
            _MaxMessageBytes = maxMessageBytes;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Whether an operation is a filesystem operation.
        /// </summary>
        /// <param name="operation">Operation.</param>
        /// <returns>True for FileResolve to FileCommit.</returns>
        public static bool Handles(WsOperationEnum operation)
        {
            switch (operation)
            {
                case WsOperationEnum.FileResolve:
                case WsOperationEnum.FileObjectRead:
                case WsOperationEnum.FileAttributesUpdate:
                case WsOperationEnum.FileEntryList:
                case WsOperationEnum.FileEntryCreate:
                case WsOperationEnum.FileEntryDelete:
                case WsOperationEnum.FileRename:
                case WsOperationEnum.FileDelete:
                case WsOperationEnum.FileDeleteRead:
                case WsOperationEnum.FileDeleteCancel:
                case WsOperationEnum.FileLink:
                case WsOperationEnum.FileDataRead:
                case WsOperationEnum.FileDataWrite:
                case WsOperationEnum.FileCommit:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Run a filesystem operation.
        /// </summary>
        /// <param name="request">Request envelope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response envelope.</returns>
        /// <exception cref="ArgumentException">The envelope or body is malformed.</exception>
        public async Task<WsResponseEnvelope> DispatchAsync(WsRequestEnvelope request, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            string container = !String.IsNullOrEmpty(request.Container) ? request.Container : throw new ArgumentException("Container is required.");
            JsonObject body = BodyOf(request.Body);

            switch (request.Operation)
            {
                case WsOperationEnum.FileResolve:
                {
                    string? path = RequestKeys.Merge(Text(body, "Path"), RequestKeys.FromBase64(Text(body, "PathBase64"), "PathBase64"));
                    bool follow = Flag(body, "FollowSymlinks");
                    return Ok(request, await _Files.ResolveAsync(container, path ?? String.Empty, follow, token).ConfigureAwait(false));
                }

                case WsOperationEnum.FileObjectRead:
                    return Ok(request, await _Files.ReadObjectAsync(container, ObjectIdOf(body), token).ConfigureAwait(false));

                case WsOperationEnum.FileAttributesUpdate:
                {
                    long id = ObjectIdOf(body);
                    string? ifMatch = Take(body, "IfMatch");
                    FileAttributesUpdate update = Bind<FileAttributesUpdate>(body) ?? new FileAttributesUpdate();
                    return Ok(request, await _Files.UpdateAttributesAsync(container, id, update, ifMatch, token, String.Empty).ConfigureAwait(false));
                }

                case WsOperationEnum.FileEntryList:
                {
                    long id = ObjectIdOf(body);
                    FileEntryQuery query = Bind<FileEntryQuery>(body) ?? new FileEntryQuery();
                    return Ok(request, await _Files.ListEntriesAsync(container, id, query, token).ConfigureAwait(false));
                }

                case WsOperationEnum.FileEntryCreate:
                {
                    long id = ObjectIdOf(body);
                    FileEntryCreateRequest create = Bind<FileEntryCreateRequest>(body) ?? throw new ArgumentException("Body is required.");
                    FileEntryCreateResult result = await _Files.CreateEntryAsync(container, id, create, token).ConfigureAwait(false);
                    return Ok(request, result.Entry, result.Created ? 201 : 200);
                }

                case WsOperationEnum.FileEntryDelete:
                {
                    long id = ObjectIdOf(body);
                    string? name = RequestKeys.Merge(Text(body, "Name"), RequestKeys.FromBase64(Text(body, "NameBase64"), "NameBase64"));
                    if (name == null) throw new ArgumentException("Name or NameBase64 is required.");
                    FileKindEnum? expect = null;
                    string? kind = Text(body, "ExpectKind");
                    if (kind != null)
                    {
                        if (!Enum.TryParse(kind, true, out FileKindEnum parsed) || (parsed != FileKindEnum.File && parsed != FileKindEnum.Directory))
                            throw new ArgumentException("ExpectKind must be File or Directory.");
                        expect = parsed;
                    }
                    await _Files.RemoveEntryAsync(container, id, name, expect, token, String.Empty).ConfigureAwait(false);
                    return Ok(request, new { Deleted = true }, 204);
                }

                case WsOperationEnum.FileRename:
                    return Ok(request, await _Files.RenameAsync(container, Bind<FileRenameRequest>(body) ?? throw new ArgumentException("Body is required."), token, String.Empty).ConfigureAwait(false));

                case WsOperationEnum.FileDelete:
                {
                    FileDeleteStatus status = await _Files.DeleteAsync(container, Bind<FileDeleteRequest>(body) ?? throw new ArgumentException("Body is required."), token).ConfigureAwait(false);
                    return Ok(request, status, FileSystemApiService.IsRunning(status) ? 202 : 200);
                }

                case WsOperationEnum.FileDeleteRead:
                    return Ok(request, await _Files.ReadDeleteAsync(container, JobIdOf(body), token).ConfigureAwait(false));

                case WsOperationEnum.FileDeleteCancel:
                    return Ok(request, await _Files.CancelDeleteAsync(container, JobIdOf(body), token).ConfigureAwait(false));

                case WsOperationEnum.FileLink:
                    return Ok(request, await _Files.LinkAsync(container, Bind<FileLinkRequest>(body) ?? throw new ArgumentException("Body is required."), token).ConfigureAwait(false), 201);

                case WsOperationEnum.FileDataRead:
                {
                    long id = ObjectIdOf(body);
                    long offset = Number(body, "Offset") ?? 0;
                    int limit = (int)Math.Min(FileSystemApiService.MaxRangeBytes, _MaxMessageBytes / 4 * 3);
                    long count = Number(body, "Count") ?? limit;
                    if (count < 0 || count > limit) throw new ArgumentException("Count must be 0 to " + limit.ToString(CultureInfo.InvariantCulture) + " (Websocket.MaxMessageBytes bounds a read).");
                    FileDataRead read = await _Files.ReadDataAsync(container, id, offset, (int)count, token, String.Empty).ConfigureAwait(false);
                    WsResponseEnvelope response = Ok(request, read);
                    response.DataBase64 = Convert.ToBase64String(read.Data);
                    return response;
                }

                case WsOperationEnum.FileDataWrite:
                {
                    long id = ObjectIdOf(body);
                    long offset = Number(body, "Offset") ?? throw new ArgumentException("Offset is required.");
                    bool stable = !body.ContainsKey("Stable") || Flag(body, "Stable");
                    string? ifMatch = Text(body, "IfMatch");
                    string? data = request.DataBase64 ?? Text(body, "DataBase64");
                    byte[] bytes;
                    try
                    {
                        bytes = String.IsNullOrEmpty(data) ? Array.Empty<byte>() : Convert.FromBase64String(data);
                    }
                    catch (FormatException ex)
                    {
                        throw new ArgumentException("DataBase64 is not valid base64.", ex);
                    }
                    return Ok(request, await _Files.WriteDataAsync(container, id, offset, bytes, stable, ifMatch, token, String.Empty).ConfigureAwait(false));
                }

                case WsOperationEnum.FileCommit:
                    return Ok(request, await _Files.CommitAsync(container, ObjectIdOf(body), token).ConfigureAwait(false));

                default:
                    throw new ArgumentException("Not a filesystem operation: " + request.Operation + ".");
            }
        }

        #endregion

        #region Private-Methods

        private static WsResponseEnvelope Ok(WsRequestEnvelope request, object? result, int statusCode = 200)
        {
            return new WsResponseEnvelope { RequestId = request.RequestId, Success = true, StatusCode = statusCode, Result = result };
        }

        private static string JobIdOf(JsonObject body)
        {
            string? jobId = Text(body, "JobId");
            return String.IsNullOrEmpty(jobId) ? throw new ArgumentException("JobId is required.") : jobId;
        }

        private JsonObject BodyOf(object? body)
        {
            if (body == null) return new JsonObject();
            string json = _Serializer.SerializeJson(body, false) ?? "null";
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(json);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException("Body is not valid JSON: " + ex.Message, ex);
            }
            if (node == null) return new JsonObject();
            return node as JsonObject ?? throw new ArgumentException("Body must be a JSON object.");
        }

        // The object ID (a number, or "root" for the root folder), removed from the body so the rest binds strictly.
        private static long ObjectIdOf(JsonObject body)
        {
            JsonNode? node = body[_ObjectIdField];
            body.Remove(_ObjectIdField);
            if (node == null) throw new ArgumentException("ObjectId is required (a number, or 'root').");
            if (node is JsonValue value)
            {
                if (value.TryGetValue(out long id)) return id > 0 ? id : throw new ArgumentException("ObjectId must be positive, or 'root'.");
                if (value.TryGetValue(out string? text)) return FileSystemApiService.ParseObjectRef(text);
            }
            throw new ArgumentException("ObjectId must be a number, or 'root'.");
        }

        private static string? Take(JsonObject body, string name)
        {
            string? text = Text(body, name);
            body.Remove(name);
            return text;
        }

        private static string? Text(JsonObject body, string name)
        {
            JsonNode? node = body[name];
            if (node == null) return null;
            if (node is JsonValue value && value.TryGetValue(out string? text)) return text;
            throw new ArgumentException(name + " must be a string.");
        }

        private static bool Flag(JsonObject body, string name)
        {
            JsonNode? node = body[name];
            if (node == null) return false;
            if (node is JsonValue value && value.TryGetValue(out bool flag)) return flag;
            throw new ArgumentException(name + " must be true or false.");
        }

        private static long? Number(JsonObject body, string name)
        {
            JsonNode? node = body[name];
            if (node == null) return null;
            if (node is JsonValue value && value.TryGetValue(out long number) && number >= 0) return number;
            throw new ArgumentException(name + " must be a whole number, zero or greater.");
        }

        private T? Bind<T>(JsonObject body) where T : class
        {
            string json = body.ToJsonString();
            try
            {
                StrictJson.Check(json, typeof(T));
                return _Serializer.DeserializeJson<T>(json);
            }
            catch (JsonException ex)
            {
                throw new ArgumentException("Body is not a valid " + typeof(T).Name + ": " + ex.Message, ex);
            }
        }

        #endregion
    }
}
