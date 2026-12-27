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
    using PepperX.Core.S3;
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
        internal const string KeyParameterText = "Object key, percent-decoded to octets (%FF is the byte 0xFF). Give key or keyBase64. The empty key is refused with 400 (\"Keys must be file paths, so the empty key is refused on every protocol.\")";
        internal const string VersionIdParameterText = "Version ID from a listing or a write, or null for the null version (the version an unversioned or suspended container writes). Omit for the current version";
        // S12.5: the conditional read headers, as S3 GetObject and HeadObject evaluate them.
        private const string IfMatchText = "Entity tags (quoted or not, comma-separated, or *). When none matches the object's ETag, 412 PreconditionFailed. When present, If-Unmodified-Since is not evaluated";
        private const string IfNoneMatchText = "Entity tags (quoted, weak, comma-separated, or *). When one matches the object's ETag, 304 Not Modified. When present, If-Modified-Since is not evaluated";
        private const string IfModifiedSinceText = "HTTP date. When the object was not modified after it (whole seconds), 304 Not Modified. An invalid date is ignored";
        private const string IfUnmodifiedSinceText = "HTTP date. When the object was modified after it (whole seconds), 412 PreconditionFailed. An invalid date is ignored";
        internal const string KeyBase64ParameterText = "Object key bytes in base64 (standard or URL-safe alphabet, padding optional), for a key that is not valid UTF-8. With key as well, both must name the same bytes, otherwise 400. Invalid base64 and the empty value are 400";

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

            server.Put("/v1.0/containers/{container}/object", RouteHelpers.WithShareModes(RawWriteAsync), openApi => openApi
                .WithTags("Objects", "Data Types").WithDescription("Write an object with the payload as the request body. Metadata via x-pepperx-* headers. Expiry via x-pepperx-ttl-seconds (whole seconds), x-pepperx-expires-utc (ISO 8601), or x-pepperx-no-expiry: true; with none, the container's default TTL applies. With Content-Type: application/vnd.pepperx.value+json the body is a value envelope (the JSON a read of a hash, list, set, sorted set, or stream returns) and the key becomes that structured value, replacing any value of any type; an envelope with no members deletes the key (200, Deleted: true). The envelope is capped by Storage.MaxStructuredWriteBytes (413). Any other content type, including application/json, stores the body as a string. The response carries x-pepperx-version-id, the version the write created (null for a null version). A string also stores Content-Disposition, Content-Encoding, Content-Language, Cache-Control, and Expires (returned on reads as sent; the bytes are stored as sent, never decoded) and user metadata from x-pepperx-user-<name> headers (the S3 x-amz-meta-<name> entries; names lowercase, the pepperx- prefix reserved, at most Storage.MaxUserMetadataBytes bytes of names and values, 413 TooLarge over it). A structured value refuses them (400 BadRequest). A string write also stores a full-object CRC64NVME checksum of its bytes (ChecksumAlgorithm, ChecksumValue, ChecksumType in metadata), as an S3 PutObject does; S3.DefaultChecksumAlgorithm None turns it off. The x-pepperx-file-mode (octal), x-pepperx-file-uid, x-pepperx-file-gid, and x-pepperx-file-mtime (ISO 8601) request headers set the file attributes; a new key otherwise takes the container's defaults and an existing key keeps its own.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("nooverwrite", "Fail if the key exists", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.TtlSecondsHeader, "Time-to-live in whole seconds (greater than zero)", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.ExpiresUtcHeader, "Absolute ISO 8601 UTC expiry (must be in the future)", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.NoExpiryHeader, "true to never expire, overriding the container default TTL", false))
                .WithParameter(OpenApiParameterMetadata.Header(ObjectAttributeFields.ContentDispositionHeader, "Stored and returned on reads, for example attachment; filename=\"a.txt\". Strings only", false))
                .WithParameter(OpenApiParameterMetadata.Header(ObjectAttributeFields.ContentEncodingHeader, "Stored and returned on reads, for example gzip; the bytes are stored as sent. Strings only", false))
                .WithParameter(OpenApiParameterMetadata.Header(ObjectAttributeFields.ContentLanguageHeader, "Stored and returned on reads. Strings only", false))
                .WithParameter(OpenApiParameterMetadata.Header(ObjectAttributeFields.CacheControlHeader, "Stored and returned on reads. Strings only; ignored (not stored or refused) on a structured value, since HTTP clients send it as a request directive", false))
                .WithParameter(OpenApiParameterMetadata.Header(ObjectAttributeFields.ExpiresHeader, "Stored verbatim and returned on reads; does not expire the object (use x-pepperx-ttl-seconds or x-pepperx-expires-utc). Strings only; ignored (not stored or refused) on a structured value", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.UserMetadataHeaderPrefix + "{name}", "User metadata entry {name} (one header per entry; S3 x-amz-meta-{name}). Names are stored lowercase; the pepperx- prefix is reserved. Strings only", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileModeHeader, "File mode as octal text, for example 0640 (FP1.6). Strings only", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileUidHeader, "File owner, 0 to 4294967294. Strings only", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileGidHeader, "File group, 0 to 4294967294. Strings only", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileMtimeHeader, "File modification time, ISO 8601 UTC. Strings only", false))
                .WithParameter(OpenApiParameterMetadata.Header("If-None-Match", "* to write only if the key has no current object (412 PreconditionFailed if it has one). Only * is accepted (501 otherwise)", false))
                .WithParameter(OpenApiParameterMetadata.Header("If-Match", "Write only if the current object's ETag (its Md5, a multipart object's S3 ETag, or a structured value's envelope MD5) is one of these entity tags: 412 PreconditionFailed on a mismatch, 404 NotFound when the key has no current object, 409 Conflict when another write changed the key first", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, RouteHelpers.ShareText, false))
                .WithRequestBody(DataTypeOpenApi.ObjectWriteBody())
                .WithResponse(201, OpenApiResponseMetadata.Json("Write result", OpenApiSchemaMetadata.CreateRef("ObjectWriteResponse")))
                .WithResponse(200, OpenApiResponseMetadata.Json("An empty envelope deleted the key (Deleted: true)", OpenApiSchemaMetadata.CreateRef("ObjectWriteResponse")))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid expiry (BadRequest), a malformed envelope (InvalidValueEnvelope, naming the JSON path), a bad key (BadRequest: missing, key and keyBase64 naming different keys, invalid base64, or the empty key), an invalid user metadata name or value or a content header over 8 KB, or user metadata or content headers on a structured value (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found, or If-Match on a key with no current object (NotFound)"))
                .WithResponse(409, OpenApiResponseMetadata.Create("Key exists (nooverwrite), or a conditional write lost a race with another write of the key (Conflict), or an NFS or SMB client has the file open without sharing the access (ShareModeConflict)"))
                .WithResponse(412, DataTypeOpenApi.Error("If-None-Match: * on a key that has an object, or an If-Match that does not match its ETag (PreconditionFailed)"))
                .WithResponse(413, DataTypeOpenApi.Error("Payload, envelope over Storage.MaxStructuredWriteBytes, or user metadata over Storage.MaxUserMetadataBytes (TooLarge)"))
                .WithResponse(507, DataTypeOpenApi.Error("Memory mode: the memory limit is reached and nothing can be evicted (InsufficientStorage)")));

            server.Post<WriteObjectRequest>("/v1.0/containers/{container}/object", RouteHelpers.WithShareModes(EnvelopeWriteAsync), openApi => openApi
                .WithTags("Objects", "Data Types").WithDescription("Write an object using a JSON request with a base64 payload and metadata. Optional TtlSeconds, ExpiresUtc, or NoExpiry set the expiry; with none, the container's default TTL applies. For a structured value, send Value (the whole value envelope, or with ValueType only the envelope's inner Value) instead of DataBase64; ContentType application/vnd.pepperx.value+json with DataBase64 holding the envelope also works. The response carries VersionId and the x-pepperx-version-id header. A string also takes UserMetadata, ContentDisposition, ContentEncoding, ContentLanguage, CacheControl, and ExpiresHeader (the Expires header returned on reads, not the object's expiry); a structured value refuses them (400 BadRequest). A string write stores a full-object CRC64NVME checksum of its bytes, as an S3 PutObject does (S3.DefaultChecksumAlgorithm None turns it off).")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Header("If-None-Match", "* to write only if the key has no current object (412 PreconditionFailed if it has one). Only * is accepted (501 otherwise). Ignored with NoOverwrite: true", false))
                .WithParameter(OpenApiParameterMetadata.Header("If-Match", "Write only if the current object's ETag (its Md5, a multipart object's S3 ETag, or a structured value's envelope MD5) is one of these entity tags: 412 PreconditionFailed on a mismatch, 404 NotFound when the key has no current object, 409 Conflict when another write changed the key first. Ignored with NoOverwrite: true", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, RouteHelpers.ShareText, false))
                .WithRequestBody(DataTypeOpenApi.WriteObjectRequestBody())
                .WithResponse(201, OpenApiResponseMetadata.Json("Write result", OpenApiSchemaMetadata.CreateRef("ObjectWriteResponse")))
                .WithResponse(200, OpenApiResponseMetadata.Json("An empty envelope deleted the key (Deleted: true)", OpenApiSchemaMetadata.CreateRef("ObjectWriteResponse")))
                .WithResponse(400, DataTypeOpenApi.Error("Malformed request or envelope, a bad key (missing, key and keyBase64 naming different keys, invalid base64, or the empty key), an invalid user metadata name or value, or user metadata or content headers on a structured value"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found, or If-Match on a key with no current object (NotFound)"))
                .WithResponse(409, OpenApiResponseMetadata.Create("Key exists (NoOverwrite), or a conditional write lost a race with another write of the key (Conflict), or an NFS or SMB client has the file open without sharing the access (ShareModeConflict)"))
                .WithResponse(412, DataTypeOpenApi.Error("If-None-Match: * on a key that has an object, or an If-Match that does not match its ETag (PreconditionFailed)"))
                .WithResponse(413, DataTypeOpenApi.Error("Payload or envelope too large, or user metadata over Storage.MaxUserMetadataBytes (TooLarge)")));

            server.Get("/v1.0/containers/{container}/object", RouteHelpers.WithShareModes(ReadAsync), openApi => openApi
                .WithTags("Objects", "Data Types").WithDescription("Read an object. A string returns its bytes. A structured value (hash, list, set, sorted set, stream) returns its JSON value envelope with Content-Type application/vnd.pepperx.value+json, members in deterministic order, paged by offset and count, and truncated at Storage.MaxRenderMembers (Truncated: true; Count is always the total). Content-Length and ETag describe the JSON body, and the Range header applies to it. x-pepperx-value-type, x-pepperx-version, x-pepperx-version-id, and (for structured values) x-pepperx-member-count are returned on every read. A string also returns its stored Content-Disposition, Content-Encoding, Content-Language, Cache-Control, and Expires, and its user metadata as x-pepperx-user-<name> (those of the version read). With versionId, the read returns that version (a noncurrent one too; a structured version returns its envelope exactly as above); a delete marker's version ID is 405 with x-pepperx-delete-marker: true. Every read sends ETag (the value S3 reports: the stored S3 ETag of a multipart object, else the content MD5; for a structured value the MD5 of the JSON body) and Last-Modified (the time of the last write). If-Match, If-None-Match, If-Modified-Since, and If-Unmodified-Since are evaluated as S3 GetObject evaluates them, before any body is sent and before a Range: 304 Not Modified with ETag and Last-Modified and no body, or 412 PreconditionFailed. A string carries its file attributes in x-pepperx-object-id, x-pepperx-file-mode, x-pepperx-file-uid, x-pepperx-file-gid, x-pepperx-file-mtime, and x-pepperx-change-counter.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("versionId", VersionIdParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("offset", "Structured values: members to skip (zero or greater). Ignored for strings.", false))
                .WithParameter(OpenApiParameterMetadata.Query("count", "Structured values: members to return (zero or greater). Ignored for strings.", false))
                .WithParameter(OpenApiParameterMetadata.Header("If-Match", IfMatchText, false))
                .WithParameter(OpenApiParameterMetadata.Header("If-None-Match", IfNoneMatchText, false))
                .WithParameter(OpenApiParameterMetadata.Header("If-Modified-Since", IfModifiedSinceText, false))
                .WithParameter(OpenApiParameterMetadata.Header("If-Unmodified-Since", IfUnmodifiedSinceText, false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, RouteHelpers.ShareText, false))
                .WithResponse(200, DataTypeOpenApi.ObjectReadResponse())
                .WithResponse(409, DataTypeOpenApi.Error("An NFS or SMB client has the file open without sharing the access (ShareModeConflict)"))
                .WithResponse(206, OpenApiResponseMetadata.Binary("Partial content for a Range request"))
                .WithResponse(304, OpenApiResponseMetadata.Create("Not Modified: If-None-Match matched or the object was not modified since If-Modified-Since. ETag and Last-Modified, no body"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid offset, count, or versionId, or a bad key (missing, key and keyBase64 naming different keys, invalid base64, or the empty key)"))
                .WithResponse(404, DataTypeOpenApi.Error("Object not found (NotFound), or the key has no version with that versionId (NoSuchVersion)"))
                .WithResponse(405, DataTypeOpenApi.Error("versionId names a delete marker, which has no content (MethodNotAllowed); x-pepperx-delete-marker: true"))
                .WithResponse(412, DataTypeOpenApi.Error("If-Match did not match, or the object was modified since If-Unmodified-Since (PreconditionFailed; the message names the header)")));

            server.Head("/v1.0/containers/{container}/object", HeadAsync, openApi => openApi
                .WithTags("Objects", "Data Types").WithDescription("Check object existence and return metadata headers, including x-pepperx-value-type, x-pepperx-version, x-pepperx-version-id, (for structured values) x-pepperx-member-count, and for a string its stored content headers and x-pepperx-user-<name> user metadata, as GET returns them, and ETag and Last-Modified. With versionId, the headers of that version; a delete marker's version ID is 405 with x-pepperx-delete-marker: true. The conditional headers are evaluated as on GET: 304 with ETag and Last-Modified, or 412 with no body. A string carries its file attributes in x-pepperx-object-id, x-pepperx-file-mode, x-pepperx-file-uid, x-pepperx-file-gid, x-pepperx-file-mtime, and x-pepperx-change-counter.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("versionId", VersionIdParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Header("If-Match", IfMatchText, false))
                .WithParameter(OpenApiParameterMetadata.Header("If-None-Match", IfNoneMatchText, false))
                .WithParameter(OpenApiParameterMetadata.Header("If-Modified-Since", IfModifiedSinceText, false))
                .WithParameter(OpenApiParameterMetadata.Header("If-Unmodified-Since", IfUnmodifiedSinceText, false))
                .WithResponse(400, OpenApiResponseMetadata.Create("A bad key: missing, key and keyBase64 naming different keys, invalid base64, or the empty key; or an invalid versionId (BadRequest)"))
                .WithResponse(200, OpenApiResponseMetadata.Create("Exists"))
                .WithResponse(304, OpenApiResponseMetadata.Create("Not Modified (If-None-Match or If-Modified-Since); ETag and Last-Modified"))
                .WithResponse(404, OpenApiResponseMetadata.Create("Object not found, or no version with that versionId"))
                .WithResponse(405, OpenApiResponseMetadata.Create("versionId names a delete marker; x-pepperx-delete-marker: true"))
                .WithResponse(412, OpenApiResponseMetadata.Create("If-Match or If-Unmodified-Since did not hold (PreconditionFailed); no body")));

            server.Get("/v1.0/containers/{container}/object/metadata", ReadMetadataAsync, openApi => openApi
                .WithTags("Objects", "Data Types").WithDescription("Read an object's full metadata, including labels, tags, the metadata object, ValueType, Version, MemberCount, MemberBytes, EncodingHint, VersionId, IsLatest, and IsDeleteMarker, and when set UserMetadata, ContentDisposition, ContentEncoding, ContentLanguage, CacheControl, ExpiresHeader, ChecksumAlgorithm, ChecksumValue, ChecksumType, and PartCount (each omitted when unset; each version has its own). With versionId, the metadata of that version; a delete marker's version ID answers 200 with IsDeleteMarker true (and x-pepperx-delete-marker: true).")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("versionId", VersionIdParameterText, false))
                .WithResponse(400, OpenApiResponseMetadata.Create("A bad key: missing, key and keyBase64 naming different keys, invalid base64, or the empty key; or an invalid versionId (BadRequest)"))
                .WithResponse(200, OpenApiResponseMetadata.Json("Object metadata", OpenApiSchemaMetadata.CreateRef("ObjectMetadata")))
                .WithResponse(404, DataTypeOpenApi.Error("Object not found (NotFound), or the key has no version with that versionId (NoSuchVersion)")));

            server.Put<UpdateMetadataRequest>("/v1.0/containers/{container}/object/metadata", UpdateMetadataAsync, openApi => openApi
                .WithTag("Objects").WithDescription("Update an object's metadata, labels, and tags (rewrites the extent, preserving the payload). Applies to the current version. With versionId, applies to that version: the current version takes every change; a noncurrent version takes labels and tags only, in place (changing its metadata object is 400 BadRequest). An unknown version is 404 NoSuchVersion and a delete marker is 405 MethodNotAllowed. FileAttributes (FP1.6) changes any of Mode (octal text such as \"0640\"), Uid, Gid, AccessedUtc, ModifiedUtc, and DosAttributes in place, without a rewrite and without changing the ETag or version ID; the other FileAttributes fields are read-only (400 names the field), and FileAttributes cannot be sent with versionId, because attributes belong to the object.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("versionId", "Version to update, from a listing or a write, or null for the null version. Omit for the current version. A noncurrent version takes labels and tags only", false))
                .WithResponse(400, OpenApiResponseMetadata.Create("A bad key: missing, key and keyBase64 naming different keys, invalid base64, or the empty key; an invalid versionId; or a change to a noncurrent version's metadata object (BadRequest)"))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "Metadata update", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Write result", null))
                .WithResponse(404, DataTypeOpenApi.Error("Object not found (NotFound), or the key has no version with that versionId (NoSuchVersion)"))
                .WithResponse(405, DataTypeOpenApi.Error("versionId names a delete marker, which has no metadata to change (MethodNotAllowed)")));

            server.Put<UpdateExpiryRequest>("/v1.0/containers/{container}/object/expiry", UpdateExpiryAsync, openApi => openApi
                .WithTag("Objects").WithDescription("Set, change, or clear an object's expiry in place (the payload is not rewritten). Send ExpiresUtc or TtlSeconds to set it, or neither to clear it so the object never expires. An expiry at or before now expires the object immediately. Condition (Always, IfNoExpiry, IfHasExpiry, IfGreater, IfLess) mirrors Redis EXPIRE NX/XX/GT/LT; Applied is false when it is not met.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(null, "Expiry update", true))
                .WithResponse(200, OpenApiResponseMetadata.Json("Expiry result", null))
                .WithResponse(400, OpenApiResponseMetadata.Create("Both ExpiresUtc and TtlSeconds set, or a bad key (missing, key and keyBase64 naming different keys, invalid base64, or the empty key)"))
                .WithResponse(404, OpenApiResponseMetadata.NotFound()));

            server.Delete("/v1.0/containers/{container}/object", RouteHelpers.WithShareModes(DeleteAsync), openApi => openApi
                .WithTag("Objects").WithDescription("Delete an object. Waits for in-flight reads before destroying the payload. In a versioned container a delete without versionId leaves a delete marker (the previous version is kept); the response carries the marker's x-pepperx-version-id and x-pepperx-delete-marker: true. With versionId the version or delete marker is removed permanently (x-pepperx-version-id names it, and x-pepperx-delete-marker: true when it was a marker); removing the latest delete marker undeletes the key. In an unversioned container the only version is null.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("versionId", "Version or delete marker to remove permanently, or null for the null version. Omit to delete the current version (a delete marker in a versioned container)", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, RouteHelpers.ShareText, false))
                .WithResponse(400, OpenApiResponseMetadata.Create("A bad key: missing, key and keyBase64 naming different keys, invalid base64, or the empty key; or an invalid versionId (BadRequest)"))
                .WithResponse(204, OpenApiResponseMetadata.NoContent())
                .WithResponse(409, DataTypeOpenApi.Error("An NFS or SMB client has the file open without sharing the access (ShareModeConflict)"))
                .WithResponse(404, DataTypeOpenApi.Error("Object not found (NotFound), or the key has no version with that versionId (NoSuchVersion)")));

            // Object versioning (S3_VERSIONING_PLAN.md V9.3, V9.4).
            server.Get("/v1.0/containers/{container}/versions", ListVersionsAsync, openApi => openApi
                .WithTags("Objects", "Versioning").WithDescription("List the container's object versions and delete markers (S3 ListObjectVersions), in key order (byte order of the UTF-8 key) and newest first within a key. An unversioned container lists each current object as its only version, null. Page with the previous page's NextKeyMarker and NextVersionIdMarker.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("prefix", "Only keys that start with this prefix", false))
                .WithParameter(OpenApiParameterMetadata.Query("delimiter", "Roll keys up to the first delimiter after the prefix into CommonPrefixes", false))
                .WithParameter(OpenApiParameterMetadata.Query("keyMarker", "Start after this key (NextKeyMarker)", false))
                .WithParameter(OpenApiParameterMetadata.Query("versionIdMarker", "With keyMarker, start after this version of that key (NextVersionIdMarker)", false))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Versions and common prefixes per page (1-1000, default 1000)", false))
                .WithResponse(200, DataTypeOpenApi.Json("Version page", "VersionPage"))
                .WithResponse(400, DataTypeOpenApi.Error("maxResults out of range, or versionIdMarker without keyMarker (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Post<VersionListRequest>("/v1.0/containers/{container}/versions/enumerate", EnumerateVersionsAsync, openApi => openApi
                .WithTags("Objects", "Versioning").WithDescription("The version listing with the query in a JSON body (Prefix, Delimiter, KeyMarker, VersionIdMarker, MaxResults), for prefixes and markers too long for a URL.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("VersionListRequest", "Version listing query (every field optional)"))
                .WithResponse(200, DataTypeOpenApi.Json("Version page", "VersionPage"))
                .WithResponse(400, DataTypeOpenApi.Error("MaxResults out of range, or VersionIdMarker without KeyMarker (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Post("/v1.0/containers/{container}/object/restore", RouteHelpers.WithShareModes(RestoreVersionAsync), openApi => openApi
                .WithTags("Objects", "Versioning").WithDescription("Restore a version: copy version versionId of the key to a new current version (the undo of an overwrite or a delete). The source version stays. To undelete a key whose latest version is a delete marker, either restore an older version or DELETE the marker by its versionId.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("key", KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("versionId", "The version to copy (required), or null for the null version", true))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, RouteHelpers.ShareText, false))
                .WithResponse(200, DataTypeOpenApi.Json("Restored: Key, SourceVersionId, and the new VersionId", "RestoreVersionResult"))
                .WithResponse(409, DataTypeOpenApi.Error("An NFS or SMB client has the file open without sharing the access (ShareModeConflict)"))
                .WithResponse(400, DataTypeOpenApi.Error("A bad key, or versionId missing or invalid (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound), or the key has no version with that versionId (NoSuchVersion)"))
                .WithResponse(405, DataTypeOpenApi.Error("versionId names a delete marker, which has no content to restore (MethodNotAllowed)")));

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
                // S07: the content headers and x-pepperx-user-* user metadata (S06 fields), strings only (D9).
                ObjectAttributes? attributes = ObjectAttributeFields.FromHeaders(request.Http.Request.Headers);
                // FP1.6: x-pepperx-file-mode, -uid, -gid, -mtime set the file attributes (checked before the body is read).
                PepperX.Core.Models.FileAttributes? fileAttributes = FileAttributeHeaders.Parse(request.Http.Request.Headers);
                if (fileAttributes != null) fileAttributes.ApplyTo(PepperX.Core.Models.PosixAttributes.Defaults);

                // S13.4: If-Match and If-None-Match: *, evaluated before the body is read and held to the commit, with the
                // results S3 PutObject gives.
                ObjectWriteCondition? condition = noOverwrite ? null : await ResolveWriteConditionAsync(request, container, key).ConfigureAwait(false);

                if (DataTypeService.IsEnvelopeContentType(contentType))
                {
                    // D12: the envelope content type creates or replaces a structured value; any other type is a string.
                    // D9: the S06 fields are refused, except Cache-Control and Expires, which HTTP clients send as
                    // request directives on their own; those are ignored (not stored) for a structured value.
                    ObjectAttributeFields.RefuseForStructured(ObjectAttributeFields.WithoutRequestDirectives(attributes), true);
                    DataTypeService dataTypes = RequireDataTypes();
                    ObjectWriteResponse structured;
                    if (request.Http.Request.ChunkedTransfer)
                    {
                        using (MemoryStream buffered = new MemoryStream(request.Http.Request.DataAsBytes ?? Array.Empty<byte>(), false))
                        {
                            structured = await dataTypes.WriteValueAsync(container, key, buffered, labels, tags, metadataObject, noOverwrite, expiry, CommandSourceEnum.Rest, request.CancellationToken, condition).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        structured = await dataTypes.WriteValueAsync(container, key, request.Http.Request.Data ?? Stream.Null, labels, tags, metadataObject, noOverwrite, expiry, CommandSourceEnum.Rest, request.CancellationToken, condition).ConfigureAwait(false);
                    }
                    request.Http.Response.StatusCode = structured.Deleted ? 200 : 201;
                    if (!structured.Deleted) AddVersionHeader(request, structured.VersionId);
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
                        response = await _Writes.WriteAsync(container, key, buffered, contentType, labels, tags, metadataObject, noOverwrite, request.CancellationToken, null, expiry, attributes, null, _Writes.DefaultChecksum(), condition, fileAttributes).ConfigureAwait(false);
                    }
                }
                else
                {
                    Stream payload = request.Http.Request.Data ?? Stream.Null;
                    // S10.6: a REST write computes and stores the default full-object checksum, as an S3 PutObject does.
                    response = await _Writes.WriteAsync(container, key, payload, contentType, labels, tags, metadataObject, noOverwrite, request.CancellationToken, null, expiry, attributes, null, _Writes.DefaultChecksum(), condition, fileAttributes).ConfigureAwait(false);
                }

                request.Http.Response.StatusCode = 201;
                AddVersionHeader(request, response.VersionId);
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
                ObjectAttributes? attributes = ObjectAttributeFields.FromRequest(body);
                ObjectWriteCondition? condition = body.NoOverwrite ? null : await ResolveWriteConditionAsync(request, container, key).ConfigureAwait(false);

                if (body.Value != null || DataTypeService.IsEnvelopeContentType(body.ContentType))
                {
                    ObjectAttributeFields.RefuseForStructured(attributes, false);
                    DataTypeService dataTypes = RequireDataTypes();
                    byte[] envelope = body.Value != null
                        ? DataTypeService.EnvelopeJson(body.ValueType, body.Value)
                        : (String.IsNullOrEmpty(body.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(body.DataBase64));
                    using (MemoryStream es = new MemoryStream(envelope, false))
                    {
                        ObjectWriteResponse structured = await dataTypes.WriteValueAsync(container, key, es, body.Labels, body.Tags, body.Object, body.NoOverwrite, expiry, CommandSourceEnum.Rest, request.CancellationToken, condition).ConfigureAwait(false);
                        request.Http.Response.StatusCode = structured.Deleted ? 200 : 201;
                        if (!structured.Deleted) AddVersionHeader(request, structured.VersionId);
                        return structured;
                    }
                }

                byte[] data = String.IsNullOrEmpty(body.DataBase64) ? Array.Empty<byte>() : Convert.FromBase64String(body.DataBase64);

                using (MemoryStream ms = new MemoryStream(data))
                {
                    ObjectWriteResponse response = await _Writes.WriteAsync(container, key, ms, body.ContentType, body.Labels, body.Tags, body.Object, body.NoOverwrite, request.CancellationToken, null, expiry, attributes, null, _Writes.DefaultChecksum(), condition).ConfigureAwait(false);
                    request.Http.Response.StatusCode = 201;
                    AddVersionHeader(request, response.VersionId);
                    return response;
                }
            });
        }

        /// <summary>
        /// S13.4: the compare-and-write condition of a REST write from its <c>If-Match</c> and <c>If-None-Match</c>
        /// headers (the same evaluator and results as S3 <c>PutObject</c>), or null when it has neither.
        /// </summary>
        private Task<ObjectWriteCondition?> ResolveWriteConditionAsync(ApiRequest request, string container, string key)
        {
            PepperX.Core.S3.S3Preconditions conditions = PepperX.Core.S3.S3Preconditions.FromEntityTagHeaders(
                request.Headers[PepperX.Core.S3.S3Preconditions.IfMatchHeader],
                request.Headers[PepperX.Core.S3.S3Preconditions.IfNoneMatchHeader]);
            if (!conditions.NeedsEtag) return Task.FromResult<ObjectWriteCondition?>(null);
            DataTypeService? dataTypes = _DataTypes;
            Func<System.Threading.CancellationToken, Task<StructuredValueRead?>>? readStructured = dataTypes == null
                ? null
                : ct => dataTypes.ReadValueAsync(container, key, 0, null, CommandSourceEnum.Rest, ct);
            return _Writes.ResolveConditionAsync(container, key, conditions, readStructured, request.CancellationToken);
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
                string? versionId = RouteHelpers.VersionId(request);
                // S12.5: the conditional headers, evaluated as S3 GetObject evaluates them, before any body is sent.
                S3Preconditions conditions = S3Preconditions.FromHeaders(request.Http.Request.Headers);

                if (versionId != null)
                {
                    // A structured version (D10, V25): its envelope, exactly as a read of the current value sends it.
                    (StructuredValueRead? version, ObjectMetadata versionMetadata) = await ObjectVersions.ReadStructuredWithMetadataAsync(_Reads, _DataTypes, container, key, versionId, memberOffset, memberCount, CommandSourceEnum.Rest, request.CancellationToken).ConfigureAwait(false);
                    if (version != null)
                    {
                        AddVersionHeader(request, version.VersionId);
                        return await SendEnvelopeAsync(request, version, offset, count, versionMetadata.CreatedUtc, conditions).ConfigureAwait(false);
                    }
                }

                ObjectReadHandle? handle = null;
                for (int attempt = 0; ; attempt++)
                {
                    // With a version ID: that version, a noncurrent one too; an unknown version is 404 NoSuchVersion and
                    // a delete marker 405 (V9.2).
                    handle = versionId != null
                        ? await ObjectVersions.OpenAsync(_Reads, container, key, versionId, offset, count, request.CancellationToken).ConfigureAwait(false)
                        : await _Reads.ReadAsync(container, key, offset, count, request.CancellationToken).ConfigureAwait(false);
                    if (handle == null || handle.Extent.ValueType == ValueTypeEnum.String) break;

                    // A structured value: render its envelope through the engine (D12). The engine read is the
                    // authority; if the key became a string in between, read it again as a string. A structured
                    // version was answered above, so this is the current value.
                    string structuredVersionId = handle.Extent.VersionId;
                    DateTime structuredLastModified = handle.Extent.CreatedUtc;
                    await handle.DisposeAsync().ConfigureAwait(false);
                    handle = null;
                    StructuredValueRead? value = await RequireDataTypes().ReadValueAsync(container, key, memberOffset, memberCount, CommandSourceEnum.Rest, request.CancellationToken).ConfigureAwait(false);
                    if (value == null) break;
                    if (value.Body != null)
                    {
                        AddVersionHeader(request, structuredVersionId);
                        return await SendEnvelopeAsync(request, value, offset, count, structuredLastModified, conditions).ConfigureAwait(false);
                    }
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
                    // S12.5: the ETag and Last-Modified S3 reports for the same object; a failed condition answers
                    // before any payload byte is sent (a 412 throws the REST error).
                    string etag = RestConditionalRead.Etag(handle.Extent.Etag, handle.Extent.Md5, handle.Extent.Sha256);
                    DateTime lastModified = handle.Extent.CreatedUtc;
                    if (RestConditionalRead.NotModified(conditions, etag, lastModified))
                    {
                        response.Headers.Add(ObjectVersions.VersionIdHeader, handle.Extent.VersionId);
                        return await RestConditionalRead.SendNotModifiedAsync(request, etag, lastModified).ConfigureAwait(false);
                    }
                    RestConditionalRead.AddValidators(response, etag, lastModified);
                    if (offset.HasValue && offset.Value >= handle.Extent.SizeBytes)
                    {
                        response.StatusCode = 416;
                        response.Headers.Add("Content-Range", "bytes */" + handle.Extent.SizeBytes);
                        await response.Send(request.CancellationToken).ConfigureAwait(false);
                        return null!;
                    }
                    response.Headers.Add(Constants.ValueTypeHeader, ValueTypeEnum.String.ToString());
                    response.Headers.Add(Constants.VersionHeader, handle.Extent.Version.ToString(CultureInfo.InvariantCulture));
                    response.StatusCode = offset.HasValue ? 206 : 200;
                    response.ContentType = handle.Extent.ContentType ?? Constants.OctetStreamContentType;
                    response.Headers.Add(Constants.ExtentIdHeader, handle.Extent.Id);
                    response.Headers.Add(ObjectVersions.VersionIdHeader, handle.Extent.VersionId);
                    response.Headers.Add(Constants.Sha256Header, handle.Extent.Sha256);
                    if (!String.IsNullOrEmpty(handle.Extent.Md5)) response.Headers.Add(Constants.Md5Header, handle.Extent.Md5);
                    if (handle.Extent.HasMetadataObject) response.Headers.Add(Constants.ObjectAvailableHeader, "true");
                    if (handle.Extent.ExpiresUtc.HasValue) response.Headers.Add(Constants.ExpiresUtcHeader, RouteHelpers.FormatExpiry(handle.Extent.ExpiresUtc.Value));
                    ObjectAttributeFields.AddHeaders(response, handle.Extent.Attributes);
                    FileAttributeHeaders.Add(response.Headers, handle.Extent);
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
                string? versionId = RouteHelpers.VersionId(request);
                ObjectMetadata? metadata = versionId != null
                    ? await _Reads.ReadVersionMetadataAsync(container, key, versionId, request.CancellationToken).ConfigureAwait(false)
                    : await _Reads.ReadMetadataAsync(container, key, request.CancellationToken).ConfigureAwait(false);
                if (metadata == null)
                {
                    request.Http.Response.StatusCode = 404;
                    return null!;
                }

                HttpResponseBase response = request.Http.Response;
                if (metadata.IsDeleteMarker)
                {
                    // A delete marker has no content: 405, as S3 HeadObject answers it (V9.2).
                    response.StatusCode = 405;
                    response.Headers.Add(ObjectVersions.DeleteMarkerHeader, "true");
                    response.Headers.Add(ObjectVersions.VersionIdHeader, metadata.VersionId);
                    return null!;
                }

                // The Content-Length and ETag a GET would send are those of the rendered JSON envelope for a structured
                // value, as S3 HeadObject reports them; for a string, those of its bytes (S12.5).
                StructuredValueRead? value = null;
                string etag;
                if (metadata.ValueType != ValueTypeEnum.String)
                {
                    value = versionId != null
                        ? await RequireDataTypes().ReadValueVersionAsync(container, key, versionId, 0, null, CommandSourceEnum.Rest, request.CancellationToken).ConfigureAwait(false)
                        : await RequireDataTypes().ReadValueAsync(container, key, 0, null, CommandSourceEnum.Rest, request.CancellationToken).ConfigureAwait(false);
                    etag = value?.Body != null ? (value.Md5 ?? String.Empty) : String.Empty;
                }
                else
                {
                    etag = RestConditionalRead.Etag(metadata.Etag, metadata.Md5, metadata.Sha256);
                }

                // S12.5: the conditions, as S3 HeadObject evaluates them. A HEAD has no body, so the 412 is headers only.
                S3Preconditions conditions = S3Preconditions.FromHeaders(request.Http.Request.Headers);
                bool notModified;
                try
                {
                    notModified = RestConditionalRead.NotModified(conditions, etag, metadata.CreatedUtc);
                }
                catch (PepperXException failed) when (failed.ErrorType == ApiErrorEnum.PreconditionFailed)
                {
                    response.Headers.Add(ObjectVersions.VersionIdHeader, metadata.VersionId);
                    return await RestConditionalRead.SendHeadFailedAsync(request, failed).ConfigureAwait(false);
                }
                if (notModified)
                {
                    response.Headers.Add(ObjectVersions.VersionIdHeader, metadata.VersionId);
                    return await RestConditionalRead.SendNotModifiedAsync(request, etag, metadata.CreatedUtc).ConfigureAwait(false);
                }
                RestConditionalRead.AddValidators(response, etag, metadata.CreatedUtc);

                response.Headers.Add(Constants.ExtentIdHeader, metadata.ExtentId);
                response.Headers.Add(ObjectVersions.VersionIdHeader, metadata.VersionId);
                response.Headers.Add(Constants.ValueTypeHeader, metadata.ValueType.ToString());
                response.Headers.Add(Constants.VersionHeader, metadata.Version.ToString(CultureInfo.InvariantCulture));
                if (metadata.ValueType != ValueTypeEnum.String)
                {
                    response.Headers.Add(Constants.MemberCountHeader, metadata.MemberCount.ToString(CultureInfo.InvariantCulture));
                    response.ContentType = Constants.ValueEnvelopeContentType;
                    if (metadata.ExpiresUtc.HasValue) response.Headers.Add(Constants.ExpiresUtcHeader, RouteHelpers.FormatExpiry(metadata.ExpiresUtc.Value));

                    long length = value?.Body != null ? value.Body.LongLength : 0;
                    response.StatusCode = 200;
                    await response.Send(length, request.CancellationToken).ConfigureAwait(false);
                    return null!;
                }
                response.Headers.Add(Constants.Sha256Header, metadata.Sha256);
                if (!String.IsNullOrEmpty(metadata.Md5)) response.Headers.Add(Constants.Md5Header, metadata.Md5);
                if (!String.IsNullOrEmpty(metadata.ContentType)) response.ContentType = metadata.ContentType;
                if (metadata.HasMetadataObject) response.Headers.Add(Constants.ObjectAvailableHeader, "true");
                if (metadata.ExpiresUtc.HasValue) response.Headers.Add(Constants.ExpiresUtcHeader, RouteHelpers.FormatExpiry(metadata.ExpiresUtc.Value));
                ObjectAttributeFields.AddHeaders(response, metadata.Attributes);
                FileAttributeHeaders.Add(response.Headers, metadata.FileAttributes);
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
                string? versionId = RouteHelpers.VersionId(request);
                ObjectMetadata? metadata = versionId != null
                    ? await ObjectVersions.MetadataAsync(_Reads, container, key, versionId, request.CancellationToken).ConfigureAwait(false)
                    : await _Reads.ReadMetadataAsync(container, key, request.CancellationToken).ConfigureAwait(false);
                if (metadata == null)
                {
                    request.Http.Response.StatusCode = 404;
                    return new ApiErrorResponse(ApiErrorEnum.NotFound, "Object '" + key + "' not found.", 404);
                }
                AddVersionHeader(request, metadata.VersionId);
                if (metadata.IsDeleteMarker) request.Http.Response.Headers.Add(ObjectVersions.DeleteMarkerHeader, "true");
                return metadata;
            });
        }

        private Task<object> UpdateMetadataAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                string? versionId = RouteHelpers.VersionId(request);
                UpdateMetadataRequest body = request.GetData<UpdateMetadataRequest>() ?? new UpdateMetadataRequest();
                ObjectWriteResponse response = await ObjectVersions.UpdateMetadataAsync(_Reads, _Writes, container, key, body, versionId, request.CancellationToken).ConfigureAwait(false);
                AddVersionHeader(request, response.VersionId);
                return response;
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
                string? versionId = RouteHelpers.VersionId(request);
                ObjectDeleteResult result = versionId != null
                    ? await _Deletes.DeleteVersionAsync(container, key, versionId, request.CancellationToken).ConfigureAwait(false)
                    : await _Deletes.DeleteWithResultAsync(container, key, request.CancellationToken).ConfigureAwait(false);
                if (!result.Deleted)
                {
                    request.Http.Response.StatusCode = 404;
                    if (versionId != null) return new ApiErrorResponse(ApiErrorEnum.NoSuchVersion, VersionNotReadableException.Unknown(key, versionId).Message, 404);
                    return new ApiErrorResponse(ApiErrorEnum.NotFound, "Object '" + key + "' not found.", 404);
                }

                // V9.2: the version the delete created (a marker) or removed, and whether it is a marker.
                AddVersionHeader(request, result.DeleteMarkerCreated ? (result.DeleteMarkerVersionId ?? result.VersionId) : (result.VersionId ?? versionId));
                if (result.IsDeleteMarker || result.DeleteMarkerCreated) request.Http.Response.Headers.Add(ObjectVersions.DeleteMarkerHeader, "true");
                request.Http.Response.StatusCode = 204;
                return null!;
            });
        }

        private Task<object> ListVersionsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                VersionListRequest query = new VersionListRequest
                {
                    Prefix = RouteHelpers.OptionalQuery(request, "prefix"),
                    Delimiter = RouteHelpers.OptionalQuery(request, "delimiter"),
                    KeyMarker = RouteHelpers.OptionalQuery(request, "keyMarker"),
                    VersionIdMarker = RouteHelpers.OptionalQuery(request, "versionIdMarker")
                };
                string? max = RouteHelpers.OptionalQuery(request, "maxResults");
                if (max != null)
                {
                    if (!Int32.TryParse(max, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)) throw new ArgumentException("maxResults must be a whole number from 1 to 1000.");
                    query.MaxResults = parsed;
                }
                ObjectVersionEnumerationResult result = await _Reads.EnumerateVersionsAsync(container, query.ToQuery(), request.CancellationToken).ConfigureAwait(false);
                return ObjectVersions.ToPage(result);
            });
        }

        private Task<object> EnumerateVersionsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                VersionListRequest query = request.GetData<VersionListRequest>() ?? new VersionListRequest();
                ObjectVersionEnumerationResult result = await _Reads.EnumerateVersionsAsync(container, query.ToQuery(), request.CancellationToken).ConfigureAwait(false);
                return ObjectVersions.ToPage(result);
            });
        }

        private Task<object> RestoreVersionAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                string? versionId = RouteHelpers.VersionId(request);
                if (versionId == null) throw new ArgumentException("The 'versionId' query parameter is required: the version to restore, or null for the null version.");

                // The source must be a version with content: an unknown one is 404 NoSuchVersion, a marker 405.
                ObjectMetadata source = await ObjectVersions.MetadataAsync(_Reads, container, key, versionId, request.CancellationToken).ConfigureAwait(false);
                if (source.IsDeleteMarker) throw VersionNotReadableException.Marker(key, versionId);

                string restored = await _Writes.RestoreVersionAsync(container, key, versionId, request.CancellationToken).ConfigureAwait(false);
                AddVersionHeader(request, restored);
                return RestoreVersionResult.Create(key, versionId, restored);
            });
        }

        private static void AddVersionHeader(ApiRequest request, string? versionId)
        {
            request.Http.Response.Headers.Add(ObjectVersions.VersionIdHeader, String.IsNullOrEmpty(versionId) ? Constants.NullVersionId : versionId);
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

        internal static long? MemberQuery(ApiRequest request, string name)
        {
            string? text = request.Query[name];
            if (String.IsNullOrEmpty(text)) return null;
            if (!Int64.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) || value < 0)
                throw new ArgumentException(name + " must be a whole number, zero or greater.");
            return value;
        }

        internal static async Task<object> SendEnvelopeAsync(ApiRequest request, StructuredValueRead value, long? rangeOffset, long? rangeCount, DateTime lastModifiedUtc, S3Preconditions conditions)
        {
            byte[] body = value.Body!;
            HttpResponseBase response = request.Http.Response;

            // S12.4 and S12.5: the conditions compare the rendered envelope's ETag, before the range is checked.
            string etag = value.Md5 ?? String.Empty;
            if (RestConditionalRead.NotModified(conditions, etag, lastModifiedUtc))
            {
                return await RestConditionalRead.SendNotModifiedAsync(request, etag, lastModifiedUtc).ConfigureAwait(false);
            }

            response.ContentType = Constants.ValueEnvelopeContentType;
            if (!String.IsNullOrEmpty(value.ExtentId)) response.Headers.Add(Constants.ExtentIdHeader, value.ExtentId);
            response.Headers.Add(Constants.ValueTypeHeader, value.ValueType.ToString());
            response.Headers.Add(Constants.MemberCountHeader, value.MemberCount.ToString(CultureInfo.InvariantCulture));
            response.Headers.Add(Constants.VersionHeader, value.Version.ToString(CultureInfo.InvariantCulture));
            RestConditionalRead.AddValidators(response, etag, lastModifiedUtc);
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

        internal static void ParseRange(ApiRequest request, out long? offset, out long? count)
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
