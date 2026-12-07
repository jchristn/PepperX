namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;
    using ApiErrorResponse = PepperX.Core.Responses.ApiErrorResponse;

    /// <summary>
    /// Object data-plane and object-listing routes. The object key is carried as the <c>key</c> query
    /// parameter so it may contain any characters, including slashes.
    /// </summary>
    public sealed class ObjectRoutes
    {
        #region Private-Members

        private const int _ChunkBytes = 65536;
        // M24.6: the key of an object route, in either form.
        private const string KeyParameterText = "Object key, percent-decoded to octets (%FF is the byte 0xFF). Give key or keyBase64. The empty key is refused with 400 (\"The empty key is reachable only over RESP and the command interface.\")";
        private const string KeyBase64ParameterText = "Object key bytes in base64 (standard or URL-safe alphabet, padding optional), for a key that is not valid UTF-8. With key as well, both must name the same bytes, otherwise 400. Invalid base64 and the empty value are 400";

        private readonly ObjectWriteService _Writes;
        private readonly ObjectReadService _Reads;
        private readonly ObjectDeleteService _Deletes;
        private readonly ObjectExpiryService _Expiry;
        private readonly SearchService _Search;
        private readonly DataTypeService? _DataTypes;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate object routes.
        /// </summary>
        /// <param name="writes">Write service.</param>
        /// <param name="reads">Read service.</param>
        /// <param name="deletes">Delete service.</param>
        /// <param name="expiry">Expiry service.</param>
        /// <param name="search">Search service.</param>
        /// <param name="dataTypes">Data-type service for structured values (D12), or null when the node has no engine.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ObjectRoutes(ObjectWriteService writes, ObjectReadService reads, ObjectDeleteService deletes, ObjectExpiryService expiry, SearchService search, DataTypeService? dataTypes = null)
        {
            _DataTypes = dataTypes;
            _Expiry = expiry ?? throw new ArgumentNullException(nameof(expiry));
            _Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            _Reads = reads ?? throw new ArgumentNullException(nameof(reads));
            _Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
            _Search = search ?? throw new ArgumentNullException(nameof(search));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the object routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        public void Register(Webserver server)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));

            server.Put("/v1.0/containers/{container}/object", RawWriteAsync, openApi => openApi
                .WithTags("Objects", "Data Types").WithDescription("Write an object with the payload as the request body. Metadata via x-pepperx-* headers. Expiry via x-pepperx-ttl-seconds (whole seconds), x-pepperx-expires-utc (ISO 8601), or x-pepperx-no-expiry: true; with none, the container's default TTL applies. With Content-Type: application/vnd.pepperx.value+json the body is a value envelope (the JSON a read of a hash, list, set, sorted set, or stream returns) and the key becomes that structured value, replacing any value of any type; an envelope with no members deletes the key (200, Deleted: true). The envelope is capped by Storage.MaxStructuredWriteBytes (413). Any other content type, including application/json, stores the body as a string.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("nooverwrite", "Fail if the key exists", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.TtlSecondsHeader, "Time-to-live in whole seconds (greater than zero)", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.ExpiresUtcHeader, "Absolute ISO 8601 UTC expiry (must be in the future)", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.NoExpiryHeader, "true to never expire, overriding the container default TTL", false))
                .WithRequestBody(DataTypeOpenApi.ObjectWriteBody())
                .WithResponse(201, OpenApiResponseMetadata.Json("Write result", OpenApiSchemaMetadata.CreateRef("ObjectWriteResponse")))
                .WithResponse(200, OpenApiResponseMetadata.Json("An empty envelope deleted the key (Deleted: true)", OpenApiSchemaMetadata.CreateRef("ObjectWriteResponse")))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid expiry (BadRequest), a malformed envelope (InvalidValueEnvelope, naming the JSON path), or a bad key (BadRequest: missing, key and keyBase64 naming different keys, invalid base64, or the empty key)"))
                .WithResponse(409, OpenApiResponseMetadata.Create("Key exists"))
                .WithResponse(413, DataTypeOpenApi.Error("Payload, or envelope over Storage.MaxStructuredWriteBytes (ObjectTooLarge)"))
                .WithResponse(507, DataTypeOpenApi.Error("Memory mode: the memory limit is reached and nothing can be evicted (InsufficientStorage)")));

            server.Post<WriteObjectRequest>("/v1.0/containers/{container}/object", EnvelopeWriteAsync, openApi => openApi
                .WithTags("Objects", "Data Types").WithDescription("Write an object using a JSON request with a base64 payload and metadata. Optional TtlSeconds, ExpiresUtc, or NoExpiry set the expiry; with none, the container's default TTL applies. For a structured value, send Value (the whole value envelope, or with ValueType only the envelope's inner Value) instead of DataBase64; ContentType application/vnd.pepperx.value+json with DataBase64 holding the envelope also works.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithRequestBody(DataTypeOpenApi.WriteObjectRequestBody())
                .WithResponse(201, OpenApiResponseMetadata.Json("Write result", OpenApiSchemaMetadata.CreateRef("ObjectWriteResponse")))
                .WithResponse(200, OpenApiResponseMetadata.Json("An empty envelope deleted the key (Deleted: true)", OpenApiSchemaMetadata.CreateRef("ObjectWriteResponse")))
                .WithResponse(400, DataTypeOpenApi.Error("Malformed request or envelope, or a bad key (missing, key and keyBase64 naming different keys, invalid base64, or the empty key)"))
                .WithResponse(413, DataTypeOpenApi.Error("Payload or envelope too large")));

            server.Get("/v1.0/containers/{container}/object", ReadAsync, openApi => openApi
                .WithTags("Objects", "Data Types").WithDescription("Read an object. A string returns its bytes. A structured value (hash, list, set, sorted set, stream) returns its JSON value envelope with Content-Type application/vnd.pepperx.value+json, members in deterministic order, paged by offset and count, and truncated at Storage.MaxRenderMembers (Truncated: true; Count is always the total). Content-Length and ETag describe the JSON body, and the Range header applies to it. x-pepperx-value-type, x-pepperx-version, and (for structured values) x-pepperx-member-count are returned on every read.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("offset", "Structured values: members to skip (zero or greater). Ignored for strings.", false))
                .WithParameter(OpenApiParameterMetadata.Query("count", "Structured values: members to return (zero or greater). Ignored for strings.", false))
                .WithResponse(200, DataTypeOpenApi.ObjectReadResponse())
                .WithResponse(206, OpenApiResponseMetadata.Binary("Partial content for a Range request"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid offset or count, or a bad key (missing, key and keyBase64 naming different keys, invalid base64, or the empty key)"))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Head("/v1.0/containers/{container}/object", HeadAsync, openApi => openApi
                .WithTags("Objects", "Data Types").WithDescription("Check object existence and return metadata headers, including x-pepperx-value-type, x-pepperx-version, and (for structured values) x-pepperx-member-count.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithResponse(400, OpenApiResponseMetadata.Create("A bad key: missing, key and keyBase64 naming different keys, invalid base64, or the empty key (BadRequest)"))
                .WithResponse(200, OpenApiResponseMetadata.Create("Exists"))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Get("/v1.0/containers/{container}/object/metadata", ReadMetadataAsync, openApi => openApi
                .WithTags("Objects", "Data Types").WithDescription("Read an object's full metadata, including labels, tags, the metadata object, and ValueType, Version, MemberCount, MemberBytes, and EncodingHint.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithResponse(400, OpenApiResponseMetadata.Create("A bad key: missing, key and keyBase64 naming different keys, invalid base64, or the empty key (BadRequest)"))
                .WithResponse(200, OpenApiResponseMetadata.Json("Object metadata", null))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Put<UpdateMetadataRequest>("/v1.0/containers/{container}/object/metadata", UpdateMetadataAsync, openApi => openApi
                .WithTag("Objects").WithDescription("Update an object's metadata (rewrites the extent, preserving the payload).")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithResponse(400, OpenApiResponseMetadata.Create("A bad key: missing, key and keyBase64 naming different keys, invalid base64, or the empty key (BadRequest)"))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "Metadata update", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Write result", null))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Put<UpdateExpiryRequest>("/v1.0/containers/{container}/object/expiry", UpdateExpiryAsync, openApi => openApi
                .WithTag("Objects").WithDescription("Set, change, or clear an object's expiry in place (the payload is not rewritten). Send ExpiresUtc or TtlSeconds to set it, or neither to clear it so the object never expires. An expiry at or before now expires the object immediately. Condition (Always, IfNoExpiry, IfHasExpiry, IfGreater, IfLess) mirrors Redis EXPIRE NX/XX/GT/LT; Applied is false when it is not met.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "Expiry update", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Expiry result", null))
                .WithResponse(400, OpenApiResponseMetadata.Create("Both ExpiresUtc and TtlSeconds set, or a bad key (missing, key and keyBase64 naming different keys, invalid base64, or the empty key)"))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Delete("/v1.0/containers/{container}/object", DeleteAsync, openApi => openApi
                .WithTag("Objects").WithDescription("Delete an object. Waits for in-flight reads before destroying the payload.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithResponse(400, OpenApiResponseMetadata.Create("A bad key: missing, key and keyBase64 naming different keys, invalid base64, or the empty key (BadRequest)"))
                .WithResponse(204, OpenApiResponseMetadata.NoContent())
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Get("/v1.0/containers/{container}/objects", ListAsync, openApi => openApi
                .WithTag("Objects").WithDescription("List objects in a container with pagination and filters. Each entry carries ValueType, Version, MemberCount, MemberBytes, and EncodingHint; SizeBytes of a structured value is its member byte total.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (1-1000)", false))
                .WithParameter(OpenApiParameterMetadata.Query("prefix", "Key prefix", false))
                .WithParameter(OpenApiParameterMetadata.Query("valueType", "Comma-separated value types to keep (String, Hash, List, Set, SortedSet, Stream, ...)", false))
                .WithResponse(200, OpenApiResponseMetadata.Json("Paginated object metadata", null)));

            server.Post<EnumerationQuery>("/v1.0/containers/{container}/objects/enumerate", EnumerateAsync, openApi => openApi
                .WithTag("Objects").WithDescription("Search objects in a container by labels, tags, prefix, value type (ValueTypes), and more.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "Enumeration query", false))
                .WithResponse(200, OpenApiResponseMetadata.Json("Paginated object metadata", null)));
        }

        #endregion

        #region Private-Methods

        private Task<object> RawWriteAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                bool noOverwrite = RouteHelpers.BoolQuery(request, "nooverwrite");
                string? contentType = request.Http.Request.ContentType;
                List<string>? labels = RouteHelpers.ParseLabelsHeader(request);
                Dictionary<string, string>? tags = RouteHelpers.ParseTagsHeader(request);
                object? metadataObject = RouteHelpers.ParseObjectHeader(request);
                PepperX.Core.Models.ObjectExpiry expiry = RouteHelpers.ParseExpiryHeaders(request);

                if (DataTypeService.IsEnvelopeContentType(contentType))
                {
                    // D12: the envelope content type creates or replaces a structured value; any other type is a string.
                    DataTypeService dataTypes = RequireDataTypes();
                    ObjectWriteResponse structured;
                    if (request.Http.Request.ChunkedTransfer)
                    {
                        using (MemoryStream buffered = new MemoryStream(request.Http.Request.DataAsBytes ?? Array.Empty<byte>(), false))
                        {
                            structured = await dataTypes.WriteValueAsync(container, key, buffered, labels, tags, metadataObject, noOverwrite, expiry, CommandSourceEnum.Rest, request.CancellationToken).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        structured = await dataTypes.WriteValueAsync(container, key, request.Http.Request.Data ?? Stream.Null, labels, tags, metadataObject, noOverwrite, expiry, CommandSourceEnum.Rest, request.CancellationToken).ConfigureAwait(false);
                    }
                    request.Http.Response.StatusCode = structured.Deleted ? 200 : 201;
                    return structured;
                }

                // A request that declares a length streams straight through without buffering. A chunked
                // upload (a client streaming a body of unknown length) is decoded by the web server instead:
                // its framing and the connection's read position are owned by the server's parser, and
                // consuming the socket directly leaves the connection unusable for the next request.
                // Chunked uploads are therefore materialized, and are bounded by the same size limits.
                ObjectWriteResponse response;
                if (request.Http.Request.ChunkedTransfer)
                {
                    byte[] decoded = request.Http.Request.DataAsBytes ?? Array.Empty<byte>();
                    using (MemoryStream buffered = new MemoryStream(decoded, false))
                    {
                        response = await _Writes.WriteAsync(container, key, buffered, contentType, labels, tags, metadataObject, noOverwrite, request.CancellationToken, null, expiry).ConfigureAwait(false);
                    }
                }
                else
                {
                    Stream payload = request.Http.Request.Data ?? Stream.Null;
                    response = await _Writes.WriteAsync(container, key, payload, contentType, labels, tags, metadataObject, noOverwrite, request.CancellationToken, null, expiry).ConfigureAwait(false);
                }

                request.Http.Response.StatusCode = 201;
                return response;
            });
        }

        private Task<object> EnvelopeWriteAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                WriteObjectRequest body = request.GetData<WriteObjectRequest>() ?? new WriteObjectRequest();
                PepperX.Core.Models.ObjectExpiry expiry = PepperX.Core.Models.ObjectExpiry.FromRequest(body.TtlSeconds, body.ExpiresUtc, body.NoExpiry);

                if (body.Value != null || DataTypeService.IsEnvelopeContentType(body.ContentType))
                {
                    DataTypeService dataTypes = RequireDataTypes();
                    byte[] envelope = body.Value != null
                        ? DataTypeService.EnvelopeJson(body.ValueType, body.Value)
                        : (String.IsNullOrEmpty(body.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(body.DataBase64));
                    using (MemoryStream es = new MemoryStream(envelope, false))
                    {
                        ObjectWriteResponse structured = await dataTypes.WriteValueAsync(container, key, es, body.Labels, body.Tags, body.Object, body.NoOverwrite, expiry, CommandSourceEnum.Rest, request.CancellationToken).ConfigureAwait(false);
                        request.Http.Response.StatusCode = structured.Deleted ? 200 : 201;
                        return structured;
                    }
                }

                byte[] data = String.IsNullOrEmpty(body.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(body.DataBase64);

                using (MemoryStream ms = new MemoryStream(data))
                {
                    ObjectWriteResponse response = await _Writes.WriteAsync(container, key, ms, body.ContentType, body.Labels, body.Tags, body.Object, body.NoOverwrite, request.CancellationToken, null, expiry).ConfigureAwait(false);
                    request.Http.Response.StatusCode = 201;
                    return response;
                }
            });
        }

        private Task<object> ReadAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                ParseRange(request, out long? offset, out long? count);
                long memberOffset = MemberQuery(request, "offset") ?? 0;
                long? memberCount = MemberQuery(request, "count");

                ObjectReadHandle? handle = null;
                for (int attempt = 0; ; attempt++)
                {
                    handle = await _Reads.ReadAsync(container, key, offset, count, request.CancellationToken).ConfigureAwait(false);
                    if (handle == null || handle.Extent.ValueType == ValueTypeEnum.String) break;

                    // A structured value: render its envelope through the engine (D12). The engine read is the
                    // authority; if the key became a string in between, read it again as a string.
                    await handle.DisposeAsync().ConfigureAwait(false);
                    handle = null;
                    StructuredValueRead? value = await RequireDataTypes().ReadValueAsync(container, key, memberOffset, memberCount, CommandSourceEnum.Rest, request.CancellationToken).ConfigureAwait(false);
                    if (value == null) break;
                    if (value.Body != null) return await SendEnvelopeAsync(request, value, offset, count).ConfigureAwait(false);
                    if (attempt >= 2) throw new InvalidOperationException("The value changed type repeatedly during the read; retry.");
                }

                if (handle == null)
                {
                    request.Http.Response.StatusCode = 404;
                    return new ApiErrorResponse(ApiErrorEnum.NotFound, "Object '" + key + "' not found.", 404);
                }

                await using (handle)
                {
                    HttpResponseBase response = request.Http.Response;
                    response.Headers.Add(Constants.ValueTypeHeader, ValueTypeEnum.String.ToString());
                    response.Headers.Add(Constants.VersionHeader, handle.Extent.Version.ToString(CultureInfo.InvariantCulture));
                    response.StatusCode = offset.HasValue ? 206 : 200;
                    response.ContentType = handle.Extent.ContentType ?? Constants.OctetStreamContentType;
                    response.Headers.Add(Constants.ExtentIdHeader, handle.Extent.Id);
                    response.Headers.Add(Constants.Sha256Header, handle.Extent.Sha256);
                    if (!String.IsNullOrEmpty(handle.Extent.Md5)) response.Headers.Add(Constants.Md5Header, handle.Extent.Md5);
                    if (handle.Extent.HasMetadataObject) response.Headers.Add(Constants.ObjectAvailableHeader, "true");
                    if (handle.Extent.ExpiresUtc.HasValue) response.Headers.Add(Constants.ExpiresUtcHeader, RouteHelpers.FormatExpiry(handle.Extent.ExpiresUtc.Value));
                    if (offset.HasValue)
                    {
                        long end = offset.Value + handle.Payload.Length - 1;
                        response.Headers.Add("Content-Range", "bytes " + offset.Value + "-" + end + "/" + handle.Extent.SizeBytes);
                    }
                    // Send the payload as a length-declared stream in a single call rather than
                    // hand-rolling chunked framing.
                    //
                    // Chunking here emitted the terminator twice: the loop wrote its own final chunk,
                    // and then the typed-route wrapper sent an empty response for the null return,
                    // appending a second "0\r\n\r\n". curl tolerated the trailing bytes; Node's HTTP
                    // parser rejected the whole response with "Data after Connection: close", which
                    // broke every Node-based client on object reads.
                    //
                    // Content-Length is also simply better here: the size is known up front, so
                    // clients can show progress and size the buffer, and range responses no longer
                    // have to reconcile Content-Range against chunked framing.
                    await response.Send(handle.Payload.Length, handle.Payload, request.CancellationToken).ConfigureAwait(false);
                    return null!;
                }
            });
        }

        private Task<object> HeadAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                ObjectMetadata? metadata = await _Reads.ReadMetadataAsync(container, key, request.CancellationToken).ConfigureAwait(false);
                if (metadata == null)
                {
                    request.Http.Response.StatusCode = 404;
                    return null!;
                }

                HttpResponseBase response = request.Http.Response;
                response.Headers.Add(Constants.ExtentIdHeader, metadata.ExtentId);
                response.Headers.Add(Constants.ValueTypeHeader, metadata.ValueType.ToString());
                response.Headers.Add(Constants.VersionHeader, metadata.Version.ToString(CultureInfo.InvariantCulture));
                if (metadata.ValueType != ValueTypeEnum.String)
                {
                    response.Headers.Add(Constants.MemberCountHeader, metadata.MemberCount.ToString(CultureInfo.InvariantCulture));
                    response.ContentType = Constants.ValueEnvelopeContentType;
                    if (metadata.ExpiresUtc.HasValue) response.Headers.Add(Constants.ExpiresUtcHeader, RouteHelpers.FormatExpiry(metadata.ExpiresUtc.Value));

                    // The Content-Length and ETag a GET would send are those of the rendered JSON envelope, as S3
                    // HeadObject reports them.
                    StructuredValueRead? value = await RequireDataTypes().ReadValueAsync(container, key, 0, null, CommandSourceEnum.Rest, request.CancellationToken).ConfigureAwait(false);
                    long length = value?.Body != null ? value.Body.LongLength : 0;
                    if (value?.Body != null) response.Headers.Add("ETag", "\"" + value.Md5 + "\"");
                    response.StatusCode = 200;
                    await response.Send(length, request.CancellationToken).ConfigureAwait(false);
                    return null!;
                }
                response.Headers.Add(Constants.Sha256Header, metadata.Sha256);
                if (!String.IsNullOrEmpty(metadata.Md5)) response.Headers.Add(Constants.Md5Header, metadata.Md5);
                if (!String.IsNullOrEmpty(metadata.ContentType)) response.ContentType = metadata.ContentType;
                if (metadata.HasMetadataObject) response.Headers.Add(Constants.ObjectAvailableHeader, "true");
                if (metadata.ExpiresUtc.HasValue) response.Headers.Add(Constants.ExpiresUtcHeader, RouteHelpers.FormatExpiry(metadata.ExpiresUtc.Value));
                response.StatusCode = 200;

                // Headers only, with the Content-Length a GET would send (curl -I and HTTP caches read the size here).
                await response.Send(metadata.SizeBytes, request.CancellationToken).ConfigureAwait(false);
                return null!;
            });
        }

        private Task<object> ReadMetadataAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                ObjectMetadata? metadata = await _Reads.ReadMetadataAsync(container, key, request.CancellationToken).ConfigureAwait(false);
                if (metadata == null)
                {
                    request.Http.Response.StatusCode = 404;
                    return new ApiErrorResponse(ApiErrorEnum.NotFound, "Object '" + key + "' not found.", 404);
                }
                return metadata;
            });
        }

        private Task<object> UpdateMetadataAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                UpdateMetadataRequest body = request.GetData<UpdateMetadataRequest>() ?? new UpdateMetadataRequest();
                return await _Writes.UpdateMetadataAsync(container, key, body, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> UpdateExpiryAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                UpdateExpiryRequest body = request.GetData<UpdateExpiryRequest>() ?? new UpdateExpiryRequest();
                return await _Expiry.UpdateAsync(container, key, body, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> DeleteAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                bool deleted = await _Deletes.DeleteAsync(container, key, request.CancellationToken).ConfigureAwait(false);
                if (!deleted)
                {
                    request.Http.Response.StatusCode = 404;
                    return new ApiErrorResponse(ApiErrorEnum.NotFound, "Object '" + key + "' not found.", 404);
                }
                request.Http.Response.StatusCode = 204;
                return null!;
            });
        }

        private Task<object> ListAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                EnumerationQuery query = EnumerationQuery.FromQueryString(RouteHelpers.QueryToNvc(request));
                if (!query.Validate(out string? error)) throw new ArgumentException(error);
                return await _Search.EnumerateContainerAsync(container, query, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> EnumerateAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                EnumerationQuery query = request.GetData<EnumerationQuery>() ?? new EnumerationQuery();
                if (!query.Validate(out string? error)) throw new ArgumentException(error);
                return await _Search.EnumerateContainerAsync(container, query, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private DataTypeService RequireDataTypes()
        {
            if (_DataTypes == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Structured values are not available on this node.");
            return _DataTypes;
        }

        private static long? MemberQuery(ApiRequest request, string name)
        {
            string? text = request.Query[name];
            if (String.IsNullOrEmpty(text)) return null;
            if (!Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) || value < 0)
                throw new ArgumentException(name + " must be a whole number, zero or greater.");
            return value;
        }

        private static async Task<object> SendEnvelopeAsync(ApiRequest request, StructuredValueRead value, long? rangeOffset, long? rangeCount)
        {
            byte[] body = value.Body!;
            HttpResponseBase response = request.Http.Response;
            response.ContentType = Constants.ValueEnvelopeContentType;
            if (!String.IsNullOrEmpty(value.ExtentId)) response.Headers.Add(Constants.ExtentIdHeader, value.ExtentId);
            response.Headers.Add(Constants.ValueTypeHeader, value.ValueType.ToString());
            response.Headers.Add(Constants.MemberCountHeader, value.MemberCount.ToString(CultureInfo.InvariantCulture));
            response.Headers.Add(Constants.VersionHeader, value.Version.ToString(CultureInfo.InvariantCulture));
            response.Headers.Add("ETag", "\"" + value.Md5 + "\"");
            if (value.ExpiresUtc.HasValue) response.Headers.Add(Constants.ExpiresUtcHeader, RouteHelpers.FormatExpiry(value.ExpiresUtc.Value));

            // Range requests apply to the JSON body (5.1).
            if (rangeOffset.HasValue)
            {
                long start = rangeOffset.Value;
                if (start >= body.LongLength)
                {
                    response.StatusCode = 416;
                    response.Headers.Add("Content-Range", "bytes */" + body.LongLength);
                    await response.Send(request.CancellationToken).ConfigureAwait(false);
                    return null!;
                }
                long length = rangeCount ?? (body.LongLength - start);
                if (start + length > body.LongLength) length = body.LongLength - start;
                byte[] slice = new byte[length];
                Array.Copy(body, start, slice, 0, length);
                response.StatusCode = 206;
                response.Headers.Add("Content-Range", "bytes " + start + "-" + (start + length - 1) + "/" + body.LongLength);
                await response.Send(slice, request.CancellationToken).ConfigureAwait(false);
                return null!;
            }

            response.StatusCode = 200;
            await response.Send(body, request.CancellationToken).ConfigureAwait(false);
            return null!;
        }

        private static void ParseRange(ApiRequest request, out long? offset, out long? count)
        {
            offset = null;
            count = null;
            string? range = request.Headers["Range"];
            if (String.IsNullOrEmpty(range) || !range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return;

            string spec = range.Substring("bytes=".Length);
            int dash = spec.IndexOf('-');
            if (dash < 0) return;

            string startText = spec.Substring(0, dash);
            string endText = spec.Substring(dash + 1);
            if (!Int64.TryParse(startText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long start)) return;
            offset = start;

            if (Int64.TryParse(endText, NumberStyles.Integer, CultureInfo.InvariantCulture, out long end) && end >= start)
            {
                count = end - start + 1;
            }
        }

        #endregion
    }
}
