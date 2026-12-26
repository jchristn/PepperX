namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Text.RegularExpressions;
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
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using SyslogLogging;

    /// <summary>
    /// Container snapshots and clones (archive/SNAPSHOTS_AND_CLONES_PLAN.md). A snapshot is a read-only view of one container at one
    /// instant that holds the container's payloads by reference; a clone is a new, independent container copied from a snapshot.
    /// Rollback makes a container match one of its snapshots, after taking a safety snapshot of what it replaces.
    /// </summary>
    public sealed class SnapshotService
    {
        #region Public-Members

        /// <summary>
        /// Whether snapshots can be taken on this node (a metadata database, Durable or Memory, with snapshots enabled).
        /// </summary>
        public bool Available => _Methods != null && _Settings.Enabled;

        /// <summary>
        /// Whether this node keeps snapshots at all. Existing snapshots can be read, listed, and deleted while
        /// <c>Snapshots.Enabled</c> is false; only new snapshots, clones, rollback, and restore are refused then.
        /// </summary>
        public bool Supported => _Methods != null;

        #endregion

        #region Private-Members

        private const string _Header = "[SnapshotService] ";
        private const int _MaxWarnings = 100;
        private const int _CapturePageSize = 1000;
        private static readonly Regex _TokenPattern = new Regex("^" + Constants.SnapshotIdPrefix + "[A-Za-z0-9_]{1,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private const int _MaxScheduleNameLength = 64;
        private static readonly Regex _NamePattern = new Regex("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly TimeSpan _TouchInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan _ProgressInterval = TimeSpan.FromSeconds(1);

        private readonly IMetadataDatabaseDriver _Db;
        private static readonly TimeSpan _PeerCheckInterval = TimeSpan.FromSeconds(5);
        private DateTime _PeersCheckedUntil = DateTime.MinValue;
        private string? _OlderPeer = null;
        private readonly SemaphoreSlim? _HoldSlots;
        private readonly ISnapshotMethods? _Methods;
        private readonly IExtentStorageDriver _Storage;
        private readonly ContentResolver _Content;
        private readonly PepperXSettings _AllSettings;
        private readonly ContainerService _Containers;
        private readonly BackupService _Backups;
        private readonly ObjectDeleteService _Deletes;
        private readonly ContainerCacheManager _Cache;
        private readonly ObjectEventBus? _Events;
        private readonly string? _NodeId;
        private readonly LoggingModule? _Logging;
        private readonly PepperXSerializer _Serializer = new PepperXSerializer();
        // Requests run their own jobs; a worker only takes over what a stopped controller left, and retries.
        private const int _WorkersPerKind = 1;
        private const string _NotLinkedField = "NotLinked";
        private const int _MaxFailedKeysNamed = 5;
        private readonly JobHostService _Jobs;
        private readonly ServiceJobHandler _CloneJobs;
        private readonly ServiceJobHandler _ScheduleJobs;
        private readonly ServiceJobHandler _DeleteJobs;
        private readonly bool _IsMemory;
        private readonly ConcurrentDictionary<string, string> _CopyingFrom = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        private const int _MaxRollbackChanges = 1000;
        private readonly ConcurrentDictionary<SnapshotUse, string> _InUse = new ConcurrentDictionary<SnapshotUse, string>();

        private SnapshotSettings _Settings => _AllSettings.Snapshots;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="storage">Extent storage.</param>
        /// <param name="settings">Settings (read live, so changes apply without a restart).</param>
        /// <param name="containers">Container service.</param>
        /// <param name="backups">Backup service (its per-record restore and snapshot-file writer are reused).</param>
        /// <param name="deletes">Delete service.</param>
        /// <param name="cache">Container cache manager.</param>
        /// <param name="events">Event bus, or null.</param>
        /// <param name="nodeId">This node's identifier, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="jobs">The controller's job host, or null to run this service's jobs in its own calls only.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public SnapshotService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings, ContainerService containers, BackupService backups, ObjectDeleteService deletes, ContainerCacheManager cache, ObjectEventBus? events = null, string? nodeId = null, LoggingModule? logging = null, JobHostService? jobs = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Methods = db.Snapshots;
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Content = new ContentResolver(db, storage);
            _AllSettings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Backups = backups ?? throw new ArgumentNullException(nameof(backups));
            _Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
            _Cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _Events = events;
            _NodeId = nodeId;
            _Logging = logging;
            _IsMemory = db.DatabaseType == DatabaseTypeEnum.Memory;
            _HoldSlots = _IsMemory ? null : new SemaphoreSlim(Math.Max(1, settings.Database.MaxPoolSize / 4));
            _Jobs = jobs ?? new JobHostService(db, settings, String.IsNullOrEmpty(nodeId) ? Environment.MachineName : nodeId, null, logging);
            _CloneJobs = new ServiceJobHandler(
                new JobKindInfo { Kind = JobKinds.Clone, Description = "Copies a snapshot into a new container.", Unit = "objects", Cancellable = true, Retryable = false },
                _ => _WorkersPerKind, RunCloneStepAsync, EndCloneAsync);
            _DeleteJobs = new ServiceJobHandler(
                new JobKindInfo { Kind = JobKinds.SnapshotDelete, Description = "Frees the manifest and extents of a deleted snapshot.", Unit = "extents" },
                _ => _WorkersPerKind, (context, ct) => RunDeleteStepAsync(context, null, ct));
            _ScheduleJobs = new ServiceJobHandler(
                new JobKindInfo { Kind = JobKinds.SnapshotSchedule, Description = "Takes the snapshot a snapshot schedule asks for and applies the schedule's keep rules.", Unit = "snapshots", Cancellable = true },
                _ => _WorkersPerKind, (context, ct) => RunScheduleStepAsync(context, null, ct));
            if (db.Snapshots != null)
            {
                _Jobs.RegisterOnce(_ScheduleJobs);
                _Jobs.RegisterOnce(_CloneJobs);
                if (!_IsMemory) _Jobs.RegisterOnce(_DeleteJobs);
            }
        }

        #endregion

        #region Public-Members

        /// <summary>
        /// The object write service Memory mode restores strings through (SN9); set by the server. Durable mode restores rows
        /// through the backup service instead.
        /// </summary>
        public ObjectWriteService? MemoryWrites { get; set; } = null;

        /// <summary>
        /// The data-type engine Memory mode restores structured values through (SN9); set by the server.
        /// </summary>
        public PepperX.Core.DataTypes.Engine.IValueEngine? MemoryEngine { get; set; } = null;

        /// <summary>
        /// The data-type engine whose Query Engine catalog a snapshot keeps and a clone recreates (SN10); set by the server in
        /// both modes. When null, snapshots keep no catalog and clones get no indexes.
        /// </summary>
        public IDataTypeEngine? SearchEngine { get; set; } = null;

        #endregion

        #region Public-Methods-Snapshots

        /// <summary>
        /// Take a snapshot of a container and wait for it to be ready.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="request">Request, or null for defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The ready snapshot.</returns>
        public Task<Snapshot> CreateAsync(string containerName, SnapshotCreateRequest? request, CancellationToken token = default)
        {
            return CreateAsync(containerName, request, SnapshotKindEnum.Manual, null, token);
        }

        /// <summary>
        /// Take a snapshot of a container of a given kind and wait for it to be ready.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="request">Request, or null for defaults.</param>
        /// <param name="kind">Kind.</param>
        /// <param name="scheduleId">Schedule that took it, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The ready snapshot.</returns>
        public async Task<Snapshot> CreateAsync(string containerName, SnapshotCreateRequest? request, SnapshotKindEnum kind, string? scheduleId, CancellationToken token = default)
        {
            SnapshotTelemetry.SetStallLimit(_Settings.MaxCaptureStallMs);
            long started = Stopwatch.GetTimestamp();
            using (Activity? span = SnapshotTelemetry.Start("capture"))
            {
                span?.SetTag("pepperx.kind", kind.ToString());
                try
                {
                    Snapshot ready = await CreateCoreAsync(containerName, request, kind, scheduleId, token).ConfigureAwait(false);
                    SnapshotTelemetry.RecordCapture(kind, Stopwatch.GetElapsedTime(started).TotalSeconds, ready.CaptureStallMs, true);
                    span?.SetTag("pepperx.snapshot.objects", ready.ObjectCount);
                    return ready;
                }
                catch (Exception ex)
                {
                    SnapshotTelemetry.RecordCapture(kind, Stopwatch.GetElapsedTime(started).TotalSeconds, 0, false);
                    span?.SetStatus(ActivityStatusCode.Error, ex.Message);
                    throw;
                }
            }
        }

        private async Task<Snapshot> CreateCoreAsync(string containerName, SnapshotCreateRequest? request, SnapshotKindEnum kind, string? scheduleId, CancellationToken token)
        {
            ISnapshotMethods methods = Require();
            await RequireCurrentPeersAsync(token).ConfigureAwait(false);
            request ??= new SnapshotCreateRequest();
            Container container = await _Containers.RequireAsync(containerName, token).ConfigureAwait(false);

            string name = String.IsNullOrWhiteSpace(request.Name) ? DefaultName(kind == SnapshotKindEnum.Safety ? "pre-rollback" : "snap") : request.Name.Trim();
            ValidateName(name, "snapshot");
            DateTime? expires = ResolveExpiry(request);

            if (kind == SnapshotKindEnum.Manual || kind == SnapshotKindEnum.Scheduled)
            {
                long count = await methods.CountLimitedAsync(container.Id, token).ConfigureAwait(false);
                if (count >= _Settings.MaxPerContainer)
                {
                    throw new PepperXException(ApiErrorEnum.SnapshotLimitReached, 409, "Container '" + container.Name + "' has " + count + " snapshot(s), the most Snapshots.MaxPerContainer allows; delete one first, or raise Snapshots.MaxPerContainer.");
                }
            }

            Snapshot snapshot = new Snapshot
            {
                Id = IdGenerator.GenerateSnapshotId(),
                ContainerId = container.Id,
                ContainerName = container.Name,
                Name = name,
                Description = request.Description,
                State = SnapshotStateEnum.Capturing,
                Kind = kind,
                NodeId = _NodeId,
                ExpiresUtc = expires,
                ScheduleId = scheduleId,
                CreatedUtc = DateTime.UtcNow
            };
            if (!await methods.CreateAsync(snapshot, token).ConfigureAwait(false))
            {
                // A Failed snapshot left by an earlier attempt gives its name up: it is deleted (its extents reclaimed) and the
                // capture takes the name, so a retry with the same name works.
                Snapshot? holder = await methods.ReadByNameAsync(container.Id, name, token).ConfigureAwait(false);
                bool taken = false;
                if (holder == null || holder.State == SnapshotStateEnum.Failed)
                {
                    if (holder != null)
                    {
                        _Logging?.Info(_Header + "snapshot " + holder.Id + " (" + name + ") of container '" + container.Name + "' is Failed; deleting it so a new capture can take the name");
                        try
                        {
                            await DeleteSnapshotAsync(holder, false, token).ConfigureAwait(false);
                        }
                        catch (SnapshotNotFoundException)
                        {
                            // Deleted meanwhile.
                        }
                    }
                    taken = await methods.CreateAsync(snapshot, token).ConfigureAwait(false);
                    if (!taken) holder = await methods.ReadByNameAsync(container.Id, name, token).ConfigureAwait(false) ?? holder;
                }
                if (!taken)
                {
                    string state = holder != null && holder.State == SnapshotStateEnum.Capturing
                        ? "; it is still being taken, so wait for it or choose another name"
                        : "; delete it or choose another name";
                    throw new PepperXException(ApiErrorEnum.Conflict, 409, "Container '" + container.Name + "' already has a snapshot named '" + name + "'" + state + ".");
                }
            }

            long ts = Stopwatch.GetTimestamp();

            // From here until the snapshot is Ready the row is kept fresh, however long one page, value, or manifest takes, so
            // that maintenance fails only captures whose node stopped.
            await using CaptureHeartbeat heartbeat = new CaptureHeartbeat(methods, snapshot.Id);

            SnapshotCaptureResult captured;
            string? catalogJson;
            try
            {
                // The catalog is read just before the objects are captured: an index created, altered, or dropped between the two
                // is the one gap (definitions change rarely; the objects themselves are captured at one instant). A snapshot whose
                // indexes cannot be read fails: its clones would lack them, and nothing would say so.
                SearchCatalogExport? catalog = await ExportSearchCatalogAsync(container, token).ConfigureAwait(false);
                catalogJson = catalog == null ? null : _Serializer.SerializeJson(catalog);
                SnapshotCaptureSink sink = new SnapshotCaptureSink(this, snapshot.Id);
                captured = await methods.CaptureAsync(snapshot, sink, _Settings.MaxCaptureStallMs, _Settings.CaptureAttempts, _CapturePageSize, token).ConfigureAwait(false);
                if (catalogJson != null) await methods.WriteSearchCatalogAsync(snapshot.Id, catalogJson, token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                string reason = ex is OperationCanceledException ? "The capture was cancelled; delete it and take another." : ex.Message;
                try
                {
                    IReadOnlyList<Extent> released = await methods.FailAsync(snapshot.Id, reason, CancellationToken.None).ConfigureAwait(false);
                    await _Deletes.Reclaimer.ReclaimManyAsync(released, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception inner)
                {
                    _Logging?.Warn(_Header + "could not mark snapshot " + snapshot.Id + " failed: " + inner.Message);
                }
                _Logging?.Warn(_Header + "snapshot " + snapshot.Id + " of container '" + container.Name + "' failed: " + reason);
                bool isDeleted = false;
                try
                {
                    isDeleted = await methods.ReadAsync(snapshot.Id, CancellationToken.None).ConfigureAwait(false) == null;
                    // Nobody asked for an implicit or a safety snapshot by itself, so a failed one is not left behind.
                    if (!isDeleted && (kind == SnapshotKindEnum.Implicit || kind == SnapshotKindEnum.Safety)) await DeleteQuietlyAsync(snapshot).ConfigureAwait(false);
                }
                catch (Exception inner)
                {
                    _Logging?.Warn(_Header + "could not read snapshot " + snapshot.Id + " after it failed: " + inner.Message);
                }
                if (ex is OperationCanceledException || ex is PepperXException) throw;
                if (isDeleted) throw DeletedWhileTaken(name);
                if (ex is PepperX.Core.Database.Postgresql.Implementations.CaptureFenceTimeoutException)
                {
                    throw new PepperXException(ApiErrorEnum.CaptureTimeout, 503, "Writers to container '" + container.Name + "' did not pause within Snapshots.MaxCaptureStallMs ("
                        + _Settings.MaxCaptureStallMs + " ms)" + (_IsMemory ? String.Empty : " after " + _Settings.CaptureAttempts + " attempt(s)") + "; try again, or raise Snapshots.MaxCaptureStallMs.", ex);
                }
                throw new PepperXException(ApiErrorEnum.Conflict, 409, "The snapshot of container '" + container.Name + "' could not be captured: " + reason, ex);
            }

            snapshot.AsOfUtc = captured.AsOfUtc;
            snapshot.ObjectCount = captured.ObjectCount;
            snapshot.VersionCount = captured.VersionCount;
            snapshot.TotalBytes = captured.TotalBytes;
            snapshot.CaptureStallMs = Math.Round(captured.StallMs, 3);

            // A Memory-mode snapshot does not outlive the process, so it has no manifest to rebuild from.
            string? manifest = _IsMemory ? null : await WriteManifestAsync(snapshot, catalogJson, token).ConfigureAwait(false);
            Snapshot? ready = await methods.CompleteAsync(snapshot, manifest, token).ConfigureAwait(false);
            if (captured.Released.Count > 0) await _Deletes.Reclaimer.ReclaimManyAsync(captured.Released, token).ConfigureAwait(false);
            if (ready == null)
            {
                Snapshot? now = await methods.ReadAsync(snapshot.Id, token).ConfigureAwait(false);
                if (now != null)
                {
                    // Another node gave the capture up; what it entered since is dropped.
                    IReadOnlyList<Extent> dropped = await methods.FailAsync(snapshot.Id, now.Error ?? "The capture was given up.", CancellationToken.None).ConfigureAwait(false);
                    await _Deletes.Reclaimer.ReclaimManyAsync(dropped, CancellationToken.None).ConfigureAwait(false);
                    throw new PepperXException(ApiErrorEnum.Conflict, 409, "The capture of snapshot '" + name + "' was given up after no sign of progress for Snapshots.StaleJobSeconds; take it again.");
                }

                throw DeletedWhileTaken(name);
            }

            foreach (string warning in captured.Warnings) _Logging?.Warn(_Header + "snapshot " + snapshot.Id + ": " + warning);
            _Logging?.Info(_Header + "snapshot " + ready.Id + " (" + ready.Name + ") of container '" + container.Name + "': " + ready.ObjectCount + " object(s), "
                + ready.VersionCount + " version(s), stall " + ready.CaptureStallMs.ToString("0.###", CultureInfo.InvariantCulture) + " ms, "
                + Stopwatch.GetElapsedTime(ts).TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms in all");
            Publish(ObjectEventTypeEnum.SnapshotCreated, ready.ContainerId, ready.ContainerName, ready.Id, ready.Name, ready.TotalBytes);
            return ready;
        }

        /// <summary>
        /// List snapshots, newest first: one container's (including those of a deleted container of that name), or every
        /// container's when <paramref name="containerName"/> is null.
        /// </summary>
        /// <param name="containerName">Container, or null for all.</param>
        /// <param name="request">Paging and filters.</param>
        /// <param name="allowedContainers">Only these containers' (an access scope), or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        public Task<EnumerationResult<Snapshot>> ListAsync(string? containerName, SnapshotListRequest? request, IReadOnlyCollection<string>? allowedContainers = null, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            request ??= new SnapshotListRequest();
            // A token is the identifier of the last snapshot of the previous page; anything else is refused, not used as a bound.
            if (request.ContinuationToken != null && !_TokenPattern.IsMatch(request.ContinuationToken))
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, "The continuation token is not valid.");
            if (allowedContainers != null && allowedContainers.Count > 1000)
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, "containers lists at most 1000 names; split the query.");
            return methods.EnumerateAsync(null, String.IsNullOrEmpty(containerName) ? null : containerName, allowedContainers, request.Kind, Math.Clamp(request.MaxResults, 1, 1000), request.ContinuationToken, request.Skip, token);
        }

        /// <summary>
        /// Read a container's snapshot by name or identifier. A snapshot outlives its container: for a deleted container, the
        /// snapshot is found by the name the container had.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="nameOrId">Snapshot name or identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshot.</returns>
        /// <exception cref="SnapshotNotFoundException">No such snapshot.</exception>
        public async Task<Snapshot> ReadAsync(string containerName, string nameOrId, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            if (String.IsNullOrWhiteSpace(containerName) || String.IsNullOrWhiteSpace(nameOrId)) throw new SnapshotNotFoundException(containerName ?? String.Empty, nameOrId ?? String.Empty);

            Container? container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false);
            if (container != null)
            {
                Snapshot? found = null;
                if (nameOrId.StartsWith(Constants.SnapshotIdPrefix, StringComparison.Ordinal))
                {
                    found = await methods.ReadAsync(nameOrId, token).ConfigureAwait(false);
                    if (found != null && !String.Equals(found.ContainerId, container.Id, StringComparison.Ordinal)) found = null;
                }
                found ??= await methods.ReadByNameAsync(container.Id, nameOrId, token).ConfigureAwait(false);
                if (found != null) return found;
            }

            Snapshot? orphan = await methods.ReadByContainerNameAsync(containerName, nameOrId, token).ConfigureAwait(false);
            if (orphan != null) return orphan;
            throw new SnapshotNotFoundException(containerName, nameOrId);
        }

        /// <summary>
        /// Read a snapshot by identifier.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshot.</returns>
        /// <exception cref="SnapshotNotFoundException">No such snapshot.</exception>
        public async Task<Snapshot> ReadByIdAsync(string id, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            if (String.IsNullOrWhiteSpace(id)) throw new SnapshotNotFoundException(String.Empty, id ?? String.Empty);
            return await methods.ReadAsync(id, token).ConfigureAwait(false) ?? throw new SnapshotNotFoundException(String.Empty, id);
        }

        /// <summary>
        /// Delete a container's snapshot by name or identifier. Payloads that only it held are reclaimed. A name means one
        /// snapshot or none, so that a repeated delete never removes another: the live container's while there is one, and
        /// otherwise the only one of that name among the deleted containers. Any other is deleted by its identifier.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="nameOrId">Snapshot name or identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The deleted snapshot.</returns>
        /// <exception cref="SnapshotNotFoundException">No such snapshot, or only an earlier container has one of that name.</exception>
        /// <exception cref="PepperXException">409 <c>Conflict</c>: the container is deleted, and several had a snapshot of that name.</exception>
        public async Task<Snapshot> DeleteAsync(string containerName, string nameOrId, CancellationToken token = default)
        {
            Snapshot snapshot = await ReadAsync(containerName, nameOrId, token).ConfigureAwait(false);
            if (!String.Equals(snapshot.Id, nameOrId, StringComparison.Ordinal))
            {
                Container? live = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false);
                if (live != null && !String.Equals(live.Id, snapshot.ContainerId, StringComparison.Ordinal))
                    throw new SnapshotNotFoundException(containerName, nameOrId, snapshot.Id);
                if (live == null && await RequireMethods().CountByContainerNameAsync(containerName, nameOrId, token).ConfigureAwait(false) > 1)
                    throw new PepperXException(ApiErrorEnum.Conflict, 409, "Several deleted containers named '" + containerName + "' have a snapshot named '" + nameOrId + "'. Delete it by its identifier.");
            }

            await DeleteSnapshotAsync(snapshot, false, token).ConfigureAwait(false);
            return snapshot;
        }

        /// <summary>
        /// Delete a snapshot by identifier.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The deleted snapshot.</returns>
        public async Task<Snapshot> DeleteByIdAsync(string id, CancellationToken token = default)
        {
            Snapshot snapshot = await ReadByIdAsync(id, token).ConfigureAwait(false);
            await DeleteSnapshotAsync(snapshot, false, token).ConfigureAwait(false);
            return snapshot;
        }

        /// <summary>
        /// List the objects of a snapshot in key order. Objects whose expiry has passed by now are left out (absolute expiry).
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="nameOrId">Snapshot.</param>
        /// <param name="request">Paging and filters.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page of records.</returns>
        public async Task<EnumerationResult<BackupObjectRecord>> ListObjectsAsync(string containerName, string nameOrId, SnapshotObjectListRequest? request, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            request ??= new SnapshotObjectListRequest();
            Snapshot snapshot = RequireReady(await ReadAsync(containerName, nameOrId, token).ConfigureAwait(false));
            EnumerationResult<BackupObjectRecord> page;
            try
            {
                page = await methods.EnumerateEntriesAsync(snapshot.Id, request.Prefix, request.IncludeVersions, request.MaxResults, request.ContinuationToken, request.Skip, token).ConfigureAwait(false);
            }
            catch (ArgumentException ex)
            {
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, ex.Message);
            }
            // Expired entries are left out by the query itself, so pages are full and EndOfResults and the counts agree.
            return page;
        }

        /// <summary>
        /// Resolve a container's ready snapshot by name or identifier, for reads.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="nameOrId">Snapshot.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The ready snapshot.</returns>
        public async Task<Snapshot> ReadReadyAsync(string containerName, string nameOrId, CancellationToken token = default)
        {
            return RequireReady(await ReadAsync(containerName, nameOrId, token).ConfigureAwait(false));
        }

        /// <summary>
        /// A page of a snapshot's current, unexpired objects in key order, after <paramref name="keyAfter"/> or from
        /// <paramref name="keyAtOrAfter"/> (the paging a listing that skips groups needs).
        /// </summary>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="prefix">Only keys with this prefix, or null.</param>
        /// <param name="keyAfter">Start after this key, or null.</param>
        /// <param name="keyAtOrAfter">Start at this key, or null.</param>
        /// <param name="limit">Most records.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Records, and whether the snapshot has no more.</returns>
        public async Task<(List<BackupObjectRecord> Records, bool End)> ListCurrentAsync(Snapshot snapshot, string? prefix, string? keyAfter, string? keyAtOrAfter, int limit, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            limit = Math.Clamp(limit, 1, 1000);
            List<BackupObjectRecord> records = new List<BackupObjectRecord>();
            DateTime now = DateTime.UtcNow;
            string? afterKey = keyAtOrAfter ?? keyAfter;
            long afterSeq = keyAtOrAfter != null ? long.MinValue : long.MaxValue;
            if (afterKey == null) afterSeq = 0;
            while (true)
            {
                List<BackupObjectRecord> batch = await methods.ReadEntriesBatchAsync(snapshot.Id, prefix, afterKey, afterSeq, 1000, token).ConfigureAwait(false);
                if (batch.Count == 0) return (records, true);
                foreach (BackupObjectRecord record in batch)
                {
                    if (record.State != ExtentStateEnum.Active || record.IsDeleteMarker || IsExpired(record, now)) continue;
                    records.Add(record);
                    if (records.Count >= limit) return (records, false);
                }
                BackupObjectRecord last = batch[batch.Count - 1];
                afterKey = last.Key;
                afterSeq = last.VersionSequence;
                if (batch.Count < 1000) return (records, true);
            }
        }

        /// <summary>
        /// Read the record of an object in a snapshot: its current entry, or with <paramref name="versionId"/> that version.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="nameOrId">Snapshot.</param>
        /// <param name="key">Key.</param>
        /// <param name="versionId">Version ID, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The snapshot and the record.</returns>
        /// <exception cref="SnapshotObjectNotFoundException">The snapshot does not hold the key (or it has expired by now).</exception>
        public async Task<(Snapshot Snapshot, BackupObjectRecord Record)> ReadObjectAsync(string containerName, string nameOrId, string key, string? versionId, CancellationToken token = default)
        {
            Snapshot snapshot = RequireReady(await ReadAsync(containerName, nameOrId, token).ConfigureAwait(false));
            BackupObjectRecord? record = await ReadEntryAsync(snapshot, key, versionId, token).ConfigureAwait(false);
            if (record == null) throw new SnapshotObjectNotFoundException(snapshot.Name, snapshot.ContainerName, RedisKeyCodec.Display(key), versionId);
            return (snapshot, record);
        }

        /// <summary>
        /// Read a key's record in a snapshot, or null when it holds none (or the object has expired by now).
        /// </summary>
        /// <param name="snapshot">Snapshot.</param>
        /// <param name="key">Key.</param>
        /// <param name="versionId">Version ID, or null for the current object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Record or null.</returns>
        public async Task<BackupObjectRecord?> ReadEntryAsync(Snapshot snapshot, string key, string? versionId, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            BackupObjectRecord? record = await methods.ReadEntryAsync(snapshot.Id, key, versionId, token).ConfigureAwait(false);
            if (record == null || (versionId == null && IsExpired(record, DateTime.UtcNow))) return null;
            return record;
        }

        /// <summary>
        /// Open the payload of a string in a snapshot.
        /// </summary>
        /// <param name="record">The string's record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A read handle; dispose it.</returns>
        public Task<ObjectReadHandle> OpenStringAsync(BackupObjectRecord record, CancellationToken token = default)
        {
            return OpenStringAsync(record, null, null, token);
        }

        /// <summary>
        /// Open a byte range of the payload of a string in a snapshot.
        /// </summary>
        /// <param name="record">The string's record.</param>
        /// <param name="offset">First byte, or null for the whole payload.</param>
        /// <param name="count">Bytes, or null for the rest.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A read handle; dispose it.</returns>
        public async Task<ObjectReadHandle> OpenStringAsync(BackupObjectRecord record, long? offset, long? count, CancellationToken token = default)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (offset.HasValue)
            {
                if (record.ValueType != ValueTypeEnum.String) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Key '" + RedisKeyCodec.Display(record.Key) + "' holds a " + record.ValueType + ", not a string.");
                long length = count ?? Math.Max(0, record.SizeBytes - offset.Value);
                ExtentPayloadStream ranged = await _Content.OpenRecordAsync(record, offset.Value, length, true, token).ConfigureAwait(false);
                return new ObjectReadHandle(ToExtent(record), ranged, () => ValueTask.CompletedTask);
            }
            if (record.ValueType != ValueTypeEnum.String) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Key '" + RedisKeyCodec.Display(record.Key) + "' holds a " + record.ValueType + ", not a string.");
            ExtentPayloadStream payload = await _Content.OpenRecordAsync(record, null, null, true, token).ConfigureAwait(false);
            return new ObjectReadHandle(ToExtent(record), payload, () => ValueTask.CompletedTask);
        }

        /// <summary>
        /// Read a structured value in a snapshot.
        /// </summary>
        /// <param name="record">The value's record.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value.</returns>
        public async Task<ValueEnvelope> ReadValueAsync(BackupObjectRecord record, CancellationToken token = default)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (record.ValueType == ValueTypeEnum.String) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Key '" + RedisKeyCodec.Display(record.Key) + "' holds a string, not a structured value.");
            await using (ExtentPayloadStream stream = await DriverOf(record).OpenReadAsync(record.StorageLocation, true, token).ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms, token).ConfigureAwait(false);
                return ValueSnapshotCodec.Decode(ms.ToArray());
            }
        }

        /// <summary>
        /// Render a structured value in a snapshot as the JSON value envelope a live read sends, paged by member offset and count.
        /// </summary>
        /// <param name="record">The value's record.</param>
        /// <param name="offset">Members to skip.</param>
        /// <param name="count">Members to return, or null for all (up to <c>Storage.MaxRenderMembers</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The rendered value.</returns>
        public async Task<StructuredValueRead> RenderValueAsync(BackupObjectRecord record, long offset, long? count, CancellationToken token = default)
        {
            ValueEnvelope value = await ReadValueAsync(record, token).ConfigureAwait(false);
            ValueEnvelope page = ValueEnvelopePager.Page(value, Math.Max(0, offset), count, _AllSettings.Storage.MaxRenderMembers);
            StructuredValueRead read = new StructuredValueRead
            {
                Exists = true,
                ValueType = record.ValueType,
                Version = record.Version,
                ExtentId = record.ExtentId,
                ExpiresUtc = record.ExpiresUtc,
                EncodingHint = record.EncodingHint,
                VersionId = record.VersionId,
                Body = ValueEnvelopeWriter.Write(page),
                MemberCount = page.Count,
                Truncated = page.Truncated
            };
            read.Md5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(read.Body)).ToLowerInvariant();
            return read;
        }

        /// <summary>
        /// Make a container match one of its snapshots: every key the snapshot holds gets the snapshot's value, and every key
        /// it does not hold is deleted. With <see cref="SnapshotRollbackRequest.PreserveCurrent"/> (the default) a safety
        /// snapshot of the container is taken first, so the rollback can itself be undone. Writes made while the rollback runs
        /// are not held back; a key written meanwhile can end with either value.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="nameOrId">Snapshot.</param>
        /// <param name="request">Request, or null for defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        public Task<SnapshotRollbackResult> RollbackAsync(string containerName, string nameOrId, SnapshotRollbackRequest? request, CancellationToken token = default)
        {
            return MeasureAsync("rollback", () => RollbackCoreAsync(containerName, nameOrId, request, false, token), r => r.Failed == 0);
        }

        /// <summary>
        /// What a rollback to a snapshot would do now: the counts, and up to 1000 of the keys it would change. Changes nothing.
        /// Writers go on, so a rollback made later can differ.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="nameOrId">Snapshot.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result, with <see cref="SnapshotRollbackResult.DryRun"/> true.</returns>
        public Task<SnapshotRollbackResult> PreviewRollbackAsync(string containerName, string nameOrId, CancellationToken token = default)
        {
            return RollbackCoreAsync(containerName, nameOrId, null, true, token);
        }

        private async Task<SnapshotRollbackResult> RollbackCoreAsync(string containerName, string nameOrId, SnapshotRollbackRequest? request, bool dryRun, CancellationToken token)
        {
            ISnapshotMethods methods = Require();
            request ??= new SnapshotRollbackRequest();
            long ts = Stopwatch.GetTimestamp();
            Container container = await _Containers.RequireAsync(containerName, token).ConfigureAwait(false);
            await using SnapshotUse use = await UseAsync(containerName, nameOrId, token).ConfigureAwait(false);
            Snapshot snapshot = use.Snapshot;
            if (!String.Equals(snapshot.ContainerId, container.Id, StringComparison.Ordinal))
            {
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Snapshot '" + snapshot.Name + "' was taken of an earlier container named '" + containerName
                    + "'; restore it into this one with POST .../restore instead.");
            }

            SnapshotRollbackResult result = new SnapshotRollbackResult { ContainerName = container.Name, SnapshotId = snapshot.Id, DryRun = dryRun };
            if (dryRun) result.Changes = new List<SnapshotRollbackChange>();
            if (request.PreserveCurrent && !dryRun)
            {
                SnapshotCreateRequest safety = new SnapshotCreateRequest
                {
                    Name = String.IsNullOrWhiteSpace(request.SafetySnapshotName) ? DefaultName("pre-rollback") : request.SafetySnapshotName,
                    Description = "Taken before rolling back to snapshot '" + snapshot.Name + "' (" + snapshot.Id + ")."
                };
                Snapshot taken = await CreateAsync(container.Name, safety, SnapshotKindEnum.Safety, null, token).ConfigureAwait(false);
                result.SafetySnapshotId = taken.Id;
                result.SafetySnapshotName = taken.Name;
            }

            // From here on a caller that gives up does not stop the work: a container left half rolled back is worse than one
            // that finishes unwatched. A preview changes nothing, so it stops.
            try
            {
                return await ApplyRollbackAsync(methods, container, snapshot, result, ts, dryRun ? token : CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (!dryRun)
            {
                _Logging?.Warn(_Header + "rollback of container '" + container.Name + "' to snapshot " + snapshot.Id + " stopped part way: " + result.KeysRestored + " restored, "
                    + result.KeysDeleted + " deleted" + (result.SafetySnapshotId == null ? String.Empty : "; safety snapshot " + result.SafetySnapshotId) + ": " + ex.Message);
                throw;
            }
        }

        private async Task<SnapshotRollbackResult> ApplyRollbackAsync(ISnapshotMethods methods, Container container, Snapshot snapshot, SnapshotRollbackResult result, long ts, CancellationToken token)
        {
            bool dryRun = result.DryRun;
            DateTime now = DateTime.UtcNow;

            HardLinkRestorer links = new HardLinkRestorer(_Db, _Deletes, container);

            // Pass 1: live keys the snapshot does not hold (or holds expired) are deleted.
            string? after = null;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                EnumerationQuery query = new EnumerationQuery { MaxResults = 1000, Ordering = EnumerationOrderEnum.KeyAscending, KeyAfter = after };
                EnumerationResult<Extent> live = await _Db.Extents.EnumerateAsync(container.Id, query, token).ConfigureAwait(false);
                if (live.Objects.Count == 0) break;
                List<string> keys = new List<string>(live.Objects.Count);
                foreach (Extent e in live.Objects) keys.Add(e.Key);
                List<BackupObjectRecord> held = await methods.ReadEntriesOfKeysAsync(snapshot.Id, keys, token).ConfigureAwait(false);
                await RequireStillThereAsync(methods, snapshot, token).ConfigureAwait(false);
                HashSet<string> current = new HashSet<string>(StringComparer.Ordinal);
                foreach (BackupObjectRecord r in held)
                {
                    if (r.State == ExtentStateEnum.Active && !r.IsDeleteMarker && !IsExpired(r, now)) current.Add(r.Key);
                }
                Dictionary<string, Extent> byKey = new Dictionary<string, Extent>(StringComparer.Ordinal);
                foreach (Extent e in live.Objects) byKey[e.Key] = e;
                foreach (string key in keys)
                {
                    if (current.Contains(key)) continue;
                    if (await IsLinkToHeldObjectAsync(methods, container, snapshot, byKey[key], key, token).ConfigureAwait(false)) continue;
                    if (dryRun)
                    {
                        result.KeysDeleted++;
                        AddChange(result, key, SnapshotRollbackChangeEnum.Delete);
                        continue;
                    }
                    try
                    {
                        // One name of a file with others goes alone.
                        if ((_Db.Namespace != null && await _Db.Namespace.UnlinkNameAsync(container.Id, key, token).ConfigureAwait(false))
                            || await _Deletes.DeleteAsync(container.Name, key, token).ConfigureAwait(false)) result.KeysDeleted++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        result.Failed++;
                        Warn(result.Warnings, "Key '" + RedisKeyCodec.Display(key) + "' could not be deleted: " + ex.Message);
                    }
                }
                after = keys[keys.Count - 1];
                if (live.EndOfResults) break;
            }

            // Pass 2: the snapshot's current objects are restored where the live value differs.
            string? afterKey = null;
            long afterSeq = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                List<BackupObjectRecord> batch = await methods.ReadEntriesBatchAsync(snapshot.Id, null, afterKey, afterSeq, _Settings.CloneCopyBatchSize, token).ConfigureAwait(false);
                await RequireStillThereAsync(methods, snapshot, token).ConfigureAwait(false);
                if (batch.Count == 0) break;
                foreach (BackupObjectRecord record in batch)
                {
                    if (record.State != ExtentStateEnum.Active || record.IsDeleteMarker) continue;
                    if (IsExpired(record, now))
                    {
                        result.ExpiredSkipped++;
                        continue;
                    }
                    try
                    {
                        string? source = await links.SourceOfAsync(record, token).ConfigureAwait(false);
                        Extent? live = source == null ? await _Db.Extents.ReadActiveAsync(container.Id, record.Key, token).ConfigureAwait(false) : null;
                        bool unchanged = source != null
                            ? await links.AreOneObjectAsync(source, record.Key, token).ConfigureAwait(false)
                            : live != null && (Same(live, record) || SameContent(live, record)) && !await links.HasOtherNamesAsync(live, record, token).ConfigureAwait(false);
                        if (unchanged)
                        {
                            links.Restored(record);
                            result.KeysUnchanged++;
                            continue;
                        }
                        if (dryRun)
                        {
                            AddChange(result, record.Key, SnapshotRollbackChangeEnum.Restore);
                            links.Restored(record);
                        }
                        else if (source != null) await links.LinkAsync(source, record, token).ConfigureAwait(false);
                        else await RestoreRecordAsync(record, container, links, token).ConfigureAwait(false);
                        result.KeysRestored++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        result.Failed++;
                        Warn(result.Warnings, "Key '" + RedisKeyCodec.Display(record.Key) + "' could not be restored: " + ex.Message);
                    }
                }
                BackupObjectRecord last = batch[batch.Count - 1];
                afterKey = last.Key;
                afterSeq = last.VersionSequence;
                if (batch.Count < _Settings.CloneCopyBatchSize) break;
            }

            result.DurationMs = Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
            if (dryRun) return result;
            await RequireContainerStillThereAsync(container).ConfigureAwait(false);
            _Logging?.Info(_Header + "rolled container '" + container.Name + "' back to snapshot " + snapshot.Id + ": " + result.KeysRestored + " restored, "
                + result.KeysDeleted + " deleted, " + result.KeysUnchanged + " unchanged, " + result.Failed + " failed");
            Publish(ObjectEventTypeEnum.SnapshotRolledBack, container.Id, container.Name, snapshot.Id, snapshot.Name, null);
            return result;
        }

        /// <summary>
        /// Whether a live name the snapshot does not hold is another name (a hard link) of an object the snapshot holds, and the
        /// snapshot cannot say whether that name existed: its record counts several names but lists none (a snapshot taken before
        /// names were recorded, FILE_PROTOCOLS_PLAN.md FP4.9). A rollback keeps such a name rather than deleting it.
        /// </summary>
        private async Task<bool> IsLinkToHeldObjectAsync(ISnapshotMethods methods, Container container, Snapshot snapshot, Extent live, string key, CancellationToken token)
        {
            if (_Db.Namespace == null || live.ObjectId <= 0 || live.Posix == null || live.Posix.LinkCount <= 1) return false;
            List<string> names = await _Db.Namespace.NamesOfAsync(container.Id, live.ObjectId, token).ConfigureAwait(false);
            names.RemoveAll(n => String.Equals(n, key, StringComparison.Ordinal));
            if (names.Count == 0) return false;
            List<BackupObjectRecord> held = await methods.ReadEntriesOfKeysAsync(snapshot.Id, names, token).ConfigureAwait(false);
            foreach (BackupObjectRecord r in held)
            {
                if (r.State == ExtentStateEnum.Active && !r.IsDeleteMarker && r.ObjectId == live.ObjectId && r.Links == null && r.Posix != null && r.Posix.LinkCount > 1) return true;
            }
            return false;
        }

        private static void AddChange(SnapshotRollbackResult result, string key, SnapshotRollbackChangeEnum change)
        {
            if (result.Changes!.Count >= _MaxRollbackChanges) result.ChangesTruncated = true;
            else result.Changes.Add(new SnapshotRollbackChange { Key = key, Change = change });
        }

        /// <summary>
        /// Restore some or all of a snapshot's current objects, into its own container or another (created when missing).
        /// </summary>
        /// <param name="containerName">Container of the snapshot.</param>
        /// <param name="nameOrId">Snapshot.</param>
        /// <param name="request">What to restore and where.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        public Task<SnapshotRestoreResult> RestoreAsync(string containerName, string nameOrId, SnapshotRestoreRequest? request, CancellationToken token = default)
        {
            return MeasureAsync("restore", () => RestoreCoreAsync(containerName, nameOrId, request, token), r => r.Failed == 0);
        }

        private async Task<SnapshotRestoreResult> RestoreCoreAsync(string containerName, string nameOrId, SnapshotRestoreRequest? request, CancellationToken token)
        {
            ISnapshotMethods methods = Require();
            request ??= new SnapshotRestoreRequest();
            long ts = Stopwatch.GetTimestamp();
            List<string> named = new List<string>();
            if (request.Keys != null) named.AddRange(request.Keys);
            if (request.KeysBase64 != null)
            {
                foreach (string encoded in request.KeysBase64)
                {
                    if (!RedisKeyCodec.TryFromBase64(encoded, out string? decoded) || decoded == null)
                        throw new PepperXException(ApiErrorEnum.BadRequest, 400, "KeysBase64 holds '" + encoded + "', which is not base64.");
                    named.Add(decoded);
                }
            }
            if (named.Count > 1000) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Keys and KeysBase64 together name at most 1000 keys per call.");
            if (named.Count == 0 && String.IsNullOrEmpty(request.Prefix) && !request.All)
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Name Keys, KeysBase64, or Prefix, or set All to restore every object; to make the container match the snapshot, roll back instead.");

            await using SnapshotUse use = await UseAsync(containerName, nameOrId, token).ConfigureAwait(false);
            Snapshot snapshot = use.Snapshot;
            string targetName = String.IsNullOrWhiteSpace(request.TargetContainer) ? containerName : request.TargetContainer!;
            bool created = await _Db.Containers.ReadByNameAsync(targetName, token).ConfigureAwait(false) == null;
            Container target = await EnsureContainerAsync(targetName, token).ConfigureAwait(false);
            SnapshotRestoreResult result = new SnapshotRestoreResult { SnapshotId = snapshot.Id, TargetContainer = target.Name };
            try
            {
                // Finishes when the caller gives up, as a rollback does.
                return await ApplyRestoreAsync(methods, request, named, snapshot, target, created, result, ts, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + "restore of snapshot " + snapshot.Id + " into '" + target.Name + "' stopped part way, " + result.KeysRestored + " object(s) restored: " + ex.Message);
                throw;
            }
        }

        private async Task<SnapshotRestoreResult> ApplyRestoreAsync(ISnapshotMethods methods, SnapshotRestoreRequest request, List<string> named, Snapshot snapshot, Container target, bool created, SnapshotRestoreResult result, long ts, CancellationToken token)
        {
            DateTime now = DateTime.UtcNow;
            HardLinkRestorer links = new HardLinkRestorer(_Db, _Deletes, target);

            async Task RestoreOneAsync(BackupObjectRecord record)
            {
                if (IsExpired(record, now))
                {
                    result.ExpiredSkipped++;
                    return;
                }
                try
                {
                    Extent? live = await _Db.Extents.ReadActiveAsync(target.Id, record.Key, token).ConfigureAwait(false);
                    if (live != null && !request.Overwrite)
                    {
                        result.Skipped++;
                        return;
                    }
                    string? source = await links.SourceOfAsync(record, token).ConfigureAwait(false);
                    if (source == null && live != null && String.Equals(target.Id, snapshot.ContainerId, StringComparison.Ordinal) && (Same(live, record) || SameContent(live, record))
                        && !await links.HasOtherNamesAsync(live, record, token).ConfigureAwait(false))
                    {
                        links.Restored(record);
                        result.Skipped++;
                        return;
                    }
                    if (source != null)
                    {
                        // FP4.9: another name of a file this restore brought back, or that is still there.
                        if (await links.LinkAsync(source, record, token).ConfigureAwait(false)) result.KeysRestored++;
                        else result.Skipped++;
                        return;
                    }
                    await RestoreRecordAsync(record, target, links, token).ConfigureAwait(false);
                    result.KeysRestored++;
                    result.BytesRestored += record.SizeBytes;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    result.Failed++;
                    Warn(result.Warnings, "Key '" + RedisKeyCodec.Display(record.Key) + "' could not be restored into '" + target.Name + "': " + ex.Message);
                }
            }


            if (named.Count > 0)
            {
                List<string> keys = new List<string>(new HashSet<string>(named, StringComparer.Ordinal));
                for (int i = 0; i < keys.Count; i += 1000)
                {
                    List<string> chunk = keys.GetRange(i, Math.Min(1000, keys.Count - i));
                    List<BackupObjectRecord> held = await methods.ReadEntriesOfKeysAsync(snapshot.Id, chunk, token).ConfigureAwait(false);
                    await RequireStillThereAsync(methods, snapshot, token).ConfigureAwait(false);
                    HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
                    foreach (BackupObjectRecord record in held)
                    {
                        if (record.State != ExtentStateEnum.Active || record.IsDeleteMarker) continue;
                        found.Add(record.Key);
                        await RestoreOneAsync(record).ConfigureAwait(false);
                    }
                    result.NotFound += chunk.Count - found.Count;
                }
            }
            else
            {
                string? afterKey = null;
                long afterSeq = 0;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    List<BackupObjectRecord> batch = await methods.ReadEntriesBatchAsync(snapshot.Id, request.Prefix, afterKey, afterSeq, _Settings.CloneCopyBatchSize, token).ConfigureAwait(false);
                    await RequireStillThereAsync(methods, snapshot, token).ConfigureAwait(false);
                    if (batch.Count == 0) break;
                    foreach (BackupObjectRecord record in batch)
                    {
                        if (record.State != ExtentStateEnum.Active || record.IsDeleteMarker) continue;
                        await RestoreOneAsync(record).ConfigureAwait(false);
                    }
                    BackupObjectRecord last = batch[batch.Count - 1];
                    afterKey = last.Key;
                    afterSeq = last.VersionSequence;
                    if (batch.Count < _Settings.CloneCopyBatchSize) break;
                }
            }

            // A container the restore made gets the snapshot's indexes; one that existed keeps its own definitions.
            if (created)
            {
                foreach (string warning in await ImportSearchCatalogAsync(snapshot, target, token).ConfigureAwait(false)) Warn(result.Warnings, warning);
            }

            await RequireContainerStillThereAsync(target).ConfigureAwait(false);
            result.DurationMs = Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
            _Logging?.Info(_Header + "restored " + result.KeysRestored + " object(s) of snapshot " + snapshot.Id + " into '" + target.Name + "'");
            return result;
        }

        #endregion

        #region Public-Methods-Clones

        /// <summary>
        /// Create a container as an independent full copy of another at one instant: of a named snapshot, or of the container
        /// now (through an implicit snapshot, deleted when the copy finishes unless <see cref="CloneCreateRequest.KeepSnapshot"/>).
        /// The new container exists at once and fills as the copy runs; keys written to it meanwhile are kept, not overwritten.
        /// </summary>
        /// <param name="sourceContainerName">Source container (for a snapshot, the container it was taken of).</param>
        /// <param name="snapshotNameOrId">Snapshot to copy, or null for the container now.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The clone's record (Ready when <see cref="CloneCreateRequest.Wait"/>, otherwise Copying).</returns>
        /// <exception cref="CloneFailedException">With <see cref="CloneCreateRequest.Wait"/>, the copy ended Failed.</exception>
        public async Task<CloneRecord> CloneAsync(string sourceContainerName, string? snapshotNameOrId, CloneCreateRequest request, CancellationToken token = default)
        {
            ISnapshotMethods methods = Require();
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (String.IsNullOrWhiteSpace(request.Name)) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Name the new container.");
            string name = request.Name.Trim();
            // The name is checked before an implicit snapshot stalls the source's writers for nothing.
            if (!Container.IsValidName(name))
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Container name must be 3 to 63 characters using lowercase letters, digits, or hyphens, and must start and end with a letter or digit.");
            if (await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false) != null)
                throw new PepperXException(ApiErrorEnum.Conflict, 409, "Container '" + name + "' already exists; a clone is always a new container.");

            Snapshot snapshot;
            bool implicitSnapshot = String.IsNullOrWhiteSpace(snapshotNameOrId);
            Container? source = await _Db.Containers.ReadByNameAsync(sourceContainerName, token).ConfigureAwait(false);
            if (implicitSnapshot)
            {
                if (source == null) throw new ContainerNotFoundException(sourceContainerName);
                // The name does not carry the clone's: a gateway that renames containers cannot rewrite it, since it is looked up by.
                SnapshotCreateRequest create = new SnapshotCreateRequest { Name = DefaultName("clone") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6), Description = "Taken to clone '" + sourceContainerName + "'." };
                snapshot = await CreateAsync(sourceContainerName, create, SnapshotKindEnum.Implicit, null, token).ConfigureAwait(false);
            }
            else
            {
                snapshot = RequireReady(await ReadAsync(sourceContainerName, snapshotNameOrId!, token).ConfigureAwait(false));
            }

            SnapshotUse? use = null;
            Container target;
            try
            {
                use = await UseAsync(sourceContainerName, snapshot.Id, token).ConfigureAwait(false);
                target = await CreateCloneContainerAsync(name, source, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                if (use != null) await use.DisposeAsync().ConfigureAwait(false);
                if (implicitSnapshot) await DeleteQuietlyAsync(snapshot).ConfigureAwait(false);
                throw;
            }

            bool replayHistory = target.VersioningState != ContainerVersioningStateEnum.Unversioned;
            CloneRecord clone = new CloneRecord
            {
                ContainerId = target.Id,
                ContainerName = target.Name,
                SourceContainerId = snapshot.ContainerId,
                SourceContainerName = snapshot.ContainerName,
                SourceSnapshotId = snapshot.Id,
                SourceSnapshotName = snapshot.Name,
                ImplicitSnapshot = implicitSnapshot,
                KeepSnapshot = request.KeepSnapshot || !implicitSnapshot,
                State = CloneStateEnum.Copying,
                TotalObjects = replayHistory ? snapshot.ObjectCount + snapshot.VersionCount : snapshot.ObjectCount,
                NodeId = _NodeId,
                CreatedUtc = DateTime.UtcNow
            };
            JobCreateResult job;
            _CopyingFrom[target.Id] = snapshot.Id;
            try
            {
                JobCreate create = new JobCreate
                {
                    Kind = JobKinds.Clone,
                    PurposeKey = target.Id,
                    ContainerId = target.Id,
                    Unit = "objects",
                    UnitsTotal = clone.TotalObjects,
                    Payload = new JsonObject { ["SourceContainer"] = clone.SourceContainerName, ["SnapshotId"] = snapshot.Id, ["Snapshot"] = snapshot.Name, ["DropSnapshot"] = clone.ImplicitSnapshot && !clone.KeepSnapshot, ["Failed"] = 0L, ["FailedKeys"] = new JsonArray() }
                };
                await _Jobs.PrepareRunAsync(create).ConfigureAwait(false);
                job = await methods.CreateCloneAsync(clone, create, token).ConfigureAwait(false) ?? await _Db.Jobs!.CreateAsync(create, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                _CopyingFrom.TryRemove(target.Id, out string? _);
                await use.DisposeAsync().ConfigureAwait(false);
                if (implicitSnapshot) await DeleteQuietlyAsync(snapshot).ConfigureAwait(false);
                await RemoveUnfilledAsync(name).ConfigureAwait(false);
                throw;
            }
            // From here on the open job keeps the snapshot from being deleted, on every controller and between two of them.
            await use.DisposeAsync().ConfigureAwait(false);
            Publish(ObjectEventTypeEnum.CloneCreated, target.Id, target.Name, snapshot.Id, snapshot.Name, null);

            Task<JobRun> run = _Jobs.StartHere(job, _CloneJobs);
            if (request.Wait)
            {
                while (true)
                {
                    await run.WaitAsync(token).ConfigureAwait(false);
                    CloneRecord ended = await methods.ReadCloneAsync(target.Id, token).ConfigureAwait(false) ?? clone;
                    // A caller that waited is told plainly when the copy failed: the container holds only part of the snapshot.
                    if (ended.State == CloneStateEnum.Failed) throw new CloneFailedException(ended);
                    if (ended.State == CloneStateEnum.Ready) return ended;
                    // A step failed on a lost connection and the job is tried again; go on waiting for it.
                    if (await _Db.Jobs!.ReadOpenAsync(JobKinds.Clone, target.Id, token).ConfigureAwait(false) == null) return ended;
                    run = _Jobs.StartHere(new JobCreateResult { Job = job.Job, Created = false }, _CloneJobs);
                }
            }
            return clone;
        }

        /// <summary>
        /// Read a clone's record (progress while it copies), or null when the container is not a clone.
        /// </summary>
        /// <param name="containerName">The clone container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Record or null.</returns>
        public async Task<CloneRecord?> ReadCloneAsync(string containerName, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            Container container = await _Containers.RequireAsync(containerName, token).ConfigureAwait(false);
            return await WithProgressAsync(await methods.ReadCloneAsync(container.Id, token).ConfigureAwait(false), token).ConfigureAwait(false);
        }

        /// <summary>
        /// A container's lineage: what it was cloned from, and the clones made from it.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Lineage.</returns>
        public async Task<ContainerLineage> ReadLineageAsync(string containerName, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            Container container = await _Containers.RequireAsync(containerName, token).ConfigureAwait(false);
            ContainerLineage lineage = new ContainerLineage { ContainerName = container.Name };
            lineage.ClonedFrom = await WithProgressAsync(await methods.ReadCloneAsync(container.Id, token).ConfigureAwait(false), token).ConfigureAwait(false);
            lineage.Clones = new List<CloneRecord>(await methods.ListClonesOfAsync(container.Id, token).ConfigureAwait(false));
            foreach (CloneRecord clone in lineage.Clones) await WithProgressAsync(clone, token).ConfigureAwait(false);
            return lineage;
        }

        /// <summary>
        /// Wait for the clone copies this node is running (tests and shutdown).
        /// </summary>
        /// <returns>Task.</returns>
        public Task WaitForRunningAsync()
        {
            return _Jobs.WaitForRunsAsync();
        }

        #endregion

        #region Public-Methods-Schedules

        /// <summary>
        /// Create or replace a container's schedule by name.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="request">Schedule.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule.</returns>
        public async Task<SnapshotSchedule> PutScheduleAsync(string containerName, SnapshotScheduleRequest request, CancellationToken token = default)
        {
            return (await UpsertScheduleAsync(containerName, request, token).ConfigureAwait(false)).Schedule;
        }

        /// <summary>
        /// Create or replace a container's schedule by name, saying which it did.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="request">Schedule.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule, and true when it was created rather than replaced.</returns>
        public async Task<(SnapshotSchedule Schedule, bool Created)> UpsertScheduleAsync(string containerName, SnapshotScheduleRequest request, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            if (request == null) throw new ArgumentNullException(nameof(request));
            Container container = await _Containers.RequireAsync(containerName, token).ConfigureAwait(false);
            if (String.IsNullOrWhiteSpace(request.Name)) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Name the schedule.");
            string name = request.Name.Trim();
            PepperX.Core.Helpers.CronSchedule cron = ValidateSchedule(name, request);

            SnapshotSchedule? existing = await methods.ReadScheduleByNameAsync(container.Id, name, token).ConfigureAwait(false);
            if (existing != null && request.CreateOnly)
                throw new PepperXException(ApiErrorEnum.Conflict, 409, "Container '" + container.Name + "' already has a schedule named '" + name + "'; leave CreateOnly out to replace it.");
            SnapshotSchedule schedule = existing ?? new SnapshotSchedule { Id = IdGenerator.GenerateSnapshotScheduleId(), ContainerId = container.Id, ContainerName = container.Name, Name = name, CreatedUtc = DateTime.UtcNow };
            schedule.Cron = cron.Expression.Trim();
            schedule.KeepLast = request.KeepLast;
            schedule.KeepHourly = request.KeepHourly;
            schedule.KeepDaily = request.KeepDaily;
            schedule.KeepWeekly = request.KeepWeekly;
            schedule.Enabled = request.Enabled;
            schedule.NextRunUtc = request.Enabled ? cron.Next(DateTime.UtcNow) : null;
            if (!await methods.UpsertScheduleAsync(schedule, token).ConfigureAwait(false))
                throw new PepperXException(ApiErrorEnum.Conflict, 409, "Container '" + container.Name + "' already has a schedule named '" + name + "'.");
            return (await methods.ReadScheduleAsync(schedule.Id, token).ConfigureAwait(false) ?? schedule, existing == null);
        }

        /// <summary>
        /// What the next run of a schedule would keep and delete if it were saved as given. Saves nothing.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="request">The schedule as it would be saved; its name need not exist yet.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Preview.</returns>
        public async Task<SnapshotSchedulePreview> PreviewScheduleAsync(string containerName, SnapshotScheduleRequest request, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            if (request == null) throw new ArgumentNullException(nameof(request));
            Container container = await _Containers.RequireAsync(containerName, token).ConfigureAwait(false);
            if (String.IsNullOrWhiteSpace(request.Name)) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Name the schedule.");
            string name = request.Name.Trim();
            PepperX.Core.Helpers.CronSchedule cron = ValidateSchedule(name, request);

            // The run's own snapshot counts against the rules.
            List<Snapshot> taken = new List<Snapshot> { new Snapshot { Id = "next", AsOfUtc = cron.Next(DateTime.UtcNow) ?? DateTime.UtcNow } };
            SnapshotSchedule? existing = await methods.ReadScheduleByNameAsync(container.Id, name, token).ConfigureAwait(false);
            if (existing != null) taken.AddRange(await methods.ListByScheduleAsync(existing.Id, token).ConfigureAwait(false));

            SnapshotSchedulePreview preview = new SnapshotSchedulePreview();
            bool prunes = request.KeepLast.HasValue || request.KeepHourly.HasValue || request.KeepDaily.HasValue || request.KeepWeekly.HasValue;
            HashSet<string> keep = SelectKept(taken, request.KeepLast ?? 0, request.KeepHourly ?? 0, request.KeepDaily ?? 0, request.KeepWeekly ?? 0);
            foreach (Snapshot snapshot in taken)
            {
                if (!prunes || keep.Contains(snapshot.Id))
                {
                    preview.Kept++;
                    continue;
                }
                preview.Deleted++;
                preview.FreedBytes += snapshot.ExclusiveBytes ?? 0;
                preview.Snapshots.Add(snapshot);
            }
            return preview;
        }

        private static PepperX.Core.Helpers.CronSchedule ValidateSchedule(string name, SnapshotScheduleRequest request)
        {
            ValidateName(name, "schedule", _MaxScheduleNameLength);
            if (!PepperX.Core.Helpers.CronSchedule.TryParse(request.Cron, out PepperX.Core.Helpers.CronSchedule? cron, out string? error)) throw new PepperXException(ApiErrorEnum.BadRequest, 400, error ?? "The cron expression is not valid.");
            if (!cron!.Next(DateTime.UtcNow).HasValue) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "The cron expression '" + request.Cron + "' names a time that never comes, so the schedule would never run.");
            ValidateKeep(request.KeepLast, "KeepLast");
            ValidateKeep(request.KeepHourly, "KeepHourly");
            ValidateKeep(request.KeepDaily, "KeepDaily");
            ValidateKeep(request.KeepWeekly, "KeepWeekly");
            return cron;
        }

        /// <summary>
        /// List a container's schedules.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="maxResults">Page size.</param>
        /// <param name="continuationToken">Token, or null.</param>
        /// <param name="skip">Records to skip.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Page.</returns>
        public async Task<EnumerationResult<SnapshotSchedule>> ListSchedulesAsync(string containerName, int maxResults, string? continuationToken, int skip, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            Container container = await _Containers.RequireAsync(containerName, token).ConfigureAwait(false);
            // A token is the name of the last schedule of the previous page.
            if (continuationToken != null && !_NamePattern.IsMatch(continuationToken))
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, "The continuation token is not valid.");
            return await methods.EnumerateSchedulesAsync(container.Id, Math.Clamp(maxResults, 1, 1000), continuationToken, skip, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a container's schedule by name or identifier.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="nameOrId">Schedule.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Schedule.</returns>
        public async Task<SnapshotSchedule> ReadScheduleAsync(string containerName, string nameOrId, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            Container container = await _Containers.RequireAsync(containerName, token).ConfigureAwait(false);
            SnapshotSchedule? schedule = null;
            if (nameOrId.StartsWith(Constants.SnapshotScheduleIdPrefix, StringComparison.Ordinal))
            {
                schedule = await methods.ReadScheduleAsync(nameOrId, token).ConfigureAwait(false);
                if (schedule != null && !String.Equals(schedule.ContainerId, container.Id, StringComparison.Ordinal)) schedule = null;
            }
            schedule ??= await methods.ReadScheduleByNameAsync(container.Id, nameOrId, token).ConfigureAwait(false);
            return schedule ?? throw new PepperXException(ApiErrorEnum.NotFound, 404, "Container '" + container.Name + "' has no snapshot schedule '" + nameOrId + "'; list its schedules with GET /v1.0/containers/" + container.Name + "/snapshot-schedules.");
        }

        /// <summary>
        /// Delete a schedule. The snapshots it took stay until their own expiry or deletion.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="nameOrId">Schedule.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task DeleteScheduleAsync(string containerName, string nameOrId, CancellationToken token = default)
        {
            SnapshotSchedule schedule = await ReadScheduleAsync(containerName, nameOrId, token).ConfigureAwait(false);
            await RequireMethods().DeleteScheduleAsync(schedule.Id, token).ConfigureAwait(false);
        }

        #endregion

        #region Public-Methods-Maintenance

        /// <summary>
        /// Snapshot maintenance, run by the janitor: run due schedules and apply their keep rules, delete expired snapshots, fail
        /// captures and clone copies whose node stopped, and refresh exclusive bytes.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshots deleted.</returns>
        public async Task<int> RunMaintenanceAsync(CancellationToken token = default)
        {
            ISnapshotMethods? methods = _Methods;
            if (methods == null) return 0;
            int deleted = 0;

            if (_Settings.Enabled)
            {
                IReadOnlyList<SnapshotSchedule> due = await methods.ListDueSchedulesAsync(DateTime.UtcNow, token).ConfigureAwait(false);
                foreach (SnapshotSchedule schedule in due)
                {
                    token.ThrowIfCancellationRequested();
                    deleted += await RunScheduleAsync(methods, schedule, token).ConfigureAwait(false);
                }
            }

            foreach (string id in await methods.ListExpiredAsync(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                Snapshot? snapshot = await methods.ReadAsync(id, token).ConfigureAwait(false);
                if (snapshot == null || IsInUse(snapshot.Id)) continue;
                try
                {
                    await DeleteSnapshotAsync(snapshot, true, token).ConfigureAwait(false);
                    deleted++;
                }
                catch (PepperXException ex) when (IsHeld(ex))
                {
                    // Another node reads it; a later pass deletes it.
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "could not delete expired snapshot " + id + ": " + ex.Message);
                }
            }

            TimeSpan stale = TimeSpan.FromSeconds(_Settings.StaleJobSeconds);
            foreach (string id in await methods.ListStaleCapturingAsync(stale, token).ConfigureAwait(false))
            {
                IReadOnlyList<Extent> released = await methods.FailAsync(id, "The node taking it stopped; delete it and take another.", token).ConfigureAwait(false);
                await _Deletes.Reclaimer.ReclaimManyAsync(released, token).ConfigureAwait(false);
                _Logging?.Warn(_Header + "failed stale capture " + id);
            }

            foreach (CloneRecord clone in await methods.ListStaleClonesAsync(stale, token).ConfigureAwait(false))
            {
                clone.State = CloneStateEnum.Failed;
                clone.Error = "The node copying it stopped";
                clone.CompletedUtc = DateTime.UtcNow;
                await methods.UpdateCloneAsync(clone, token).ConfigureAwait(false);
                _Logging?.Warn(_Header + "failed stale clone '" + clone.ContainerName + "'");
                if (clone.ImplicitSnapshot && !clone.KeepSnapshot)
                {
                    Snapshot? made = await methods.ReadAsync(clone.SourceSnapshotId, token).ConfigureAwait(false);
                    if (made != null) await DeleteQuietlyAsync(made).ConfigureAwait(false);
                }
                Publish(ObjectEventTypeEnum.CloneFailed, clone.ContainerId, clone.ContainerName, clone.SourceSnapshotId, clone.SourceSnapshotName, clone.CopiedBytes);
            }

            await methods.ComputeExclusiveBytesAsync(TimeSpan.FromSeconds(_Settings.ExclusiveBytesIntervalSeconds), 10, token).ConfigureAwait(false);
            SnapshotTelemetry.SetSummary(await methods.ReadSummaryAsync(token).ConfigureAwait(false));
            SnapshotTelemetry.SetStallLimit(_Settings.MaxCaptureStallMs);
            return deleted;
        }

        /// <summary>
        /// Refresh the snapshot gauges that this controller reports.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RefreshGaugesAsync(CancellationToken token = default)
        {
            if (_Methods == null) return;
            SnapshotTelemetry.SetSummary(await _Methods.ReadSummaryAsync(token).ConfigureAwait(false));
            SnapshotTelemetry.SetStallLimit(_Settings.MaxCaptureStallMs);
        }

        /// <summary>
        /// How a container's space divides between live data and its snapshots.
        /// </summary>
        /// <param name="containerName">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Space.</returns>
        public async Task<ContainerSnapshotSpace> ReadSpaceAsync(string containerName, CancellationToken token = default)
        {
            ISnapshotMethods methods = RequireMethods();
            Container container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false) ?? throw new ContainerNotFoundException(containerName);
            (long snapshotOnly, long shared) = await methods.ReadContainerSpaceAsync(container.Id, token).ConfigureAwait(false);
            return new ContainerSnapshotSpace
            {
                ContainerName = container.Name,
                LiveBytes = container.TotalBytes,
                SnapshotExclusiveBytes = snapshotOnly,
                SharedBytes = shared,
                SnapshotCount = await methods.CountLimitedAsync(container.Id, token).ConfigureAwait(false)
            };
        }

        /// <summary>
        /// Counts for statistics and telemetry, or null when snapshots are not kept in the database.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Summary or null.</returns>
        public async Task<SnapshotSummary?> ReadSummaryAsync(CancellationToken token = default)
        {
            ISnapshotMethods? methods = _Methods;
            if (methods == null) return null;
            return await methods.ReadSummaryAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Forget a deleted container's schedules and clone record (its snapshots stay).
        /// </summary>
        /// <param name="containerId">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task OnContainerDeletedAsync(string containerId, CancellationToken token = default)
        {
            ISnapshotMethods? methods = _Methods;
            if (methods == null || String.IsNullOrEmpty(containerId)) return;
            await methods.ForgetContainerAsync(containerId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Register snapshots that storage holds manifests for but the database does not know (after the database was rebuilt).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Snapshots registered.</returns>
        public async Task<int> RegisterFromManifestsAsync(CancellationToken token = default)
        {
            return (await RegisterFromManifestsAsync(_Db, _Storage, _Logging, token).ConfigureAwait(false)).Snapshots;
        }

        /// <summary>
        /// Register snapshots that storage holds manifests for but the database does not know: the step a rebuild runs
        /// after the live objects are back (SN8). A file a row already names (a live object's) is shared; a file only
        /// snapshots need gets a <c>Retained</c> row. A manifest whose snapshot is registered already is skipped.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="storage">Extent storage.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was registered.</returns>
        public static async Task<SnapshotRegistration> RegisterFromManifestsAsync(IMetadataDatabaseDriver db, IExtentStorageDriver storage, LoggingModule? logging, CancellationToken token = default)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (storage == null) throw new ArgumentNullException(nameof(storage));
            SnapshotRegistration result = new SnapshotRegistration();
            ISnapshotMethods? methods = db.Snapshots;
            if (methods == null) return result;
            PepperXSerializer serializer = new PepperXSerializer();
            IReadOnlyList<string> ids = await storage.ListSnapshotManifestsAsync(token).ConfigureAwait(false);
            foreach (string id in ids)
            {
                token.ThrowIfCancellationRequested();
                if (await methods.ReadAsync(id, token).ConfigureAwait(false) != null) continue;
                try
                {
                    SnapshotManifest? manifest = await ReadManifestAsync(storage, serializer, id, token).ConfigureAwait(false);
                    if (manifest == null || manifest.Snapshot == null) continue;
                    Dictionary<string, Extent> extents = new Dictionary<string, Extent>(StringComparer.Ordinal);
                    List<BackupObjectRecord> entries = new List<BackupObjectRecord>();
                    foreach (BackupObjectRecord obj in manifest.Objects)
                    {
                        if (obj.IsDeleteMarker)
                        {
                            entries.Add(obj);
                            continue;
                        }
                        string fileId = String.IsNullOrEmpty(obj.FileExtentId) ? obj.ExtentId : obj.FileExtentId;
                        if (String.IsNullOrEmpty(fileId)) continue;
                        IExtentStorageDriver driver = obj.StorageDriver.HasValue ? storage.For(obj.StorageDriver.Value) : storage;
                        if (!extents.ContainsKey(fileId))
                        {
                            if (!await driver.ExistsAsync(obj.StorageLocation, token).ConfigureAwait(false))
                            {
                                logging?.Warn(_Header + "snapshot " + id + ": the file of key '" + RedisKeyCodec.Display(obj.Key) + "' is missing from storage; it is left out");
                                continue;
                            }
                            extents[fileId] = new Extent
                            {
                                Id = fileId,
                                ContainerId = obj.ContainerId,
                                Key = obj.Key,
                                State = ExtentStateEnum.Retained,
                                SizeBytes = obj.FileBytes,
                                Sha256 = obj.Sha256,
                                Md5 = obj.ValueType == ValueTypeEnum.String ? obj.Md5 : null,
                                Etag = obj.Etag,
                                ContentType = obj.ContentType,
                                StorageDriver = driver.Type,
                                StorageLocation = obj.StorageLocation,
                                HasMetadataObject = obj.HasMetadataObject,
                                CreatedUtc = obj.CreatedUtc,
                                ValueType = obj.ValueType,
                                Version = obj.Version,
                                SourceExtentId = obj.LiveExtentId,
                                Attributes = obj.ValueType == ValueTypeEnum.String ? ObjectAttributes.CloneOrNull(obj.Attributes) : null
                            };
                        }
                        // The entry references the row that owns the file, the only one a rebuild is sure to have.
                        obj.ExtentId = fileId;
                        obj.FileExtentId = fileId;
                        entries.Add(obj);
                    }
                    Snapshot snapshot = manifest.Snapshot;
                    snapshot.State = SnapshotStateEnum.Ready;
                    await methods.RegisterAsync(snapshot, new List<Extent>(extents.Values), entries, token).ConfigureAwait(false);
                    if (manifest.SearchCatalog != null && !manifest.SearchCatalog.IsEmpty)
                        await methods.WriteSearchCatalogAsync(snapshot.Id, serializer.SerializeJson(manifest.SearchCatalog), token).ConfigureAwait(false);
                    result.Snapshots++;
                    foreach (Extent extent in extents.Values) result.Extents[extent.Id] = extent.SizeBytes;
                    logging?.Info(_Header + "registered snapshot " + id + " (" + snapshot.Name + ") of container '" + snapshot.ContainerName + "' from its manifest");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    result.Failed++;
                    logging?.Warn(_Header + "could not register snapshot " + id + " from its manifest: " + ex.Message);
                }
            }
            return result;
        }

        #endregion

        #region Private-Methods

        private ISnapshotMethods RequireMethods()
        {
            if (_Methods == null) throw new PepperXException(ApiErrorEnum.NotSupportedInMode, 409, "Snapshots are not available on this node: it has no metadata database.");
            return _Methods;
        }

        private ISnapshotMethods Require()
        {
            ISnapshotMethods methods = RequireMethods();
            if (!_Settings.Enabled) throw new PepperXException(ApiErrorEnum.SnapshotsDisabled, 409, "Snapshots are disabled on this node (Snapshots.Enabled); turn them on with PUT /v1.0/admin/settings and SnapshotsEnabled true.");
            return methods;
        }

        // FP4.9: a record written over a file that also has a name the snapshot does not know would change that name too.
        private async Task RestoreRecordAsync(BackupObjectRecord record, Container target, HardLinkRestorer links, CancellationToken token)
        {
            await links.SeparateAsync(record, token).ConfigureAwait(false);
            await RestoreRecordAsync(record, target, token).ConfigureAwait(false);
            if (record.State == ExtentStateEnum.Active) links.Restored(record);
        }

        /// <summary>
        /// Restore one record into a container: in Durable mode the backup service's row-level restore, in Memory mode a write
        /// through the object write service or the data-type engine (SN9), which keeps every index and the memory accounting.
        /// </summary>
        private async Task RestoreRecordAsync(BackupObjectRecord record, Container target, CancellationToken token)
        {
            if (!_IsMemory)
            {
                await _Backups.RestoreRecordAsync(record, target, token).ConfigureAwait(false);
                return;
            }

            if (record.IsDeleteMarker)
            {
                await _Deletes.DeleteAsync(target.Name, record.Key, token).ConfigureAwait(false);
                return;
            }

            object? metadataObject = null;
            if (record.MetadataObjectJson != null) metadataObject = MetadataObjectCodec.Decode(record.MetadataObjectJson);
            else if (record.HasMetadataObject)
            {
                ExtentHeader header = await DriverOf(record).ReadHeaderAsync(record.StorageLocation, token).ConfigureAwait(false);
                metadataObject = header.Object;
            }
            List<string>? labels = record.Labels.Count > 0 ? new List<string>(record.Labels) : null;
            Dictionary<string, string>? tags = record.Tags.Count > 0 ? new Dictionary<string, string>(record.Tags) : null;

            if (record.ValueType == ValueTypeEnum.String)
            {
                ObjectWriteService writes = MemoryWrites ?? throw new InvalidOperationException("Memory-mode restores need SnapshotService.MemoryWrites.");
                ObjectExpiry expiry = ObjectExpiry.FromRequest(null, record.ExpiresUtc, !record.ExpiresUtc.HasValue);
                await using (ExtentPayloadStream stream = await _Content.OpenRecordAsync(record, null, null, true, token).ConfigureAwait(false))
                {
                    // FP1.9: the clone or restored object takes the record's file attributes.
                    await writes.WriteAsync(target.Name, record.Key, stream, record.ContentType, labels, tags, metadataObject, false, token, null, expiry, ObjectAttributes.CloneOrNull(record.Attributes),
                        null, null, null, PepperX.Core.Models.FileAttributes.Settable(record.Posix)).ConfigureAwait(false);
                }
                return;
            }

            PepperX.Core.DataTypes.Engine.IValueEngine engine = MemoryEngine ?? throw new InvalidOperationException("Memory-mode restores need SnapshotService.MemoryEngine.");
            ValueEnvelope value = await ReadValueAsync(record, token).ConfigureAwait(false);
            PepperX.Core.DataTypes.Engine.DataTypeContext context = new PepperX.Core.DataTypes.Engine.DataTypeContext(new PepperX.Core.DataTypes.Engine.DataTypeContainer(target.Id, target.Name))
            {
                Source = CommandSourceEnum.Rest,
                CanBlock = false,
                NoTouch = true
            };
            PepperX.Core.DataTypes.Engine.ValueReplaceRequest replace = new PepperX.Core.DataTypes.Engine.ValueReplaceRequest
            {
                Key = record.Key,
                Envelope = value,
                Labels = labels,
                Tags = tags,
                MetadataObject = metadataObject,
                ExpiresUtc = record.ExpiresUtc,
                NoDefaultTtl = true
            };
            await engine.ValueReplaceAsync(context, replace, token).ConfigureAwait(false);
        }

        private static PepperXException DeletedWhileTaken(string name)
        {
            return new PepperXException(ApiErrorEnum.Conflict, 409, "Snapshot '" + name + "' was deleted while it was being taken; take another.");
        }

        /// <summary>
        /// Read a container's Query Engine catalog for a snapshot, or null when it has none. In Memory mode a script that holds
        /// the container is waited for as the capture itself waits, at most <c>Snapshots.MaxCaptureStallMs</c>.
        /// </summary>
        private async Task<SearchCatalogExport?> ExportSearchCatalogAsync(Container container, CancellationToken token)
        {
            IDataTypeEngine? engine = SearchEngine;
            if (engine == null) return null;
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                if (_IsMemory) limit.CancelAfter(_Settings.MaxCaptureStallMs);
                try
                {
                    SearchCatalogExport catalog = await PepperX.Core.DataTypes.Search.SearchCatalogTransfer.ExportAsync(engine, container.Id, container.Name, limit.Token).ConfigureAwait(false);
                    return catalog.IsEmpty ? null : catalog;
                }
                catch (ScriptBusyException) when (_IsMemory)
                {
                    throw new PepperX.Core.Database.Postgresql.Implementations.CaptureFenceTimeoutException("A script has held container '" + container.Name + "' for longer than Scripting.BusyReplyThresholdMs; try again when it has ended.");
                }
                catch (OperationCanceledException) when (_IsMemory && !token.IsCancellationRequested)
                {
                    throw new PepperX.Core.Database.Postgresql.Implementations.CaptureFenceTimeoutException("A script held container '" + container.Name + "' for more than " + _Settings.MaxCaptureStallMs + " ms (Snapshots.MaxCaptureStallMs); try again.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new InvalidOperationException("its search indexes could not be read: " + ex.Message, ex);
                }
            }
        }

        /// <summary>
        /// Recreate a snapshot's Query Engine catalog in a container (a clone, or a container a restore made). Returns one
        /// warning per definition that could not be recreated; never throws for those.
        /// </summary>
        private async Task<List<string>> ImportSearchCatalogAsync(Snapshot snapshot, Container target, CancellationToken token)
        {
            List<string> warnings = new List<string>();
            IDataTypeEngine? engine = SearchEngine;
            ISnapshotMethods? methods = _Methods;
            if (engine == null || methods == null) return warnings;
            string? json;
            SearchCatalogExport? catalog;
            try
            {
                json = await methods.ReadSearchCatalogAsync(snapshot.Id, token).ConfigureAwait(false);
                if (String.IsNullOrEmpty(json)) return warnings;
                catalog = _Serializer.DeserializeJson<SearchCatalogExport>(json);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add("The search catalog of snapshot '" + snapshot.Name + "' could not be read, so no indexes were recreated: " + ex.Message);
                return warnings;
            }
            if (catalog == null || catalog.IsEmpty) return warnings;
            warnings.AddRange(await PepperX.Core.DataTypes.Search.SearchCatalogTransfer.ImportAsync(engine, target.Id, target.Name, catalog, token).ConfigureAwait(false));
            _Logging?.Info(_Header + "recreated " + (catalog.Indexes.Count) + " index definition(s) and " + catalog.Dictionaries.Count + " dictionary(ies) of snapshot "
                + snapshot.Id + " in '" + target.Name + "'" + (warnings.Count > 0 ? ", " + warnings.Count + " failed" : String.Empty));
            return warnings;
        }

        private static Snapshot RequireReady(Snapshot snapshot)
        {
            if (snapshot.State == SnapshotStateEnum.Ready) return snapshot;
            string advice = snapshot.State switch
            {
                SnapshotStateEnum.Capturing => " It is still being taken; wait for it and try again.",
                SnapshotStateEnum.Failed => " It failed" + (String.IsNullOrWhiteSpace(snapshot.Error) ? String.Empty : " (" + snapshot.Error!.TrimEnd('.') + ")") + "; delete it and take another.",
                _ => " It is being deleted."
            };
            throw new PepperXException(ApiErrorEnum.SnapshotNotReady, 409, "Snapshot '" + snapshot.Name + "' is " + snapshot.State + "; only a ready snapshot can be read or used." + advice);
        }

        private static void ValidateName(string name, string what, int maxLength = 128)
        {
            if (!_NamePattern.IsMatch(name) || name.Length > maxLength)
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, "A " + what + " name is 1 to " + maxLength + " letters, digits, '.', '_', or '-', starting with a letter or digit; '" + name + "' is not.");
        }

        private static void ValidateKeep(int? value, string field)
        {
            // 0 would keep none of the snapshots the schedule takes (each deleted as soon as it is taken), so it is refused.
            if (value.HasValue && (value.Value < 1 || value.Value > 10000))
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, field + " takes 1 to 10000; leave it out to keep every snapshot.");
        }

        private static DateTime? ResolveExpiry(SnapshotCreateRequest request)
        {
            if (request.ExpiresUtc.HasValue && request.RetentionDays.HasValue)
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, "Give ExpiresUtc or RetentionDays, not both.");
            if (request.RetentionDays.HasValue)
            {
                // 0 keeps the snapshot until it is deleted, as it keeps a backup.
                if (request.RetentionDays.Value < 0 || request.RetentionDays.Value > 36500) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "RetentionDays takes 0 (keep until deleted) to 36500.");
                return request.RetentionDays.Value == 0 ? null : DateTime.UtcNow.AddDays(request.RetentionDays.Value);
            }
            if (request.ExpiresUtc.HasValue)
            {
                DateTime expires = ObjectExpiry.ToUtc(request.ExpiresUtc.Value);
                if (expires <= DateTime.UtcNow) throw new PepperXException(ApiErrorEnum.BadRequest, 400, "ExpiresUtc is in the past.");
                return expires;
            }
            return null;
        }

        private static string DefaultName(string prefix)
        {
            return prefix + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        }

        private static string Truncate(string value, int max)
        {
            string safe = Regex.Replace(value, "[^A-Za-z0-9._-]", "-");
            return safe.Length <= max ? safe : safe.Substring(0, max);
        }

        private static bool IsExpired(BackupObjectRecord record, DateTime now)
        {
            return record.ExpiresUtc.HasValue && record.ExpiresUtc.Value <= now;
        }

        private static bool Same(Extent live, BackupObjectRecord record)
        {
            // A string is unchanged while its row is; a structured value while its row and version are.
            string id = record.ValueType == ValueTypeEnum.String ? record.ExtentId : (String.IsNullOrEmpty(record.LiveExtentId) ? record.ExtentId : record.LiveExtentId!);
            return String.Equals(live.Id, id, StringComparison.Ordinal) && live.Version == record.Version && live.ExpiresUtc == record.ExpiresUtc;
        }

        /// <summary>
        /// Whether a live string holds what the record would restore, though it is another object: after a rollback, or when the
        /// same value was written again. A structured value and one with a metadata object cannot be told from the rows.
        /// </summary>
        private bool SameContent(Extent live, BackupObjectRecord record)
        {
            return record.ValueType == ValueTypeEnum.String && live.ValueType == ValueTypeEnum.String
                && !live.HasMetadataObject && !record.HasMetadataObject
                && live.SizeBytes == record.SizeBytes && record.Sha256.Length > 0
                && String.Equals(live.Sha256, record.Sha256, StringComparison.OrdinalIgnoreCase)
                && String.Equals(live.Etag ?? String.Empty, record.Etag ?? String.Empty, StringComparison.Ordinal)
                && String.Equals(live.ContentType, record.ContentType, StringComparison.Ordinal)
                && live.ExpiresUtc == record.ExpiresUtc
                && new HashSet<string>(live.Labels, StringComparer.Ordinal).SetEquals(record.Labels)
                && live.Tags.Count == record.Tags.Count
                && new HashSet<KeyValuePair<string, string>>(live.Tags).SetEquals(record.Tags)
                && String.Equals(_Serializer.SerializeJson(ObjectAttributes.NullIfEmpty(live.Attributes), false), _Serializer.SerializeJson(ObjectAttributes.NullIfEmpty(record.Attributes), false), StringComparison.Ordinal);
        }

        private IExtentStorageDriver DriverOf(BackupObjectRecord record)
        {
            return record.StorageDriver.HasValue ? _Storage.For(record.StorageDriver.Value) : _Storage;
        }

        private static Extent ToExtent(BackupObjectRecord record)
        {
            return new Extent
            {
                Id = record.ExtentId,
                ContainerId = record.ContainerId,
                Key = record.Key,
                State = record.State,
                SizeBytes = record.SizeBytes,
                Sha256 = record.Sha256,
                Md5 = record.Md5,
                Etag = record.Etag,
                ContentType = record.ContentType,
                StorageDriver = record.StorageDriver ?? default,
                StorageLocation = record.StorageLocation,
                HasMetadataObject = record.HasMetadataObject,
                MetadataObjectJson = record.MetadataObjectJson,
                Labels = new List<string>(record.Labels),
                Tags = new Dictionary<string, string>(record.Tags),
                CreatedUtc = record.CreatedUtc,
                LastUpdateUtc = record.CreatedUtc,
                ExpiresUtc = record.ExpiresUtc,
                ValueType = record.ValueType,
                Version = record.Version,
                VersionId = record.VersionId,
                VersionSequence = record.VersionSequence,
                IsDeleteMarker = record.IsDeleteMarker,
                NoncurrentSinceUtc = record.NoncurrentSinceUtc,
                Attributes = ObjectAttributes.CloneOrNull(record.Attributes)
            };
        }

        private bool IsInUse(string snapshotId)
        {
            return IsCopying(snapshotId) || _InUse.Values.Contains(snapshotId);
        }

        private bool IsCopying(string snapshotId)
        {
            return _CopyingFrom.Values.Contains(snapshotId);
        }

        /// <summary>
        /// Find a ready snapshot and hold it against deletion, on every node, until the result is disposed.
        /// </summary>
        private async Task<SnapshotUse> UseAsync(string containerName, string nameOrId, CancellationToken token)
        {
            ISnapshotMethods methods = RequireMethods();
            Snapshot snapshot = RequireReady(await ReadAsync(containerName, nameOrId, token).ConfigureAwait(false));
            // A hold keeps a database connection for the whole operation, so only so many run at once and the rest wait here.
            if (_HoldSlots != null) await _HoldSlots.WaitAsync(token).ConfigureAwait(false);
            SnapshotUse use = new SnapshotUse(this, snapshot, _HoldSlots);
            _InUse[use] = snapshot.Id;
            try
            {
                use.Hold = await methods.HoldAsync(snapshot.Id, token).ConfigureAwait(false);
                Snapshot? held = await methods.ReadAsync(snapshot.Id, token).ConfigureAwait(false);
                if (held == null) throw new SnapshotNotFoundException(containerName, nameOrId);
                RequireReady(held);
                return use;
            }
            catch (Exception)
            {
                await use.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Called after each read of a snapshot's entries and before acting on them. A deleted snapshot reads as one that holds
        /// nothing, which would delete a container's keys or end a copy early; the row and its entries go in one transaction, so
        /// a row that is still there means that the entries read were all there. The hold makes this rare (a lost connection).
        /// </summary>
        private static async Task RequireStillThereAsync(ISnapshotMethods methods, Snapshot snapshot, CancellationToken token)
        {
            Snapshot? now = await methods.ReadAsync(snapshot.Id, token).ConfigureAwait(false);
            if (now == null || now.State != SnapshotStateEnum.Ready)
                throw new PepperXException(ApiErrorEnum.Conflict, 409, "Snapshot '" + snapshot.Name + "' (" + snapshot.Id + ") was deleted while it was being read, so the operation stopped part way.");
        }

        private static bool IsHeld(PepperXException ex)
        {
            return ex is SnapshotInUseException || ex.ErrorType == ApiErrorEnum.CloneInProgress;
        }

        private static PepperXException BeingCloned(Snapshot snapshot)
        {
            return new PepperXException(ApiErrorEnum.CloneInProgress, 409, "Snapshot '" + snapshot.Name + "' is being copied into a clone; delete it when the copy finishes.");
        }

        private async Task DeleteSnapshotAsync(Snapshot snapshot, bool expired, CancellationToken token)
        {
            ISnapshotMethods methods = RequireMethods();
            if (IsCopying(snapshot.Id)) throw BeingCloned(snapshot);
            if (IsInUse(snapshot.Id)) throw new SnapshotInUseException(snapshot.Name);
            JobCreate create = new JobCreate
            {
                Kind = JobKinds.SnapshotDelete,
                PurposeKey = snapshot.Id,
                ContainerId = snapshot.ContainerId,
                Unit = "extents",
                Payload = new JsonObject { ["SnapshotId"] = snapshot.Id, ["Name"] = snapshot.Name, ["Expired"] = expired }
            };
            await _Jobs.PrepareRunAsync(create).ConfigureAwait(false);
            ReleasedDelete? deleted;
            try
            {
                deleted = await methods.DeleteAsync(snapshot.Id, create, token).ConfigureAwait(false);
            }
            catch (SnapshotInUseException)
            {
                // Another node reads it: a clone, or a rollback or restore.
                foreach (CloneRecord clone in await methods.ListClonesOfAsync(snapshot.ContainerId, token).ConfigureAwait(false))
                {
                    if (clone.State == CloneStateEnum.Copying && String.Equals(clone.SourceSnapshotId, snapshot.Id, StringComparison.Ordinal)) throw BeingCloned(snapshot);
                }
                throw new SnapshotInUseException(snapshot.Name);
            }
            if (deleted == null) throw new SnapshotNotFoundException(snapshot.ContainerName, snapshot.Id);
            if (deleted.Job != null)
            {
                // The snapshot is gone; the job frees what it held, here and now, or on another controller if this one stops.
                ServiceJobHandler handler = new ServiceJobHandler(_DeleteJobs.Describe(_AllSettings), _ => _WorkersPerKind, (context, ct) => RunDeleteStepAsync(context, deleted.Released, ct));
                Task<JobRun> freeing = _Jobs.StartHere(deleted.Job, handler);
                // With nothing to free, only the manifest is left, which nobody waits for. A job that could not free everything is
                // tried again and says why; the snapshot is gone all the same.
                if (deleted.Released.Count > 0) await freeing.WaitAsync(token).ConfigureAwait(false);
            }
            _Logging?.Info(_Header + (expired ? "expired" : "deleted") + " snapshot " + snapshot.Id + " (" + snapshot.Name + ") of container '" + snapshot.ContainerName + "'");
            Publish(ObjectEventTypeEnum.SnapshotDeleted, snapshot.ContainerId, snapshot.ContainerName, snapshot.Id, snapshot.Name, null);
            SnapshotTelemetry.Count("delete", true);
        }

        private async Task DeleteQuietlyAsync(Snapshot snapshot)
        {
            try
            {
                await DeleteSnapshotAsync(snapshot, false, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + "could not delete implicit snapshot " + snapshot.Id + ": " + ex.Message);
            }
        }

        private async Task<Container> EnsureContainerAsync(string name, CancellationToken token)
        {
            Container? existing = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
            if (existing != null) return existing;
            try
            {
                await _Containers.CreateAsync(new ContainerCreateRequest { Name = name }, token).ConfigureAwait(false);
            }
            catch (PepperXException)
            {
                if (await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false) == null) throw;
            }
            return await _Containers.RequireAsync(name, token).ConfigureAwait(false);
        }

        private async Task<Container> CreateCloneContainerAsync(string name, Container? source, CancellationToken token)
        {
            ContainerCreateRequest create = new ContainerCreateRequest { Name = name };
            if (source != null)
            {
                create.Tags = new Dictionary<string, string>(source.Tags);
                create.DefaultTtlSeconds = source.DefaultTtlSeconds;
                create.MultipartUploadExpiryDays = source.MultipartUploadExpiryDays;
                create.ProtectionPolicyId = source.ProtectionPolicyId;
                create.Volatile = source.Volatile;
            }
            await _Containers.CreateAsync(create, token).ConfigureAwait(false);
            try
            {
                if (source != null && source.VersioningState != ContainerVersioningStateEnum.Unversioned)
                {
                    await _Containers.SetVersioningAsync(name, ContainerVersioningStateEnum.Enabled, token).ConfigureAwait(false);
                    if (source.VersioningState == ContainerVersioningStateEnum.Suspended)
                        await _Containers.SetVersioningAsync(name, ContainerVersioningStateEnum.Suspended, token).ConfigureAwait(false);
                }
                return await _Containers.RequireAsync(name, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                await RemoveUnfilledAsync(name).ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Remove the container of a clone that could not start, so that the clone can be tried again under its name. One that
        /// someone wrote to meanwhile is kept.
        /// </summary>
        private async Task RemoveUnfilledAsync(string name)
        {
            try
            {
                await _Containers.DeleteAsync(name, false, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + "could not remove container '" + name + "', made for a clone that did not start: " + ex.Message);
            }
        }

        private async Task RequireContainerStillThereAsync(Container container)
        {
            if (await _Db.Containers.ReadByIdAsync(container.Id, CancellationToken.None).ConfigureAwait(false) == null) throw new ContainerNotFoundException(container.Name);
        }

        /// <summary>
        /// A node from before snapshots writes through the capture fence, so no snapshot is taken while a live peer (one that
        /// heartbeated within <c>Cluster.NodeDeadAfterSeconds</c>) runs an older version. The answer is cached briefly.
        /// </summary>
        private async Task RequireCurrentPeersAsync(CancellationToken token)
        {
            if (_IsMemory) return;
            DateTime now = DateTime.UtcNow;
            string? older = _OlderPeer;
            if (now >= _PeersCheckedUntil)
            {
                older = null;
                System.Version? ours = ParseVersion(Constants.ProductVersion);
                TimeSpan alive = TimeSpan.FromSeconds(Math.Max(1, _AllSettings.Cluster.NodeDeadAfterSeconds));
                if (ours != null)
                {
                    foreach (NodeRecord node in await _Db.Nodes.ListAsync(token).ConfigureAwait(false))
                    {
                        if (String.Equals(node.Id, _NodeId, StringComparison.Ordinal) || now - node.LastHeartbeatUtc > alive) continue;
                        System.Version? theirs = ParseVersion(node.Version);
                        if (theirs != null && theirs < ours)
                        {
                            older = "Node '" + node.Id + "' runs PepperX " + node.Version + ", older than " + Constants.ProductVersion + "; upgrade every node before taking a snapshot.";
                            break;
                        }
                    }
                }
                _OlderPeer = older;
                _PeersCheckedUntil = now + _PeerCheckInterval;
            }
            if (older != null) throw new PepperXException(ApiErrorEnum.ClusterUpgradeRequired, 409, older);
        }

        private static System.Version? ParseVersion(string? text)
        {
            if (String.IsNullOrWhiteSpace(text)) return null;
            string core = text.Split('-', '+')[0].Trim();
            return System.Version.TryParse(core, out System.Version? parsed) ? parsed : null;
        }

        private static async Task<T> MeasureAsync<T>(string operation, Func<Task<T>> run, Func<T, bool> succeeded)
        {
            long started = Stopwatch.GetTimestamp();
            using (Activity? span = SnapshotTelemetry.Start(operation))
            {
                try
                {
                    T result = await run().ConfigureAwait(false);
                    bool ok = succeeded(result);
                    SnapshotTelemetry.RecordOperation(operation, Stopwatch.GetElapsedTime(started).TotalSeconds, ok);
                    if (!ok) span?.SetStatus(ActivityStatusCode.Error, "some keys failed");
                    return result;
                }
                catch (Exception ex)
                {
                    SnapshotTelemetry.RecordOperation(operation, Stopwatch.GetElapsedTime(started).TotalSeconds, false);
                    span?.SetStatus(ActivityStatusCode.Error, ex.Message);
                    throw;
                }
            }
        }

        // The clone's record keeps what it is of and how it ended; while it copies, how far it is comes from its job.
        private async Task<CloneRecord?> WithProgressAsync(CloneRecord? clone, CancellationToken token)
        {
            if (clone == null || clone.State != CloneStateEnum.Copying || _Db.Jobs == null) return clone;
            Job? job = await _Db.Jobs.ReadOpenAsync(JobKinds.Clone, clone.ContainerId, token).ConfigureAwait(false);
            if (job == null) return clone;
            Fill(clone, job);
            clone.LastUpdateUtc = job.LastUpdateUtc;
            if (job.OwnerNodeId != null) clone.NodeId = job.OwnerNodeId;
            return clone;
        }

        private static void Fill(CloneRecord clone, Job job)
        {
            clone.CopiedObjects = job.UnitsDone;
            clone.CopiedBytes = job.BytesDone;
            clone.FailedObjects = (long?)job.Payload?["Failed"] ?? 0;
        }

        // Steps: the objects in batches (each saved with the cursor in its own transaction, so a takeover writes none twice), then
        // the search indexes, the implicit snapshot, and the clone's final state, each of which may be repeated.
        private async Task<JobStepResult> RunCloneStepAsync(JobStepContext context, CancellationToken token)
        {
            ISnapshotMethods methods = RequireMethods();
            try
            {
                CloneCopy? copy = context.State as CloneCopy;
                if (copy == null)
                {
                    CloneRecord? clone = await methods.ReadCloneAsync(context.Job.PurposeKey!, token).ConfigureAwait(false);
                    // Deleted with its container, or ended just before its controller died.
                    if (clone == null) await ReleaseSourceAsync(methods, context.Job, token).ConfigureAwait(false);
                    if (clone == null || clone.State != CloneStateEnum.Copying) return JobStepResult.Done(0);
                    Fill(clone, context.Job);
                    Container? target = await _Db.Containers.ReadByIdAsync(clone.ContainerId, token).ConfigureAwait(false);
                    if (target == null) return JobStepResult.Fail(new ContainerNotFoundException(clone.ContainerName));
                    copy = new CloneCopy(this, clone, target, await methods.ReadAsync(clone.SourceSnapshotId, token).ConfigureAwait(false));
                    if (context.Job.Payload?["FailedKeys"] is JsonArray failed)
                    {
                        foreach (JsonNode? key in failed) copy.FailedKeys.Add((string)key!);
                    }
                    if (context.Job.Payload?[_NotLinkedField] is JsonArray notLinked)
                    {
                        foreach (JsonNode? key in notLinked) copy.NotLinked.Add(RedisKeyCodec.FromBase64((string)key!));
                    }
                    context.State = copy;
                }

                CloneCursor cursor = CloneCursor.Decode(context.Cursor);
                if (!cursor.Copied) return await CopyBatchAsync(context, methods, copy, cursor, token).ConfigureAwait(false);
                return await FinishCloneAsync(context, methods, copy, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && !IsTransient(ex))
            {
                return JobStepResult.Fail(ex);
            }
        }

        private async Task<JobStepResult> CopyBatchAsync(JobStepContext context, ISnapshotMethods methods, CloneCopy copy, CloneCursor cursor, CancellationToken token)
        {
            Container target = copy.Target;
            Snapshot snapshot = copy.Snapshot ?? throw new PepperXException(ApiErrorEnum.Conflict, 409, "The source snapshot of clone '" + target.Name + "' was deleted before the copy finished.");
            bool replayHistory = target.VersioningState != ContainerVersioningStateEnum.Unversioned;
            int limit = context.BatchSize > 0 ? context.BatchSize : _Settings.CloneCopyBatchSize;
            List<BackupObjectRecord> batch = await methods.ReadEntriesBatchAsync(snapshot.Id, null, cursor.Key, cursor.Sequence, limit, token).ConfigureAwait(false);
            await RequireStillThereAsync(methods, snapshot, token).ConfigureAwait(false);
            // FP4.9: the names of a file follow each other in key order, possibly with others between them and on another controller.
            // The names before this one were copied, except those that the job's payload lists.
            HardLinkRestorer links = new HardLinkRestorer(_Db, _Deletes, target, (record, name) => RedisKeyComparer.Instance.Compare(name, record.Key) < 0 && !copy.NotLinked.Contains(name));
            long units = 0;
            bool changed = false;
            foreach (BackupObjectRecord record in batch)
            {
                token.ThrowIfCancellationRequested();
                // A key the clone already has when the copy comes to it was written there meanwhile: it is kept, with every version
                // the snapshot has of it left out. The decision is part of the cursor, since a takeover may resume inside a key.
                bool skipped = !replayHistory && (record.State != ExtentStateEnum.Active || record.IsDeleteMarker);
                bool skipKey = cursor.SkipKey;
                if (!skipped && !String.Equals(record.Key, cursor.DecidedKey, StringComparison.Ordinal))
                {
                    skipKey = await _Db.Extents.ReadActiveAsync(target.Id, record.Key, token).ConfigureAwait(false) != null;
                    cursor = cursor.Decide(record.Key, skipKey);
                    if (skipKey && record.Links != null && copy.NotLinked.Add(record.Key)) changed = true;
                }
                cursor = cursor.MoveTo(record.Key, record.VersionSequence);
                if (skipped || skipKey) continue;
                units++;
                // Against the time the clone was asked for, so a takeover leaves out the same objects.
                if (!record.IsDeleteMarker && IsExpired(record, context.Job.CreatedUtc)) continue;
                try
                {
                    string? source = await links.SourceOfAsync(record, token).ConfigureAwait(false);
                    await context.WriteAsync(cursor.Encode(), units, record.IsDeleteMarker || source != null ? 0 : record.SizeBytes, changed ? copy.Payload(context.Job) : null,
                        () => source != null ? links.LinkAsync(source, record, token) : RestoreRecordAsync(record, target, links, token), token).ConfigureAwait(false);
                    units = 0;
                    changed = false;
                    copy.Clone.CopiedObjects = context.Job.UnitsDone;
                    copy.Clone.CopiedBytes = context.Job.BytesDone;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not ContainerNotFoundException)
                {
                    units--;
                    copy.Clone.FailedObjects++;
                    changed = true;
                    if (record.Links != null) copy.NotLinked.Add(record.Key);
                    if (copy.FailedKeys.Count < _MaxFailedKeysNamed) copy.FailedKeys.Add(RedisKeyCodec.Display(record.Key) + " (" + ex.Message.TrimEnd('.') + ")");
                    _Logging?.Warn(_Header + "clone '" + target.Name + "': key '" + RedisKeyCodec.Display(record.Key) + "' could not be copied: " + ex.Message);
                }
                await context.CheckpointAsync("clone-object").ConfigureAwait(false);
            }
            if (batch.Count < limit) cursor = cursor.End();
            JobStepResult more = JobStepResult.More(cursor.Encode(), units);
            if (changed) more.Payload = copy.Payload(context.Job);
            return more;
        }

        private async Task<JobStepResult> FinishCloneAsync(JobStepContext context, ISnapshotMethods methods, CloneCopy copy, CancellationToken token)
        {
            CloneRecord clone = copy.Clone;
            Fill(clone, context.Job);
            await context.CheckpointAsync("clone-copied").ConfigureAwait(false);
            // The indexes are made once the objects are there, so each builds from what the clone holds.
            if (copy.Snapshot != null)
            {
                List<string> searchWarnings = await ImportSearchCatalogAsync(copy.Snapshot, copy.Target, token).ConfigureAwait(false);
                foreach (string warning in searchWarnings) _Logging?.Warn(_Header + "clone '" + copy.Target.Name + "': " + warning);
            }
            await context.CheckpointAsync("clone-imported").ConfigureAwait(false);
            if (clone.FailedObjects > 0)
                return JobStepResult.Fail(new PepperXException(ApiErrorEnum.CloneFailed, 409, clone.FailedObjects + " object(s) could not be copied, among them " + String.Join(", ", copy.FailedKeys)));

            // Released before the record says that the copy ended: who waits for that may then delete the snapshot.
            await ReleaseSourceAsync(methods, clone, token).ConfigureAwait(false);
            await context.CheckpointAsync("clone-released").ConfigureAwait(false);
            clone.State = CloneStateEnum.Ready;
            clone.CompletedUtc = DateTime.UtcNow;
            await methods.UpdateCloneAsync(clone, token).ConfigureAwait(false);
            await context.CheckpointAsync("clone-ended").ConfigureAwait(false);
            _Logging?.Info(_Header + "clone '" + copy.Target.Name + "' of snapshot " + clone.SourceSnapshotId + " is " + clone.State + ": " + clone.CopiedObjects + " object(s), " + clone.CopiedBytes + " byte(s)");
            Publish(ObjectEventTypeEnum.CloneReady, clone.ContainerId, clone.ContainerName, clone.SourceSnapshotId, clone.SourceSnapshotName, clone.CopiedBytes);
            return JobStepResult.Done(0);
        }

        // A clone whose job ends without completing is marked failed: its container holds only part of the snapshot.
        private async Task EndCloneAsync(JobStepContext context, JobStateEnum state, string? error, CancellationToken token)
        {
            ISnapshotMethods methods = RequireMethods();
            CloneRecord? clone = await methods.ReadCloneAsync(context.Job.PurposeKey!, token).ConfigureAwait(false);
            if (clone == null || clone.State != CloneStateEnum.Copying)
            {
                if (clone == null) await ReleaseSourceAsync(methods, context.Job, token).ConfigureAwait(false);
                _CopyingFrom.TryRemove(context.Job.PurposeKey!, out string? _);
                return;
            }
            Fill(clone, context.Job);
            if (context.State is CloneCopy copy) clone.FailedObjects = copy.Clone.FailedObjects;
            await ReleaseSourceAsync(methods, clone, token).ConfigureAwait(false);
            clone.State = CloneStateEnum.Failed;
            clone.Error = state == JobStateEnum.Cancelled ? "The copy was cancelled." : error ?? "The copy failed.";
            clone.CompletedUtc = DateTime.UtcNow;
            await methods.UpdateCloneAsync(clone, token).ConfigureAwait(false);
            if (context.State is CloneCopy ended) ended.Clone.State = CloneStateEnum.Failed;
            _Logging?.Warn(_Header + "clone '" + clone.ContainerName + "' failed: " + clone.Error);
            Publish(ObjectEventTypeEnum.CloneFailed, clone.ContainerId, clone.ContainerName, clone.SourceSnapshotId, clone.SourceSnapshotName, clone.CopiedBytes);
        }

        private async Task ReleaseSourceAsync(ISnapshotMethods methods, CloneRecord clone, CancellationToken token)
        {
            _CopyingFrom.TryRemove(clone.ContainerId, out string? _);
            if (!clone.ImplicitSnapshot || clone.KeepSnapshot) return;
            Snapshot? made = await methods.ReadAsync(clone.SourceSnapshotId, token).ConfigureAwait(false);
            if (made != null) await DeleteQuietlyAsync(made).ConfigureAwait(false);
        }

        // The clone's record went with its container: the job still says which snapshot was made for it.
        private async Task ReleaseSourceAsync(ISnapshotMethods methods, Job job, CancellationToken token)
        {
            _CopyingFrom.TryRemove(job.PurposeKey!, out string? _);
            if ((bool?)job.Payload?["DropSnapshot"] != true) return;
            Snapshot? made = await methods.ReadAsync((string)job.Payload!["SnapshotId"]!, token).ConfigureAwait(false);
            if (made != null) await DeleteQuietlyAsync(made).ConfigureAwait(false);
        }

        // The snapshot's rows are gone; what it alone held follows. The controller that deleted it has the list; one that took over
        // finds the extents by their state.
        private async Task<JobStepResult> RunDeleteStepAsync(JobStepContext context, IReadOnlyList<Extent>? released, CancellationToken token)
        {
            await context.CheckpointAsync("delete-started").ConfigureAwait(false);
            int freed = await _Deletes.FreeReleasedAsync(context.Job.ContainerId, released, token).ConfigureAwait(false);
            await context.CheckpointAsync("delete-extents").ConfigureAwait(false);
            await _Storage.DeleteSnapshotManifestAsync(context.Job.PurposeKey!, token).ConfigureAwait(false);
            return JobStepResult.Done(freed);
        }

        // A lost connection is no property of the copy: the step is tried again after a backoff.
        private static bool IsTransient(Exception ex)
        {
            for (Exception? e = ex; e != null; e = e.InnerException)
            {
                if (e is Npgsql.NpgsqlException database && database.IsTransient) return true;
            }
            return false;
        }

        private async Task<int> RunScheduleAsync(ISnapshotMethods methods, SnapshotSchedule schedule, CancellationToken token)
        {
            if (!schedule.NextRunUtc.HasValue) return 0;
            DateTime? next = null;
            if (PepperX.Core.Helpers.CronSchedule.TryParse(schedule.Cron, out PepperX.Core.Helpers.CronSchedule? cron, out string? _)) next = cron!.Next(DateTime.UtcNow);
            // The next run moves on and the job for this one appears together, so a controller that stops now loses no run. The
            // job's payload fixes the snapshot's name: whoever runs the job, there is one snapshot.
            JobCreate create = new JobCreate
            {
                Kind = JobKinds.SnapshotSchedule,
                // At most one open run for a schedule: while one waits to be tried again, later ones join it.
                PurposeKey = schedule.Id,
                ContainerId = schedule.ContainerId,
                Unit = "snapshots",
                UnitsTotal = 1,
                Payload = new JsonObject { ["Schedule"] = schedule.Id, ["Name"] = schedule.Name + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) }
            };
            await _Jobs.PrepareRunAsync(create).ConfigureAwait(false);
            ReleasedDelete? claimed = await methods.ClaimScheduleRunAsync(schedule.Id, schedule.NextRunUtc.Value, next, create, token).ConfigureAwait(false);
            if (claimed == null) return 0;
            JobCreateResult created = claimed.Job ?? await _Jobs.CreateAsync(create, token).ConfigureAwait(false);
            if (!created.Created)
            {
                if (created.Job.State == JobStateEnum.Failed) await _Db.Jobs!.RetryAsync(created.Job.Id, token).ConfigureAwait(false);
                return 0;
            }
            int deleted = 0;
            ServiceJobHandler handler = new ServiceJobHandler(_ScheduleJobs.Describe(_AllSettings), _ => _WorkersPerKind, (context, ct) => RunScheduleStepAsync(context, count => deleted += count, ct));
            await _Jobs.StartHere(created, handler).WaitAsync(token).ConfigureAwait(false);
            return deleted;
        }

        private async Task<JobStepResult> RunScheduleStepAsync(JobStepContext context, Action<int>? deleted, CancellationToken token)
        {
            await context.CheckpointAsync("schedule-started").ConfigureAwait(false);
            ISnapshotMethods methods = RequireMethods();
            string id = (string)context.Job.Payload!["Schedule"]!;
            string name = (string)context.Job.Payload["Name"]!;
            SnapshotSchedule? schedule = await methods.ReadScheduleAsync(id, token).ConfigureAwait(false);
            if (schedule == null) return JobStepResult.Done(0);
            Container? container = await _Db.Containers.ReadByIdAsync(schedule.ContainerId, token).ConfigureAwait(false);
            if (container == null)
            {
                await methods.DeleteScheduleAsync(schedule.Id, token).ConfigureAwait(false);
                return JobStepResult.Done(0);
            }

            string? snapshotId = null;
            Exception? failure = null;
            try
            {
                Snapshot? made = await methods.ReadByNameAsync(container.Id, name, token).ConfigureAwait(false);
                if (made != null && made.State == SnapshotStateEnum.Capturing)
                {
                    // The controller that had this job stopped while it took the snapshot.
                    IReadOnlyList<Extent> released = await methods.FailAsync(made.Id, "The controller taking it stopped.", token).ConfigureAwait(false);
                    await _Deletes.Reclaimer.ReclaimManyAsync(released, token).ConfigureAwait(false);
                    made = null;
                }
                if (made == null || made.State != SnapshotStateEnum.Ready)
                {
                    SnapshotCreateRequest request = new SnapshotCreateRequest { Name = name, Description = "Taken by schedule '" + schedule.Name + "'." };
                    made = await CreateAsync(container.Name, request, SnapshotKindEnum.Scheduled, schedule.Id, token).ConfigureAwait(false);
                }
                snapshotId = made.Id;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failure = ex;
                _Logging?.Warn(_Header + "schedule '" + schedule.Name + "' of container '" + container.Name + "' could not take a snapshot: " + ex.Message);
            }
            await context.CheckpointAsync("schedule-taken").ConfigureAwait(false);
            await methods.RecordScheduleRunAsync(schedule.Id, snapshotId, failure?.Message, token).ConfigureAwait(false);
            SnapshotTelemetry.Count("schedule_run", failure == null);
            int removed = await ApplyKeepRulesAsync(methods, schedule, token).ConfigureAwait(false);
            deleted?.Invoke(removed);
            if (failure == null) return JobStepResult.Done(1);
            // A limit or a setting stays as it is until somebody changes it, so the next run is soon enough. The schedule and the job
            // say why. Anything else is tried again after a backoff.
            if (failure is PepperXException refused && refused.StatusCode < 500)
            {
                JobStepResult skipped = JobStepResult.Done(0);
                skipped.Payload = new JsonObject { ["Schedule"] = id, ["Name"] = name, ["Error"] = failure.Message };
                return skipped;
            }
            throw new InvalidOperationException(failure.Message, failure);
        }

        /// <summary>
        /// Keep the newest <c>KeepLast</c> snapshots, the newest of each of the last <c>KeepHourly</c> hours, <c>KeepDaily</c> days,
        /// and <c>KeepWeekly</c> ISO weeks that have one, and delete the rest of the schedule's snapshots. A schedule with no keep
        /// rule keeps everything.
        /// </summary>
        private async Task<int> ApplyKeepRulesAsync(ISnapshotMethods methods, SnapshotSchedule schedule, CancellationToken token)
        {
            if (!schedule.KeepLast.HasValue && !schedule.KeepHourly.HasValue && !schedule.KeepDaily.HasValue && !schedule.KeepWeekly.HasValue) return 0;
            IReadOnlyList<Snapshot> taken = await methods.ListByScheduleAsync(schedule.Id, token).ConfigureAwait(false);
            HashSet<string> keep = SelectKept(taken, schedule.KeepLast ?? 0, schedule.KeepHourly ?? 0, schedule.KeepDaily ?? 0, schedule.KeepWeekly ?? 0);
            int deleted = 0;
            foreach (Snapshot snapshot in taken)
            {
                if (keep.Contains(snapshot.Id) || IsInUse(snapshot.Id)) continue;
                try
                {
                    await DeleteSnapshotAsync(snapshot, true, token).ConfigureAwait(false);
                    deleted++;
                }
                catch (PepperXException ex) when (IsHeld(ex))
                {
                    // Another node reads it; the next run deletes it.
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "could not delete snapshot " + snapshot.Id + " by the keep rules of schedule '" + schedule.Name + "': " + ex.Message);
                }
            }
            return deleted;
        }

        /// <summary>
        /// Which of a schedule's snapshots (newest first) the keep rules keep.
        /// </summary>
        /// <param name="newestFirst">Snapshots, newest first.</param>
        /// <param name="keepLast">Newest to keep.</param>
        /// <param name="keepHourly">Hours to keep one of.</param>
        /// <param name="keepDaily">Days to keep one of.</param>
        /// <param name="keepWeekly">Weeks to keep one of.</param>
        /// <returns>Identifiers kept.</returns>
        internal static HashSet<string> SelectKept(IReadOnlyList<Snapshot> newestFirst, int keepLast, int keepHourly, int keepDaily, int keepWeekly)
        {
            HashSet<string> keep = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < newestFirst.Count && i < keepLast; i++) keep.Add(newestFirst[i].Id);
            KeepBuckets(newestFirst, keepHourly, s => s.ToString("yyyyMMddHH", CultureInfo.InvariantCulture), keep);
            KeepBuckets(newestFirst, keepDaily, s => s.ToString("yyyyMMdd", CultureInfo.InvariantCulture), keep);
            KeepBuckets(newestFirst, keepWeekly, s => ISOWeek.GetYear(s).ToString(CultureInfo.InvariantCulture) + "-" + ISOWeek.GetWeekOfYear(s).ToString("00", CultureInfo.InvariantCulture), keep);
            return keep;
        }

        private static void KeepBuckets(IReadOnlyList<Snapshot> newestFirst, int count, Func<DateTime, string> bucket, HashSet<string> keep)
        {
            if (count <= 0) return;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Snapshot snapshot in newestFirst)
            {
                string b = bucket(snapshot.AsOfUtc ?? snapshot.CreatedUtc);
                if (seen.Contains(b)) continue;
                seen.Add(b);
                keep.Add(snapshot.Id);
                if (seen.Count >= count) break;
            }
        }

        private async Task<string?> WriteManifestAsync(Snapshot snapshot, string? catalogJson, CancellationToken token)
        {
            ISnapshotMethods methods = RequireMethods();
            string temp = Path.Combine(Path.GetTempPath(), "pepperx-" + snapshot.Id + "-" + Guid.NewGuid().ToString("N") + ".manifest");
            try
            {
                await using (FileStream file = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose))
                {
                    await using (StreamWriter writer = new StreamWriter(file, new UTF8Encoding(false), 81920, true))
                    {
                        Snapshot copy = CloneForManifest(snapshot);
                        await writer.WriteAsync("{\"FormatVersion\":1,\"Snapshot\":").ConfigureAwait(false);
                        await writer.WriteAsync(_Serializer.SerializeJson(copy) ?? "{}").ConfigureAwait(false);
                        if (catalogJson != null)
                        {
                            await writer.WriteAsync(",\"SearchCatalog\":").ConfigureAwait(false);
                            await writer.WriteAsync(catalogJson).ConfigureAwait(false);
                        }
                        await writer.WriteAsync(",\"Objects\":[").ConfigureAwait(false);
                        bool first = true;
                        string? afterKey = null;
                        long afterSeq = 0;
                        while (true)
                        {
                            List<BackupObjectRecord> batch = await methods.ReadEntriesBatchAsync(snapshot.Id, null, afterKey, afterSeq, 1000, token).ConfigureAwait(false);
                            if (batch.Count == 0) break;
                            foreach (BackupObjectRecord record in batch)
                            {
                                if (!first) await writer.WriteAsync(",").ConfigureAwait(false);
                                first = false;
                                await writer.WriteAsync(_Serializer.SerializeJson(record) ?? "{}").ConfigureAwait(false);
                            }
                            BackupObjectRecord last = batch[batch.Count - 1];
                            afterKey = last.Key;
                            afterSeq = last.VersionSequence;
                            if (batch.Count < 1000) break;
                        }
                        await writer.WriteAsync("]}").ConfigureAwait(false);
                        await writer.FlushAsync(token).ConfigureAwait(false);
                    }
                    file.Position = 0;
                    return await _Storage.WriteSnapshotManifestAsync(snapshot.Id, file, token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The snapshot is usable without its manifest; only a rebuild of the database from storage would miss it.
                _Logging?.Warn(_Header + "could not write the manifest of snapshot " + snapshot.Id + ": " + ex.Message);
                return null;
            }
        }

        private static Snapshot CloneForManifest(Snapshot s)
        {
            return new Snapshot
            {
                Id = s.Id,
                ContainerId = s.ContainerId,
                ContainerName = s.ContainerName,
                Name = s.Name,
                Description = s.Description,
                State = SnapshotStateEnum.Ready,
                Kind = s.Kind,
                NodeId = s.NodeId,
                AsOfUtc = s.AsOfUtc,
                CompletedUtc = DateTime.UtcNow,
                ExpiresUtc = s.ExpiresUtc,
                ObjectCount = s.ObjectCount,
                VersionCount = s.VersionCount,
                TotalBytes = s.TotalBytes,
                ScheduleId = s.ScheduleId,
                CaptureStallMs = s.CaptureStallMs,
                CreatedUtc = s.CreatedUtc,
                LastUpdateUtc = DateTime.UtcNow
            };
        }

        private static async Task<SnapshotManifest?> ReadManifestAsync(IExtentStorageDriver storage, PepperXSerializer serializer, string id, CancellationToken token)
        {
            Stream? stream = await storage.OpenSnapshotManifestAsync(id, token).ConfigureAwait(false);
            if (stream == null) return null;
            await using (stream.ConfigureAwait(false))
            using (MemoryStream ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms, token).ConfigureAwait(false);
                return serializer.DeserializeJson<SnapshotManifest>(ms.ToArray());
            }
        }

        private void Publish(ObjectEventTypeEnum type, string containerId, string containerName, string snapshotId, string? name, long? bytes)
        {
            if (_Events == null || !_Events.Enabled) return;
            _Events.Publish(new ObjectEvent
            {
                EventType = type,
                ContainerId = containerId ?? String.Empty,
                ContainerName = containerName ?? String.Empty,
                Key = snapshotId,
                SnapshotId = snapshotId,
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

        /// <summary>
        /// What a clone job keeps between its steps on one controller; counts the copy in telemetry until it is disposed.
        /// </summary>
        private sealed class CloneCopy : IDisposable
        {
            internal CloneRecord Clone { get; }

            internal Container Target { get; }

            internal Snapshot? Snapshot { get; }

            internal List<string> FailedKeys { get; } = new List<string>();

            // Names of files with several names that this copy did not write: they were there already, or could not be copied.
            internal HashSet<string> NotLinked { get; } = new HashSet<string>(StringComparer.Ordinal);

            private readonly SnapshotService _Owner;
            private readonly Activity? _Span;

            internal CloneCopy(SnapshotService owner, CloneRecord clone, Container target, Snapshot? snapshot)
            {
                _Owner = owner;
                Clone = clone;
                Target = target;
                Snapshot = snapshot;
                owner._CopyingFrom[clone.ContainerId] = clone.SourceSnapshotId;
                SnapshotTelemetry.CopyStarted(clone);
                _Span = SnapshotTelemetry.Start("clone");
            }

            internal JsonObject Payload(Job job)
            {
                JsonObject payload = job.Payload == null ? new JsonObject() : (JsonObject)job.Payload.DeepClone();
                JsonArray keys = new JsonArray();
                foreach (string key in FailedKeys) keys.Add(key);
                payload["Failed"] = Clone.FailedObjects;
                payload["FailedKeys"] = keys;
                if (NotLinked.Count > 0)
                {
                    JsonArray names = new JsonArray();
                    foreach (string name in NotLinked) names.Add(RedisKeyCodec.ToBase64(name));
                    payload[_NotLinkedField] = names;
                }
                return payload;
            }

            public void Dispose()
            {
                _Owner._CopyingFrom.TryRemove(Clone.ContainerId, out string? _);
                _Span?.SetTag("pepperx.clone.objects", Clone.CopiedObjects);
                if (Clone.State == CloneStateEnum.Failed) _Span?.SetStatus(ActivityStatusCode.Error, Clone.Error);
                _Span?.Dispose();
                SnapshotTelemetry.CopyEnded(Clone);
            }
        }

        /// <summary>
        /// How far a clone's copy is: the last record it is past, and what it decided about that record's key.
        /// </summary>
        private sealed class CloneCursor
        {
            internal string? Key { get; private init; } = null;

            internal long Sequence { get; private init; } = 0;

            internal string? DecidedKey { get; private init; } = null;

            internal bool SkipKey { get; private init; } = false;

            internal bool Copied { get; private init; } = false;

            internal CloneCursor Decide(string key, bool skip)
            {
                return new CloneCursor { Key = Key, Sequence = Sequence, DecidedKey = key, SkipKey = skip };
            }

            internal CloneCursor MoveTo(string key, long sequence)
            {
                return new CloneCursor { Key = key, Sequence = sequence, DecidedKey = DecidedKey, SkipKey = SkipKey };
            }

            internal CloneCursor End()
            {
                return new CloneCursor { Key = Key, Sequence = Sequence, Copied = true };
            }

            internal byte[] Encode()
            {
                JsonObject cursor = new JsonObject { ["Sequence"] = Sequence, ["Copied"] = Copied };
                if (Key != null) cursor["Key"] = RedisKeyCodec.ToBase64(Key);
                // Within one key the decision is about that key; at the end of a batch it may be about none.
                if (DecidedKey != null && String.Equals(DecidedKey, Key, StringComparison.Ordinal)) cursor["Skip"] = SkipKey;
                return Encoding.UTF8.GetBytes(cursor.ToJsonString());
            }

            internal static CloneCursor Decode(byte[]? bytes)
            {
                if (bytes == null) return new CloneCursor();
                JsonNode cursor = JsonNode.Parse(bytes)!;
                string? key = cursor["Key"] == null ? null : RedisKeyCodec.FromBase64((string)cursor["Key"]!);
                bool? skip = (bool?)cursor["Skip"];
                return new CloneCursor { Key = key, Sequence = (long)cursor["Sequence"]!, Copied = (bool)cursor["Copied"]!, DecidedKey = skip.HasValue ? key : null, SkipKey = skip ?? false };
            }
        }

        /// <summary>
        /// A ready snapshot held against deletion while a rollback, a restore, or a clone reads it.
        /// </summary>
        private sealed class SnapshotUse : IAsyncDisposable
        {
            private readonly SnapshotService _Owner;

            internal Snapshot Snapshot { get; }

            internal IAsyncDisposable? Hold { get; set; } = null;

            private SemaphoreSlim? _Slots;

            internal SnapshotUse(SnapshotService owner, Snapshot snapshot, SemaphoreSlim? slots)
            {
                _Owner = owner;
                Snapshot = snapshot;
                _Slots = slots;
            }

            public async ValueTask DisposeAsync()
            {
                IAsyncDisposable? hold = Hold;
                Hold = null;
                try
                {
                    if (hold != null) await hold.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    _Owner._InUse.TryRemove(this, out string? _);
                    Interlocked.Exchange(ref _Slots, null)?.Release();
                }
            }
        }

        /// <summary>
        /// Touches a capturing snapshot's row every few seconds until disposed.
        /// </summary>
        private sealed class CaptureHeartbeat : IAsyncDisposable
        {
            private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
            private readonly Task _Loop;

            internal CaptureHeartbeat(ISnapshotMethods methods, string snapshotId)
            {
                _Loop = Task.Run(async () =>
                {
                    while (true)
                    {
                        await Task.Delay(_TouchInterval, _Stop.Token).ConfigureAwait(false);
                        try
                        {
                            await methods.TouchAsync(snapshotId, _Stop.Token).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // The next beat tries again; the capture itself reports a database that stays away.
                        }
                    }
                });
            }

            public async ValueTask DisposeAsync()
            {
                await _Stop.CancelAsync().ConfigureAwait(false);
                try
                {
                    await _Loop.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                _Stop.Dispose();
            }
        }

        private sealed class SnapshotCaptureSink : IBackupCaptureSink
        {
            private readonly SnapshotService _Owner;
            private readonly string _SnapshotId;
            private DateTime _LastTouchUtc = DateTime.UtcNow;

            internal SnapshotCaptureSink(SnapshotService owner, string snapshotId)
            {
                _Owner = owner;
                _SnapshotId = snapshotId;
            }

            public Task OnObjectAsync(BackupObjectRecord record, CancellationToken token)
            {
                return Task.CompletedTask;
            }

            public Task<BackupSnapshotCapture> WriteSnapshotAsync(Extent live, ValueEnvelope value, CancellationToken token)
            {
                return _Owner._Backups.WriteCaptureSnapshotAsync(live, value, token);
            }

            public async Task OnProgressAsync(long planned, long processed, CancellationToken token)
            {
                if (DateTime.UtcNow - _LastTouchUtc < _TouchInterval) return;
                _LastTouchUtc = DateTime.UtcNow;
                if (_Owner._Methods != null) await _Owner._Methods.TouchAsync(_SnapshotId, token).ConfigureAwait(false);
            }

            public Task OnRestartAsync(CancellationToken token)
            {
                return Task.CompletedTask;
            }
        }

        #endregion
    }

    /// <summary>
    /// What storage keeps of a snapshot so that a database rebuilt from storage can register it again.
    /// </summary>
    public sealed class SnapshotManifest
    {
        /// <summary>
        /// Format version.
        /// </summary>
        public int FormatVersion { get; set; } = 1;

        /// <summary>
        /// The snapshot.
        /// </summary>
        public Snapshot? Snapshot { get; set; } = null;

        /// <summary>
        /// Its entries.
        /// </summary>
        public List<BackupObjectRecord> Objects { get; set; } = new List<BackupObjectRecord>();

        /// <summary>
        /// The container's Query Engine catalog when the snapshot was taken (SN10), or null (none, or a manifest written
        /// before SN10).
        /// </summary>
        public SearchCatalogExport? SearchCatalog { get; set; } = null;
    }
}
