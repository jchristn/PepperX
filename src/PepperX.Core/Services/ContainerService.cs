namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Nodes;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Caching;
    using PepperX.Core.Database;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Coordinates container operations across the metadata database and extent storage, including the
    /// container manifest that keeps container tags recoverable during rehydration.
    /// </summary>
    public sealed class ContainerService
    {
        #region Public-Members

        /// <summary>
        /// Raised on this node when a container name or a RESP database index may stand for another container than before: a
        /// container was deleted, or an index was assigned or cleared. The argument is the identifier of the deleted container,
        /// or null when any container may be concerned. Runs on the caller's thread, so handlers must not block or throw.
        /// </summary>
        public event Action<string?>? MappingChanged;

        /// <summary>
        /// Called with a container's identifier once it is deleted (the snapshot service forgets its schedules and clone
        /// record; its snapshots stay). Failures are logged, not thrown.
        /// </summary>
        public Func<string, CancellationToken, Task>? Deleted { get; set; } = null;

        /// <summary>
        /// Checks that the protection of a new container exists and fits the storage nodes, or null when the node sets no protection.
        /// </summary>
        public Func<Container, CancellationToken, Task>? CheckProtection { get; set; } = null;

        /// <summary>
        /// Called when the protection of a container was stored.
        /// </summary>
        public Func<CancellationToken, Task>? ProtectionChanged { get; set; } = null;

        /// <summary>
        /// The Files settings that a new container's piece size comes from when its request names none. Null means the
        /// built-in defaults.
        /// </summary>
        public PepperX.Core.Settings.FilesSettings? Files { get; set; } = null;

        #endregion

        #region Private-Members

        private readonly IMetadataDatabaseDriver _Db;
        private readonly IExtentStorageDriver _Storage;
        private readonly ObjectDeleteService _DeleteService;
        private readonly ContainerCacheManager _Cache;
        private readonly ServiceJobHandler _DeleteJobs;
        // The purpose of a delete that must not remove objects; one with force has the container's identifier alone.
        private const string _IfEmpty = "/if-empty";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the container service.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="deleteService">Object delete service (used for forced container deletion).</param>
        /// <param name="cache">Per-container cache manager.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public ContainerService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, ObjectDeleteService deleteService, ContainerCacheManager cache)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _DeleteService = deleteService ?? throw new ArgumentNullException(nameof(deleteService));
            _Cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _DeleteJobs = new ServiceJobHandler(
                new JobKindInfo { Kind = JobKinds.ContainerDelete, Description = "Deletes a container: its objects, versions, and uploads, then the container itself.", Unit = "objects", Cancellable = true },
                _ => 1, (context, token) => RunDeleteStepAsync(context, null, token), EndDeleteAsync);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run container deletes and sweeps on a controller's job host, and register their kinds with it.
        /// </summary>
        /// <param name="jobs">Job host.</param>
        /// <exception cref="ArgumentNullException"><paramref name="jobs"/> is null.</exception>
        public void UseJobs(JobHostService jobs)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            _DeleteService.UseJobs(jobs);
            jobs.RegisterOnce(_DeleteJobs);
        }

        /// <summary>
        /// Create a container.
        /// </summary>
        /// <param name="request">Create request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created container.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        public async Task<ContainerResponse> CreateAsync(ContainerCreateRequest request, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.create", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (request == null) throw new ArgumentNullException(nameof(request));

                Container container = new Container { Name = request.Name };
                if (request.Tags != null) container.Tags = request.Tags;

                // Cache defaults (D9): when the caller supplies no cache settings, a new container gets caching
                // enabled (LRU) with reasonable sizes; an explicit block (including one that disables caching)
                // is honored as-is after re-clamping.
                container.Cache = request.Cache != null
                    ? request.Cache.ToSettings()
                    : ContainerCacheSettings.CreationDefault();

                if (request.RespDatabaseIndex.HasValue)
                {
                    if (request.RespDatabaseIndex.Value < 0)
                    {
                        throw new PepperXException(ApiErrorEnum.BadRequest, 400, "RespDatabaseIndex cannot be negative.");
                    }
                    container.RespDatabaseIndex = request.RespDatabaseIndex.Value;
                }

                // Optional per-container multipart-upload expiry; the model setter clamps to 1..365 and coerces
                // anything below 1 to null (inherit the system-wide default).
                container.MultipartUploadExpiryDays = request.MultipartUploadExpiryDays;

                // Optional per-container default time-to-live; the model setter coerces anything below 1 to
                // null (no default) and clamps to ten years.
                container.DefaultTtlSeconds = request.DefaultTtlSeconds;

                // The unified storage model (F3, F14): piece size and name case are fixed at creation; the default attributes
                // of objects written without any can be changed later.
                ApplyFileSettings(container, request);

                container.ProtectionPolicyId = String.IsNullOrEmpty(request.ProtectionPolicyId) ? null : request.ProtectionPolicyId;
                container.Volatile = request.Volatile;
                bool hasProtection = container.ProtectionPolicyId != null || container.Volatile;
                if (hasProtection)
                {
                    if (CheckProtection == null) throw new NotSupportedException("This node sets no protection policies.");
                    await CheckProtection(container, token).ConfigureAwait(false);
                }

                await _Db.Containers.CreateAsync(container, token).ConfigureAwait(false);
                if (hasProtection && ProtectionChanged != null) await ProtectionChanged(token).ConfigureAwait(false);
                try
                {
                    await _Storage.WriteContainerManifestAsync(ToManifest(container), token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The caller is told that nothing was stored, so that a retry can create it.
                    await UndoCreateAsync(container.Id, hasProtection).ConfigureAwait(false);
                    throw;
                }
                _Cache.Configure(container.Id, container.Cache);

                return ContainerResponse.FromModel(container);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("create", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Read a container by name.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null if not found.</returns>
        public async Task<ContainerResponse?> ReadAsync(string name, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.read", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container? container = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
                return container == null ? null : ContainerResponse.FromModel(container);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("read", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Determine whether a container exists.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if it exists.</returns>
        public async Task<bool> ExistsAsync(string name, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.exists", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                return await _Db.Containers.ExistsAsync(name, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("exists", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Enumerate containers.
        /// </summary>
        /// <param name="query">Enumeration query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of containers.</returns>
        public async Task<EnumerationResult<ContainerResponse>> EnumerateAsync(EnumerationQuery query, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.enumerate", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (query == null) throw new ArgumentNullException(nameof(query));

                EnumerationResult<Container> page = await _Db.Containers.EnumerateAsync(query, token).ConfigureAwait(false);
                List<ContainerResponse> mapped = new List<ContainerResponse>();
                foreach (Container container in page.Objects) mapped.Add(ContainerResponse.FromModel(container));

                return new EnumerationResult<ContainerResponse>
                {
                    Success = page.Success,
                    StartUtc = page.StartUtc,
                    EndUtc = page.EndUtc,
                    MaxResults = page.MaxResults,
                    ContinuationToken = page.ContinuationToken,
                    EndOfResults = page.EndOfResults,
                    TotalRecords = page.TotalRecords,
                    RecordsRemaining = page.RecordsRemaining,
                    Objects = mapped
                };
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("enumerate", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Replace a container's tags.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="tags">New tag set.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ContainerResponse> UpdateTagsAsync(string name, Dictionary<string, string> tags, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.update_tags", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireAsync(name, token).ConfigureAwait(false);
                Container? updated = await _Db.Containers.UpdateTagsAsync(container.Id, tags ?? new Dictionary<string, string>(), token).ConfigureAwait(false);
                if (updated == null) throw new ContainerNotFoundException(name);

                await _Storage.WriteContainerManifestAsync(ToManifest(updated), token).ConfigureAwait(false);
                return ContainerResponse.FromModel(updated);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("update_tags", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Assign or clear a container's RESP database index. Passing null clears it. The index must be
        /// unique across containers; a conflict is reported as 409. Reachability over RESP additionally
        /// requires the index to be within <c>Resp.DatabaseCount</c> on the serving node.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="respDatabaseIndex">The index to claim, or null to clear.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="PepperXException">The index is negative (400) or already claimed (409).</exception>
        public async Task<ContainerResponse> SetRespDatabaseIndexAsync(string name, int? respDatabaseIndex, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.set_resp_index", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireAsync(name, token).ConfigureAwait(false);

                if (respDatabaseIndex.HasValue && respDatabaseIndex.Value < 0)
                {
                    throw new PepperXException(ApiErrorEnum.BadRequest, 400, "RespDatabaseIndex cannot be negative.");
                }

                Container? updated = await _Db.Containers.UpdateRespDatabaseIndexAsync(container.Id, respDatabaseIndex, token).ConfigureAwait(false);
                if (updated == null) throw new ContainerNotFoundException(name);
                MappingChanged?.Invoke(null);

                await _Storage.WriteContainerManifestAsync(ToManifest(updated), token).ConfigureAwait(false);
                return ContainerResponse.FromModel(updated);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("set_resp_index", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Set or clear a container's default time-to-live (in seconds). Objects written to the container
        /// without an explicit expiry, on any protocol, expire this long after their write. Passing null (or a
        /// value below 1) clears the default; values above ten years are clamped. Only writes made after the
        /// change are affected; existing objects keep the expiry they were written with.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="seconds">Default time-to-live in seconds, or null to clear it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ContainerResponse> SetDefaultTtlAsync(string name, long? seconds, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.set_default_ttl", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireAsync(name, token).ConfigureAwait(false);

                // Normalize through the model setter (below 1 => null, clamp to ten years) before persisting.
                container.DefaultTtlSeconds = seconds;

                Container? updated = await _Db.Containers.UpdateDefaultTtlAsync(container.Id, container.DefaultTtlSeconds, token).ConfigureAwait(false);
                if (updated == null) throw new ContainerNotFoundException(name);

                await _Storage.WriteContainerManifestAsync(ToManifest(updated), token).ConfigureAwait(false);
                return ContainerResponse.FromModel(updated);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("set_default_ttl", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Set or clear a container's per-container multipart-upload expiry (in days). Passing null clears
        /// the override so the container inherits the system-wide <c>S3.MultipartUploadExpiryDays</c>. A
        /// provided value is clamped to 1..365. The new window applies to uploads initiated after the
        /// change; uploads already in progress keep the expiry stamped when they started.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="days">The expiry in days, or null to clear the override.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ContainerResponse> SetMultipartExpiryAsync(string name, int? days, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.set_multipart_expiry", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireAsync(name, token).ConfigureAwait(false);

                // Normalize through the model setter's clamp (1..365; below 1 => null/inherit) before persisting.
                container.MultipartUploadExpiryDays = days;

                Container? updated = await _Db.Containers.UpdateMultipartExpiryAsync(container.Id, container.MultipartUploadExpiryDays, token).ConfigureAwait(false);
                if (updated == null) throw new ContainerNotFoundException(name);

                await _Storage.WriteContainerManifestAsync(ToManifest(updated), token).ConfigureAwait(false);
                return ContainerResponse.FromModel(updated);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("set_multipart_expiry", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Set a container's object versioning state (D5). <see cref="ContainerVersioningStateEnum.Enabled"/> and
        /// <see cref="ContainerVersioningStateEnum.Suspended"/> are always accepted; asking for
        /// <see cref="ContainerVersioningStateEnum.Unversioned"/> is accepted only while the container has never been
        /// versioned (a no-op). Setting the current state again is a no-op that still returns the container.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="state">Requested versioning state.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="InvalidVersioningTransitionException">A versioned container was asked to return to unversioned (400).</exception>
        public async Task<ContainerResponse> SetVersioningAsync(string name, ContainerVersioningStateEnum state, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.set_versioning", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireAsync(name, token).ConfigureAwait(false);

                if (state == ContainerVersioningStateEnum.Unversioned && container.VersioningState != ContainerVersioningStateEnum.Unversioned)
                {
                    throw new InvalidVersioningTransitionException(container.Name, container.VersioningState, state);
                }

                if (state == container.VersioningState) return ContainerResponse.FromModel(container);

                Container? updated = await _Db.Containers.UpdateVersioningAsync(container.Id, state, token).ConfigureAwait(false);
                if (updated == null) throw new ContainerNotFoundException(name);

                await _Storage.WriteContainerManifestAsync(ToManifest(updated), token).ConfigureAwait(false);
                return ContainerResponse.FromModel(updated);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("set_versioning", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Replace a container's version retention settings (D4): noncurrent version expiry in days, the newest
        /// noncurrent versions always kept, and lone delete marker cleanup. Accepted for an unversioned container too
        /// (the settings take effect once it holds versions). The retention sweep (V4) applies them.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="settings">New retention settings; validated by <see cref="ContainerRetentionSettings"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ContainerResponse> SetRetentionAsync(string name, ContainerRetentionSettings settings, CancellationToken token = default)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.set_retention", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireAsync(name, token).ConfigureAwait(false);

                Container? updated = await _Db.Containers.UpdateRetentionAsync(container.Id, settings.Clone(), token).ConfigureAwait(false);
                if (updated == null) throw new ContainerNotFoundException(name);

                await _Storage.WriteContainerManifestAsync(ToManifest(updated), token).ConfigureAwait(false);
                return ContainerResponse.FromModel(updated);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("set_retention", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Read a container's cache settings together with this node's live cache statistics.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The cache settings and statistics.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ContainerCacheResponse> ReadCacheAsync(string name, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.read_cache", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireAsync(name, token).ConfigureAwait(false);
                ContainerCacheResponse response = ContainerCacheResponse.FromSettingsAndStatistics(container.Cache, _Cache.Statistics(container.Id));
                response.Applicable = _Cache.Applicable;
                return response;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("read_cache", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Replace a container's cache settings, persist them, and apply them to the live cache. When the
        /// request is internally inconsistent (for example an eviction count greater than the object
        /// maximum), a 400 is raised rather than silently normalizing beyond the per-field clamps.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="request">The new cache settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The applied settings and live statistics.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="PepperXException">The request is invalid.</exception>
        public async Task<ContainerCacheResponse> UpdateCacheSettingsAsync(string name, UpdateCacheSettingsRequest request, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.update_cache", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (request == null) throw new ArgumentNullException(nameof(request));

                Container container = await RequireAsync(name, token).ConfigureAwait(false);

                // Reject a clearly-invalid request pre-clamp with a 400; the settings' own setters then re-clamp
                // as a second line of defense for anything that slips through (e.g. DB-loaded legacy rows).
                if (!request.Validate(out string? error))
                {
                    throw new PepperXException(ApiErrorEnum.BadRequest, 400, error ?? "Invalid cache settings.");
                }

                ContainerCacheSettings settings = request.ToSettings();
                Container? updated = await _Db.Containers.UpdateCacheSettingsAsync(container.Id, settings, token).ConfigureAwait(false);
                if (updated == null) throw new ContainerNotFoundException(name);

                await _Storage.WriteContainerManifestAsync(ToManifest(updated), token).ConfigureAwait(false);
                _Cache.Configure(updated.Id, updated.Cache);

                ContainerCacheResponse response = ContainerCacheResponse.FromSettingsAndStatistics(updated.Cache, _Cache.Statistics(updated.Id));
                response.Applicable = _Cache.Applicable;
                return response;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("update_cache", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Delete a container. When it still holds objects, deletion requires <paramref name="force"/>, which
        /// deletes the container's contents first.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="force">Whether to delete a non-empty container's contents.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ContainerNotEmptyException">The container is not empty and force was not requested.</exception>
        public async Task DeleteAsync(string name, bool force, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("container.delete", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireAsync(name, token).ConfigureAwait(false);
                long total = container.NoncurrentVersionCount + container.DeleteMarkerCount;
                if (container.ObjectCount > 0 || total > 0)
                {
                    // The counters still include expired objects the sweep has not reached yet. Those are already gone as far as
                    // every client can tell, so only live objects make the container "not empty"; the delete removes the expired
                    // ones along with the rest. Noncurrent versions and delete markers also make it not empty, as S3
                    // BucketNotEmpty does.
                    long live = await _Db.Extents.CountActiveAsync(container.Id, token).ConfigureAwait(false);
                    if (total + live > 0 && !force) throw new ContainerNotEmptyException(name, total + live);
                    // With versioning on, deleting an object adds a noncurrent version and a marker, and only then those go.
                    total += container.VersioningState == ContainerVersioningStateEnum.Unversioned ? live : live * 2;
                }

                // The delete runs here, as a job, and goes on when the caller goes away; another controller finishes it when this
                // one stops.
                JobCreate create = new JobCreate
                {
                    Kind = JobKinds.ContainerDelete,
                    PurposeKey = force ? container.Id : container.Id + _IfEmpty,
                    ContainerId = container.Id,
                    Unit = "objects",
                    UnitsTotal = total,
                    Payload = new JsonObject { ["Container"] = container.Name, ["Force"] = force }
                };
                ServiceJobHandler handler = new ServiceJobHandler(_DeleteJobs.Describe(_DeleteService.Settings), _ => 1, (context, ct) => RunDeleteStepAsync(context, container, ct), EndDeleteAsync);
                JobRun run = await _DeleteService.Jobs.RunHereAsync(create, handler, token).ConfigureAwait(false);
                run.ThrowUnlessCompleted();
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordContainer("delete", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        // Every part can be repeated, so a controller that takes over starts from the top and finds less to do. "known" is what the
        // request has read; it was checked there.
        private async Task<JobStepResult> RunDeleteStepAsync(JobStepContext context, Container? known, CancellationToken token)
        {
            await context.CheckpointAsync("container-started").ConfigureAwait(false);
            string id = context.Job.ContainerId!;
            Container? container = known != null && context.Step == 0 ? known : await _Db.Containers.ReadByIdAsync(id, token).ConfigureAwait(false);
            if (container != null)
            {
                long versions = container.NoncurrentVersionCount + container.DeleteMarkerCount;
                if (container.ObjectCount > 0 || versions > 0)
                {
                    if (known == null && (bool?)context.Job.Payload?["Force"] != true)
                    {
                        // Written since the request was made and its controller stopped.
                        long live = versions + await _Db.Extents.CountActiveAsync(id, token).ConfigureAwait(false);
                        if (live > 0) return JobStepResult.Fail(new ContainerNotEmptyException(container.Name, live));
                    }
                    await _DeleteService.BulkDeleteContainerAsync(id, async count =>
                    {
                        await context.ReportAsync(count, null, 0, token).ConfigureAwait(false);
                        await context.CheckpointAsync("container-objects").ConfigureAwait(false);
                    }, token).ConfigureAwait(false);
                }
                else
                {
                    await _DeleteService.FreeUnlinkedAsync(id, token).ConfigureAwait(false);
                }

                // Purge in-progress multipart uploads (rows + staged parts) so their foreign key does not block
                // the container delete. The staged blobs are removed best-effort; the janitor reclaims any that
                // survive a failure here.
                IReadOnlyList<string> uploads = await _Db.MultipartUploads.DeleteByContainerAsync(id, token).ConfigureAwait(false);
                foreach (string uploadId in uploads)
                {
                    try
                    {
                        await _Storage.DeletePartsAsync(uploadId, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Best-effort; CleanupOrphanedPartsAsync reclaims staged parts whose upload row is gone.
                    }
                }

                await context.CheckpointAsync("container-emptied").ConfigureAwait(false);
                try
                {
                    await _Db.Containers.DeleteAsync(id, token).ConfigureAwait(false);
                }
                finally
                {
                    // Also after a failure: the row may be gone although the answer was lost.
                    MappingChanged?.Invoke(id);
                }
            }
            await context.CheckpointAsync("container-gone").ConfigureAwait(false);
            await CleanUpAfterDeleteAsync(id, token).ConfigureAwait(false);
            await context.CheckpointAsync("container-cleaned").ConfigureAwait(false);
            return JobStepResult.Done(0);
        }

        private async Task CleanUpAfterDeleteAsync(string id, CancellationToken token)
        {
            MappingChanged?.Invoke(id);
            if (_Db.Backups == null)
            {
                await _Storage.DeleteContainerAsync(id, token).ConfigureAwait(false);
            }
            else
            {
                // D37: a write that committed between the bulk delete and the container delete (it share-locked
                // the container row, so the delete waited for it) is swept now. Extents a backup references
                // outlive the container as Retained, so the directory goes only when no row names it; otherwise
                // only the manifest goes and the files stay for the backup.
                long remaining = await _Db.Backups.CountContainerRowsAsync(id, token).ConfigureAwait(false);
                if (remaining > 0)
                {
                    await _DeleteService.BulkDeleteContainerAsync(id, null, token).ConfigureAwait(false);
                    remaining = await _Db.Backups.CountContainerRowsAsync(id, token).ConfigureAwait(false);
                }
                bool keepFiles = remaining > 0 || await _Storage.HasExtentFilesAsync(id, token).ConfigureAwait(false);
                if (keepFiles) await _Storage.DeleteContainerManifestAsync(id, token).ConfigureAwait(false);
                else await _Storage.DeleteContainerAsync(id, token).ConfigureAwait(false);
            }
            _Cache.Remove(id);
            if (Deleted == null) return;
            try
            {
                await Deleted(id, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Trace.TraceWarning("[ContainerService] after deleting container " + id + ": " + ex.Message);
            }
        }

        // A cancelled or failed delete leaves the container with the objects it still has. One whose container is gone is finished.
        private async Task EndDeleteAsync(JobStepContext context, JobStateEnum state, string? error, CancellationToken token)
        {
            if (await _Db.Containers.ReadByIdAsync(context.Job.ContainerId!, token).ConfigureAwait(false) != null) return;
            await CleanUpAfterDeleteAsync(context.Job.ContainerId!, token).ConfigureAwait(false);
        }

        private async Task UndoCreateAsync(string containerId, bool hasProtection)
        {
            try
            {
                Container? made = await _Db.Containers.ReadByIdAsync(containerId, CancellationToken.None).ConfigureAwait(false);
                if (made == null || made.ObjectCount > 0) return;
                try
                {
                    await _Db.Containers.DeleteAsync(containerId, CancellationToken.None).ConfigureAwait(false);
                }
                finally
                {
                    MappingChanged?.Invoke(containerId);
                }
                if (hasProtection && ProtectionChanged != null) await ProtectionChanged(CancellationToken.None).ConfigureAwait(false);
                await _Storage.DeleteContainerAsync(containerId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning("[ContainerService] could not undo the creation of container " + containerId + ": " + ex.Message);
            }
        }

        /// <summary>
        /// Resolve a container by name or throw when it does not exist.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<Container> RequireAsync(string name, CancellationToken token = default)
        {
            Container? container = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
            if (container == null) throw new ContainerNotFoundException(name);
            return container;
        }

        /// <summary>
        /// Set the protection of a container that was checked to fit.
        /// </summary>
        internal async Task SetProtectionAsync(Container container, string? policyId, bool isVolatile, CancellationToken token)
        {
            if (!await _Db.StorageCluster!.SetContainerProtectionAsync(container.Id, policyId, isVolatile, token).ConfigureAwait(false)) throw new ContainerNotFoundException(container.Name);
            if (ProtectionChanged != null) await ProtectionChanged(token).ConfigureAwait(false);
            container.ProtectionPolicyId = policyId;
            container.Volatile = isVolatile;
            await _Storage.WriteContainerManifestAsync(ToManifest(container), token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private void ApplyFileSettings(Container container, ContainerCreateRequest request)
        {
            int pieceBytes = request.PieceBytes ?? Files?.PieceBytes ?? container.PieceBytes;
            if (pieceBytes < PepperX.Core.Settings.FilesSettings.MinPieceBytes || pieceBytes > PepperX.Core.Settings.FilesSettings.MaxPieceBytes)
            {
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, "PieceBytes must be " + PepperX.Core.Settings.FilesSettings.MinPieceBytes + " to " + PepperX.Core.Settings.FilesSettings.MaxPieceBytes + ".");
            }
            container.PieceBytes = pieceBytes;
            if (request.NameCase.HasValue) container.NameCase = request.NameCase.Value;
            try
            {
                container.DefaultUid = request.DefaultUid;
                container.DefaultGid = request.DefaultGid;
                container.DefaultFileMode = request.DefaultFileMode;
                container.DefaultDirectoryMode = request.DefaultDirectoryMode;
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw new PepperXException(ApiErrorEnum.BadRequest, 400, ex.Message, ex);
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
                VersioningState = container.VersioningState,
                NoncurrentVersionExpirationDays = container.NoncurrentVersionExpirationDays,
                NewerNoncurrentVersions = container.NewerNoncurrentVersions,
                ExpiredObjectDeleteMarkerCleanup = container.ExpiredObjectDeleteMarkerCleanup,
                Cache = container.Cache.Clone()
            }.WithFileSettings(container);
        }

        #endregion
    }
}
