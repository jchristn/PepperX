namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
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
    /// Container snapshot, rollback, restore, clone, and schedule routes (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN4 to SN7). A snapshot
    /// is addressed by its name or its <c>snp_</c> identifier under the container it was taken of; it outlives the container,
    /// so the container-scoped routes still find it by the name the container had. <c>/v1.0/snapshots</c> lists every
    /// container's.
    /// </summary>
    public sealed class SnapshotRoutes
    {
        #region Private-Members

        private const string Tag = "Snapshots";
        private const string SnapshotParameterText = "Snapshot name or identifier (snp_...)";
        private readonly SnapshotService _Snapshots;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="snapshots">Snapshot service.</param>
        /// <exception cref="ArgumentNullException"><paramref name="snapshots"/> is null.</exception>
        public SnapshotRoutes(SnapshotService snapshots)
        {
            _Snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the Snapshots tag and the component schemas the routes name. Called with the other OpenAPI registrations,
        /// whether or not the node has a metadata database, so the document is the same on every node.
        /// </summary>
        /// <param name="api">OpenAPI settings.</param>
        /// <exception cref="ArgumentNullException"><paramref name="api"/> is null.</exception>
        public static void RegisterOpenApi(OpenApiSettings api)
        {
            if (api == null) throw new ArgumentNullException(nameof(api));
            api.Tags.Add(new OpenApiTag { Name = Tag, Description = "Container snapshots, rollback, restore, clones, and snapshot schedules" });
            if (api.Schemas == null) api.Schemas = new Dictionary<string, OpenApiSchemaMetadata>();
            Dictionary<string, OpenApiSchemaMetadata> s = api.Schemas;
            var snapshot = new
            {
                Id = "snp_mz1m2b3c_Hq7Wn4KxR2d",
                ContainerId = "ctr_mz1m1a1b_Re1Po2Rt3Ss",
                ContainerName = "orders",
                Name = "before-migration",
                State = "Ready",
                Kind = "Manual",
                AsOfUtc = "2026-12-20T10:00:00.000000Z",
                CompletedUtc = "2026-12-20T10:00:00.120000Z",
                ExpiresUtc = "2026-12-27T10:00:00.000000Z",
                ObjectCount = 1520,
                VersionCount = 0,
                TotalBytes = 48230400L,
                ExclusiveBytes = 0L,
                CaptureStallMs = 3.2
            };
            var clone = new
            {
                ContainerId = "ctr_mz1m3a1b_Cl1On2Ee3Rr",
                ContainerName = "orders-dev",
                SourceContainerName = "orders",
                SourceSnapshotId = "snp_mz1m2b3c_Hq7Wn4KxR2d",
                SourceSnapshotName = "before-migration",
                ImplicitSnapshot = false,
                State = "Copying",
                TotalObjects = 1520,
                CopiedObjects = 600,
                CopiedBytes = 19000000L,
                PercentComplete = 39.47
            };
            var schedule = new { Id = "sch_mz1m2c4d_Lp8Vb3NzQ5e", ContainerName = "orders", Name = "nightly", Cron = "0 2 * * *", KeepDaily = 7, Enabled = true, NextRunUtc = "2026-12-21T02:00:00Z" };

            AdminOpenApi.Add(s, typeof(Snapshot), "A container snapshot: a read-only view of the container at AsOfUtc. ExclusiveBytes is what deleting it would free, refreshed every Snapshots.ExclusiveBytesIntervalSeconds (null until first computed).", snapshot);
            AdminOpenApi.Add(s, typeof(EnumerationResult<Snapshot>), "A page of snapshots, newest first.", null, "SnapshotList");
            AdminOpenApi.Add(s, typeof(SnapshotCreateRequest), "A snapshot request. Every field is optional: Name defaults to snap-yyyyMMdd-HHmmss-fff; give RetentionDays (0 keeps it until deleted, the default) or ExpiresUtc, not both.", new { Name = "before-migration", Description = "Before the schema migration", RetentionDays = 7 });
            if (!s.ContainsKey(nameof(BackupObjectRecord)))
                AdminOpenApi.Add(s, typeof(BackupObjectRecord), "The record of an object as a backup or snapshot holds it: key, size, type, labels, tags, expiry, and version (no payload).", new { ContainerName = "orders", Key = "2026/a.txt", ValueType = "String", SizeBytes = 5, ContentType = "text/plain", Version = 3, VersionId = "null", State = "Active", IsDeleteMarker = false });
            AdminOpenApi.Add(s, typeof(EnumerationResult<BackupObjectRecord>), "A page of a snapshot's object records in key order (newest version first within a key when versions are included).", null, "SnapshotObjectList");
            AdminOpenApi.Add(s, typeof(SnapshotRollbackRequest), "A rollback request. PreserveCurrent (default true) takes a safety snapshot first, named SafetySnapshotName or a generated name.", new { PreserveCurrent = true, SafetySnapshotName = "pre-rollback" });
            AdminOpenApi.Add(s, typeof(SnapshotRollbackResult), "The result of a rollback: keys restored, deleted, and left unchanged, and the safety snapshot taken first. The response is 200 even when some keys failed: check Succeeded (Failed is 0); Warnings lists the first 100 failures.", new { ContainerName = "orders", SnapshotId = "snp_mz1m2b3c_Hq7Wn4KxR2d", SafetySnapshotId = "snp_mz1m2e6f_Sa1Fe2Ty3Zz", SafetySnapshotName = "pre-rollback", KeysRestored = 12, KeysDeleted = 3, KeysUnchanged = 1505, ExpiredSkipped = 0, Failed = 0, Succeeded = true, Warnings = new string[0], DurationMs = 84.5 });
            AdminOpenApi.Add(s, typeof(SnapshotRestoreRequest), "A selective restore: Keys or KeysBase64 (at most 1000 per call together), or Prefix, or All true for every object (one of them is required); into the container or TargetContainer (created when missing). Overwrite false skips keys that exist.", new { Keys = new string[] { "2026/a.txt" }, TargetContainer = "orders-restored", Overwrite = true });
            AdminOpenApi.Add(s, typeof(SnapshotRestoreResult), "The result of a selective restore. The response is 200 even when some keys failed: check Succeeded (Failed is 0); Warnings lists the first 100 failures.", new { SnapshotId = "snp_mz1m2b3c_Hq7Wn4KxR2d", TargetContainer = "orders-restored", KeysRestored = 1, BytesRestored = 5L, NotFound = 0, Skipped = 0, ExpiredSkipped = 0, Failed = 0, Succeeded = true, Warnings = new string[0], DurationMs = 6.1 });
            AdminOpenApi.Add(s, typeof(CloneCreateRequest), "A clone request. Name (the new container) is required. KeepSnapshot keeps the implicit snapshot of a clone of the live container (a clone of a named snapshot never deletes it, so KeepSnapshot is ignored there); Wait returns once the copy finishes: 201 when Ready, 409 CloneFailed when it failed.", new { Name = "orders-dev", KeepSnapshot = false, Wait = false });
            AdminOpenApi.Add(s, typeof(CloneRecord), "The record of a container made by a clone: its source, state (Copying, Ready, Failed), and progress.", clone);
            AdminOpenApi.Add(s, typeof(ContainerSnapshotSpace), "How a container's space divides between live data, bytes only its snapshots hold, and bytes its snapshots share with live data.", new { ContainerName = "orders", LiveBytes = 48230400L, SnapshotExclusiveBytes = 1048576L, SharedBytes = 47000000L, SnapshotCount = 3 });
            AdminOpenApi.Add(s, typeof(ContainerLineage), "A container's lineage: the clone it was made by, if any, and the clones made from it, newest first.", new { ContainerName = "orders", ClonedFrom = (object?)null, Clones = new object[] { clone } });
            AdminOpenApi.Add(s, typeof(SnapshotSchedulePreview), "What a schedule's next run would keep and delete, and the least that frees.", new { Kept = 7, Deleted = 1, FreedBytes = 1048576, Snapshots = Array.Empty<object>() });
            AdminOpenApi.Add(s, typeof(SnapshotSchedule), "A snapshot schedule, with its next and last run.", schedule);
            AdminOpenApi.Add(s, typeof(EnumerationResult<SnapshotSchedule>), "A page of a container's snapshot schedules in name order.", null, "SnapshotScheduleList");
            AdminOpenApi.Add(s, typeof(SnapshotListRequest), "A snapshot list query. Every field is optional; Container and Containers apply to the node-wide list only.", new { MaxResults = 100, Skip = 0, Kind = "Manual", Containers = new string[] { "orders", "invoices" } });
            AdminOpenApi.Add(s, typeof(SnapshotObjectListRequest), "A snapshot object list query. Every field is optional.", new { MaxResults = 100, Prefix = "2026/", IncludeVersions = false });
            AdminOpenApi.Add(s, typeof(SnapshotScheduleListRequest), "A schedule list query. Every field is optional.", new { MaxResults = 100, Skip = 0 });
            AdminOpenApi.Add(s, typeof(SnapshotScheduleRequest), "A schedule. Cron is required: five UTC fields or @hourly, @daily, @weekly, @monthly. Keep rules are optional, 1 to 10000; leave them all out to keep every snapshot. The path names the schedule (1 to 64 characters); Name may be left out.", new { Cron = "0 2 * * *", KeepDaily = 7, Enabled = true });
        }

        /// <summary>
        /// Register the routes.
        /// </summary>
        /// <param name="server">Web server.</param>
        /// <exception cref="ArgumentNullException"><paramref name="server"/> is null.</exception>
        public void Register(Webserver server)
        {
            if (server == null) throw new ArgumentNullException(nameof(server));
            const string modeNote = "Durable mode keeps snapshots in PostgreSQL by reference; Memory mode copies values into memory, charged against Storage.Memory.MaxMemoryBytes (507 when they do not fit), and loses them on restart.";

            server.Post<SnapshotCreateRequest>("/v1.0/containers/{container}/snapshots", CreateAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Take a snapshot: a read-only view of the container at one instant, holding every object, noncurrent version, and delete marker by reference (no payload is copied). Writers to the container wait at most Snapshots.MaxCaptureStallMs while the instant is fixed. Returns once the snapshot is ready. " + modeNote)
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("SnapshotCreateRequest", "Name (1 to 128 letters, digits, '.', '_', '-'; case-sensitive; default snap-yyyyMMdd-HHmmss-fff), Description, and either RetentionDays (0 to 36500; 0 keeps it until deleted) or ExpiresUtc (all optional)"))
                .WithResponse(201, DataTypeOpenApi.Json("Ready snapshot", "Snapshot"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid name or expiry (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("Name taken by a snapshot that is not Failed (Conflict; a Failed one gives its name up), Snapshots.MaxPerContainer reached (SnapshotLimitReached), snapshots disabled (SnapshotsDisabled), a live node runs an older PepperX (ClusterUpgradeRequired), or no metadata database (NotSupportedInMode)"))
                .WithResponse(503, DataTypeOpenApi.Error("Writers did not pause within Snapshots.MaxCaptureStallMs in any of Snapshots.CaptureAttempts attempts (CaptureTimeout); retry after Retry-After seconds")));

            server.Get("/v1.0/containers/{container}/snapshots", ListAsync, openApi => openApi
                .WithTag(Tag).WithDescription("List the container's snapshots, newest first, including those of a deleted container that had this name.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (default 100; more than 1000 is read as 1000)", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip", false))
                .WithParameter(OpenApiParameterMetadata.Query("kind", "Only this kind: Manual, Scheduled, Implicit, or Safety", false))
                .WithResponse(200, DataTypeOpenApi.Json("Paginated snapshots", "SnapshotList"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid paging or kind (BadRequest)")));

            server.Get("/v1.0/containers/{container}/snapshots/{snapshot}", ReadAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Read a snapshot: its state, instant (AsOfUtc), counts, capture stall, expiry, and exclusive bytes (what deleting it would free, refreshed every Snapshots.ExclusiveBytesIntervalSeconds).")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", SnapshotParameterText))
                .WithResponse(200, DataTypeOpenApi.Json("Snapshot", "Snapshot"))
                .WithResponse(404, DataTypeOpenApi.Error("No such snapshot (SnapshotNotFound)")));

            server.Delete("/v1.0/containers/{container}/snapshots/{snapshot}", DeleteAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Delete a snapshot. Payloads only it held are reclaimed. A name means the live container's snapshot; one of an earlier container of that name is deleted by its identifier.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", SnapshotParameterText))
                .WithResponse(204, OpenApiResponseMetadata.Create("Deleted"))
                .WithResponse(404, DataTypeOpenApi.Error("No such snapshot (SnapshotNotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("A clone is still copying from it (CloneInProgress), or the container is deleted and several of that name had a snapshot of this name (Conflict)")));

            server.Get("/v1.0/containers/{container}/snapshots/{snapshot}/objects", ListObjectsAsync, openApi => openApi
                .WithTag(Tag).WithDescription("List the snapshot's objects in key order, as records (key, size, type, labels, tags, expiry, version). Objects whose absolute expiry has passed by now are left out.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", SnapshotParameterText))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (default 100; more than 1000 is read as 1000)", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip", false))
                .WithParameter(OpenApiParameterMetadata.Query("prefix", "Only keys with this prefix", false))
                .WithParameter(OpenApiParameterMetadata.Query("includeVersions", "true to list noncurrent versions and delete markers too", false))
                .WithResponse(200, DataTypeOpenApi.Json("Paginated object records", "SnapshotObjectList"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid paging, or a continuation token this listing did not return (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("No such snapshot (SnapshotNotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("The snapshot is not ready (SnapshotNotReady)")));

            server.Get("/v1.0/containers/{container}/snapshots/{snapshot}/object", ReadObjectAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Read an object as the snapshot holds it. A string returns its bytes; a structured value its JSON value envelope (application/vnd.pepperx.value+json), paged by offset and count. With versionId, that version. Same headers as a live read, plus x-pepperx-snapshot.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", SnapshotParameterText))
                .WithParameter(OpenApiParameterMetadata.Query("key", ObjectRoutes.KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", ObjectRoutes.KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("versionId", ObjectRoutes.VersionIdParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("offset", "Structured values: members to skip", false))
                .WithParameter(OpenApiParameterMetadata.Query("count", "Structured values: members to return", false))
                .WithResponse(200, DataTypeOpenApi.ObjectReadResponse())
                .WithResponse(404, DataTypeOpenApi.Error("No such snapshot (SnapshotNotFound), or the snapshot does not hold the key (NotFound)"))
                .WithResponse(405, DataTypeOpenApi.Error("versionId names a delete marker (MethodNotAllowed)")));

            server.Head("/v1.0/containers/{container}/snapshots/{snapshot}/object", HeadObjectAsync, openApi => openApi
                .WithTag(Tag).WithDescription("The headers a GET of the snapshot's object would send, with no body: Content-Length, ETag, Last-Modified, x-pepperx-value-type, x-pepperx-version, x-pepperx-snapshot. 404 with no body when the snapshot or key is missing; 405 for a delete marker; any other error (409 SnapshotNotReady, for one) is its status with no body.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", SnapshotParameterText))
                .WithParameter(OpenApiParameterMetadata.Query("key", ObjectRoutes.KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", ObjectRoutes.KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("versionId", ObjectRoutes.VersionIdParameterText, false))
                .WithResponse(200, OpenApiResponseMetadata.Create("Headers only"))
                .WithResponse(404, OpenApiResponseMetadata.Create("No such snapshot or key"))
                .WithResponse(405, OpenApiResponseMetadata.Create("versionId names a delete marker")));

            server.Get("/v1.0/containers/{container}/snapshots/{snapshot}/object/metadata", ReadObjectMetadataAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Read the record of an object in the snapshot (no payload).")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", SnapshotParameterText))
                .WithParameter(OpenApiParameterMetadata.Query("key", ObjectRoutes.KeyParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("keyBase64", ObjectRoutes.KeyBase64ParameterText, false))
                .WithParameter(OpenApiParameterMetadata.Query("versionId", ObjectRoutes.VersionIdParameterText, false))
                .WithResponse(200, DataTypeOpenApi.Json("Object record", "BackupObjectRecord"))
                .WithResponse(404, DataTypeOpenApi.Error("No such snapshot or key")));

            server.Post("/v1.0/containers/{container}/snapshots/{snapshot}/rollback/preview", PreviewRollbackAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Show what a rollback to the snapshot would do now, changing nothing: the rollback result's counts with DryRun true, and in Changes up to 1000 of the keys it would restore or delete (ChangesTruncated says there are more). Writers go on, so a rollback made later can differ.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", "Snapshot name or identifier (snp_...)"))
                .WithResponse(200, DataTypeOpenApi.Json("What a rollback would do", "SnapshotRollbackResult"))
                .WithResponse(400, DataTypeOpenApi.Error("The snapshot was taken of an earlier container with this name (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("No such container or snapshot"))
                .WithResponse(409, DataTypeOpenApi.Error("The snapshot is not ready, or snapshots are disabled")));

            server.Post<SnapshotRollbackRequest>("/v1.0/containers/{container}/snapshots/{snapshot}/rollback", RollbackAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Make the container match the snapshot: keys it holds get its value, keys it does not hold are deleted, unchanged keys are left alone. With PreserveCurrent (default true) a safety snapshot of the container is taken first, so the rollback can be undone by rolling back to it. Writes made while it runs are not held back.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", SnapshotParameterText))
                .WithRequestBody(AdminOpenApi.Body("SnapshotRollbackRequest", "PreserveCurrent (default true), SafetySnapshotName (optional)"))
                .WithResponse(200, DataTypeOpenApi.Json("Rollback result; check Succeeded, as some keys can fail", "SnapshotRollbackResult"))
                .WithResponse(400, DataTypeOpenApi.Error("The snapshot was taken of an earlier container with this name; use restore (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("No such container or snapshot"))
                .WithResponse(409, DataTypeOpenApi.Error("Snapshot not ready (SnapshotNotReady), snapshots disabled (SnapshotsDisabled), SafetySnapshotName taken (Conflict), or a live node runs an older PepperX (ClusterUpgradeRequired)"))
                .WithResponse(503, DataTypeOpenApi.Error("The safety snapshot could not pause writers in time (CaptureTimeout); retry")));

            server.Post<SnapshotRestoreRequest>("/v1.0/containers/{container}/snapshots/{snapshot}/restore", RestoreAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Restore some or all of the snapshot's current objects: Keys or KeysBase64 (at most 1000 per call together), or Prefix, or All true for every object; one of them is required. Into the container or into TargetContainer (created when missing). Overwrite false skips keys that exist. Keys the snapshot does not hold are left alone; to make the container match the snapshot, roll back instead.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", SnapshotParameterText))
                .WithRequestBody(AdminOpenApi.Body("SnapshotRestoreRequest", "Keys, KeysBase64, Prefix, or All (one required); TargetContainer, Overwrite (default true)"))
                .WithResponse(200, DataTypeOpenApi.Json("Restore result; check Succeeded, as some keys can fail", "SnapshotRestoreResult"))
                .WithResponse(400, DataTypeOpenApi.Error("No selector (Keys, KeysBase64, Prefix, or All), more than 1000 keys, or KeysBase64 that is not base64 (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("No such snapshot"))
                .WithResponse(409, DataTypeOpenApi.Error("Snapshot not ready, or snapshots disabled")));

            server.Post<CloneCreateRequest>("/v1.0/containers/{container}/snapshots/{snapshot}/clone", CloneSnapshotAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Create a new container (Name) as an independent full copy of the snapshot. Returns 202 with the clone record (State Copying) at once; poll GET /v1.0/containers/{name}/clone until State is Ready or Failed. With Wait true it answers 201 once the copy is Ready, or 409 CloneFailed (the record in the error's Context) when it failed. Keys written to the new container while it copies are kept. KeepSnapshot is ignored: a named snapshot is never deleted by its clone.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container the snapshot was taken of"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", SnapshotParameterText))
                .WithRequestBody(AdminOpenApi.Body("CloneCreateRequest", "Name (required), Wait"))
                .WithResponse(201, DataTypeOpenApi.Json("Ready clone (Wait true)", "CloneRecord"))
                .WithResponse(202, DataTypeOpenApi.Json("Clone copying", "CloneRecord"))
                .WithResponse(400, DataTypeOpenApi.Error("Name missing or invalid (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("No such snapshot (SnapshotNotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("A container with that name exists (Conflict), the snapshot is not ready (SnapshotNotReady), snapshots disabled (SnapshotsDisabled), or with Wait true the copy failed (CloneFailed)")));

            server.Post<CloneCreateRequest>("/v1.0/containers/{container}/clone", CloneLiveAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Create a new container (Name) as an independent full copy of this container now. An implicit snapshot fixes the instant and is deleted when the copy finishes, unless KeepSnapshot. Returns 202 at once; poll GET /v1.0/containers/{name}/clone until State is Ready or Failed. With Wait true it answers 201 once the copy is Ready, or 409 CloneFailed when it failed.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Source container"))
                .WithRequestBody(AdminOpenApi.Body("CloneCreateRequest", "Name (required), KeepSnapshot, Wait"))
                .WithResponse(201, DataTypeOpenApi.Json("Ready clone (Wait true)", "CloneRecord"))
                .WithResponse(202, DataTypeOpenApi.Json("Clone copying", "CloneRecord"))
                .WithResponse(400, DataTypeOpenApi.Error("Name missing or invalid (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("A container with that name exists (Conflict), snapshots disabled (SnapshotsDisabled), a live node runs an older PepperX (ClusterUpgradeRequired), or with Wait true the copy failed (CloneFailed)"))
                .WithResponse(503, DataTypeOpenApi.Error("The implicit snapshot could not pause writers in time (CaptureTimeout); retry")));

            server.Get("/v1.0/containers/{container}/clone", ReadCloneAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Read the clone record of a container made by a clone: its source, state (Copying, Ready, Failed), and progress.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Clone container"))
                .WithResponse(200, DataTypeOpenApi.Json("Clone record", "CloneRecord"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found, or not a clone (NotFound)")));

            server.Get("/v1.0/containers/{container}/snapshot-space", ReadSpaceAsync, openApi => openApi
                .WithTag(Tag).WithDescription("How the container's space divides: live bytes, bytes only its snapshots hold (deleting every snapshot frees them), and bytes its snapshots share with live data.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithResponse(200, DataTypeOpenApi.Json("Space", "ContainerSnapshotSpace"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Get("/v1.0/containers/{container}/lineage", ReadLineageAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Read the container's lineage: what it was cloned from, and the clones made from it.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithResponse(200, DataTypeOpenApi.Json("Lineage", "ContainerLineage"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Get("/v1.0/containers/{container}/snapshot-schedules", ListSchedulesAsync, openApi => openApi
                .WithTag(Tag).WithDescription("List the container's snapshot schedules by name.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (default 100; more than 1000 is read as 1000)", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip", false))
                .WithResponse(200, DataTypeOpenApi.Json("Paginated schedules", "SnapshotScheduleList"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid paging (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Put<SnapshotScheduleRequest>("/v1.0/containers/{container}/snapshot-schedules/{schedule}", PutScheduleAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Create or replace a schedule. Cron is five UTC fields (minute hour day-of-month month day-of-week) or @hourly, @daily, @weekly, @monthly. KeepLast keeps the newest N; KeepHourly, KeepDaily, and KeepWeekly keep the newest of each of the last N hours, days, and ISO weeks (each 1 to 10000). With no keep rule every snapshot is kept until its own expiry. Answers 201 when it created the schedule, 200 when it replaced one.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("schedule", "Schedule name"))
                .WithRequestBody(AdminOpenApi.Body("SnapshotScheduleRequest", "Cron (required), KeepLast, KeepHourly, KeepDaily, KeepWeekly, Enabled (default true), CreateOnly (default false: replace a schedule of this name)"))
                .WithResponse(409, DataTypeOpenApi.Error("CreateOnly was set and the schedule exists (Conflict)"))
                .WithResponse(200, DataTypeOpenApi.Json("Schedule replaced", "SnapshotSchedule"))
                .WithResponse(201, DataTypeOpenApi.Json("Schedule created", "SnapshotSchedule"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid name, cron, or keep rule, or the body names another schedule (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Post<SnapshotScheduleRequest>("/v1.0/containers/{container}/snapshot-schedules/{schedule}/preview", PreviewScheduleAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Show which of the schedule's snapshots its next run would keep and delete if it were saved with this body, counting the snapshot that run takes. Saves nothing; the schedule need not exist yet. FreedBytes is the least that deleting them frees.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("schedule", "Schedule name"))
                .WithRequestBody(AdminOpenApi.Body("SnapshotScheduleRequest", "As for the PUT"))
                .WithResponse(200, DataTypeOpenApi.Json("Preview", "SnapshotSchedulePreview"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid name, cron, or keep rule, or the body names another schedule (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Get("/v1.0/containers/{container}/snapshot-schedules/{schedule}", ReadScheduleAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Read a schedule, with its next and last run.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("schedule", "Schedule name or identifier (sch_...)"))
                .WithResponse(200, DataTypeOpenApi.Json("Schedule", "SnapshotSchedule"))
                .WithResponse(404, DataTypeOpenApi.Error("No such schedule (NotFound)")));

            server.Delete("/v1.0/containers/{container}/snapshot-schedules/{schedule}", DeleteScheduleAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Delete a schedule. The snapshots it took stay until they expire or are deleted.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("schedule", "Schedule name or identifier (sch_...)"))
                .WithResponse(204, OpenApiResponseMetadata.Create("Deleted"))
                .WithResponse(404, DataTypeOpenApi.Error("No such schedule (NotFound)")));

            server.Post<SnapshotListRequest>("/v1.0/containers/{container}/snapshots/enumerate", EnumerateAsync, openApi => openApi
                .WithTag(Tag).WithDescription("List the container's snapshots as GET .../snapshots does, with the query in a JSON body: MaxResults (more than 1000 is read as 1000), ContinuationToken, Skip, Kind.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("SnapshotListRequest", "MaxResults, ContinuationToken, Skip, Kind (all optional)"))
                .WithResponse(200, DataTypeOpenApi.Json("Paginated snapshots", "SnapshotList"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid paging or token (BadRequest)")));

            server.Post<SnapshotObjectListRequest>("/v1.0/containers/{container}/snapshots/{snapshot}/objects/enumerate", EnumerateObjectsAsync, openApi => openApi
                .WithTag(Tag).WithDescription("List the snapshot's objects as GET .../objects does, with the query in a JSON body: MaxResults (more than 1000 is read as 1000), ContinuationToken, Skip, Prefix, IncludeVersions.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithParameter(OpenApiParameterMetadata.Path("snapshot", SnapshotParameterText))
                .WithRequestBody(AdminOpenApi.Body("SnapshotObjectListRequest", "MaxResults, ContinuationToken, Skip, Prefix, IncludeVersions (all optional)"))
                .WithResponse(200, DataTypeOpenApi.Json("Paginated object records", "SnapshotObjectList"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid paging or token (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("No such snapshot (SnapshotNotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("The snapshot is not ready (SnapshotNotReady)")));

            server.Post<SnapshotScheduleListRequest>("/v1.0/containers/{container}/snapshot-schedules/enumerate", EnumerateSchedulesAsync, openApi => openApi
                .WithTag(Tag).WithDescription("List the container's schedules as GET .../snapshot-schedules does, with the query in a JSON body: MaxResults (more than 1000 is read as 1000), ContinuationToken, Skip.")
                .WithParameter(OpenApiParameterMetadata.Path("container", "Container name"))
                .WithRequestBody(AdminOpenApi.Body("SnapshotScheduleListRequest", "MaxResults, ContinuationToken, Skip (all optional)"))
                .WithResponse(200, DataTypeOpenApi.Json("Paginated schedules", "SnapshotScheduleList"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid paging or token (BadRequest)"))
                .WithResponse(404, DataTypeOpenApi.Error("Container not found (NotFound)")));

            server.Post<SnapshotListRequest>("/v1.0/snapshots/enumerate", EnumerateAllAsync, openApi => openApi
                .WithTag(Tag).WithDescription("List every container's snapshots as GET /v1.0/snapshots does, with the query in a JSON body: MaxResults (more than 1000 is read as 1000), ContinuationToken, Skip, Kind, Container, Containers (at most 1000). The form to use when the container list is too long for a URL.")
                .WithRequestBody(AdminOpenApi.Body("SnapshotListRequest", "MaxResults, ContinuationToken, Skip, Kind, Container, Containers (all optional)"))
                .WithResponse(200, DataTypeOpenApi.Json("Paginated snapshots", "SnapshotList"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid paging, kind, or token, or more than 1000 containers (BadRequest)")));

            server.Get("/v1.0/snapshots", ListAllAsync, openApi => openApi
                .WithTag(Tag).WithDescription("List every container's snapshots, newest first, including those of deleted containers.")
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Maximum results (default 100; more than 1000 is read as 1000)", false))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip", false))
                .WithParameter(OpenApiParameterMetadata.Query("kind", "Only this kind: Manual, Scheduled, Implicit, or Safety", false))
                .WithParameter(OpenApiParameterMetadata.Query("container", "Only those of containers with this name", false))
                .WithParameter(OpenApiParameterMetadata.Query("containers", "Only those of these container names, comma-separated, at most 1000", false))
                .WithResponse(200, DataTypeOpenApi.Json("Paginated snapshots", "SnapshotList"))
                .WithResponse(400, DataTypeOpenApi.Error("Invalid paging or kind, or more than 1000 containers (BadRequest)")));

            server.Get("/v1.0/snapshots/{id}", ReadByIdAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Read a snapshot by identifier.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Snapshot identifier (snp_...)"))
                .WithResponse(200, DataTypeOpenApi.Json("Snapshot", "Snapshot"))
                .WithResponse(404, DataTypeOpenApi.Error("No such snapshot (SnapshotNotFound)")));

            server.Delete("/v1.0/snapshots/{id}", DeleteByIdAsync, openApi => openApi
                .WithTag(Tag).WithDescription("Delete a snapshot by identifier.")
                .WithParameter(OpenApiParameterMetadata.Path("id", "Snapshot identifier (snp_...)"))
                .WithResponse(204, OpenApiResponseMetadata.Create("Deleted"))
                .WithResponse(404, DataTypeOpenApi.Error("No such snapshot (SnapshotNotFound)"))
                .WithResponse(409, DataTypeOpenApi.Error("A clone is still copying from it (CloneInProgress)")));
        }

        #endregion

        #region Private-Methods

        private Task<object> CreateAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                SnapshotCreateRequest body = request.GetData<SnapshotCreateRequest>() ?? new SnapshotCreateRequest();
                Snapshot snapshot = await _Snapshots.CreateAsync(RouteHelpers.Container(request), body, request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 201;
                return snapshot;
            });
        }

        private Task<object> ListAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                SnapshotListRequest list = ListQuery(request);
                return await _Snapshots.ListAsync(RouteHelpers.Container(request), list, null, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> ListAllAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                SnapshotListRequest list = ListQuery(request);
                string? container = RouteHelpers.OptionalQuery(request, "container");
                string? containers = RouteHelpers.OptionalQuery(request, "containers");
                List<string>? names = null;
                if (containers != null)
                {
                    names = ContainerNames(new List<string>(containers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
                }
                return await _Snapshots.ListAsync(container, list, names, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> EnumerateAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                SnapshotListRequest list = request.GetData<SnapshotListRequest>() ?? new SnapshotListRequest();
                list.MaxResults = ClampMaxResults(list.MaxResults);
                CheckSkip(list.Skip);
                return await _Snapshots.ListAsync(RouteHelpers.Container(request), list, null, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> EnumerateAllAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                SnapshotListRequest list = request.GetData<SnapshotListRequest>() ?? new SnapshotListRequest();
                list.MaxResults = ClampMaxResults(list.MaxResults);
                CheckSkip(list.Skip);
                return await _Snapshots.ListAsync(list.Container, list, ContainerNames(list.Containers), request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> EnumerateObjectsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                SnapshotObjectListRequest list = request.GetData<SnapshotObjectListRequest>() ?? new SnapshotObjectListRequest();
                list.MaxResults = ClampMaxResults(list.MaxResults);
                CheckSkip(list.Skip);
                return await _Snapshots.ListObjectsAsync(RouteHelpers.Container(request), SnapshotName(request), list, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> EnumerateSchedulesAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                SnapshotScheduleListRequest list = request.GetData<SnapshotScheduleListRequest>() ?? new SnapshotScheduleListRequest();
                CheckSkip(list.Skip);
                return await _Snapshots.ListSchedulesAsync(RouteHelpers.Container(request), ClampMaxResults(list.MaxResults), list.ContinuationToken, list.Skip, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> ReadAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Snapshots.ReadAsync(RouteHelpers.Container(request), SnapshotName(request), request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> ReadByIdAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Snapshots.ReadByIdAsync(Required(request, "id", "Snapshot identifier"), request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> DeleteAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                await _Snapshots.DeleteAsync(RouteHelpers.Container(request), SnapshotName(request), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            });
        }

        private Task<object> DeleteByIdAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                await _Snapshots.DeleteByIdAsync(Required(request, "id", "Snapshot identifier"), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            });
        }

        private Task<object> ListObjectsAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                SnapshotObjectListRequest list = new SnapshotObjectListRequest
                {
                    MaxResults = MaxResultsQuery(request),
                    ContinuationToken = RouteHelpers.OptionalQuery(request, "continuationToken"),
                    Skip = IntQuery(request, "skip", 0, 0, Int32.MaxValue),
                    Prefix = RouteHelpers.OptionalQuery(request, "prefix"),
                    IncludeVersions = RouteHelpers.BoolQuery(request, "includeVersions")
                };
                return await _Snapshots.ListObjectsAsync(RouteHelpers.Container(request), SnapshotName(request), list, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> ReadObjectMetadataAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                (Snapshot _, BackupObjectRecord record) = await _Snapshots.ReadObjectAsync(RouteHelpers.Container(request), SnapshotName(request), RouteHelpers.Key(request), RouteHelpers.VersionId(request), request.CancellationToken).ConfigureAwait(false);
                return record;
            });
        }

        private Task<object> ReadObjectAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                string? versionId = RouteHelpers.VersionId(request);
                (Snapshot snapshot, BackupObjectRecord record) = await _Snapshots.ReadObjectAsync(container, SnapshotName(request), key, versionId, request.CancellationToken).ConfigureAwait(false);
                HttpResponseBase response = request.Http.Response;
                response.Headers.Add(SnapshotHeader, snapshot.Id);
                if (record.IsDeleteMarker)
                {
                    response.Headers.Add("x-pepperx-delete-marker", "true");
                    response.StatusCode = 405;
                    return new ApiErrorResponse(ApiErrorEnum.MethodNotAllowed, "Version '" + versionId + "' of key '" + key + "' is a delete marker, which has no content.", 405);
                }

                S3Preconditions conditions = S3Preconditions.FromHeaders(request.Http.Request.Headers);
                ObjectRoutes.ParseRange(request, out long? rangeOffset, out long? rangeCount);
                if (record.ValueType != ValueTypeEnum.String)
                {
                    long offset = ObjectRoutes.MemberQuery(request, "offset") ?? 0;
                    long? count = ObjectRoutes.MemberQuery(request, "count");
                    StructuredValueRead value = await _Snapshots.RenderValueAsync(record, offset, count, request.CancellationToken).ConfigureAwait(false);
                    if (!String.IsNullOrEmpty(record.VersionId)) response.Headers.Add(ObjectVersions.VersionIdHeader, record.VersionId);
                    return await ObjectRoutes.SendEnvelopeAsync(request, value, rangeOffset, rangeCount, record.CreatedUtc, conditions).ConfigureAwait(false);
                }

                if (rangeOffset.HasValue)
                {
                    long left = Math.Max(0, record.SizeBytes - rangeOffset.Value);
                    rangeCount = Math.Min(rangeCount ?? left, left);
                }
                bool isPastEnd = rangeCount == 0;
                await using (ObjectReadHandle handle = await _Snapshots.OpenStringAsync(record, isPastEnd ? null : rangeOffset, isPastEnd ? null : rangeCount, request.CancellationToken).ConfigureAwait(false))
                {
                    string etag = RestConditionalRead.Etag(record.Etag, record.Md5, record.Sha256);
                    if (RestConditionalRead.NotModified(conditions, etag, record.CreatedUtc))
                    {
                        return await RestConditionalRead.SendNotModifiedAsync(request, etag, record.CreatedUtc).ConfigureAwait(false);
                    }
                    RestConditionalRead.AddValidators(response, etag, record.CreatedUtc);
                    response.Headers.Add(Constants.ValueTypeHeader, ValueTypeEnum.String.ToString());
                    response.Headers.Add(Constants.VersionHeader, record.Version.ToString(CultureInfo.InvariantCulture));
                    response.ContentType = record.ContentType ?? Constants.OctetStreamContentType;
                    response.Headers.Add(Constants.Sha256Header, record.Sha256);
                    if (!String.IsNullOrEmpty(record.VersionId)) response.Headers.Add(ObjectVersions.VersionIdHeader, record.VersionId);
                    if (!String.IsNullOrEmpty(record.Md5)) response.Headers.Add(Constants.Md5Header, record.Md5);
                    if (record.ExpiresUtc.HasValue) response.Headers.Add(Constants.ExpiresUtcHeader, RouteHelpers.FormatExpiry(record.ExpiresUtc.Value));
                    ObjectAttributeFields.AddHeaders(response, record.Attributes);
                    if (isPastEnd)
                    {
                        response.StatusCode = 416;
                        response.Headers.Add("Content-Range", "bytes */" + record.SizeBytes);
                        await response.Send(request.CancellationToken).ConfigureAwait(false);
                        return null!;
                    }
                    response.StatusCode = rangeOffset.HasValue ? 206 : 200;
                    if (rangeOffset.HasValue) response.Headers.Add("Content-Range", "bytes " + rangeOffset.Value + "-" + (rangeOffset.Value + rangeCount!.Value - 1) + "/" + record.SizeBytes);
                    await response.Send(handle.Payload.Length, handle.Payload, request.CancellationToken).ConfigureAwait(false);
                    return null!;
                }
            });
        }

        private Task<object> HeadObjectAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                string key = RouteHelpers.Key(request);
                string? versionId = RouteHelpers.VersionId(request);
                HttpResponseBase response = request.Http.Response;
                Snapshot snapshot;
                BackupObjectRecord record;
                try
                {
                    (snapshot, record) = await _Snapshots.ReadObjectAsync(container, SnapshotName(request), key, versionId, request.CancellationToken).ConfigureAwait(false);
                }
                catch (PepperXException ex)
                {
                    // A HEAD has no body to carry an error, as on the live object route: the status alone (404 for a missing
                    // snapshot or key, 409 for a snapshot that is not ready, and so on).
                    response.StatusCode = ex.StatusCode;
                    return null!;
                }

                response.Headers.Add(SnapshotHeader, snapshot.Id);
                if (!String.IsNullOrEmpty(record.VersionId)) response.Headers.Add(ObjectVersions.VersionIdHeader, record.VersionId);
                if (record.IsDeleteMarker)
                {
                    response.Headers.Add(ObjectVersions.DeleteMarkerHeader, "true");
                    response.StatusCode = 405;
                    return null!;
                }

                // The Content-Length and ETag a GET would send: the rendered envelope's for a structured value.
                StructuredValueRead? value = null;
                string etag;
                if (record.ValueType != ValueTypeEnum.String)
                {
                    value = await _Snapshots.RenderValueAsync(record, 0, null, request.CancellationToken).ConfigureAwait(false);
                    etag = value?.Body != null ? (value.Md5 ?? String.Empty) : String.Empty;
                }
                else
                {
                    etag = RestConditionalRead.Etag(record.Etag, record.Md5, record.Sha256);
                }

                S3Preconditions conditions = S3Preconditions.FromHeaders(request.Http.Request.Headers);
                bool notModified;
                try
                {
                    notModified = RestConditionalRead.NotModified(conditions, etag, record.CreatedUtc);
                }
                catch (PepperXException failed) when (failed.ErrorType == ApiErrorEnum.PreconditionFailed)
                {
                    return await RestConditionalRead.SendHeadFailedAsync(request, failed).ConfigureAwait(false);
                }
                if (notModified) return await RestConditionalRead.SendNotModifiedAsync(request, etag, record.CreatedUtc).ConfigureAwait(false);
                RestConditionalRead.AddValidators(response, etag, record.CreatedUtc);
                response.Headers.Add(Constants.ValueTypeHeader, record.ValueType.ToString());
                response.Headers.Add(Constants.VersionHeader, record.Version.ToString(CultureInfo.InvariantCulture));
                if (record.ExpiresUtc.HasValue) response.Headers.Add(Constants.ExpiresUtcHeader, RouteHelpers.FormatExpiry(record.ExpiresUtc.Value));
                response.StatusCode = 200;
                if (record.ValueType != ValueTypeEnum.String)
                {
                    response.ContentType = Constants.ValueEnvelopeContentType;
                    await response.Send(value?.Body != null ? value.Body.LongLength : 0, request.CancellationToken).ConfigureAwait(false);
                    return null!;
                }

                response.ContentType = record.ContentType ?? Constants.OctetStreamContentType;
                response.Headers.Add(Constants.Sha256Header, record.Sha256);
                if (!String.IsNullOrEmpty(record.Md5)) response.Headers.Add(Constants.Md5Header, record.Md5);
                ObjectAttributeFields.AddHeaders(response, record.Attributes);
                await response.Send(record.SizeBytes, request.CancellationToken).ConfigureAwait(false);
                return null!;
            });
        }

                private Task<object> PreviewRollbackAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Snapshots.PreviewRollbackAsync(RouteHelpers.Container(request), SnapshotName(request), request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> RollbackAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                SnapshotRollbackRequest body = request.GetData<SnapshotRollbackRequest>() ?? new SnapshotRollbackRequest();
                return await _Snapshots.RollbackAsync(RouteHelpers.Container(request), SnapshotName(request), body, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> RestoreAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                SnapshotRestoreRequest body = request.GetData<SnapshotRestoreRequest>() ?? new SnapshotRestoreRequest();
                if (body.Keys != null && body.Keys.Count > 1000) throw new ArgumentException("Keys and KeysBase64 together name at most 1000 keys per call.");
                return await _Snapshots.RestoreAsync(RouteHelpers.Container(request), SnapshotName(request), body, request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> CloneSnapshotAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                CloneCreateRequest body = request.GetData<CloneCreateRequest>() ?? new CloneCreateRequest();
                CloneRecord clone = await _Snapshots.CloneAsync(RouteHelpers.Container(request), SnapshotName(request), body, request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = clone.State == CloneStateEnum.Copying ? 202 : 201;
                return clone;
            });
        }

        private Task<object> CloneLiveAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                CloneCreateRequest body = request.GetData<CloneCreateRequest>() ?? new CloneCreateRequest();
                CloneRecord clone = await _Snapshots.CloneAsync(RouteHelpers.Container(request), null, body, request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = clone.State == CloneStateEnum.Copying ? 202 : 201;
                return clone;
            });
        }

        private Task<object> ReadCloneAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                string container = RouteHelpers.Container(request);
                CloneRecord? clone = await _Snapshots.ReadCloneAsync(container, request.CancellationToken).ConfigureAwait(false);
                if (clone == null)
                {
                    request.Http.Response.StatusCode = 404;
                    return new ApiErrorResponse(ApiErrorEnum.NotFound, "Container '" + container + "' was not made by a clone.", 404);
                }
                return clone;
            });
        }

        private Task<object> ReadSpaceAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Snapshots.ReadSpaceAsync(RouteHelpers.Container(request), request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> ReadLineageAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Snapshots.ReadLineageAsync(RouteHelpers.Container(request), request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> ListSchedulesAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Snapshots.ListSchedulesAsync(RouteHelpers.Container(request), MaxResultsQuery(request),
                    RouteHelpers.OptionalQuery(request, "continuationToken"), IntQuery(request, "skip", 0, 0, Int32.MaxValue), request.CancellationToken).ConfigureAwait(false);
            });
        }

        private static SnapshotScheduleRequest ScheduleBody(ApiRequest request)
        {
            SnapshotScheduleRequest body = request.GetData<SnapshotScheduleRequest>() ?? new SnapshotScheduleRequest();
            string name = Required(request, "schedule", "Schedule name");
            if (!String.IsNullOrEmpty(body.Name) && !String.Equals(body.Name, name, StringComparison.Ordinal))
                throw new ArgumentException("The body names schedule '" + body.Name + "', the path '" + name + "'; leave Name out or make them agree.");
            body.Name = name;
            return body;
        }

        private Task<object> PreviewScheduleAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Snapshots.PreviewScheduleAsync(RouteHelpers.Container(request), ScheduleBody(request), request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> PutScheduleAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                SnapshotScheduleRequest body = ScheduleBody(request);
                (SnapshotSchedule schedule, bool created) = await _Snapshots.UpsertScheduleAsync(RouteHelpers.Container(request), body, request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = created ? 201 : 200;
                return schedule;
            });
        }

        private Task<object> ReadScheduleAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                return await _Snapshots.ReadScheduleAsync(RouteHelpers.Container(request), Required(request, "schedule", "Schedule name"), request.CancellationToken).ConfigureAwait(false);
            });
        }

        private Task<object> DeleteScheduleAsync(ApiRequest request)
        {
            return RouteHelpers.HandleAsync(request, async () =>
            {
                await _Snapshots.DeleteScheduleAsync(RouteHelpers.Container(request), Required(request, "schedule", "Schedule name"), request.CancellationToken).ConfigureAwait(false);
                request.Http.Response.StatusCode = 204;
                return null!;
            });
        }

        /// <summary>
        /// The response header naming the snapshot a read was served from.
        /// </summary>
        internal const string SnapshotHeader = "x-pepperx-snapshot";

        private static SnapshotListRequest ListQuery(ApiRequest request)
        {
            SnapshotListRequest list = new SnapshotListRequest
            {
                MaxResults = MaxResultsQuery(request),
                ContinuationToken = RouteHelpers.OptionalQuery(request, "continuationToken"),
                Skip = IntQuery(request, "skip", 0, 0, Int32.MaxValue)
            };
            string? kind = RouteHelpers.OptionalQuery(request, "kind");
            if (kind != null)
            {
                if (!Enum.TryParse(kind, true, out SnapshotKindEnum parsed) || !Enum.IsDefined(parsed))
                    throw new ArgumentException("kind is Manual, Scheduled, Implicit, or Safety.");
                list.Kind = parsed;
            }
            return list;
        }

        /// <summary>
        /// <c>maxResults</c>: at least 1, and more than 1000 is read as 1000, as the other collections do.
        /// </summary>
        private static int MaxResultsQuery(ApiRequest request)
        {
            string? raw = RouteHelpers.OptionalQuery(request, "maxResults");
            if (raw == null) return 100;
            if (!Int32.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < 1)
            {
                // A number too large for an int is still "more than 1000".
                if (Int64.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long big) && big > Int32.MaxValue) return 1000;
                throw new ArgumentException("maxResults must be 1 or more (more than 1000 is read as 1000).");
            }
            return ClampMaxResults(value);
        }

        private static int ClampMaxResults(int value)
        {
            if (value < 1) throw new ArgumentException("maxResults must be 1 or more (more than 1000 is read as 1000).");
            return Math.Min(value, 1000);
        }

        private static void CheckSkip(int skip)
        {
            if (skip < 0) throw new ArgumentException("skip must be 0 or more.");
        }

        private static List<string>? ContainerNames(List<string>? names)
        {
            if (names != null && names.Count > 1000) throw new ArgumentException("containers lists at most 1000 names; split the query.");
            return names;
        }

        private static int IntQuery(ApiRequest request, string name, int defaultValue, int min, int max)
        {
            string? raw = RouteHelpers.OptionalQuery(request, name);
            if (raw == null) return defaultValue;
            if (!Int32.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
                throw new ArgumentException(name + " must be an integer from " + min + " to " + max + ".");
            return value;
        }

        private static string SnapshotName(ApiRequest request)
        {
            return Required(request, "snapshot", "Snapshot name or identifier");
        }

        private static string Required(ApiRequest request, string parameter, string what)
        {
            string? value = request.Parameters[parameter];
            if (String.IsNullOrEmpty(value)) throw new ArgumentException(what + " is required.");
            return Uri.UnescapeDataString(value);
        }

        #endregion
    }
}
