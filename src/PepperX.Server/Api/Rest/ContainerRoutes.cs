namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;
    using ApiErrorResponse = PepperX.Core.Responses.ApiErrorResponse;

    /// <summary>
    /// Container management routes.
    /// </summary>
    public sealed class ContainerRoutes
    {
        #region Private-Members

        private readonly ContainerService _Containers;
        private readonly MultipartUploadService _Multipart;
        private readonly int _DefaultMaxUploads = 1000;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate container routes.
        /// </summary>
        /// <param name="containers">Container service.</param>
        /// <param name="multipart">Multipart upload service.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ContainerRoutes(ContainerService containers, MultipartUploadService multipart)
        {
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Multipart = multipart ?? throw new ArgumentNullException(nameof(multipart));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the container routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        public void Register(Webserver server)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));

            server.Put<ContainerCreateRequest>("/v1.0/containers", CreateAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Create a container.")
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "Container to create", true))
                .WithResponse(201, OpenApiResponseMetadata.Json("Created container", null))
                .WithResponse(409, OpenApiResponseMetadata.Create("Container already exists")));

            server.Get("/v1.0/containers", ListAsync, openApi => openApi
                .WithTag("Containers").WithDescription("List containers with pagination.")
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (1-1000)", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip", false))
                .WithParameter(OpenApiParameterMetadata.Query("prefix", "Name prefix filter", false))
                .WithParameter(OpenApiParameterMetadata.Query("names", "Exact container names, comma-separated, at most 1000", false))
                .WithParameter(OpenApiParameterMetadata.Query("order", "Ordering", false))
                .WithResponse(200, OpenApiResponseMetadata.Json("Paginated containers", null)));

            server.Post<EnumerationQuery>("/v1.0/containers/enumerate", EnumerateAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Enumerate containers with a query body. Names (at most 1000 exact container names) returns only those containers, paged and ordered like any other filter.")
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "Enumeration query", false))
                .WithResponse(200, OpenApiResponseMetadata.Json("Paginated containers", null))
                .WithResponse(400, OpenApiResponseMetadata.Create("Invalid query, or more than 1000 names")));

            server.Get("/v1.0/containers/{container}", ReadAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Read a container by name.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithResponse(200, OpenApiResponseMetadata.Json("Container", null))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Head("/v1.0/containers/{container}", ExistsAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Check whether a container exists.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithResponse(200, OpenApiResponseMetadata.Create("Exists"))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Put<Dictionary<string, string>>("/v1.0/containers/{container}/tags", UpdateTagsAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Replace a container's tags.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "Tag map", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Updated container", null))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Delete("/v1.0/containers/{container}", DeleteAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Delete a container. Pass force=true to delete a non-empty container's contents.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("force", "Delete contents when not empty", false))
                .WithResponse(204, OpenApiResponseMetadata.NoContent())
                .WithResponse(409, OpenApiResponseMetadata.Create("Container not empty")));

            server.Get("/v1.0/containers/{container}/cache", ReadCacheAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Read a container's cache settings and this node's live cache statistics.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithResponse(200, OpenApiResponseMetadata.Json("Cache settings and statistics", null))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Put<UpdateCacheSettingsRequest>("/v1.0/containers/{container}/cache", UpdateCacheAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Replace a container's cache settings and apply them to the live cache.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "Cache settings", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Applied cache settings and statistics", null))
                .WithResponse(400, OpenApiResponseMetadata.Create("Invalid cache settings"))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Get("/v1.0/containers/{container}/multipart-uploads", ListMultipartUploadsAsync, openApi => openApi
                .WithTag("Containers").WithDescription("List in-progress S3 multipart uploads for the container, paginated.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("keyMarker", "Resume after this object key", false))
                .WithParameter(OpenApiParameterMetadata.Query("uploadIdMarker", "Resume after this upload id (paired with keyMarker)", false))
                .WithParameter(OpenApiParameterMetadata.Query("maxUploads", "Maximum uploads to return (1-1000)", false))
                .WithResponse(200, OpenApiResponseMetadata.Json("Paginated in-progress uploads", null))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Delete("/v1.0/containers/{container}/multipart-uploads/{uploadId}", AbortMultipartUploadAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Abort an in-progress S3 multipart upload, discarding its staged parts.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("uploadId", "Upload id"))
                .WithResponse(204, OpenApiResponseMetadata.NoContent())
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Post("/v1.0/containers/{container}/multipart-uploads", InitiateMultipartUploadAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Initiate a multipart upload for an object key. Content type is taken from the optional 'contentType' query parameter and tags from the x-pepperx-tags header. Returns an UploadId to use for subsequent part uploads, completion, and abort.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", "Target object key. Text keys only: multipart uploads share S3's text object key, so a key that is not valid UTF-8 (keyBase64), or the empty key, is refused with 400", false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", "Target object key bytes in base64; accepted only when they are valid UTF-8 text", false))
                .WithParameter(OpenApiParameterMetadata.Query("contentType", "Content type for the completed object", false))
                .WithParameter(OpenApiParameterMetadata.Header(PepperX.Core.Constants.TtlSecondsHeader, "Time-to-live for the completed object, in whole seconds from completion", false))
                .WithParameter(OpenApiParameterMetadata.Header(PepperX.Core.Constants.ExpiresUtcHeader, "Absolute ISO 8601 UTC expiry for the completed object", false))
                .WithParameter(OpenApiParameterMetadata.Header(PepperX.Core.Constants.NoExpiryHeader, "true: the completed object never expires", false))
                .WithResponse(201, OpenApiResponseMetadata.Json("Upload initiated", null))
                .WithResponse(400, OpenApiResponseMetadata.Create("A bad key: missing, empty, not valid UTF-8 text, containing NUL, or key and keyBase64 naming different keys (BadRequest)"))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Put("/v1.0/containers/{container}/multipart-uploads/{uploadId}/parts/{partNumber}", UploadPartAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Upload a part. The raw request body is the part payload. To copy a part from an existing object instead, send no body and set 'x-pepperx-copy-source: {container}/{key}' (optionally 'x-pepperx-copy-source-range: bytes=start-end'). Every part except the last must be at least the configured minimum part size. Returns the part ETag (its MD5) for use in the complete request.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("uploadId", "Upload id"))
                .WithParameter(OpenApiParameterMetadata.Path("partNumber", "Part number (1-10000)"))
                .WithResponse(200, OpenApiResponseMetadata.Json("Part staged", null))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Get("/v1.0/containers/{container}/multipart-uploads/{uploadId}/parts", ListPartsAsync, openApi => openApi
                .WithTag("Containers").WithDescription("List the staged parts of an in-progress multipart upload, paginated ascending by part number. Each part carries its size, MD5/ETag, SHA-256, and staged timestamp.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("uploadId", "Upload id"))
                .WithParameter(OpenApiParameterMetadata.Query("partNumberMarker", "Resume after this part number", false))
                .WithParameter(OpenApiParameterMetadata.Query("maxParts", "Maximum parts to return (1-1000)", false))
                .WithResponse(200, OpenApiResponseMetadata.Json("Paginated parts", null))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Get("/v1.0/containers/{container}/multipart-uploads/{uploadId}/parts/{partNumber}", GetPartAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Read a single staged part's metadata: size, MD5/ETag, SHA-256, and staged timestamp.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("uploadId", "Upload id"))
                .WithParameter(OpenApiParameterMetadata.Path("partNumber", "Part number"))
                .WithResponse(200, OpenApiResponseMetadata.Json("Part metadata", null))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Delete("/v1.0/containers/{container}/multipart-uploads/{uploadId}/parts/{partNumber}", DeletePartAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Delete a single staged part, discarding its blob. Completing the upload while still listing the deleted part will fail until it is re-uploaded.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("uploadId", "Upload id"))
                .WithParameter(OpenApiParameterMetadata.Path("partNumber", "Part number"))
                .WithResponse(204, OpenApiResponseMetadata.NoContent())
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Post<CompleteMultipartUploadRequest>("/v1.0/containers/{container}/multipart-uploads/{uploadId}/complete", CompleteMultipartUploadAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Complete a multipart upload by assembling the listed parts, in ascending order, into the object. Each listed part's ETag must match the staged part. The response carries VersionId and the x-pepperx-version-id header, the version the completion created (null for a null version).")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("uploadId", "Upload id"))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "Ordered list of parts with their ETags", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Completed object", null))
                .WithResponse(400, OpenApiResponseMetadata.Create("Invalid or out-of-order part list"))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Put<UpdateRespIndexRequest>("/v1.0/containers/{container}/resp-index", UpdateRespIndexAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Assign or clear the container's RESP (Redis) database index. A Redis client issuing SELECT n with the assigned index addresses this container. The index must be unique across containers; a null index clears the mapping.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "The RESP database index to claim, or null to clear", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Updated container", null))
                .WithResponse(400, OpenApiResponseMetadata.Create("Negative index"))
                .WithResponse(404, OpenApiResponseMetadata.NotFound())
                .WithResponse(409, OpenApiResponseMetadata.Create("Index already assigned to another container")));

            server.Put<UpdateMultipartExpiryRequest>("/v1.0/containers/{container}/multipart-expiry", UpdateMultipartExpiryAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Set or clear the container's per-container multipart-upload expiry, in days. A set value (1-365) overrides the system-wide S3.MultipartUploadExpiryDays for uploads initiated in this container; a null value clears the override so the container inherits the system-wide default. Only uploads started after the change use the new window.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "The expiry in days to apply, or null to clear the override", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Updated container", null))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Put<UpdateDefaultTtlRequest>("/v1.0/containers/{container}/default-ttl", UpdateDefaultTtlAsync, openApi => openApi
                .WithTag("Containers").WithDescription("Set or clear the container's default object time-to-live, in seconds. Objects written to the container without an explicit expiry, on any protocol, expire this many seconds after the write. A null (or zero) value clears the default. Values above 315360000 (ten years) are clamped. Only writes made after the change are affected.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "The default TTL in seconds, or null to clear it", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Updated container", null))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            // Object versioning (S3_VERSIONING_PLAN.md V9.1).
            server.Get("/v1.0/containers/{container}/versioning", ReadVersioningAsync, openApi => openApi
                .WithTags("Containers", "Versioning").WithDescription("Read the container's versioning state: Unversioned (the default), Enabled (every overwrite and delete keeps the previous version), or Suspended (new writes get the null version; existing versions stay).")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithResponse(200, DataTypeOpenApi.Json("Versioning state", "VersioningState"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Put<VersioningStateBody>("/v1.0/containers/{container}/versioning", UpdateVersioningAsync, openApi => openApi
                .WithTags("Containers", "Versioning").WithDescription("Enable or suspend versioning: { \"State\": \"Enabled\" } or { \"State\": \"Suspended\" }. A container that has been versioned can be suspended but never returned to Unversioned. Setting the current state again is a no-op.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("VersioningState", "The requested state", true))
                .WithResponse(200, DataTypeOpenApi.Json("The state now in effect", "VersioningState"))
                .WithResponse(400, DataTypeOpenApi.Error("State missing or unknown (BadRequest), or Unversioned asked of a container that has been versioned (InvalidVersioningTransition)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Get("/v1.0/containers/{container}/retention", ReadRetentionAsync, openApi => openApi
                .WithTags("Containers", "Versioning").WithDescription("Read the container's version retention: NoncurrentVersionExpirationDays (noncurrent versions older than this are removed), NewerNoncurrentVersions (the newest noncurrent versions of each key always kept), and ExpiredObjectDeleteMarkerCleanup (remove a delete marker that is the only version left of its key). The same settings as the S3 lifecycle configuration.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithResponse(200, DataTypeOpenApi.Json("Retention settings", "Retention"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Put<RetentionBody>("/v1.0/containers/{container}/retention", UpdateRetentionAsync, openApi => openApi
                .WithTags("Containers", "Versioning").WithDescription("Replace the container's version retention. All three values are replaced; null (or an absent number) clears it. Accepted for an unversioned container too; it takes effect once the container keeps versions.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("Retention", "The retention settings", true))
                .WithResponse(200, DataTypeOpenApi.Json("The stored settings", "Retention"))
                .WithResponse(400, DataTypeOpenApi.Error("A value out of range (BadRequest): NoncurrentVersionExpirationDays 1 to 36500, NewerNoncurrentVersions 1 to 100"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));
        }

        #endregion

        #region Private-Methods

        private Task<object> CreateAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                ContainerCreateRequest body = request.GetData<ContainerCreateRequest>() ?? new ContainerCreateRequest();
                ContainerResponse response = await _Containers.CreateAsync(body, request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 201;
                return response;
            });
        }

        private Task<object> ListAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                EnumerationQuery query = EnumerationQuery.FromQueryString(RouteHelpers.QueryToNvc(request));
                if (!query.Validate(out string? error)) throw new ArgumentException(error);
                return await _Containers.EnumerateAsync(query, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> EnumerateAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                EnumerationQuery query = request.GetData<EnumerationQuery>() ?? new EnumerationQuery();
                if (!query.Validate(out string? error)) throw new ArgumentException(error);
                return await _Containers.EnumerateAsync(query, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> ReadAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                ContainerResponse? response = await _Containers.ReadAsync(name, request.CancellationToken).ConfigureAwait(false);
                if (response == null)
                {
                    request.Http.Response.StatusCode = 404;
                    return new ApiErrorResponse(Core.Enums.ApiErrorEnum.NotFound, "Container '" + name + "' not found.", 404);
                }
                return response;
            });
        }

        private Task<object> ExistsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                bool exists = await _Containers.ExistsAsync(name, request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = exists ? 200 : 404;
                return null!;
            });
        }

        private Task<object> UpdateTagsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                Dictionary<string, string> tags = request.GetData<Dictionary<string, string>>() ?? new Dictionary<string, string>();
                return await _Containers.UpdateTagsAsync(name, tags, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> DeleteAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                bool force = RouteHelpers.BoolQuery(request, "force");
                await _Containers.DeleteAsync(name, force, request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            });
        }

        private Task<object> ReadCacheAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                return await _Containers.ReadCacheAsync(name, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> UpdateCacheAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                UpdateCacheSettingsRequest body = request.GetData<UpdateCacheSettingsRequest>() ?? new UpdateCacheSettingsRequest();
                return await _Containers.UpdateCacheSettingsAsync(name, body, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> ListMultipartUploadsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                System.Collections.Specialized.NameValueCollection query = RouteHelpers.QueryToNvc(request);
                string? keyMarker = String.IsNullOrEmpty(query["keyMarker"]) ? null : query["keyMarker"];
                string? uploadIdMarker = String.IsNullOrEmpty(query["uploadIdMarker"]) ? null : query["uploadIdMarker"];
                int maxUploads = _DefaultMaxUploads;
                if (!String.IsNullOrEmpty(query["maxUploads"]) && Int32.TryParse(query["maxUploads"], out int parsed)) maxUploads = Math.Clamp(parsed, 1, _DefaultMaxUploads);

                MultipartUploadListResult result = await _Multipart.ListUploadsAsync(name, keyMarker, uploadIdMarker, maxUploads, request.CancellationToken).ConfigureAwait(false);

                MultipartUploadInfoPage page = new MultipartUploadInfoPage
                {
                    IsTruncated = result.IsTruncated,
                    NextKeyMarker = result.NextKeyMarker,
                    NextUploadIdMarker = result.NextUploadIdMarker
                };
                foreach (Core.Models.MultipartUpload upload in result.Uploads)
                {
                    page.Uploads.Add(new MultipartUploadInfo
                    {
                        UploadId = upload.Id,
                        Key = upload.Key,
                        ContentType = upload.ContentType,
                        InitiatedUtc = upload.InitiatedUtc,
                        ExpiresUtc = upload.ExpiresUtc,
                        ChecksumAlgorithm = upload.Attributes?.ChecksumAlgorithm,
                        ChecksumType = upload.Attributes?.ChecksumAlgorithm != null ? upload.Attributes.ChecksumType : null
                    });
                }

                return page;
            });
        }

        private Task<object> AbortMultipartUploadAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                string uploadId = request.Parameters["uploadId"] ?? String.Empty;
                await _Multipart.AbortAsync(name, uploadId, request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            });
        }

        private Task<object> InitiateMultipartUploadAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                // Multipart uploads share S3's text object key (multipart_uploads.object_key), so only text keys.
                if (!PepperX.Core.DataTypes.RedisKeyCodec.IsText(key)) throw new ArgumentException("Multipart uploads take text keys only; this key is not valid UTF-8. Write it with PUT /object?keyBase64= instead.");
                if (key.IndexOf('\0') >= 0) throw new ArgumentException("Multipart uploads take keys without NUL characters.");
                string? contentType = RouteHelpers.OptionalQuery(request, "contentType");
                Dictionary<string, string>? tags = RouteHelpers.ParseTagsHeader(request);
                long? ttl = null;
                string? ttlHeader = request.Headers[PepperX.Core.Constants.TtlSecondsHeader];
                if (!String.IsNullOrWhiteSpace(ttlHeader))
                {
                    if (!Int64.TryParse(ttlHeader.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long parsedTtl) || parsedTtl <= 0)
                        throw new ArgumentException("The time-to-live must be a whole number of seconds greater than zero.");
                    ttl = parsedTtl;
                }
                PepperX.Core.Models.ObjectExpiry parsed = RouteHelpers.ParseExpiry(null, request.Headers[PepperX.Core.Constants.ExpiresUtcHeader], request.Headers[PepperX.Core.Constants.NoExpiryHeader]);
                DateTime? expiresUtc = parsed.Mode == PepperX.Core.Enums.ExpiryModeEnum.At ? parsed.ExpiresUtc : null;
                bool noExpiry = parsed.Mode == PepperX.Core.Enums.ExpiryModeEnum.None;

                // FP1.9: the completed object's file attributes, from x-pepperx-file-mode, -uid, -gid, -mtime.
                PepperX.Core.Models.FileAttributes? fileAttributes = FileAttributeHeaders.Parse(request.Http.Request.Headers);
                MultipartUpload upload = await _Multipart.InitiateAsync(name, key, contentType, tags, request.CancellationToken, ttl, expiresUtc, noExpiry, null, fileAttributes).ConfigureAwait(false);
                request.Http.Response.StatusCode = 201;
                return new MultipartInitiateResponse { UploadId = upload.Id, Key = upload.Key };
            });
        }

        private Task<object> UploadPartAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                string uploadId = request.Parameters["uploadId"] ?? String.Empty;
                int partNumber = ParsePartNumber(request);

                MultipartPart part;
                string? copySource = request.Http.Request.Headers["x-pepperx-copy-source"];
                if (!String.IsNullOrEmpty(copySource))
                {
                    ParseCopySource(copySource, out string sourceContainer, out string sourceKey);
                    long? rangeStart = null;
                    long? rangeCount = null;
                    string? range = request.Http.Request.Headers["x-pepperx-copy-source-range"];
                    if (!String.IsNullOrEmpty(range)) ParseCopyRange(range, out rangeStart, out rangeCount);
                    part = await _Multipart.UploadPartCopyAsync(name, uploadId, partNumber, sourceContainer, sourceKey, rangeStart, rangeCount, request.CancellationToken).ConfigureAwait(false);
                }
                else if (request.Http.Request.ChunkedTransfer)
                {
                    // A chunked (unknown-length) upload is materialized by the web server; consuming the
                    // socket directly would break the connection for the next request. Mirrors ObjectRoutes.
                    byte[] decoded = request.Http.Request.DataAsBytes ?? Array.Empty<byte>();
                    using (MemoryStream buffered = new MemoryStream(decoded, false))
                    {
                        part = await _Multipart.UploadPartAsync(name, uploadId, partNumber, buffered, request.CancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    Stream payload = request.Http.Request.Data ?? Stream.Null;
                    part = await _Multipart.UploadPartAsync(name, uploadId, partNumber, payload, request.CancellationToken).ConfigureAwait(false);
                }

                return new MultipartPartResponse { PartNumber = part.PartNumber, ETag = part.Md5, SizeBytes = part.SizeBytes };
            });
        }

        private Task<object> ListPartsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                string uploadId = request.Parameters["uploadId"] ?? String.Empty;
                System.Collections.Specialized.NameValueCollection query = RouteHelpers.QueryToNvc(request);

                int marker = 0;
                if (!String.IsNullOrEmpty(query["partNumberMarker"]) && Int32.TryParse(query["partNumberMarker"], out int m)) marker = m;
                int maxParts = 1000;
                if (!String.IsNullOrEmpty(query["maxParts"]) && Int32.TryParse(query["maxParts"], out int mp)) maxParts = Math.Clamp(mp, 1, 1000);

                MultipartPartListResult result = await _Multipart.ListPartsAsync(name, uploadId, marker, maxParts, request.CancellationToken).ConfigureAwait(false);

                MultipartPartInfoPage page = new MultipartPartInfoPage
                {
                    IsTruncated = result.IsTruncated,
                    NextPartNumberMarker = result.NextPartNumberMarker
                };
                foreach (MultipartPart p in result.Parts)
                {
                    page.Parts.Add(ToPartInfo(p));
                }

                return page;
            });
        }

        private Task<object> GetPartAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                string uploadId = request.Parameters["uploadId"] ?? String.Empty;
                int partNumber = ParsePartNumber(request);

                MultipartPart? part = await _Multipart.GetPartAsync(name, uploadId, partNumber, request.CancellationToken).ConfigureAwait(false);
                if (part == null)
                {
                    request.Http.Response.StatusCode = 404;
                    return new ApiErrorResponse(Core.Enums.ApiErrorEnum.NotFound, "Part " + partNumber + " was not found for upload '" + uploadId + "'.", 404);
                }
                return ToPartInfo(part);
            });
        }

        private Task<object> DeletePartAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                string uploadId = request.Parameters["uploadId"] ?? String.Empty;
                int partNumber = ParsePartNumber(request);

                bool deleted = await _Multipart.DeletePartAsync(name, uploadId, partNumber, request.CancellationToken).ConfigureAwait(false);
                if (!deleted)
                {
                    request.Http.Response.StatusCode = 404;
                    return new ApiErrorResponse(Core.Enums.ApiErrorEnum.NotFound, "Part " + partNumber + " was not found for upload '" + uploadId + "'.", 404);
                }
                request.Http.Response.StatusCode = 204;
                return null!;
            });
        }

        private static MultipartPartInfo ToPartInfo(MultipartPart p)
        {
            return new MultipartPartInfo
            {
                PartNumber = p.PartNumber,
                ETag = p.Md5,
                Md5 = p.Md5,
                Sha256 = p.Sha256,
                SizeBytes = p.SizeBytes,
                CreatedUtc = p.CreatedUtc,
                Checksum = String.IsNullOrEmpty(p.Checksum) ? null : p.Checksum
            };
        }

        private Task<object> CompleteMultipartUploadAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                string uploadId = request.Parameters["uploadId"] ?? String.Empty;
                CompleteMultipartUploadRequest body = request.GetData<CompleteMultipartUploadRequest>() ?? new CompleteMultipartUploadRequest();
                CompleteMultipartUploadResponse completed = await _Multipart.CompleteAsync(name, uploadId, body, request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.Headers.Add(ObjectVersions.VersionIdHeader, completed.VersionId);
                return completed;
            });
        }

        private static int ParsePartNumber(ApiRequest request)
        {
            string raw = request.Parameters["partNumber"] ?? String.Empty;
            if (!Int32.TryParse(raw, out int n) || n < 1) throw new ArgumentException("Part number must be a positive integer.");
            return n;
        }

        private static void ParseCopySource(string header, out string container, out string key)
        {
            string s = header.Trim();
            if (s.StartsWith("/", StringComparison.Ordinal)) s = s.Substring(1);
            int slash = s.IndexOf('/');
            if (slash <= 0 || slash >= s.Length - 1) throw new ArgumentException("x-pepperx-copy-source must be of the form '{container}/{key}'.");
            container = s.Substring(0, slash);
            key = s.Substring(slash + 1);
        }

        private static void ParseCopyRange(string header, out long? start, out long? count)
        {
            start = null;
            count = null;
            string v = header.Trim();
            if (v.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) v = v.Substring("bytes=".Length);
            string[] parts = v.Split('-');
            if (parts.Length != 2) return;
            if (Int64.TryParse(parts[0], out long s) && Int64.TryParse(parts[1], out long e) && e >= s)
            {
                start = s;
                count = e - s + 1;
            }
        }

        private Task<object> UpdateRespIndexAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                UpdateRespIndexRequest body = request.GetData<UpdateRespIndexRequest>() ?? new UpdateRespIndexRequest();
                return await _Containers.SetRespDatabaseIndexAsync(name, body.Index, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> UpdateDefaultTtlAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                UpdateDefaultTtlRequest body = request.GetData<UpdateDefaultTtlRequest>() ?? new UpdateDefaultTtlRequest();
                return await _Containers.SetDefaultTtlAsync(name, body.Seconds, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> ReadVersioningAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                ContainerResponse container = await RequireContainerAsync(request).ConfigureAwait(false);
                return VersioningStateBody.From(container);
            });
        }

        private Task<object> UpdateVersioningAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                VersioningStateBody body = request.GetData<VersioningStateBody>() ?? new VersioningStateBody();
                Core.Enums.ContainerVersioningStateEnum state = ObjectVersions.ParseState(body.State);
                ContainerResponse updated = await _Containers.SetVersioningAsync(name, state, request.CancellationToken).ConfigureAwait(false);
                return VersioningStateBody.From(updated);
            });
        }

        private Task<object> ReadRetentionAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                ContainerResponse container = await RequireContainerAsync(request).ConfigureAwait(false);
                return RetentionBody.From(container);
            });
        }

        private Task<object> UpdateRetentionAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                RetentionBody body = request.GetData<RetentionBody>() ?? new RetentionBody();
                ContainerResponse updated = await _Containers.SetRetentionAsync(name, body.ToSettings(), request.CancellationToken).ConfigureAwait(false);
                return RetentionBody.From(updated);
            });
        }

        private async Task<ContainerResponse> RequireContainerAsync(ApiRequest request)
        {
            string name = RouteHelpers.Container(request);
            ContainerResponse? container = await _Containers.ReadAsync(name, request.CancellationToken).ConfigureAwait(false);
            if (container == null) throw new Core.Exceptions.PepperXException(Core.Enums.ApiErrorEnum.NotFound, 404, "Container '" + name + "' not found.");
            return container;
        }

        private Task<object> UpdateMultipartExpiryAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string name = RouteHelpers.Container(request);
                UpdateMultipartExpiryRequest body = request.GetData<UpdateMultipartExpiryRequest>() ?? new UpdateMultipartExpiryRequest();
                return await _Containers.SetMultipartExpiryAsync(name, body.Days, request.CancellationToken).ConfigureAwait(false);
            });
        }

        #endregion
    }
}
