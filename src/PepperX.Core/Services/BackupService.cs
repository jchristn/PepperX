namespace PepperX.Core.Services
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Caching;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Backups (D37): take, list, read, delete, and restore backups of a container or of the whole node. A backup
    /// references the extents its objects are made of at one point in time and writes a metadata export next to
    /// them; it copies no payloads. Restored objects reference the same extents. While a backup references an
    /// extent, deleting, replacing, or expiring its object keeps the extent (Retained) instead of destroying it.
    /// Durable mode only: in Memory mode every operation throws <see cref="NotSupportedInModeException"/>.
    /// </summary>
    public sealed class BackupService
    {
        #region Public-Members

        /// <summary>
        /// True when backups are available (Durable mode).
        /// </summary>
        public bool Available
        {
            get
            {
                return _Db.Backups != null;
            }
        }

        /// <summary>
        /// Minimum interval between progress writes while a backup is taken. Default one second.
        /// </summary>
        public TimeSpan ProgressInterval
        {
            get
            {
                return _ProgressInterval;
            }
            set
            {
                if (value < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(ProgressInterval));
                _ProgressInterval = value;
            }
        }

        #endregion

        #region Private-Members

        private const string _MemoryRefusal = "Backups are not available in Memory mode: a Memory-mode node keeps no extent files. Use a Durable-mode node.";
        private const int _MaxWarnings = 1000;
        private const int _MaxContainerNames = 1000;
        private readonly string _Header = "[BackupService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ContentResolver _Content;
        private readonly IExtentStorageDriver _Storage;
        private readonly FunctionBackupService? _Functions = null;
        private readonly BackupSettings _Settings;
        private readonly PepperXSettings _AllSettings;
        private readonly ContainerService _Containers;
        private readonly ObjectDeleteService _Deletes;
        private readonly ContainerCacheManager _Cache;
        private readonly StructuredSnapshotWriter? _Snapshots;
        private readonly ObjectEventBus? _Events;
        private readonly string? _NodeId;
        private readonly LoggingModule? _Logging;
        private readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private const int _RestoreBatchSize = 200;
        // Requests run their own jobs; a worker only takes over what a stopped controller left, and retries.
        private const int _WorkersPerKind = 1;
        private const string _NotRestoredField = "NotRestored";
        private readonly JobHostService _Jobs;
        private readonly ServiceJobHandler _BackupJobs;
        private readonly ServiceJobHandler _DeleteJobs;
        private TimeSpan _ProgressInterval = TimeSpan.FromSeconds(1);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the backup service.
        /// </summary>
        /// <param name="db">Metadata database driver; backups are available when it offers <see cref="IMetadataDatabaseDriver.Backups"/>.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="containers">Container service.</param>
        /// <param name="deletes">Delete service (every destroy goes through its reclaimer).</param>
        /// <param name="cache">Container cache manager.</param>
        /// <param name="snapshots">Structured snapshot writer, or null when structured values are not stored.</param>
        /// <param name="events">Event bus, or null.</param>
        /// <param name="nodeId">This node's identifier, or null.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="jobs">The controller's job host, or null to run this service's jobs in its own calls only.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public BackupService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings, ContainerService containers, ObjectDeleteService deletes, ContainerCacheManager cache, StructuredSnapshotWriter? snapshots = null, ObjectEventBus? events = null, string? nodeId = null, LoggingModule? logging = null, JobHostService? jobs = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Content = new ContentResolver(db, storage);
            _Settings = settings.Backups;
            _AllSettings = settings;
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
            _Cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _Snapshots = snapshots;
            _Events = events;
            _NodeId = nodeId;
            if (db.Functions != null) _Functions = new FunctionBackupService(db.Functions, storage);
            _Logging = logging;
            _Jobs = jobs ?? new JobHostService(db, settings, String.IsNullOrEmpty(nodeId) ? Environment.MachineName : nodeId, null, logging);
            _BackupJobs = new ServiceJobHandler(
                new JobKindInfo { Kind = JobKinds.Backup, Description = "Takes a backup: captures its scope at one moment and writes the export.", Unit = "objects", Cancellable = true },
                _ => _WorkersPerKind, RunBackupStepAsync, EndBackupAsync);
            _DeleteJobs = new ServiceJobHandler(
                new JobKindInfo { Kind = JobKinds.BackupDelete, Description = "Frees the export and extents of a deleted backup.", Unit = "extents" },
                _ => _WorkersPerKind, (context, ct) => RunDeleteStepAsync(context, null, ct));
            if (db.Backups != null)
            {
                _Jobs.RegisterOnce(_BackupJobs);
                _Jobs.RegisterOnce(_DeleteJobs);
                _Jobs.RegisterOnce(RestoreHandler(null));
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Take a backup and wait for it to complete.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The completed backup.</returns>
        /// <exception cref="NotSupportedInModeException">Memory mode.</exception>
        /// <exception cref="ContainerNotFoundException">The named container does not exist.</exception>
        public async Task<Backup> CreateAsync(BackupCreateRequest request, CancellationToken token = default)
        {
            (Backup backup, JobCreateResult job) = await BeginAsync(request, token).ConfigureAwait(false);
            JobRun run = await _Jobs.StartHere(job, _BackupJobs).WaitAsync(token).ConfigureAwait(false);
            run.ThrowUnlessCompleted();
            return await ReadAsync(backup.Id, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Start a backup and return at once with its record (state Creating); it completes in the background.
        /// Read it to follow its progress.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token (for starting only).</param>
        /// <returns>The backup record.</returns>
        public async Task<Backup> StartAsync(BackupCreateRequest request, CancellationToken token = default)
        {
            (Backup backup, JobCreateResult job) = await BeginAsync(request, token).ConfigureAwait(false);
            _ = _Jobs.StartHere(job, _BackupJobs);
            return backup;
        }

        /// <summary>
        /// Wait for every backup started with <see cref="StartAsync"/> to finish.
        /// </summary>
        /// <returns>Task.</returns>
        public Task WaitForRunningAsync()
        {
            return _Jobs.WaitForRunsAsync();
        }

        /// <summary>
        /// Read a backup.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The backup.</returns>
        /// <exception cref="BackupNotFoundException">No such backup.</exception>
        public async Task<Backup> ReadAsync(string id, CancellationToken token = default)
        {
            IBackupMethods backups = Require();
            if (String.IsNullOrWhiteSpace(id)) throw new BackupNotFoundException(id ?? String.Empty);
            Backup? backup = await backups.ReadAsync(id, token).ConfigureAwait(false);
            if (backup == null) throw new BackupNotFoundException(id);
            return backup;
        }

        /// <summary>
        /// List backups newest first.
        /// </summary>
        /// <param name="maxResults">Page size, 1 to 1000.</param>
        /// <param name="continuationToken">Token from the previous page, or null.</param>
        /// <param name="containerName">Only backups of this container, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        public Task<EnumerationResult<Backup>> ListAsync(int maxResults, string? continuationToken, string? containerName, CancellationToken token = default)
        {
            IBackupMethods backups = Require();
            return backups.EnumerateAsync(maxResults, continuationToken, containerName, token);
        }

        /// <summary>
        /// List backups newest first, optionally only those of some containers.
        /// </summary>
        /// <param name="maxResults">Page size, 1 to 1000.</param>
        /// <param name="continuationToken">Token from the previous page, or null.</param>
        /// <param name="containerName">Only backups of this container, or null.</param>
        /// <param name="containerNames">Only backups of these containers (any of them), at most 1000; null or empty for all. Combined with <paramref name="containerName"/>, both apply.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        /// <exception cref="PepperXException">More than 1000 container names (400).</exception>
        public Task<EnumerationResult<Backup>> ListAsync(int maxResults, string? continuationToken, string? containerName, IReadOnlyCollection<string>? containerNames, CancellationToken token = default)
        {
            IBackupMethods backups = Require();
            List<string>? names = null;
            if (containerNames != null)
            {
                HashSet<string> distinct = new HashSet<string>(StringComparer.Ordinal);
                foreach (string? name in containerNames)
                {
                    if (!String.IsNullOrWhiteSpace(name)) distinct.Add(name.Trim());
                }
                if (distinct.Count > _MaxContainerNames)
                {
                    throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Containers accepts at most " + _MaxContainerNames + " container names; " + distinct.Count + " were given.");
                }
                if (distinct.Count > 0) names = new List<string>(distinct);
            }
            if (names == null) return backups.EnumerateAsync(maxResults, continuationToken, containerName, token);
            return backups.EnumerateAsync(maxResults, continuationToken, containerName, names, token);
        }

        /// <summary>
        /// Delete a backup: drop its references and its export, and reclaim the retained extents nothing else
        /// references.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="BackupNotFoundException">No such backup.</exception>
        public async Task DeleteAsync(string id, CancellationToken token = default)
        {
            IBackupMethods backups = Require();
            if (String.IsNullOrWhiteSpace(id)) throw new BackupNotFoundException(id ?? String.Empty);
            Job? open = await _Db.Jobs!.ReadOpenAsync(JobKinds.Backup, id, token).ConfigureAwait(false);
            if (open != null && open.State != JobStateEnum.Failed) throw new PepperXException(ApiErrorEnum.Conflict, 409, "Backup '" + id + "' is still being taken.");

            long ts = Stopwatch.GetTimestamp();
            bool ok = false;
            try
            {
                Backup? backup = await backups.ReadAsync(id, token).ConfigureAwait(false);
                JobCreate create = new JobCreate { Kind = JobKinds.BackupDelete, PurposeKey = id, ContainerId = backup?.ContainerId, Unit = "extents", Payload = new JsonObject { ["BackupId"] = id, ["Name"] = backup?.Name } };
                await _Jobs.PrepareRunAsync(create).ConfigureAwait(false);
                ReleasedDelete? deleted = await backups.DeleteAsync(id, create, token).ConfigureAwait(false);
                if (deleted == null) throw new BackupNotFoundException(id);
                IReadOnlyList<Extent> released = deleted.Released;
                // A failed backup's job has nothing left to retry.
                if (open != null) await _Db.Jobs!.CancelAsync(open.Id, false, CancellationToken.None).ConfigureAwait(false);
                ServiceJobHandler handler = new ServiceJobHandler(_DeleteJobs.Describe(_AllSettings), _ => _WorkersPerKind, (context, ct) => RunDeleteStepAsync(context, released, ct));
                (await _Jobs.StartHere(deleted.Job!, handler).WaitAsync(token).ConfigureAwait(false)).ThrowUnlessCompleted();
                ok = true;

                PublishBackupEvent(ObjectEventTypeEnum.BackupDeleted, id, backup?.Name, backup?.ContainerId, backup?.ContainerName, backup?.TotalBytes);
                _Logging?.Info(_Header + "deleted backup " + id + ", released " + released.Count + " extent(s)");
            }
            finally
            {
                BackupTelemetry.RecordOperation("delete", Stopwatch.GetElapsedTime(ts).TotalSeconds, ok, 0);
            }
        }

        /// <summary>
        /// Restore a backup. Each object becomes the live object at its key in the target container (replacing any
        /// live object there), referencing the backup's extents. Objects whose expiry has passed are skipped. When the
        /// database has no record of the backup but its export exists (a fresh database), the backup is registered
        /// from the export first.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="request">Request, or null for defaults (restore into the original containers).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result.</returns>
        /// <exception cref="BackupNotFoundException">Neither the backup's record nor its export exists.</exception>
        public async Task<BackupRestoreResult> RestoreAsync(string id, BackupRestoreRequest? request, CancellationToken token = default)
        {
            IBackupMethods backups = Require();
            if (String.IsNullOrWhiteSpace(id)) throw new BackupNotFoundException(id ?? String.Empty);
            request ??= new BackupRestoreRequest();

            long ts = Stopwatch.GetTimestamp();
            bool ok = false;
            BackupRestoreResult result = new BackupRestoreResult { BackupId = id };
            try
            {
                Backup? record = await backups.ReadAsync(id, token).ConfigureAwait(false);
                if (record != null && record.State != BackupStateEnum.Completed)
                {
                    throw new PepperXException(ApiErrorEnum.Conflict, 409, "Backup '" + id + "' is " + record.State + "; only a completed backup can be restored.");
                }

                BackupExport? export = await ReadExportAsync(id, token).ConfigureAwait(false);
                if (export == null)
                {
                    // A database that was restored or made anew does not know which storage nodes hold the export.
                    StorageRebuildResult rebuilt = await _Storage.RebuildAsync(true, token).ConfigureAwait(false);
                    if (rebuilt.Extents > 0) export = await ReadExportAsync(id, token).ConfigureAwait(false);
                }
                if (export == null)
                {
                    if (record == null) throw new BackupNotFoundException(id);
                    throw new PepperXException(ApiErrorEnum.Conflict, 409, "The export of backup '" + id + "' is missing from storage; it cannot be restored.");
                }

                if (record == null)
                {
                    await RegisterAsync(backups, export, result, token).ConfigureAwait(false);
                    result.Registered = true;
                }

                List<BackupObjectRecord> selected = new List<BackupObjectRecord>();
                HashSet<string> sourceContainers = new HashSet<string>(StringComparer.Ordinal);
                foreach (BackupObjectRecord obj in export.Objects)
                {
                    if (!String.IsNullOrEmpty(request.SourceContainer) && !String.Equals(obj.ContainerName, request.SourceContainer, StringComparison.Ordinal)) continue;
                    selected.Add(obj);
                    sourceContainers.Add(obj.ContainerId);
                }

                if (!String.IsNullOrEmpty(request.SourceContainer) && selected.Count == 0)
                {
                    bool known = false;
                    foreach (ContainerManifest m in export.Containers) if (String.Equals(m.Name, request.SourceContainer, StringComparison.Ordinal)) known = true;
                    if (!known) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Backup '" + id + "' holds no container named '" + request.SourceContainer + "'.");
                }

                if (!String.IsNullOrEmpty(request.TargetContainer) && sourceContainers.Count > 1)
                {
                    throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Backup '" + id + "' holds " + sourceContainers.Count + " containers; name one with SourceContainer to restore it into '" + request.TargetContainer + "'.");
                }

                // Resolve (and create) the target container of every source container up front.
                Dictionary<string, Container> targets = new Dictionary<string, Container>(StringComparer.Ordinal);
                if (!String.IsNullOrEmpty(request.TargetContainer))
                {
                    Container target = await EnsureNamedContainerAsync(request.TargetContainer, token).ConfigureAwait(false);
                    foreach (string sourceId in sourceContainers) targets[sourceId] = target;
                    if (sourceContainers.Count == 0) targets[String.Empty] = target;
                }
                else
                {
                    foreach (ContainerManifest manifest in export.Containers)
                    {
                        if (!String.IsNullOrEmpty(request.SourceContainer) && !String.Equals(manifest.Name, request.SourceContainer, StringComparison.Ordinal)) continue;
                        targets[manifest.Id] = await EnsureContainerAsync(manifest, token).ConfigureAwait(false);
                    }
                    foreach (string sourceId in sourceContainers)
                    {
                        if (targets.ContainsKey(sourceId)) continue;
                        BackupObjectRecord? sample = null;
                        foreach (BackupObjectRecord obj in selected) if (String.Equals(obj.ContainerId, sourceId, StringComparison.Ordinal)) { sample = obj; break; }
                        ContainerManifest fallback = new ContainerManifest { Id = sourceId, Name = sample?.ContainerName ?? sourceId };
                        targets[sourceId] = await EnsureContainerAsync(fallback, token).ConfigureAwait(false);
                    }
                }

                // Before the objects, so that a conflict leaves everything as it was.
                if (_Functions != null && String.IsNullOrEmpty(export.Backup.ContainerId) && String.IsNullOrEmpty(request.SourceContainer) && String.IsNullOrEmpty(request.TargetContainer))
                    result.FunctionLibrariesRestored = await _Functions.RestoreAsync(export.Functions, request.Functions, token).ConfigureAwait(false);

                foreach (Container target in targets.Values)
                {
                    if (!result.Containers.Contains(target.Name)) result.Containers.Add(target.Name);
                }

                RestorePlan plan = new RestorePlan(export, ReplayOrder(selected), targets);
                JobCreate create = new JobCreate
                {
                    Kind = JobKinds.Restore,
                    ContainerId = result.Containers.Count == 1 ? FirstOf(targets).Id : null,
                    Unit = "objects",
                    UnitsTotal = selected.Count,
                    Payload = RestorePayload(id, request, targets, result)
                };
                JobRun run = await _Jobs.RunHereAsync(create, RestoreHandler(plan), token).ConfigureAwait(false);
                Job job = run.ThrowUnlessCompleted();
                result = RestoreResultOf(job);

                ok = true;
                result.DurationMs = Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
                return result;
            }
            finally
            {
                BackupTelemetry.RecordOperation("restore", Stopwatch.GetElapsedTime(ts).TotalSeconds, ok, ok ? result.BytesRestored : 0);
            }
        }

        /// <summary>
        /// Backup maintenance, run by the janitor: fail backups whose node stopped taking them, and delete completed
        /// backups past their retention (<c>Backups.RetentionDays</c> through their expiry, and
        /// <c>Backups.MaxBackups</c>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Backups deleted.</returns>
        public async Task<int> RunMaintenanceAsync(CancellationToken token = default)
        {
            IBackupMethods? backups = _Db.Backups;
            if (backups == null) return 0;

            IReadOnlyList<string> stale = await backups.ListStaleCreatingAsync(TimeSpan.FromSeconds(_Settings.StaleCreatingSeconds), token).ConfigureAwait(false);
            foreach (string id in stale)
            {
                IReadOnlyList<Extent> released = await backups.FailAsync(id, "The backup stopped making progress (its node stopped); it was abandoned.", token).ConfigureAwait(false);
                await _Storage.DeleteBackupExportAsync(id, token).ConfigureAwait(false);
                await _Deletes.Reclaimer.ReclaimManyAsync(released, token).ConfigureAwait(false);
                _Logging?.Warn(_Header + "abandoned stale backup " + id);
            }

            int deleted = 0;
            IReadOnlyList<string> due = await backups.ListRetentionCandidatesAsync(_Settings.MaxBackups, token).ConfigureAwait(false);
            foreach (string id in due)
            {
                try
                {
                    await DeleteAsync(id, token).ConfigureAwait(false);
                    deleted++;
                }
                catch (BackupNotFoundException)
                {
                    // Another node deleted it first.
                }
            }
            if (deleted > 0) _Logging?.Info(_Header + "retention deleted " + deleted + " backup(s)");
            return deleted;
        }

        /// <summary>
        /// The backup section of the statistics response. On a Memory-mode node it reports <c>Applicable: false</c>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The section.</returns>
        public async Task<BackupStatisticsResponse> GetStatisticsAsync(CancellationToken token = default)
        {
            IBackupMethods? backups = _Db.Backups;
            if (backups == null) return new BackupStatisticsResponse { Applicable = false };

            ExtentReferenceSummary summary = await backups.ReadSummaryAsync(token).ConfigureAwait(false);
            BackupTelemetry.SetSummary(summary);
            return BackupStatisticsResponse.FromSummary(summary);
        }

        /// <summary>
        /// Read a backup's export from storage, or null when it does not exist.
        /// </summary>
        /// <param name="id">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The export, or null.</returns>
        public async Task<BackupExport?> ReadExportAsync(string id, CancellationToken token = default)
        {
            Require();
            Stream? stream = await _Storage.OpenBackupExportAsync(id, token).ConfigureAwait(false);
            if (stream == null) return null;
            byte[] bytes;
            await using (stream.ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms, token).ConfigureAwait(false);
                bytes = ms.ToArray();
            }
            BackupExport export = _Serializer.DeserializeJson<BackupExport>(bytes);
            if (export?.Objects != null)
            {
                // The JSON reader hands back local-kind times on a host west or east of UTC; restore
                // compares expiry with DateTime.UtcNow, so normalize every object's times to UTC here.
                foreach (BackupObjectRecord obj in export.Objects)
                {
                    obj.CreatedUtc = ObjectExpiry.ToUtc(obj.CreatedUtc);
                    if (obj.ExpiresUtc.HasValue) obj.ExpiresUtc = ObjectExpiry.ToUtc(obj.ExpiresUtc.Value);
                }
            }
            return export;
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Restore one record into a container: a delete marker, a string (sharing the kept file when the target is its own
        /// container and key, otherwise copying it), or a structured value from its snapshot file. Snapshot rollback, selective
        /// restore, and clones use the same paths (archive/SNAPSHOTS_AND_CLONES_PLAN.md). The caller skips expired records.
        /// </summary>
        /// <param name="obj">Record.</param>
        /// <param name="target">Target container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task RestoreRecordAsync(BackupObjectRecord obj, Container target, CancellationToken token)
        {
            IBackupMethods backups = Require();
            if (obj.IsDeleteMarker) await RestoreMarkerAsync(obj, target, token).ConfigureAwait(false);
            else if (obj.ValueType == ValueTypeEnum.String) await RestoreStringAsync(backups, obj, target, token).ConfigureAwait(false);
            else await RestoreStructuredAsync(backups, obj, target, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Write the snapshot file of a structured value for a capture (the backup capture sink's own path).
        /// </summary>
        /// <param name="live">The value's live row.</param>
        /// <param name="value">The value as the capture sees it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The written file.</returns>
        internal async Task<BackupSnapshotCapture> WriteCaptureSnapshotAsync(Extent live, ValueEnvelope value, CancellationToken token)
        {
            if (_Snapshots == null) throw new InvalidOperationException("Structured values cannot be snapshotted on this node.");
            Container? container = await _Db.Containers.ReadByIdAsync(live.ContainerId, token).ConfigureAwait(false);
            object? metadataObject = null;
            if (live.HasMetadataObject && !String.IsNullOrEmpty(live.StorageLocation))
            {
                try
                {
                    ExtentHeader header = await _Storage.For(live).ReadHeaderAsync(live.StorageLocation, token).ConfigureAwait(false);
                    metadataObject = header.Object;
                }
                catch (Exception)
                {
                    // The metadata object is best effort; the members are what matter.
                }
            }
            return await _Snapshots.WriteSnapshotFileAsync(live, container?.Name ?? String.Empty, metadataObject, value, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Order records for replay: by version sequence when any is history (oldest first), otherwise as given.
        /// </summary>
        /// <param name="records">Records.</param>
        /// <returns>Records in replay order.</returns>
        internal static List<BackupObjectRecord> ReplayOrder(List<BackupObjectRecord> records)
        {
            if (!HasHistory(records)) return records;
            List<BackupObjectRecord> ordered = new List<BackupObjectRecord>(records);
            Dictionary<BackupObjectRecord, int> position = new Dictionary<BackupObjectRecord, int>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < ordered.Count; i++) position[ordered[i]] = i;
            ordered.Sort((a, b) =>
            {
                int bySequence = a.VersionSequence.CompareTo(b.VersionSequence);
                return bySequence != 0 ? bySequence : position[a].CompareTo(position[b]);
            });
            return ordered;
        }

        private IBackupMethods Require()
        {
            IBackupMethods? backups = _Db.Backups;
            if (backups == null) throw new NotSupportedInModeException(ServerModeEnum.Memory, _MemoryRefusal);
            return backups;
        }

        private async Task<(Backup Backup, JobCreateResult Job)> BeginAsync(BackupCreateRequest request, CancellationToken token)
        {
            IBackupMethods backups = Require();
            request ??= new BackupCreateRequest();

            Container? container = null;
            if (!String.IsNullOrEmpty(request.Container)) container = await _Containers.RequireAsync(request.Container, token).ConfigureAwait(false);

            int retentionDays = request.RetentionDays ?? _Settings.RetentionDays;
            if (retentionDays < 0) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "RetentionDays cannot be negative.");
            if (request.Name != null && request.Name.Length > 256) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Name is limited to 256 characters.");

            Backup backup = new Backup
            {
                ContainerId = container?.Id,
                ContainerName = container?.Name,
                NodeId = _NodeId,
                State = BackupStateEnum.Creating,
                CreatedUtc = DateTime.UtcNow,
                ExpiresUtc = retentionDays > 0 ? DateTime.UtcNow.AddDays(retentionDays) : (DateTime?)null,
                IncludeVersions = request.IncludeVersions
            };
            backup.Name = String.IsNullOrWhiteSpace(request.Name) ? backup.Id : request.Name;
            JobCreate create = new JobCreate
            {
                Kind = JobKinds.Backup,
                PurposeKey = backup.Id,
                ContainerId = backup.ContainerId,
                Unit = "objects",
                Payload = new JsonObject { ["BackupId"] = backup.Id, ["Name"] = backup.Name, ["IncludeVersions"] = backup.IncludeVersions }
            };
            await _Jobs.PrepareRunAsync(create).ConfigureAwait(false);
            JobCreateResult job = await backups.CreateAsync(backup, create, token).ConfigureAwait(false);
            return (backup, job);
        }

        // One step: a capture reads its scope at one moment, so a takeover or a retry takes it again from the start, under the same
        // identifier. Until it completes, the backup is Creating and every extent in its scope is kept.
        private async Task<JobStepResult> RunBackupStepAsync(JobStepContext context, CancellationToken token)
        {
            IBackupMethods backups = Require();
            string id = context.Job.PurposeKey ?? throw new InvalidOperationException("Backup job " + context.Job.Id + " names no backup.");
            List<Extent> dropped = new List<Extent>();
            Backup? backup = await backups.RestartAsync(id, dropped, token).ConfigureAwait(false);
            if (backup == null || backup.State == BackupStateEnum.Completed) return JobStepResult.Done(0);
            if (dropped.Count > 0) await _Deletes.Reclaimer.ReclaimManyAsync(dropped, token).ConfigureAwait(false);
            await context.CheckpointAsync("backup-started").ConfigureAwait(false);
            long ts = Stopwatch.GetTimestamp();
            string temp = Path.Combine(Path.GetTempPath(), "pepperx-" + backup.Id + "-" + Guid.NewGuid().ToString("N") + ".export");
            CaptureSink? sink = null;
            try
            {
                sink = new CaptureSink(this, context, temp);
                await sink.OpenAsync().ConfigureAwait(false);
                BackupCaptureResult captured = await backups.CaptureAsync(backup, sink, token).ConfigureAwait(false);
                await _Deletes.Reclaimer.ReclaimManyAsync(captured.Released, token).ConfigureAwait(false);
                foreach (string warning in captured.Warnings) _Logging?.Warn(_Header + "backup " + backup.Id + ": " + warning);

                await context.CheckpointAsync("backup-captured").ConfigureAwait(false);

                List<ContainerManifest> containers = await ReadScopeContainersAsync(backup, sink.ContainerIds, token).ConfigureAwait(false);
                HashSet<string> references = await backups.ReadReferencesAsync(backup.Id, token).ConfigureAwait(false);

                Backup exported = _Serializer.CopyObject(backup);
                exported.State = BackupStateEnum.Completed;
                exported.CompletedUtc = DateTime.UtcNow;
                exported.ObjectCount = captured.ObjectCount;
                exported.TotalBytes = captured.TotalBytes;
                exported.ExtentCount = references.Count;
                exported.PlannedObjects = captured.ObjectCount;
                exported.ProcessedObjects = captured.ObjectCount;
                List<FunctionLibraryManifest> functions = _Functions != null && String.IsNullOrEmpty(backup.ContainerId) ? await _Functions.ReadAllAsync(token).ConfigureAwait(false) : new List<FunctionLibraryManifest>();
                await sink.CloseAsync(_Serializer.SerializeJson(containers) ?? "[]", _Serializer.SerializeJson(functions) ?? "[]", _Serializer.SerializeJson(exported) ?? "{}").ConfigureAwait(false);

                string location;
                using (FileStream input = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous))
                {
                    location = await _Storage.WriteBackupExportAsync(backup.Id, input, token).ConfigureAwait(false);
                }

                await context.CheckpointAsync("backup-exported").ConfigureAwait(false);
                Backup? completed = await backups.CompleteAsync(backup.Id, location, captured.ObjectCount, captured.TotalBytes, token).ConfigureAwait(false);
                if (completed == null)
                {
                    // Deleted while it was being taken: nothing to keep.
                    await _Storage.DeleteBackupExportAsync(backup.Id, token).ConfigureAwait(false);
                    throw new BackupNotFoundException(backup.Id);
                }

                await context.CheckpointAsync("backup-completed").ConfigureAwait(false);
                PublishBackupEvent(ObjectEventTypeEnum.BackupCreated, completed.Id, completed.Name, completed.ContainerId, completed.ContainerName, completed.TotalBytes);
                _Logging?.Info(_Header + "backup " + completed.Id + " (" + completed.Scope + (completed.ContainerName != null ? " " + completed.ContainerName : String.Empty) + ") completed: " + completed.ObjectCount + " object(s), " + completed.ExtentCount + " extent(s)");
                BackupTelemetry.RecordOperation("create", Stopwatch.GetElapsedTime(ts).TotalSeconds, true, completed.TotalBytes);
                JobStepResult result = JobStepResult.Done(Math.Max(0, completed.ObjectCount - context.Job.UnitsDone));
                result.UnitsTotal = completed.ObjectCount;
                result.BytesDone = completed.TotalBytes;
                result.BytesTotal = completed.TotalBytes;
                return result;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                BackupTelemetry.RecordOperation("create", Stopwatch.GetElapsedTime(ts).TotalSeconds, false, 0);
                // A backup that could not be taken fails at once, as its caller was told; a retry of the job takes it again.
                return JobStepResult.Fail(ex);
            }
            finally
            {
                if (sink != null) await sink.DisposeAsync().ConfigureAwait(false);
                try
                {
                    if (File.Exists(temp)) File.Delete(temp);
                }
                catch (Exception)
                {
                    // Temp file; the OS reclaims it.
                }
            }
        }

        // A backup whose job ends without completing is marked failed and lets go of its extents before the job is.
        private async Task EndBackupAsync(JobStepContext context, JobStateEnum state, string? error, CancellationToken token)
        {
            IBackupMethods backups = Require();
            string id = context.Job.PurposeKey!;
            IReadOnlyList<Extent> released = await backups.FailAsync(id, state == JobStateEnum.Cancelled ? "The backup was cancelled." : error ?? "The backup failed.", token).ConfigureAwait(false);
            await context.CheckpointAsync("backup-failed").ConfigureAwait(false);
            Backup? now = await backups.ReadAsync(id, token).ConfigureAwait(false);
            if (now != null && now.State == BackupStateEnum.Completed) return;
            await _Storage.DeleteBackupExportAsync(id, token).ConfigureAwait(false);
            await _Deletes.Reclaimer.ReclaimManyAsync(released, token).ConfigureAwait(false);
        }

        // The backup's row is gone; what it held follows. The controller that deleted it has the list; one that took over finds the
        // extents by their state.
        private async Task<JobStepResult> RunDeleteStepAsync(JobStepContext context, IReadOnlyList<Extent>? released, CancellationToken token)
        {
            await context.CheckpointAsync("delete-started").ConfigureAwait(false);
            await _Storage.DeleteBackupExportAsync(context.Job.PurposeKey!, token).ConfigureAwait(false);
            await context.CheckpointAsync("delete-file").ConfigureAwait(false);
            return JobStepResult.Done(await _Deletes.FreeReleasedAsync(context.Job.ContainerId, released, token).ConfigureAwait(false));
        }

        private ServiceJobHandler RestoreHandler(RestorePlan? plan)
        {
            return new ServiceJobHandler(
                new JobKindInfo { Kind = JobKinds.Restore, Description = "Restores a backup's objects into containers.", Unit = "objects", Cancellable = true },
                _ => _WorkersPerKind,
                (context, ct) =>
                {
                    if (plan != null) context.State ??= plan;
                    return RunRestoreStepAsync(context, ct);
                });
        }

        // Steps: clear the targets (when asked), the objects in batches (each saved with the cursor in its own transaction, so a
        // takeover repeats none), then the hard links, which are idempotent. The cursor is the index of the next object.
        private async Task<JobStepResult> RunRestoreStepAsync(JobStepContext context, CancellationToken token)
        {
            IBackupMethods backups = Require();
            JsonObject payload = context.Job.Payload ?? throw new InvalidOperationException("Restore job " + context.Job.Id + " has no payload.");
            string id = (string)payload["BackupId"]!;
            BackupRestoreRequest request = JsonSerializer.Deserialize<BackupRestoreRequest>(payload["Request"]!.ToJsonString())!;
            RestorePlan plan = context.State as RestorePlan ?? await ReadPlanAsync(id, request, payload, token).ConfigureAwait(false);
            context.State = plan;
            BackupRestoreResult result = RestoreResultOf(context.Job);

            if (context.Cursor == null)
            {
                if (request.ClearTarget)
                {
                    HashSet<string> cleared = new HashSet<string>(StringComparer.Ordinal);
                    foreach (Container target in plan.Targets.Values)
                    {
                        if (cleared.Add(target.Id)) await _Deletes.BulkDeleteContainerAsync(target.Id, null, token).ConfigureAwait(false);
                    }
                }
                await context.CheckpointAsync("restore-cleared").ConfigureAwait(false);
                return JobStepResult.More(CursorOf(0), 0);
            }

            int index = (int)BinaryPrimitives.ReadInt64BigEndian(context.Cursor);
            if (index < plan.Records.Count) return await RestoreBatchAsync(context, backups, plan, result, index, token).ConfigureAwait(false);

            List<KeyValuePair<Container, BackupObjectRecord>> linked = new List<KeyValuePair<Container, BackupObjectRecord>>();
            HashSet<long> failed = NotRestored(payload);
            for (int i = 0; i < plan.Records.Count; i++)
            {
                BackupObjectRecord obj = plan.Records[i];
                if (!failed.Contains(i) && obj.Links != null && obj.Links.Count > 0 && obj.State == ExtentStateEnum.Active && !obj.IsDeleteMarker && obj.ValueType == ValueTypeEnum.String && !Expired(context.Job, obj))
                    linked.Add(new KeyValuePair<Container, BackupObjectRecord>(plan.Targets[obj.ContainerId], obj));
            }
            await RestoreLinksAsync(context, linked, result, token).ConfigureAwait(false);
            await context.CheckpointAsync("restore-linked").ConfigureAwait(false);

            JobStepResult done = JobStepResult.Done(0);
            done.Payload = WithResult(payload, result, null);
            string scope = result.Containers.Count == 1 ? result.Containers[0] : String.Empty;
            PublishBackupEvent(ObjectEventTypeEnum.BackupRestored, id, plan.Export.Backup.Name, null, scope, result.BytesRestored);
            _Logging?.Info(_Header + "restored backup " + id + ": " + result.ObjectsRestored + " object(s), " + result.ExpiredSkipped + " expired, " + result.Failed + " failed");
            return done;
        }

        private async Task<JobStepResult> RestoreBatchAsync(JobStepContext context, IBackupMethods backups, RestorePlan plan, BackupRestoreResult result, int index, CancellationToken token)
        {
            HashSet<long> failed = NotRestored(context.Job.Payload!);
            int end = Math.Min(plan.Records.Count, index + (context.BatchSize > 0 ? context.BatchSize : _RestoreBatchSize));
            bool changed = false;
            for (int i = index; i < end; i++)
            {
                token.ThrowIfCancellationRequested();
                BackupObjectRecord obj = plan.Records[i];
                Container target = plan.Targets[obj.ContainerId];
                if (!obj.IsDeleteMarker && Expired(context.Job, obj))
                {
                    result.ExpiredSkipped++;
                    changed = true;
                    continue;
                }
                bool structured = !obj.IsDeleteMarker && obj.ValueType != ValueTypeEnum.String;
                if (structured)
                {
                    result.StructuredRestored++;
                    changed = true;
                }
                try
                {
                    await using CachingChange? changing = await _Db.ChangingAsync(target.Id, obj.Key, token).ConfigureAwait(false);
                    await context.WriteAsync(CursorOf(i + 1), 1, obj.IsDeleteMarker ? 0 : obj.SizeBytes, changed ? WithResult(context.Job.Payload!, result, failed) : null, async () =>
                    {
                        // FP4.9: a live file that also has a name the backup does not know keeps it, with what it holds.
                        if (obj.ValueType == ValueTypeEnum.String) await new HardLinkRestorer(_Db, _Deletes, target).SeparateAsync(obj, token).ConfigureAwait(false);
                        await RestoreRecordAsync(obj, target, token).ConfigureAwait(false);
                    }, token).ConfigureAwait(false);
                    changed = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (structured) result.StructuredRestored--;
                    // Its other names must not be linked to whatever the key holds.
                    if (obj.Links != null) failed.Add(i);
                    result.Failed++;
                    changed = true;
                    Warn(result.Warnings, obj.IsDeleteMarker
                        ? "The delete marker of key '" + RedisKeyCodec.Display(obj.Key) + "' in container '" + target.Name + "' could not be restored: " + ex.Message
                        : "Key '" + RedisKeyCodec.Display(obj.Key) + "' into container '" + target.Name + "' could not be restored: " + ex.Message);
                }
                await context.CheckpointAsync("restore-object").ConfigureAwait(false);
            }
            JobStepResult more = JobStepResult.More(CursorOf(end), 0);
            if (changed) more.Payload = WithResult(context.Job.Payload!, result, failed);
            return more;
        }

        // After a takeover: the same export, selection, and order, and the containers the request resolved.
        private async Task<RestorePlan> ReadPlanAsync(string id, BackupRestoreRequest request, JsonObject payload, CancellationToken token)
        {
            BackupExport export = await ReadExportAsync(id, token).ConfigureAwait(false)
                ?? throw new PepperXException(ApiErrorEnum.Conflict, 409, "The export of backup '" + id + "' is missing from storage; it cannot be restored.");
            List<BackupObjectRecord> selected = new List<BackupObjectRecord>();
            foreach (BackupObjectRecord obj in export.Objects)
            {
                if (String.IsNullOrEmpty(request.SourceContainer) || String.Equals(obj.ContainerName, request.SourceContainer, StringComparison.Ordinal)) selected.Add(obj);
            }
            Dictionary<string, Container> targets = new Dictionary<string, Container>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, JsonNode?> pair in payload["Targets"]!.AsObject())
            {
                string targetId = (string)pair.Value!;
                targets[pair.Key] = await _Db.Containers.ReadByIdAsync(targetId, token).ConfigureAwait(false)
                    ?? throw new PepperXException(ApiErrorEnum.Conflict, 409, "A container that backup '" + id + "' was being restored into was deleted.");
            }
            return new RestorePlan(export, ReplayOrder(selected), targets);
        }

        private static Container FirstOf(Dictionary<string, Container> targets)
        {
            foreach (Container target in targets.Values) return target;
            throw new InvalidOperationException("No target container.");
        }

        // Against the time the restore was asked for, so a takeover skips the same objects.
        private static bool Expired(Job job, BackupObjectRecord obj)
        {
            return obj.ExpiresUtc.HasValue && obj.ExpiresUtc.Value <= job.CreatedUtc;
        }

        private static byte[] CursorOf(long index)
        {
            byte[] cursor = new byte[sizeof(long)];
            BinaryPrimitives.WriteInt64BigEndian(cursor, index);
            return cursor;
        }

        private static JsonObject RestorePayload(string id, BackupRestoreRequest request, Dictionary<string, Container> targets, BackupRestoreResult result)
        {
            JsonObject map = new JsonObject();
            foreach (KeyValuePair<string, Container> pair in targets) map[pair.Key] = pair.Value.Id;
            return new JsonObject { ["BackupId"] = id, ["Request"] = JsonSerializer.SerializeToNode(request), ["Targets"] = map, ["Result"] = JsonSerializer.SerializeToNode(result) };
        }

        private static JsonObject WithResult(JsonObject payload, BackupRestoreResult result, HashSet<long>? notRestored)
        {
            JsonObject next = (JsonObject)payload.DeepClone();
            next["Result"] = JsonSerializer.SerializeToNode(result);
            if (notRestored != null && notRestored.Count > 0) next[_NotRestoredField] = JsonSerializer.SerializeToNode(notRestored);
            return next;
        }

        // The places of the records with hard links that could not be restored.
        private static HashSet<long> NotRestored(JsonObject payload)
        {
            return payload[_NotRestoredField] is JsonArray places ? JsonSerializer.Deserialize<HashSet<long>>(places.ToJsonString())! : new HashSet<long>();
        }

        // The counts of objects and bytes are the job's own, which are saved with each object.
        private static BackupRestoreResult RestoreResultOf(Job job)
        {
            BackupRestoreResult result = JsonSerializer.Deserialize<BackupRestoreResult>(job.Payload!["Result"]!.ToJsonString())!;
            result.ObjectsRestored = job.UnitsDone;
            result.BytesRestored = job.BytesDone;
            return result;
        }

        private async Task<List<ContainerManifest>> ReadScopeContainersAsync(Backup backup, HashSet<string> seen, CancellationToken token)
        {
            List<ContainerManifest> manifests = new List<ContainerManifest>();
            if (!String.IsNullOrEmpty(backup.ContainerId))
            {
                Container? container = await _Db.Containers.ReadByIdAsync(backup.ContainerId, token).ConfigureAwait(false);
                if (container != null) manifests.Add(ToManifest(container));
                return manifests;
            }

            HashSet<string> added = new HashSet<string>(StringComparer.Ordinal);
            string? continuation = null;
            while (true)
            {
                EnumerationQuery query = new EnumerationQuery { MaxResults = 1000, ContinuationToken = continuation };
                EnumerationResult<Container> page = await _Db.Containers.EnumerateAsync(query, token).ConfigureAwait(false);
                foreach (Container container in page.Objects)
                {
                    if (added.Add(container.Id)) manifests.Add(ToManifest(container));
                }
                if (page.EndOfResults || String.IsNullOrEmpty(page.ContinuationToken)) break;
                continuation = page.ContinuationToken;
            }

            foreach (string id in seen)
            {
                if (added.Contains(id)) continue;
                Container? container = await _Db.Containers.ReadByIdAsync(id, token).ConfigureAwait(false);
                if (container != null && added.Add(id)) manifests.Add(ToManifest(container));
            }
            return manifests;
        }

        private async Task RegisterAsync(IBackupMethods backups, BackupExport export, BackupRestoreResult result, CancellationToken token)
        {
            Backup record = export.Backup;
            record.State = BackupStateEnum.Completed;

            Dictionary<string, Extent> extents = new Dictionary<string, Extent>(StringComparer.Ordinal);
            foreach (BackupObjectRecord obj in export.Objects)
            {
                if (obj.IsDeleteMarker || String.IsNullOrEmpty(obj.FileExtentId) || extents.ContainsKey(obj.FileExtentId)) continue;
                if (obj.ContentForm.HasValue && obj.ContentForm.Value != ContentFormEnum.Extent)
                {
                    if (!obj.IsSelfContained)
                    {
                        // A format 1 export has no content for these; a rebuild restores them from the object manifests.
                        Warn(result.Warnings, "Key '" + RedisKeyCodec.Display(obj.Key) + "' is stored as " + obj.ContentForm.Value + " and this export (format " + export.FormatVersion + ") does not hold its content; it is restored from the object manifests, not from this export.");
                        continue;
                    }
                    // FP1.9: inline content is in the record; a piece list's data extents go in as Retained, like a file
                    // the backup kept, so the backup references them and a restore reads through the list.
                    if (obj.Pieces != null) await RegisterPiecesAsync(obj, extents, result, token).ConfigureAwait(false);
                    continue;
                }
                if (!await DriverOf(obj).ExistsAsync(obj.StorageLocation, token).ConfigureAwait(false))
                {
                    Warn(result.Warnings, "The file of key '" + RedisKeyCodec.Display(obj.Key) + "' (" + obj.StorageLocation + ") is missing from storage.");
                    continue;
                }

                // The extent that owns the file goes in as Retained (no live object yet); restored objects then
                // share its file, and the backup references it.
                extents[obj.FileExtentId] = new Extent
                {
                    Id = obj.FileExtentId,
                    ContainerId = obj.ContainerId,
                    Key = obj.Key,
                    State = ExtentStateEnum.Retained,
                    SizeBytes = obj.FileBytes,
                    Sha256 = obj.Sha256,
                    Md5 = obj.ValueType == ValueTypeEnum.String ? obj.Md5 : null,
                    Etag = obj.Etag,
                    ContentType = obj.ContentType,
                    StorageDriver = DriverOf(obj).Type,
                    StorageLocation = obj.StorageLocation,
                    HasMetadataObject = obj.HasMetadataObject,
                    CreatedUtc = obj.CreatedUtc,
                    ValueType = obj.ValueType,
                    Version = obj.Version,
                    SourceExtentId = obj.LiveExtentId,
                    Attributes = obj.ValueType == ValueTypeEnum.String ? ObjectAttributes.CloneOrNull(obj.Attributes) : null
                };
            }

            int inserted = await backups.RegisterAsync(record, new List<Extent>(extents.Values), token).ConfigureAwait(false);
            _Logging?.Info(_Header + "registered backup " + record.Id + " from its export (" + inserted + " extent row(s) added)");
        }

        private async Task RegisterPiecesAsync(BackupObjectRecord obj, Dictionary<string, Extent> extents, BackupRestoreResult result, CancellationToken token)
        {
            foreach (BackupPieceRecord piece in obj.Pieces!)
            {
                long end = piece.ExtentOffset + piece.Length;
                if (extents.TryGetValue(piece.ExtentId, out Extent? known))
                {
                    if (end > known.SizeBytes) known.SizeBytes = end;
                    continue;
                }
                if (!await _Storage.For(piece.StorageDriver).ExistsAsync(piece.StorageLocation, token).ConfigureAwait(false))
                {
                    Warn(result.Warnings, "A data extent of key '" + RedisKeyCodec.Display(obj.Key) + "' (" + piece.StorageLocation + ") is missing from storage.");
                    continue;
                }
                extents[piece.ExtentId] = new Extent
                {
                    Id = piece.ExtentId,
                    ContainerId = obj.ContainerId,
                    Key = obj.Key,
                    State = ExtentStateEnum.Retained,
                    SizeBytes = end,
                    StorageDriver = piece.StorageDriver,
                    StorageLocation = piece.StorageLocation,
                    CreatedUtc = obj.CreatedUtc,
                    ValueType = ValueTypeEnum.String
                };
            }
        }

        private IExtentStorageDriver DriverOf(BackupObjectRecord obj)
        {
            return obj.StorageDriver.HasValue ? _Storage.For(obj.StorageDriver.Value) : _Storage;
        }

        // FP4.9: the metadata object of an inline or piece-list version is in its record; a record made before it was carried there
        // is asked for through its row, which the backup holds. (A backup taken before 0.7.0 has no such version.)
        private async Task<object?> MetadataObjectOfAsync(BackupObjectRecord obj, CancellationToken token)
        {
            if (!obj.HasMetadataObject) return null;
            if (obj.MetadataObjectJson != null) return MetadataObjectCodec.Decode(obj.MetadataObjectJson);
            Extent? row = await _Db.Extents.ReadByIdAsync(obj.ExtentId, token).ConfigureAwait(false);
            return row != null ? MetadataObjectCodec.Decode(row.MetadataObjectJson) : null;
        }

        private async Task RestoreStringAsync(IBackupMethods backups, BackupObjectRecord obj, Container target, CancellationToken token)
        {
            Extent restored = new Extent
            {
                Id = IdGenerator.GenerateExtentId(),
                ContainerId = target.Id,
                Key = obj.Key,
                State = ExtentStateEnum.Active,
                SizeBytes = obj.SizeBytes,
                Sha256 = obj.Sha256,
                Md5 = obj.Md5,
                Etag = obj.Etag,
                ContentType = obj.ContentType,
                StorageDriver = DriverOf(obj).Type,
                StorageLocation = obj.StorageLocation,
                HasMetadataObject = obj.HasMetadataObject,
                Labels = new List<string>(obj.Labels),
                Tags = new Dictionary<string, string>(obj.Tags),
                CreatedUtc = obj.CreatedUtc,
                LastUpdateUtc = DateTime.UtcNow,
                ExpiresUtc = obj.ExpiresUtc,
                ValueType = ValueTypeEnum.String,
                FileExtentId = String.IsNullOrEmpty(obj.FileExtentId) ? obj.ExtentId : obj.FileExtentId,
                // S06: a record from a backup taken before the attributes existed has none, so the object has none.
                Attributes = ObjectAttributes.CloneOrNull(obj.Attributes),
                // FP1.9: the record's file attributes (the defaults for a record without them), not the target key's.
                Posix = obj.Posix?.Clone() ?? PosixAttributes.Defaults,
                PosixExplicit = true,
                // FP4.6: the object ID the record holds, which the database gives the restored object when no other object has
                // it (an object restored where it was keeps its NFS file handles); else the key's own, or a new one.
                ObjectId = obj.ObjectId
            };

            // The link count is the number of names the object has here, not the number it had: a link that is restored after it counts itself.
            if (restored.Posix.LinkCount != 1) restored.Posix.LinkCount = (await _Db.Extents.ReadActiveAsync(target.Id, obj.Key, token).ConfigureAwait(false))?.Posix?.LinkCount ?? 1;

            // V5.2: in an enabled target a restored version keeps its version ID unless the key already has it.
            if (target.VersioningState == ContainerVersioningStateEnum.Enabled && VersionIdGenerator.IsValid(obj.VersionId)
                && await _Db.Extents.ReadVersionAsync(target.Id, obj.Key, obj.VersionId, token).ConfigureAwait(false) == null)
            {
                restored.VersionId = obj.VersionId;
            }

            // Sharing the file costs nothing, but a rebuild from storage alone finds in a file only the key and container that its
            // header names. Anywhere else, or behind a newer version, the object gets a file of its own.
            // FP1.3: inline content and piece lists have no file to share; they are copied into a file of their own.
            bool hasFile = !obj.ContentForm.HasValue || obj.ContentForm.Value == ContentFormEnum.Extent;
            ExtentHeader source = hasFile
                ? await DriverOf(obj).ReadHeaderAsync(obj.StorageLocation, token).ConfigureAwait(false)
                : new ExtentHeader { ExtentId = obj.ExtentId, ContainerId = obj.ContainerId, Key = obj.Key, Object = await MetadataObjectOfAsync(obj, token).ConfigureAwait(false) };
            bool shares = hasFile && String.Equals(source.ContainerId, target.Id, StringComparison.Ordinal) && String.Equals(source.Key, obj.Key, StringComparison.Ordinal)
                && await backups.CanShareFileAsync(restored.FileExtentId, target.Id, obj.Key, target.IsVersioned, token).ConfigureAwait(false);

            _Cache.Get(target.Id)?.Remove(obj.Key);
            string? oldId = shares
                ? await ReplaceSharingAsync(restored, source, token).ConfigureAwait(false)
                : await ReplaceWithCopyAsync(restored, source, target, obj, token).ConfigureAwait(false);
            _Cache.Get(target.Id)?.Remove(obj.Key);

            if (oldId != null)
            {
                Extent? old = await _Db.Extents.ReadByIdAsync(oldId, token).ConfigureAwait(false);
                if (old != null) await _Deletes.FinishTombstonedAsync(old, token).ConfigureAwait(false);
            }
            await RestoreNameKindAsync(obj, target, token).ConfigureAwait(false);
            PublishWritten(target, obj.Key, restored.Id, restored.SizeBytes, restored.ExpiresUtc, ValueTypeEnum.String);
        }

        /// <summary>
        /// A symbolic link is a string whose content is its target, marked by its content type; its entry is marked again so the
        /// file protocols see a link, not a file (archive/FILE_PROTOCOLS_PLAN.md FP4.6).
        /// </summary>
        private async Task RestoreNameKindAsync(BackupObjectRecord obj, Container target, CancellationToken token)
        {
            if (_Db.Namespace == null || !String.Equals(obj.ContentType, PepperX.Core.Database.Memory.MemoryNamespaceMethods.SymlinkContentType, StringComparison.Ordinal)) return;
            if (obj.SizeBytes <= 0 || obj.SizeBytes > Constants.MaxSymlinkTargetBytes) return;
            Extent? live = await _Db.Extents.ReadActiveAsync(target.Id, obj.Key, token).ConfigureAwait(false);
            if (live == null) return;
            await using (ExtentPayloadStream payload = await _Content.OpenAsync(live, null, null, false, token).ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                await payload.CopyToAsync(ms, token).ConfigureAwait(false);
                await _Db.Namespace.MarkSymlinkAsync(target.Id, obj.Key, Encoding.UTF8.GetString(ms.ToArray()), token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Give restored objects the other names their records hold (hard links, export format 3), once every record is restored,
        /// so each name's folder exists. A name that is taken by another object is left alone, with a warning.
        /// </summary>
        private async Task RestoreLinksAsync(JobStepContext context, List<KeyValuePair<Container, BackupObjectRecord>> linked, BackupRestoreResult result, CancellationToken token)
        {
            if (_Db.Namespace == null) return;
            foreach (KeyValuePair<Container, BackupObjectRecord> pair in linked)
            {
                HardLinkRestorer links = new HardLinkRestorer(_Db, _Deletes, pair.Key);
                foreach (string name in pair.Value.Links ?? new List<string>())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        // A restore without ClearTarget replaces what the backup names: the name goes back to the restored object.
                        await links.LinkNameAsync(pair.Value.Key, name, token, () => context.CheckpointAsync("restore-unlinked")).ConfigureAwait(false);
                        await context.CheckpointAsync("restore-link").ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && ex is not JobLeaseLostException)
                    {
                        result.Failed++;
                        Warn(result.Warnings, "The hard link '" + RedisKeyCodec.Display(name) + "' of key '" + RedisKeyCodec.Display(pair.Value.Key) + "' in container '" + pair.Key.Name + "' could not be restored: " + ex.Message);
                    }
                }
            }
        }

        /// <summary>
        /// Make a restored string live on the file of the extent that the backup kept. That file can be marked as deleted, or carry an
        /// expiry that the object did not have. What a crash leaves is at worst a deleted value that a rebuild brings back.
        /// </summary>
        private async Task<string?> ReplaceSharingAsync(Extent restored, ExtentHeader source, CancellationToken token)
        {
            string fileExtentId = restored.FileExtentId!;
            ExtentExpiryRecord? record = await _Storage.For(restored).ReadExpiryRecordAsync(restored.StorageLocation, token).ConfigureAwait(false);
            DateTime? stored = record != null ? record.ExpiresUtc : source.ExpiresUtc;
            // Until the commit the file can still be that of the live value, so it gets the later expiry of both.
            DateTime? later = stored.HasValue && restored.ExpiresUtc.HasValue ? (stored.Value > restored.ExpiresUtc.Value ? stored : restored.ExpiresUtc) : null;
            string? oldId;
            try
            {
                if (later != stored) await WriteExpiryAsync(restored, later, token).ConfigureAwait(false);
                oldId = await ReplaceAsync(restored, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                await _Deletes.Reclaimer.MarkForBackupsOnlyAsync(new string[] { fileExtentId }, CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            // From here on nobody marks the file. Somebody could have until the commit.
            record = await _Storage.For(restored).ReadExpiryRecordAsync(restored.StorageLocation, token).ConfigureAwait(false);
            stored = record != null ? record.ExpiresUtc : source.ExpiresUtc;
            if (stored != restored.ExpiresUtc)
            {
                Extent? live = await _Db.Extents.ReadByIdAsync(restored.Id, token).ConfigureAwait(false);
                if (live != null && live.State == ExtentStateEnum.Active) await WriteExpiryAsync(restored, live.ExpiresUtc, token).ConfigureAwait(false);
            }
            return oldId;
        }

        private Task WriteExpiryAsync(Extent restored, DateTime? expiresUtc, CancellationToken token)
        {
            ExtentExpiryRecord record = new ExtentExpiryRecord { ExtentId = restored.FileExtentId!, ExpiresUtc = expiresUtc, UpdatedUtc = DateTime.UtcNow };
            return _Storage.For(restored).WriteExpiryRecordAsync(restored.StorageLocation, record, token);
        }

        /// <summary>
        /// Make a restored string live on a copy of the file that the backup kept, with a header for its own container and version.
        /// </summary>
        private async Task<string?> ReplaceWithCopyAsync(Extent restored, ExtentHeader source, Container target, BackupObjectRecord obj, CancellationToken token)
        {
            string from = restored.StorageLocation;
            IExtentStorageDriver fromDriver = _Storage.For(restored);
            if (target.VersioningState == ContainerVersioningStateEnum.Enabled && !VersionIdGenerator.IsValid(restored.VersionId)) restored.VersionId = VersionIdGenerator.Generate();
            ExtentHeader header = new ExtentHeader
            {
                ExtentId = restored.Id,
                ContainerId = target.Id,
                ContainerName = target.Name,
                Key = restored.Key,
                ContentType = restored.ContentType,
                Etag = restored.Etag,
                Labels = new List<string>(restored.Labels),
                Tags = new Dictionary<string, string>(restored.Tags),
                Object = source.Object,
                CreatedUtc = restored.CreatedUtc,
                ExpiresUtc = restored.ExpiresUtc,
                Attributes = ObjectAttributes.CloneOrNull(restored.Attributes),
                Posix = PosixAttributes.NullIfDefault(restored.Posix),
                VersionId = target.VersioningState == ContainerVersioningStateEnum.Enabled ? restored.VersionId
                    : (target.VersioningState == ContainerVersioningStateEnum.Suspended ? Constants.NullVersionId : null)
            };
            restored.FileExtentId = null;
            restored.StorageDriver = _Storage.Type;
            restored.StorageLocation = _Storage.ResolveLocation(target.Id, restored.Id) ?? String.Empty;
            Extent intent = new Extent
            {
                Id = restored.Id,
                ContainerId = target.Id,
                Key = restored.Key,
                State = ExtentStateEnum.Pending,
                StorageDriver = _Storage.Type,
                StorageLocation = restored.StorageLocation
            };
            await _Db.Extents.RecordPendingAsync(intent, token).ConfigureAwait(false);
            try
            {
                bool hasFile = !obj.ContentForm.HasValue || obj.ContentForm.Value == ContentFormEnum.Extent;
                await using (ExtentPayloadStream stream = hasFile
                    ? await fromDriver.OpenReadAsync(from, true, token).ConfigureAwait(false)
                    : await _Content.OpenRecordAsync(obj, null, null, true, token).ConfigureAwait(false))
                {
                    await _Storage.WriteAsync(header, stream, token).ConfigureAwait(false);
                }
                // The intent row becomes the live one.
                restored.State = ExtentStateEnum.Pending;
                string? oldId = await ReplaceAsync(restored, token).ConfigureAwait(false);
                restored.State = ExtentStateEnum.Active;
                return oldId;
            }
            catch (Exception)
            {
                try
                {
                    await _Db.Extents.AbandonPendingAsync(restored.Id, ct => _Storage.DeleteAsync(intent.StorageLocation, ct), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging?.Debug(_Header + "could not abandon extent " + restored.Id + ", the janitor will: " + ex.Message);
                }
                throw;
            }
        }

        private async Task<string?> ReplaceAsync(Extent restored, CancellationToken token)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return await _Db.Extents.ReplaceAsync(restored, token).ConfigureAwait(false);
                }
                catch (ConcurrentModificationException) when (attempt < 3)
                {
                    await Task.Delay(5 * (attempt + 1), token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// What a restore job keeps between its steps on one controller.
        /// </summary>
        private sealed class RestorePlan
        {
            internal BackupExport Export { get; }

            internal List<BackupObjectRecord> Records { get; }

            internal Dictionary<string, Container> Targets { get; }

            internal RestorePlan(BackupExport export, List<BackupObjectRecord> records, Dictionary<string, Container> targets)
            {
                Export = export;
                Records = records;
                Targets = targets;
            }
        }

        /// <summary>
        /// Write the first snapshot of a restored value now, not after the snapshot delay: the file of the backup may be marked as
        /// deleted, so until then a rebuild from storage alone would find neither.
        /// </summary>
        private async Task SnapshotRestoredAsync(string extentId, CancellationToken token)
        {
            if (_Snapshots == null) return;
            try
            {
                if (await _Snapshots.WriteSnapshotAsync(extentId, token).ConfigureAwait(false)) return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging?.Warn(_Header + "the first snapshot of restored value " + extentId + " failed and will be tried again: " + ex.Message);
            }
            _Snapshots.MarkDirty(extentId);
        }

        private static bool HasHistory(List<BackupObjectRecord> records)
        {
            foreach (BackupObjectRecord obj in records)
            {
                if (obj.IsDeleteMarker || obj.State == ExtentStateEnum.Noncurrent) return true;
            }
            return false;
        }

        private async Task RestoreMarkerAsync(BackupObjectRecord obj, Container target, CancellationToken token)
        {
            // A delete without a version ID at this point of the key's history: a marker in a versioned target, a
            // plain delete in an unversioned one.
            _Cache.Get(target.Id)?.Remove(obj.Key);
            ExtentCurrentDeleteResult deleted = await _Db.Extents.DeleteCurrentAsync(target.Id, obj.Key, false, true, token).ConfigureAwait(false);
            _Cache.Get(target.Id)?.Remove(obj.Key);
            foreach (Extent tomb in deleted.Reclaimed) await _Deletes.FinishTombstonedAsync(tomb, token).ConfigureAwait(false);
        }

        private async Task RestoreStructuredAsync(IBackupMethods backups, BackupObjectRecord obj, Container target, CancellationToken token)
        {
            ValueEnvelope value;
            await using (ExtentPayloadStream stream = await DriverOf(obj).OpenReadAsync(obj.StorageLocation, true, token).ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms, token).ConfigureAwait(false);
                value = ValueSnapshotCodec.Decode(ms.ToArray());
            }
            if (value.ValueType != obj.ValueType) throw new InvalidDataException("the snapshot holds a " + value.ValueType + ", the backup says " + obj.ValueType);

            Extent restored = new Extent
            {
                Id = IdGenerator.GenerateExtentId(),
                ContainerId = target.Id,
                Key = obj.Key,
                State = ExtentStateEnum.Active,
                Sha256 = String.Empty,
                StorageDriver = _Storage.Type,
                Labels = new List<string>(obj.Labels),
                Tags = new Dictionary<string, string>(obj.Tags),
                CreatedUtc = obj.CreatedUtc,
                ExpiresUtc = obj.ExpiresUtc,
                ValueType = obj.ValueType,
                EncodingHint = obj.EncodingHint
            };

            // D10, V25: as for strings (V5.2), in an enabled target a restored version keeps its version ID unless the
            // key already has it; the restore retires the key's current value by the versioning rules, so a backup taken
            // with versions replays a structured key's history in version order too.
            if (target.VersioningState == ContainerVersioningStateEnum.Enabled && VersionIdGenerator.IsValid(obj.VersionId)
                && await _Db.Extents.ReadVersionAsync(target.Id, obj.Key, obj.VersionId, token).ConfigureAwait(false) == null)
            {
                restored.VersionId = obj.VersionId;
            }

            _Cache.Get(target.Id)?.Remove(obj.Key);
            IReadOnlyList<Extent> replaced = await backups.RestoreStructuredAsync(restored, value, token).ConfigureAwait(false);
            _Cache.Get(target.Id)?.Remove(obj.Key);
            await SnapshotRestoredAsync(restored.Id, token).ConfigureAwait(false);
            foreach (Extent old in replaced) await _Deletes.FinishTombstonedAsync(old, token).ConfigureAwait(false);
            PublishWritten(target, obj.Key, restored.Id, restored.SizeBytes, restored.ExpiresUtc, obj.ValueType);
        }

        private async Task<Container> EnsureNamedContainerAsync(string name, CancellationToken token)
        {
            Container? existing = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
            if (existing != null) return existing;
            try
            {
                await _Containers.CreateAsync(new ContainerCreateRequest { Name = name }, token).ConfigureAwait(false);
            }
            catch (PepperXException)
            {
                // Created concurrently is fine; anything else (an invalid name) is the caller's error.
                if (await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false) == null) throw;
            }
            return await _Containers.RequireAsync(name, token).ConfigureAwait(false);
        }

        private async Task<Container> EnsureContainerAsync(ContainerManifest manifest, CancellationToken token)
        {
            Container? byId = await _Db.Containers.ReadByIdAsync(manifest.Id, token).ConfigureAwait(false);
            if (byId != null) return byId;
            Container? byName = await _Db.Containers.ReadByNameAsync(manifest.Name, token).ConfigureAwait(false);
            if (byName != null) return byName;

            // Recreate the deleted container with its identifier and settings (its RESP index only if still free).
            Container container = new Container { Id = manifest.Id, Name = manifest.Name, Tags = new Dictionary<string, string>(manifest.Tags) };
            container.Cache = manifest.Cache;
            container.MultipartUploadExpiryDays = manifest.MultipartUploadExpiryDays;
            container.DefaultTtlSeconds = manifest.DefaultTtlSeconds;
            container.RespDatabaseIndex = manifest.RespDatabaseIndex;
            manifest.ApplyFileSettings(container);
            try
            {
                await _Db.Containers.CreateAsync(container, token).ConfigureAwait(false);
            }
            catch (Exception) when (manifest.RespDatabaseIndex.HasValue)
            {
                container.RespDatabaseIndex = null;
                await _Db.Containers.CreateAsync(container, token).ConfigureAwait(false);
            }
            await ApplyVersioningAsync(manifest, token).ConfigureAwait(false);
            await ProtectionRestorer.RestoreAsync(_Db, manifest, null, token).ConfigureAwait(false);
            Container created = await _Db.Containers.ReadByIdAsync(manifest.Id, token).ConfigureAwait(false) ?? throw new ContainerNotFoundException(manifest.Name);
            await _Storage.WriteContainerManifestAsync(ToManifest(created), token).ConfigureAwait(false);
            return created;
        }

        private async Task ApplyVersioningAsync(ContainerManifest manifest, CancellationToken token)
        {
            // V5.3: a recreated container gets the versioning state and retention it had (suspended needs enabled first).
            if (manifest.VersioningState != ContainerVersioningStateEnum.Unversioned)
                await _Db.Containers.UpdateVersioningAsync(manifest.Id, manifest.VersioningState, token).ConfigureAwait(false);
            if (manifest.NoncurrentVersionExpirationDays.HasValue || manifest.NewerNoncurrentVersions.HasValue || manifest.ExpiredObjectDeleteMarkerCleanup)
            {
                ContainerRetentionSettings retention = new ContainerRetentionSettings
                {
                    NoncurrentVersionExpirationDays = manifest.NoncurrentVersionExpirationDays,
                    NewerNoncurrentVersions = manifest.NewerNoncurrentVersions,
                    ExpiredObjectDeleteMarkerCleanup = manifest.ExpiredObjectDeleteMarkerCleanup
                };
                await _Db.Containers.UpdateRetentionAsync(manifest.Id, retention, token).ConfigureAwait(false);
            }
        }

        private static ContainerManifest ToManifest(Container container)
        {
            return new ContainerManifest
            {
                Id = container.Id,
                Name = container.Name,
                Tags = new Dictionary<string, string>(container.Tags),
                CreatedUtc = container.CreatedUtc,
                ProtectionPolicyId = container.ProtectionPolicyId,
                Volatile = container.Volatile,
                RespDatabaseIndex = container.RespDatabaseIndex,
                MultipartUploadExpiryDays = container.MultipartUploadExpiryDays,
                DefaultTtlSeconds = container.DefaultTtlSeconds,
                Cache = container.Cache,
                VersioningState = container.VersioningState,
                NoncurrentVersionExpirationDays = container.NoncurrentVersionExpirationDays,
                NewerNoncurrentVersions = container.NewerNoncurrentVersions,
                ExpiredObjectDeleteMarkerCleanup = container.ExpiredObjectDeleteMarkerCleanup
            }.WithFileSettings(container);
        }

        private void PublishWritten(Container container, string key, string extentId, long size, DateTime? expiresUtc, ValueTypeEnum valueType)
        {
            if (_Events == null || !_Events.Enabled) return;
            _Events.Publish(new ObjectEvent
            {
                EventType = valueType == ValueTypeEnum.String ? ObjectEventTypeEnum.Written : ObjectEventTypeEnum.Modified,
                ContainerId = container.Id,
                ContainerName = container.Name,
                Key = key,
                ExtentId = extentId,
                SizeBytes = size,
                ValueType = valueType,
                Command = valueType == ValueTypeEnum.String ? null : "restore",
                ExpiresUtc = expiresUtc,
                TimestampUtc = DateTime.UtcNow
            });
        }

        private void PublishBackupEvent(ObjectEventTypeEnum type, string backupId, string? name, string? containerId, string? containerName, long? bytes)
        {
            if (_Events == null || !_Events.Enabled) return;
            _Events.Publish(new ObjectEvent
            {
                EventType = type,
                ContainerId = containerId ?? String.Empty,
                ContainerName = containerName ?? String.Empty,
                Key = backupId,
                BackupId = backupId,
                Reason = name,
                SizeBytes = bytes,
                TimestampUtc = DateTime.UtcNow
            });
        }

        private static void Warn(List<string> warnings, string message)
        {
            if (warnings.Count < _MaxWarnings) warnings.Add(message);
        }

        #endregion

        #region Private-Classes

        private sealed class CaptureSink : IBackupCaptureSink, IAsyncDisposable
        {
            internal HashSet<string> ContainerIds { get; } = new HashSet<string>(StringComparer.Ordinal);

            private static readonly string _Prefix = "{\"FormatVersion\":" + BackupExport.CurrentFormatVersion + ",\"Objects\":[";
            private readonly BackupService _Owner;
            private readonly JobStepContext _Context;
            private long _Reported = 0;
            private readonly string _Path;
            private FileStream? _File;
            private StreamWriter? _Writer;
            private bool _First = true;
            private DateTime _LastProgressUtc = DateTime.MinValue;

            internal CaptureSink(BackupService owner, JobStepContext context, string path)
            {
                _Owner = owner;
                _Context = context;
                _Reported = context.Job.UnitsDone;
                _Path = path;
            }

            internal async Task OpenAsync()
            {
                _File = new FileStream(_Path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);
                _Writer = new StreamWriter(_File, new UTF8Encoding(false), 81920);
                await _Writer.WriteAsync(_Prefix).ConfigureAwait(false);
                _First = true;
            }

            internal async Task CloseAsync(string containersJson, string functionsJson, string backupJson)
            {
                if (_Writer == null) throw new InvalidOperationException("The export is not open.");
                await _Writer.WriteAsync("],\"Containers\":").ConfigureAwait(false);
                await _Writer.WriteAsync(containersJson).ConfigureAwait(false);
                await _Writer.WriteAsync(",\"Functions\":").ConfigureAwait(false);
                await _Writer.WriteAsync(functionsJson).ConfigureAwait(false);
                await _Writer.WriteAsync(",\"Backup\":").ConfigureAwait(false);
                await _Writer.WriteAsync(backupJson).ConfigureAwait(false);
                await _Writer.WriteAsync("}").ConfigureAwait(false);
                await _Writer.FlushAsync().ConfigureAwait(false);
                await DisposeAsync().ConfigureAwait(false);
            }

            public async Task OnObjectAsync(BackupObjectRecord record, CancellationToken token)
            {
                if (_Writer == null) throw new InvalidOperationException("The export is not open.");
                if (!_First) await _Writer.WriteAsync(",").ConfigureAwait(false);
                _First = false;
                // FP4.6 (format 3): a current file with more than one name records the others, so a restore brings back every
                // hard link of it as one object. Only such files cost the lookup.
                if (record.ValueType == ValueTypeEnum.String && !record.IsDeleteMarker && record.State == ExtentStateEnum.Active
                    && record.Posix != null && record.Posix.LinkCount > 1 && record.ObjectId > 0 && _Owner._Db.Namespace != null)
                {
                    List<string> names = await _Owner._Db.Namespace.NamesOfAsync(record.ContainerId, record.ObjectId, token).ConfigureAwait(false);
                    names.RemoveAll(n => String.Equals(n, record.Key, StringComparison.Ordinal));
                    if (names.Count > 0) record.Links = names;
                }
                await _Writer.WriteAsync(_Owner._Serializer.SerializeJson(record) ?? "{}").ConfigureAwait(false);
                ContainerIds.Add(record.ContainerId);
            }

            public Task<BackupSnapshotCapture> WriteSnapshotAsync(Extent live, ValueEnvelope value, CancellationToken token)
            {
                return _Owner.WriteCaptureSnapshotAsync(live, value, token);
            }

            public async Task OnProgressAsync(long planned, long processed, CancellationToken token)
            {
                DateTime now = DateTime.UtcNow;
                if (processed != 0 && processed < planned && now - _LastProgressUtc < _Owner._ProgressInterval) return;
                _LastProgressUtc = now;
                // The job's count is what the backup shows while it is taken; a capture that starts over counts from zero again.
                await _Context.ReportAsync(processed - _Reported, planned, 0, token).ConfigureAwait(false);
                _Reported = processed;
            }

            public async Task OnRestartAsync(CancellationToken token)
            {
                if (_Writer == null || _File == null) throw new InvalidOperationException("The export is not open.");
                await _Writer.FlushAsync(token).ConfigureAwait(false);
                _File.SetLength(0);
                _File.Position = 0;
                await _Writer.WriteAsync(_Prefix).ConfigureAwait(false);
                _First = true;
                ContainerIds.Clear();
            }

            public async ValueTask DisposeAsync()
            {
                if (_Writer != null)
                {
                    await _Writer.DisposeAsync().ConfigureAwait(false);
                    _Writer = null;
                }
                if (_File != null)
                {
                    await _File.DisposeAsync().ConfigureAwait(false);
                    _File = null;
                }
            }
        }

        #endregion
    }
}
