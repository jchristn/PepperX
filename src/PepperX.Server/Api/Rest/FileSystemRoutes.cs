namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Globalization;
    using System.Threading.Tasks;
    using PepperX.Core;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using WatsonWebserver;
    using WatsonWebserver.Core;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// The node filesystem API (FILE_PROTOCOLS_PLAN.md FP6, design/files/DX.md "Node filesystem API") under
    /// <c>/v1.0/containers/{container}/fs</c>: resolve a path, read and change an object's attributes, list a folder by page,
    /// create, remove, rename, and link names, read and write bytes by range, commit buffered writes, and the internal protocol
    /// state routes Warden uses. Data travels as raw bodies, never base64.
    /// </summary>
    public sealed partial class FileSystemRoutes
    {
        #region Private-Members

        private const string _Tag = FileSystemOpenApi.Tag;
        private const string _Base = "/v1.0/containers/{container}/fs";
        private const string _Object = _Base + "/objects/{id}";
        private const string _State = _Base + "/state";
        private const string _BytesUnit = "bytes=";
        private const string _IdText = "Object ID, or 'root' for the container's root folder";
        private const string _StateText = " Internal: Warden uses it to keep the NFS and SMB state it hosts in the cluster's state (FP5, F11). Warden refuses it to every tenant principal, and the SDKs do not offer it.";
        private const string _ShareText = "The client (state routes) whose own opens do not refuse the request, or * from a caller that checks share modes itself; without it, any open that does not share the access refuses (409 ShareModeConflict)";
        private readonly FileSystemApiService _Files;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="files">Filesystem API service.</param>
        /// <exception cref="ArgumentNullException"><paramref name="files"/> is null.</exception>
        public FileSystemRoutes(FileSystemApiService files)
        {
            _Files = files ?? throw new ArgumentNullException(nameof(files));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        public void Register(Webserver server)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));

            server.Get(_Base + "/resolve", request => RouteHelpers.HandleAsync(request, () => ResolveAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Resolve a path to its entry and object. The path is a key without a leading '/'; the empty path is the root. followSymlinks=true follows links in every part, the last included, up to Files.MaxSymlinkDepth (40); the default follows none. A missing part is 404 NotFound with Context { ResolvedPath, MissingName }; a file in the middle is 409 NotADirectory.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("path", "Path, for example reports/2026/q1.csv; empty for the root", false))
                .WithParameter(OpenApiParameterMetadata.Query("pathBase64", "Path bytes in base64, for a path that is not valid UTF-8", false))
                .WithParameter(OpenApiParameterMetadata.Query("followSymlinks", "Follow links (default false)", false))
                .WithResponse(200, DataTypeOpenApi.Json("Resolution", "FileResolution"))
                .WithResponse(404, DataTypeOpenApi.Error("Container or a part of the path not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("A part of the path is a file (NotADirectory)")));

            server.Get(_Object, request => RouteHelpers.HandleAsync(request, () => ReadObjectAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("An object's attributes: kind, size, content type, ETag, version, file attributes, and the link target or value type where they apply. An ID that no longer names anything is 404 StaleObject.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("id", _IdText))
                .WithResponse(200, DataTypeOpenApi.Json("Object", "FileObject"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound), or the ID names nothing (StaleObject)")));

            server.Patch<FileAttributesUpdate>(_Object, request => RouteHelpers.HandleAsync(request, () => UpdateAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Change attributes, truncate, or extend. Any of Mode (three or four octal digits in a string; a number is 400), Uid, Gid, SizeBytes (a file only; extending leaves a hole), AccessedUtc, ModifiedUtc, ModifiedToServerTime, and DosAttributes. A truncate is a new version in a versioned container. Answers with the object.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("id", _IdText))
                .WithParameter(OpenApiParameterMetadata.Header("If-Match", "Change only if the object's ETag is this one (412 PreconditionFailed otherwise)", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, _ShareText, false))
                .WithRequestBody(AdminOpenApi.Body("FileAttributesUpdate", "Attributes to change; a property left out keeps its value", true))
                .WithResponse(200, DataTypeOpenApi.Json("Object", "FileObject"))
                .WithResponse(400, DataTypeOpenApi.Error("A malformed value, or a read-only field (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound), or the ID names nothing (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("SizeBytes on a folder (IsADirectory), on anything else that is not a file (NotAFile), or on a file another client has open without sharing writes (ShareModeConflict)"))
                .WithResponse(412, DataTypeOpenApi.Error("If-Match does not match (PreconditionFailed)")));

            server.Get(_Object + "/entries", request => RouteHelpers.HandleAsync(request, () => ListAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription(ListText() + " The query is in the query string.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("id", "Folder object ID, or 'root'"))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Names per page, 1 to 1000 (default 100)", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Names to skip (not stable while the folder changes); not with continuationToken", false))
                .WithParameter(OpenApiParameterMetadata.Query("prefix", "Only names that start with this", false))
                .WithParameter(OpenApiParameterMetadata.Query("ordering", "KeyAscending (the default), the byte order of names; any other value is 400", false))
                .WithParameter(OpenApiParameterMetadata.Query("includeAttributes", "Add each entry's attributes (default false)", false))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "FileEntryList"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound), or the ID names nothing (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("The ID names a file (NotADirectory)")));

            server.Post<FileEntryQuery>(_Object + "/entries/enumerate", request => RouteHelpers.HandleAsync(request, () => EnumerateAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription(ListText() + " The query is in the body, with the same names in PascalCase; the answer equals the GET's.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("id", "Folder object ID, or 'root'"))
                .WithRequestBody(AdminOpenApi.Body("FileEntryQuery", "Query; every field is optional"))
                .WithResponse(200, DataTypeOpenApi.Json("Page", "FileEntryList"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound), or the ID names nothing (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("The ID names a file (NotADirectory)")));

            server.Post<FileEntryCreateRequest>(_Object + "/entries", request => RouteHelpers.HandleAsync(request, () => CreateAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Create a file (empty), folder, link, FIFO, device, or socket in a folder: one Name (or NameBase64), or a Path of several parts below the folder with CreateParents to make missing folders (mkdir -p). Mode, Uid, and Gid default from the container. DeviceMajor and DeviceMinor are for devices. A SymlinkTarget is at most 4096 bytes (413 TooLarge). A FIFO, device, or socket is a name with attributes: it holds no data and nothing passes through it. Exclusive (default true) refuses an existing name (409 AlreadyExists with Context.ObjectId); false answers 200 with the existing entry when it has the same kind. 201 with the new entry and its attributes.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("id", "Folder object ID, or 'root'"))
                .WithRequestBody(AdminOpenApi.Body("FileEntryCreateRequest", "What to create", true))
                .WithResponse(201, DataTypeOpenApi.Json("Created", "FileEntry"))
                .WithResponse(200, DataTypeOpenApi.Json("The existing entry (Exclusive false)", "FileEntry"))
                .WithResponse(400, DataTypeOpenApi.Error("A malformed request (BadRequest), or a path that cannot be a key (InvalidKey)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container or a folder of the path not found (NotFound), or the ID names nothing (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("The name exists (AlreadyExists), differs only in case in a case-insensitive container (NameCaseConflict), or a folder of the path is a file (NotADirectory)")));

            server.Delete(_Object + "/entries", request => RouteHelpers.HandleAsync(request, () => RemoveAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Remove a name from a folder. A folder must be empty (409 NotEmpty). expectKind=File or expectKind=Directory refuses the other kind (409 IsADirectory or NotADirectory). In a versioned container the name keeps a delete-marker entry. 204.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("id", "Folder object ID, or 'root'"))
                .WithParameter(OpenApiParameterMetadata.Query("name", "Name in the folder", false))
                .WithParameter(OpenApiParameterMetadata.Query("nameBase64", "Name bytes in base64, for a name that is not valid UTF-8", false))
                .WithParameter(OpenApiParameterMetadata.Query("expectKind", "File or Directory", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, _ShareText, false))
                .WithResponse(204, OpenApiResponseMetadata.NoContent())
                .WithResponse(404, DataTypeOpenApi.Error("Container or name not found (NotFound), or the ID names nothing (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("A folder that is not empty (NotEmpty, with Context.EntryCount), the kind expectKind refuses (IsADirectory, NotADirectory), or a file another client has open without sharing deletes (ShareModeConflict)")));

            server.Post<FileRenameRequest>(_Base + "/rename", request => RouteHelpers.HandleAsync(request, () => RenameAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Rename or move a name inside the container, by folder ID and name (SourceParentId, SourceName, TargetParentId, TargetName) or by path (SourcePath, TargetPath). A rename moves no data. Replace: true replaces a file with a file, or an empty folder with a folder. Moving a folder below itself is 409 RenameCycle. Answers with where the object is now and the object it replaced.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, _ShareText, false))
                .WithRequestBody(AdminOpenApi.Body("FileRenameRequest", "Source, target, and Replace", true))
                .WithResponse(200, DataTypeOpenApi.Json("Renamed", "FileRenameResult"))
                .WithResponse(400, DataTypeOpenApi.Error("A malformed request (BadRequest), or a target that cannot be a key (InvalidKey)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container, source, or target folder not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("The target exists (AlreadyExists), is a folder that is not empty (NotEmpty), is of the other kind (IsADirectory, NotADirectory), or is inside the source (RenameCycle); or another client has either file open without sharing deletes (ShareModeConflict)")));

            server.Post<FileLinkRequest>(_Base + "/link", request => RouteHelpers.HandleAsync(request, () => LinkAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Give a file another name (a hard link), by folder ID and name or by path. Folders cannot be linked (409 IsADirectory). A file has at most Files.MaxLinkCount names (409 TooManyLinks). 201 with the new entry; its LinkCount counts every name.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("FileLinkRequest", "The file and the new name", true))
                .WithResponse(201, DataTypeOpenApi.Json("Linked", "FileEntry"))
                .WithResponse(404, DataTypeOpenApi.Error("Container or folder not found (NotFound), or the ID names nothing (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("The name exists (AlreadyExists), the object is a folder (IsADirectory) or not a file (NotAFile), or it has the most names it may have (TooManyLinks)")));

            server.Get(_Object + "/data", request => RouteHelpers.HandleAsync(request, () => ReadDataAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Read bytes of a file. The query form (offset, count) never fails at the end of a file: 200 with up to count bytes and x-pepperx-eof: true when the read reached the end. The Range header form (bytes=first-last) answers 206, and 416 past the end. Holes read as zeros. On the controller that buffered them, reads include writes not yet committed; elsewhere they are seen at commit. ETag and x-pepperx-change-counter describe the committed content. A folder is 409 IsADirectory.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("id", _IdText))
                .WithParameter(OpenApiParameterMetadata.Query("offset", "First byte (default 0)", false))
                .WithParameter(OpenApiParameterMetadata.Query("count", "Most bytes (default and limit " + FileSystemApiService.MaxRangeBytes.ToString(CultureInfo.InvariantCulture) + ")", false))
                .WithParameter(OpenApiParameterMetadata.Header("Range", "bytes=first-last, in place of offset and count", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, _ShareText, false))
                .WithResponse(200, FileSystemOpenApi.DataResponse("The bytes, with x-pepperx-eof"))
                .WithResponse(206, FileSystemOpenApi.DataResponse("The bytes of a Range, with Content-Range"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound), or the ID names nothing (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("A folder (IsADirectory), anything else that is not a file (NotAFile), or a file another client has open without sharing reads (ShareModeConflict)"))
                .WithResponse(416, OpenApiResponseMetadata.Create("A Range that starts past the end")));

            server.Put(_Object + "/data", request => RouteHelpers.HandleAsync(request, () => WriteDataAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Write the raw body at an offset of a file; past the end leaves a hole. stable=true (the default) commits before answering; stable=false buffers on this controller until POST .../commit on the same controller, buffer pressure, or Files.WriteBackMaxAgeMs. Behind a balancer that spreads requests, keep stable=true. The body is at most " + FileSystemApiService.MaxRangeBytes.ToString(CultureInfo.InvariantCulture) + " bytes (413 TooLarge).")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("id", _IdText))
                .WithParameter(OpenApiParameterMetadata.Query("offset", "First byte (required)", true))
                .WithParameter(OpenApiParameterMetadata.Query("stable", "Commit before answering (default true)", false))
                .WithParameter(OpenApiParameterMetadata.Header("If-Match", "Write only if the file's ETag is this one (412 PreconditionFailed otherwise)", false))
                .WithParameter(OpenApiParameterMetadata.Header(Constants.FileClientHeader, _ShareText, false))
                .WithRequestBody(FileSystemOpenApi.DataBody())
                .WithResponse(200, DataTypeOpenApi.Json("Written", "FileWriteResult"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound), or the ID names nothing (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("A folder (IsADirectory), anything else that is not a file (NotAFile), or a file another client has open without sharing writes (ShareModeConflict)"))
                .WithResponse(412, DataTypeOpenApi.Error("If-Match does not match (PreconditionFailed)"))
                .WithResponse(413, DataTypeOpenApi.Error("The body is too large (TooLarge)"))
                .WithResponse(503, DataTypeOpenApi.Error("The write-back buffer is full and could not be flushed (WriteBufferFull), with Retry-After")));

            server.Post(_Object + "/commit", request => RouteHelpers.HandleAsync(request, () => CommitAsync(request)), openApi => openApi
                .WithTag(_Tag).WithDescription("Commit this controller's buffered writes of a file as one change (one new version in a versioned container). With nothing buffered it answers the current state. A WriteVerifier that differs from the one a write answered means the controller restarted and that write was lost; send it again.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("id", _IdText))
                .WithResponse(200, DataTypeOpenApi.Json("Committed", "FileCommitResponse"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound), or the ID names nothing (StaleObject)"))
                .WithResponse(409, DataTypeOpenApi.Error("A folder (IsADirectory), or a link or structured value (NotAFile)")));

            RegisterSnapshots(server);
            RegisterState(server);
        }

        #endregion

        #region Private-Methods

        private void RegisterState(Webserver server)
        {
            server.Post<FileStateClientRequest>(_State + "/clients", request => RouteHelpers.HandleAsync(request, async () =>
            {
                FileStateClient client = await _Files.RegisterClientAsync(RouteHelpers.Container(request), Body<FileStateClientRequest>(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 201;
                return client;
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("Register or replace a protocol client record; answers with its expiry." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("FileStateClientRequest", "Client", true))
                .WithResponse(201, DataTypeOpenApi.Json("Registered", "FileStateClient")));

            server.Post(_State + "/clients/{clientId}/renew", request => RouteHelpers.HandleAsync(request, async () =>
                (object)await _Files.RenewClientAsync(RouteHelpers.Container(request), Parameter(request, "clientId"), RouteHelpers.OptionalQuery(request, "owner"), request.CancellationToken).ConfigureAwait(false)), openApi => openApi
                .WithTag(_Tag).WithDescription("Renew a client's lease." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("clientId", "Client identifier"))
                .WithParameter(OpenApiParameterMetadata.Query("owner", "The client's identity, when it registered with an Owner", false))
                .WithResponse(200, DataTypeOpenApi.Json("Renewed", "FileStateClient"))
                .WithResponse(404, DataTypeOpenApi.Error("The client is not registered (NotFound)")));

            server.Post<FileLockRequest>(_State + "/locks", request => RouteHelpers.HandleAsync(request, async () =>
            {
                FileLock taken = await _Files.AcquireLockAsync(RouteHelpers.Container(request), Body<FileLockRequest>(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 201;
                return taken;
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("Take a byte-range lock, cluster-wide: refused when a client on any node holds an overlapping conflicting lock (409 LockConflict with Context.Holder)." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("FileLockRequest", "Lock", true))
                .WithResponse(201, DataTypeOpenApi.Json("Locked", "FileLock"))
                .WithResponse(409, DataTypeOpenApi.Error("A conflicting lock (LockConflict)")));

            server.Delete(_State + "/locks/{lockId}", request => RouteHelpers.HandleAsync(request, async () =>
            {
                await _Files.ReleaseLockAsync(RouteHelpers.Container(request), Parameter(request, "lockId"), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("Release a byte-range lock." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("lockId", "Lock identifier"))
                .WithResponse(204, OpenApiResponseMetadata.NoContent()));

            server.Post<FileOpenRequest>(_State + "/opens", request => RouteHelpers.HandleAsync(request, async () =>
            {
                FileOpen open = await _Files.OpenAsync(RouteHelpers.Container(request), Body<FileOpenRequest>(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 201;
                return open;
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("Record an open with share modes, cluster-wide: refused when another open does not allow the access, or denies what this one holds (409 ShareModeConflict)." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("FileOpenRequest", "Open", true))
                .WithResponse(201, DataTypeOpenApi.Json("Opened", "FileOpen"))
                .WithResponse(409, DataTypeOpenApi.Error("A conflicting open or grant (ShareModeConflict)")));

            server.Delete(_State + "/opens/{openId}", request => RouteHelpers.HandleAsync(request, async () =>
            {
                await _Files.CloseAsync(RouteHelpers.Container(request), Parameter(request, "openId"), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("Close an open." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("openId", "Open identifier"))
                .WithResponse(204, OpenApiResponseMetadata.NoContent()));

            server.Post<FileGrantRequest>(_State + "/grants", request => RouteHelpers.HandleAsync(request, async () =>
            {
                FileGrant grant = await _Files.GrantAsync(RouteHelpers.Container(request), Body<FileGrantRequest>(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 201;
                return grant;
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("Ask for a read or write delegation, granted only when no conflicting state exists on any node (409 ShareModeConflict otherwise)." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("FileGrantRequest", "Grant", true))
                .WithResponse(201, DataTypeOpenApi.Json("Granted", "FileGrant"))
                .WithResponse(409, DataTypeOpenApi.Error("Conflicting state (ShareModeConflict)")));

            server.Get(_State + "/grants", request => RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Files.ListGrantsAsync(RouteHelpers.Container(request), RouteHelpers.OptionalQuery(request, "clientId"), request.CancellationToken).ConfigureAwait(false);
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("The delegations held on this container's files, on any node, oldest first: at most " + FileSystemApiService.MaxGrantsListed.ToString(CultureInfo.InvariantCulture) + "." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("clientId", "Only this client's grants", false))
                .WithResponse(200, DataTypeOpenApi.Json("Grants, a JSON array", "FileGrant"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Delete(_State + "/grants/{grantId}", request => RouteHelpers.HandleAsync(request, async () =>
            {
                await _Files.ReturnGrantAsync(RouteHelpers.Container(request), Parameter(request, "grantId"), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            }), openApi => openApi
                .WithTag(_Tag).WithDescription("Return a delegation." + _StateText)
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("grantId", "Grant identifier"))
                .WithResponse(204, OpenApiResponseMetadata.NoContent()));
        }

        private static string ListText()
        {
            return "List a folder by page, in byte order of the names. ContinuationToken is opaque and names the last entry returned, so a page is stable under concurrent creates and deletes. Skip is accepted and is not stable. Prefix filters names. MaxResults is clamped to 1 to 1000. TotalRecords counts the folder's names (those with the prefix) and RecordsRemaining those after the page. Ordering is KeyAscending; any other value is 400. includeAttributes adds each entry's file attributes, size, link target, value type, device numbers, and, for a folder, EntryCount. Listing a file is 409 NotADirectory.";
        }

        private async Task<object> ResolveAsync(ApiRequest request)
        {
            string? path = RequestKeys.Merge(QueryText(request, "path"), Base64Query(request, "pathBase64"));
            return await _Files.ResolveAsync(RouteHelpers.Container(request), path ?? String.Empty, RouteHelpers.BoolQuery(request, "followSymlinks"), request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> ReadObjectAsync(ApiRequest request)
        {
            return await _Files.ReadObjectAsync(RouteHelpers.Container(request), ObjectId(request), request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> UpdateAsync(ApiRequest request)
        {
            FileAttributesUpdate update = Body<FileAttributesUpdate>(request);
            return await _Files.UpdateAttributesAsync(RouteHelpers.Container(request), ObjectId(request), update, request.Headers["If-Match"], request.CancellationToken, ShareClient(request)).ConfigureAwait(false);
        }

        private async Task<object> ListAsync(ApiRequest request)
        {
            FileEntryQuery query = StorageQueryReader.Read<FileEntryQuery>(RouteHelpers.QueryToNvc(request));
            return await _Files.ListEntriesAsync(RouteHelpers.Container(request), ObjectId(request), query, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> EnumerateAsync(ApiRequest request)
        {
            FileEntryQuery query = request.GetData<FileEntryQuery>() ?? new FileEntryQuery();
            return await _Files.ListEntriesAsync(RouteHelpers.Container(request), ObjectId(request), query, request.CancellationToken).ConfigureAwait(false);
        }

        private async Task<object> CreateAsync(ApiRequest request)
        {
            FileEntryCreateResult result = await _Files.CreateEntryAsync(RouteHelpers.Container(request), ObjectId(request), Body<FileEntryCreateRequest>(request), request.CancellationToken).ConfigureAwait(false);
            request.Http.Response.StatusCode = result.Created ? 201 : 200;
            return result.Entry;
        }

        private async Task<object> RemoveAsync(ApiRequest request)
        {
            string? name = RequestKeys.Merge(QueryText(request, "name"), Base64Query(request, "nameBase64"));
            if (name == null) throw new ArgumentException("The 'name' or 'nameBase64' query parameter is required.");
            FileKindEnum? expect = null;
            string? kind = RouteHelpers.OptionalQuery(request, "expectKind");
            if (kind != null)
            {
                if (!Enum.TryParse(kind, true, out FileKindEnum parsed) || (parsed != FileKindEnum.File && parsed != FileKindEnum.Directory))
                    throw new ArgumentException("expectKind must be File or Directory.");
                expect = parsed;
            }
            await _Files.RemoveEntryAsync(RouteHelpers.Container(request), ObjectId(request), name, expect, request.CancellationToken, ShareClient(request)).ConfigureAwait(false);
            request.Http.Response.StatusCode = 204;
            return null!;
        }

        private async Task<object> RenameAsync(ApiRequest request)
        {
            return await _Files.RenameAsync(RouteHelpers.Container(request), Body<FileRenameRequest>(request), request.CancellationToken, ShareClient(request)).ConfigureAwait(false);
        }

        private async Task<object> LinkAsync(ApiRequest request)
        {
            FileEntry entry = await _Files.LinkAsync(RouteHelpers.Container(request), Body<FileLinkRequest>(request), request.CancellationToken).ConfigureAwait(false);
            request.Http.Response.StatusCode = 201;
            return entry;
        }

        private async Task<object> ReadDataAsync(ApiRequest request)
        {
            string container = RouteHelpers.Container(request);
            long objectId = ObjectId(request);
            string? range = request.Headers["Range"];
            long offset;
            int count;
            bool ranged = !String.IsNullOrEmpty(range);
            long size = 0;
            if (ranged)
            {
                size = await _Files.SizeOfAsync(container, objectId, request.CancellationToken).ConfigureAwait(false);
                long first;
                long last;
                ParseRange(range!, size, out first, out last);
                if (first >= size)
                {
                    request.Http.Response.StatusCode = 416;
                    request.Http.Response.Headers.Add("Content-Range", "bytes */" + size.ToString(CultureInfo.InvariantCulture));
                    await request.Http.Response.Send(request.CancellationToken).ConfigureAwait(false);
                    return null!;
                }
                offset = first;
                long wanted = Math.Min(last, size - 1) - first + 1;
                if (wanted > FileSystemApiService.MaxRangeBytes) throw new ArgumentException("A Range read is at most " + FileSystemApiService.MaxRangeBytes.ToString(CultureInfo.InvariantCulture) + " bytes.");
                count = (int)wanted;
            }
            else
            {
                offset = LongQuery(request, "offset") ?? 0;
                long requested = LongQuery(request, "count") ?? FileSystemApiService.MaxRangeBytes;
                if (requested < 0 || requested > FileSystemApiService.MaxRangeBytes)
                    throw new ArgumentException("count must be 0 to " + FileSystemApiService.MaxRangeBytes.ToString(CultureInfo.InvariantCulture) + ".");
                count = (int)requested;
            }

            FileDataRead read = await _Files.ReadDataAsync(container, objectId, offset, count, request.CancellationToken, ShareClient(request)).ConfigureAwait(false);
            HttpResponseBase response = request.Http.Response;
            response.ContentType = Constants.OctetStreamContentType;
            response.Headers.Add(Constants.ObjectIdHeader, read.ObjectId.ToString(CultureInfo.InvariantCulture));
            response.Headers.Add(Constants.FileEofHeader, read.Eof ? "true" : "false");
            response.Headers.Add(Constants.ChangeCounterHeader, read.ChangeCounter.ToString(CultureInfo.InvariantCulture));
            if (read.ETag != null) response.Headers.Add("ETag", read.ETag);
            if (ranged)
            {
                response.StatusCode = 206;
                long end = offset + read.Data.Length - 1;
                response.Headers.Add("Content-Range", "bytes " + offset.ToString(CultureInfo.InvariantCulture) + "-" + end.ToString(CultureInfo.InvariantCulture) + "/" + read.SizeBytes.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                response.StatusCode = 200;
            }
            await response.Send(read.Data, request.CancellationToken).ConfigureAwait(false);
            return null!;
        }

        private async Task<object> WriteDataAsync(ApiRequest request)
        {
            long offset = LongQuery(request, "offset") ?? throw new ArgumentException("The 'offset' query parameter is required.");
            bool stable = true;
            string? stableText = RouteHelpers.OptionalQuery(request, "stable");
            if (stableText != null)
            {
                if (!Boolean.TryParse(stableText, out stable)) throw new ArgumentException("stable must be true or false.");
            }
            byte[] body = request.Http.Request.DataAsBytes ?? Array.Empty<byte>();
            FileWriteResult result = await _Files.WriteDataAsync(RouteHelpers.Container(request), ObjectId(request), offset, body, stable, request.Headers["If-Match"], request.CancellationToken, ShareClient(request)).ConfigureAwait(false);
            request.Http.Response.Headers.Add(Constants.WriteVerifierHeader, result.WriteVerifier);
            return result;
        }

        private async Task<object> CommitAsync(ApiRequest request)
        {
            return await _Files.CommitAsync(RouteHelpers.Container(request), ObjectId(request), request.CancellationToken).ConfigureAwait(false);
        }

        // Null for a caller that checks share modes itself, empty for one that names no client.
        private static string? ShareClient(ApiRequest request)
        {
            string? client = request.Headers[Constants.FileClientHeader];
            if (String.IsNullOrEmpty(client)) return String.Empty;
            return client == Constants.FileClientEnforced ? null : client;
        }

        private static T Body<T>(ApiRequest request) where T : class
        {
            return request.GetData<T>() ?? throw new ArgumentException("A JSON request body is required.");
        }

        private static long ObjectId(ApiRequest request)
        {
            return FileSystemApiService.ParseObjectRef(request.Parameters["id"]);
        }

        private static string Parameter(ApiRequest request, string name)
        {
            string? value = request.Parameters[name];
            if (String.IsNullOrEmpty(value)) throw new ArgumentException(name + " is required.");
            return Uri.UnescapeDataString(value);
        }

        // A query value as octets (percent escapes undone byte by byte), as keys travel.
        private static string? QueryText(ApiRequest request, string name)
        {
            string? raw = RequestKeys.RawQueryValue(request.Http.Request.Query?.Querystring, name);
            return raw == null ? null : RequestKeys.PercentDecodeKey(raw, true);
        }

        private static string? Base64Query(ApiRequest request, string name)
        {
            string? raw = RequestKeys.RawQueryValue(request.Http.Request.Query?.Querystring, name);
            if (raw == null) return null;
            byte[] text = RequestKeys.PercentDecode(raw, false);
            return RequestKeys.FromBase64(System.Text.Encoding.ASCII.GetString(text), name);
        }

        private static long? LongQuery(ApiRequest request, string name)
        {
            string? value = RouteHelpers.OptionalQuery(request, name);
            if (value == null) return null;
            if (!Int64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed)) throw new ArgumentException(name + " must be a whole number, zero or greater.");
            return parsed;
        }

        private static void ParseRange(string range, long size, out long first, out long last)
        {
            string value = range.Trim();
            if (!value.StartsWith(_BytesUnit, StringComparison.OrdinalIgnoreCase) || value.IndexOf(',') >= 0)
                throw new ArgumentException("Range must be one range in bytes, such as bytes=0-1023.");
            string spec = value.Substring(_BytesUnit.Length);
            int dash = spec.IndexOf('-');
            if (dash < 0) throw new ArgumentException("Range must be one range in bytes, such as bytes=0-1023.");
            string left = spec.Substring(0, dash).Trim();
            string right = spec.Substring(dash + 1).Trim();
            if (left.Length == 0)
            {
                // A suffix: the last N bytes.
                if (!Int64.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out long suffix) || suffix <= 0) throw new ArgumentException("Range has a malformed suffix length.");
                first = Math.Max(0, size - suffix);
                last = size - 1;
                return;
            }
            if (!Int64.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out first)) throw new ArgumentException("Range has a malformed first byte.");
            if (right.Length == 0)
            {
                last = Math.Max(first, size - 1);
                return;
            }
            if (!Int64.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out last) || last < first) throw new ArgumentException("Range has a malformed last byte.");
        }

        #endregion
    }
}
