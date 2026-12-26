namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Models;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// OpenAPI tag and component schemas of the node filesystem API (FP6, <see cref="FileSystemRoutes"/>).
    /// </summary>
    public static class FileSystemOpenApi
    {
        #region Public-Members

        /// <summary>
        /// Tag of the filesystem routes.
        /// </summary>
        public const string Tag = "Files";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the tag and schemas.
        /// </summary>
        /// <param name="api">OpenAPI settings.</param>
        public static void Register(OpenApiSettings api)
        {
            ArgumentNullException.ThrowIfNull(api);
            api.Tags.Add(new OpenApiTag { Name = Tag, Description = "Node filesystem API: paths, folders, names, attributes, byte ranges, and commits over the same objects the other protocols serve (FILE_PROTOCOLS_PLAN.md FP6)" });
            if (api.Schemas == null) api.Schemas = new Dictionary<string, OpenApiSchemaMetadata>();
            Dictionary<string, OpenApiSchemaMetadata> s = api.Schemas;

            object attributes = new { Mode = "0644", Uid = 1000, Gid = 1000, BirthUtc = "2026-12-01T10:00:00Z", ModifiedUtc = "2026-12-01T10:05:00Z", ChangedUtc = "2026-12-01T10:05:00Z", AccessedUtc = "2026-12-01T10:05:00Z", LinkCount = 1, ChangeCounter = 7 };
            object file = new { ObjectId = 4711, ContainerName = "photos", Kind = "File", SizeBytes = 1048576, ContentType = "image/jpeg", ETag = "\"c-7\"", VersionId = "null", FileAttributes = attributes, SymlinkTarget = (string?)null, ValueType = (string?)null };
            object entry = new { Name = "q1.csv", NameBase64 = (string?)null, Path = "reports/2026/q1.csv", ObjectId = 4711, Kind = "File", Attributes = (object?)null };

            AdminOpenApi.Add(s, typeof(FileObject), "An object's attributes (GET /fs/objects/{id}).", file);
            AdminOpenApi.Add(s, typeof(FileEntry), "A name in a folder.", entry);
            AdminOpenApi.Add(s, typeof(FileEntryAttributes), "An entry's attributes when includeAttributes is true.", null);
            AdminOpenApi.Add(s, typeof(FileResolution), "A resolved path (GET /fs/resolve).", new { Path = "reports/2026/q1.csv", ParentId = 4700, Name = "q1.csv", Object = file });
            AdminOpenApi.Add(s, typeof(EnumerationResult<FileEntry>), "A page of a folder's names.", new { Success = true, MaxResults = 100, Skip = 0, ContinuationToken = "cTEuY3N2", EndOfResults = false, TotalRecords = 250, RecordsRemaining = 150, Objects = new object[] { entry } }, "FileEntryList");
            AdminOpenApi.Add(s, typeof(FileEntryQuery), "Listing query (POST .../entries/enumerate); every field is optional.", new { MaxResults = 100, ContinuationToken = (string?)null, Prefix = "q", Ordering = "KeyAscending", IncludeAttributes = true });
            AdminOpenApi.Add(s, typeof(FileEntryCreateRequest), "Create a file, folder, link, FIFO, device, or socket.", new { Path = "reports/2026", CreateParents = true, Kind = "Directory", Mode = "0755" });
            AdminOpenApi.Add(s, typeof(FileAttributesUpdate), "Attributes to change; a property left out keeps its value.", new { Mode = "0600", SizeBytes = 0 });
            AdminOpenApi.Add(s, typeof(FileRenameRequest), "Rename or move a name.", new { SourcePath = "reports/2026/q1.csv", TargetPath = "archive/q1.csv", Replace = false });
            AdminOpenApi.Add(s, typeof(FileRenameResult), "Where a renamed object is now.", new { ObjectId = 4711, ParentId = 4800, Name = "q1.csv", Path = "archive/q1.csv", ReplacedObjectId = (long?)null });
            AdminOpenApi.Add(s, typeof(FileEntryReference), "A file, link, or folder, by path or by folder and name.", new { Path = "reports/2025", ExpectKind = "Directory" });
            AdminOpenApi.Add(s, typeof(FileDeleteRequest), "Files and folders to delete with everything in them.", new { Entries = new object[] { new { Path = "reports/2025", ExpectKind = "Directory" }, new { ParentId = 4700, Name = "q1.csv" } } });
            AdminOpenApi.Add(s, typeof(FileDeleteFailure), "A name a delete left, and why.", new { Path = "reports/2025/open.xlsx", PathBase64 = (string?)null, Error = "ShareModeConflict", Message = "'reports/2025/open.xlsx' is open in another client that does not share deletes." });
            AdminOpenApi.Add(s, typeof(FileDeleteStatus), "How far a delete is (POST /fs/delete, GET /fs/delete/{jobId}).", new { JobId = "job_mz1m2b3c_Hq7Wn4KxR2d", State = "Running", CancelRequested = false, Deleted = 18500, Failed = 0, Failures = new object[0], Error = (string?)null, CreatedUtc = "2026-12-26T10:00:00.000000Z", CompletedUtc = (string?)null });
            AdminOpenApi.Add(s, typeof(FileZipRequest), "Files and folders to read as one zip archive.", new { Entries = new object[] { new { Path = "reports/2026" } } });
            AdminOpenApi.Add(s, typeof(FileLinkRequest), "Give a file another name.", new { ObjectId = 4711, TargetPath = "latest.csv" });
            AdminOpenApi.Add(s, typeof(FileWriteResult), "A write (PUT /fs/objects/{id}/data).", new { ObjectId = 4711, Offset = 0, BytesWritten = 4096, SizeBytes = 1048576, Committed = false, WriteVerifier = "node-a-1765000000", ChangeCounter = 7, VersionId = "null" });
            AdminOpenApi.Add(s, typeof(FileCommitResponse), "A commit (POST /fs/objects/{id}/commit).", new { ObjectId = 4711, Committed = true, WriteVerifier = "node-a-1765000000", ChangeCounter = 8, VersionId = "null", SizeBytes = 1048576 });
            object old = new { NodeId = "9f2c4be01d7a5566b3a90c1d22e84f170003", Name = "q1.csv", NameBase64 = (string?)null, Path = "reports/2026/q1.csv", Kind = "File", ObjectId = 4711, Attributes = new { SizeBytes = 1048576, SymlinkTarget = (string?)null, ValueType = (string?)null, Mode = "0644", Uid = 1000, Gid = 1000, ModifiedUtc = "2026-12-01T10:05:00Z", LinkCount = 1 } };
            AdminOpenApi.Add(s, typeof(SnapshotFile), "A file or folder as a snapshot holds it (GET /snapshots/{snapshot}/fs/entry).", old);
            AdminOpenApi.Add(s, typeof(SnapshotFileList), "A page of a folder of a snapshot (GET /snapshots/{snapshot}/fs/entries).", new { SnapshotId = "snp_mz1m2b3c_Hq7Wn4KxR2d", NodeId = "9f2c4be01d7a5566b3a90c1d22e84f170002", Path = "reports/2026", MaxResults = 100, ContinuationToken = (string?)null, EndOfResults = true, Objects = new object[] { old } });
            AdminOpenApi.Add(s, typeof(FolderSnapshot), "A snapshot that holds a live folder (GET /fs/objects/{id}/snapshots).", new { SnapshotId = "snp_mz1m2b3c_Hq7Wn4KxR2d", Name = "before-migration", AsOfUtc = "2026-12-20T10:00:00.000000Z", ExpiresUtc = (string?)null, Path = "reports/2026" });
            AdminOpenApi.Add(s, typeof(FileStateClientRequest), "A protocol client record (internal).", null);
            AdminOpenApi.Add(s, typeof(FileStateClient), "A registered protocol client (internal).", null);
            AdminOpenApi.Add(s, typeof(FileLockRequest), "A byte-range lock request; Length 0 locks to the end of the file (internal).", null);
            AdminOpenApi.Add(s, typeof(FileLock), "A held byte-range lock (internal).", null);
            AdminOpenApi.Add(s, typeof(FileOpenRequest), "An open with share modes (internal).", null);
            AdminOpenApi.Add(s, typeof(FileOpen), "A recorded open (internal).", null);
            AdminOpenApi.Add(s, typeof(FileGrantRequest), "A delegation request (internal).", null);
            AdminOpenApi.Add(s, typeof(FileGrant), "A granted delegation (internal).", null);
            AdminOpenApi.Add(s, typeof(FileStateInstanceRequest), "Registration of a server outside the cluster (internal).", null);
            AdminOpenApi.Add(s, typeof(FileStateGrace), "The NFS grace period (internal).", null);
            AdminOpenApi.Add(s, typeof(FileStateInstance), "A registered server outside the cluster (internal).", null);
            AdminOpenApi.Add(s, typeof(FileStateRange), "A byte range of a lock (internal).", null);
            AdminOpenApi.Add(s, typeof(FileNfsLockOwner), "The owner of an NFS or NLM lock (internal).", null);
            AdminOpenApi.Add(s, typeof(FileNfsStateRequest), "An operation on the NFS state (internal).", null);
            AdminOpenApi.Add(s, typeof(FileNfsStateResult), "Answer to an operation on the NFS state (internal).", null);
            AdminOpenApi.Add(s, typeof(FileSmbOpen), "An SMB open (internal).", null);
            AdminOpenApi.Add(s, typeof(FileSmbLock), "An SMB lock (internal).", null);
            AdminOpenApi.Add(s, typeof(FileSmbStateRequest), "An operation on the SMB state of a file (internal).", null);
            AdminOpenApi.Add(s, typeof(FileSmbStateResult), "Answer to an operation on the SMB state of a file (internal).", null);
        }

        /// <summary>
        /// Request body of <c>PUT /fs/objects/{id}/data</c>: raw bytes.
        /// </summary>
        /// <returns>Body metadata.</returns>
        public static OpenApiRequestBodyMetadata DataBody()
        {
            OpenApiRequestBodyMetadata body = new OpenApiRequestBodyMetadata
            {
                Description = "The bytes to write, raw (not base64)",
                Required = true,
                Content = new Dictionary<string, OpenApiMediaTypeMetadata>()
            };
            body.Content[Constants.OctetStreamContentType] = new OpenApiMediaTypeMetadata { Schema = Binary() };
            return body;
        }

        /// <summary>
        /// The response of the zip route.
        /// </summary>
        /// <param name="contentType">Content type.</param>
        /// <returns>Response.</returns>
        public static OpenApiResponseMetadata ZipResponse(string contentType)
        {
            OpenApiResponseMetadata response = new OpenApiResponseMetadata
            {
                Description = "The archive",
                Content = new Dictionary<string, OpenApiMediaTypeMetadata>(),
                Headers = new Dictionary<string, OpenApiHeaderMetadata>()
            };
            response.Content[contentType] = new OpenApiMediaTypeMetadata { Schema = Binary() };
            response.Headers["Content-Disposition"] = Header("attachment, with a file name: of the one entry, or of the container");
            return response;
        }

        /// <summary>
        /// A raw byte response of <c>GET /fs/objects/{id}/data</c>.
        /// </summary>
        /// <param name="description">Description.</param>
        /// <returns>Response metadata.</returns>
        public static OpenApiResponseMetadata DataResponse(string description)
        {
            OpenApiResponseMetadata response = new OpenApiResponseMetadata
            {
                Description = description,
                Content = new Dictionary<string, OpenApiMediaTypeMetadata>(),
                Headers = new Dictionary<string, OpenApiHeaderMetadata>()
            };
            response.Content[Constants.OctetStreamContentType] = new OpenApiMediaTypeMetadata { Schema = Binary() };
            response.Headers[Constants.FileEofHeader] = Header("true when the read reached the end of the file");
            response.Headers[Constants.ChangeCounterHeader] = Header("The committed content's change counter");
            response.Headers[Constants.ObjectIdHeader] = Header("The object ID");
            response.Headers["ETag"] = Header("The committed content's ETag");
            return response;
        }

        #endregion

        #region Private-Methods

        private static OpenApiSchemaMetadata Binary()
        {
            return new OpenApiSchemaMetadata { Type = "string", Format = "binary" };
        }

        private static OpenApiHeaderMetadata Header(string description)
        {
            return new OpenApiHeaderMetadata { Description = description, Schema = new OpenApiSchemaMetadata { Type = "string" } };
        }

        #endregion
    }
}
