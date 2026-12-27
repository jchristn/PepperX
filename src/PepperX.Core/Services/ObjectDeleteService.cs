namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Caching;
    using PepperX.Core.Database;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Deletes objects while guaranteeing that a delete waits for in-flight reads before destroying a
    /// payload. In Cluster mode this is enforced by draining database read leases; in Local mode by an
    /// in-process writer lock. In both modes the database tombstone blocks new reads the moment it commits.
    /// </summary>
    public sealed class ObjectDeleteService
    {
        #region Private-Members

        private readonly string _Header = "[ObjectDeleteService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly IExtentStorageDriver _Storage;
        private readonly ClusterSettings _Cluster;
        private readonly LocalLockRegistry _LocalLocks;
        private readonly ContainerCacheManager _Cache;
        private readonly LoggingModule? _Logging;
        private readonly ObjectEventBus? _Events;
        private const int _ReleaseBatchSize = 500;
        private const int _ReadBatchSize = 100;
        private readonly ExtentReclaimer _Reclaimer;
        private readonly PepperXSettings _Settings;
        private readonly object _JobsLock = new object();
        private JobHostService? _Jobs = null;
        // For what FLUSHDB left, before a container is deleted.
        private static readonly TimeSpan _LongestWait = TimeSpan.FromSeconds(10);
        private const int _UnlinkedBatch = 100;
        private const string _ReasonContainer = "container";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the delete service.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="localLocks">Local lock registry (used only in Local coordination mode).</param>
        /// <param name="cache">Per-container cache manager.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="events">Optional event bus; when set, deletes publish <c>Deleted</c> events.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ObjectDeleteService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings, LocalLockRegistry localLocks, ContainerCacheManager cache, LoggingModule? logging = null, ObjectEventBus? events = null)
        {
            _Events = events;
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Cluster = settings.Cluster;
            _Settings = settings;
            _LocalLocks = localLocks ?? throw new ArgumentNullException(nameof(localLocks));
            _Cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _Logging = logging;
            _Reclaimer = new ExtentReclaimer(db, storage, logging);
            Sweeper = new TombstoneSweeper(db.Backups, _Reclaimer, _Cluster, _LocalLocks, db.Extents.ReadExistingIdsAsync, logging, FinishLater, () => Jobs, FinishReadAsync);
        }

        #endregion

        #region Public-Members

        /// <summary>
        /// The reclaimer every destroy goes through (D37): an extent a backup references is retained, not destroyed.
        /// </summary>
        public ExtentReclaimer Reclaimer
        {
            get
            {
                return _Reclaimer;
            }
        }

        #endregion

        #region Internal-Members

        /// <summary>
        /// Destroys many deleted extents in batches.
        /// </summary>
        internal TombstoneSweeper Sweeper { get; }

        /// <summary>
        /// Application settings.
        /// </summary>
        internal PepperXSettings Settings
        {
            get
            {
                return _Settings;
            }
        }

        /// <summary>
        /// The job host that container deletes and sweeps run on: the controller's (<see cref="UseJobs"/>), or one of this
        /// service's own for the tools and tests that have none.
        /// </summary>
        internal JobHostService Jobs
        {
            get
            {
                lock (_JobsLock)
                {
                    if (_Jobs == null) Attach(new JobHostService(_Db, _Settings, _Settings.Cluster.NodeId ?? Environment.MachineName, null, _Logging));
                    return _Jobs!;
                }
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Destroy the extents that a committed transaction deleted, in the background and in batches; one that somebody still reads
        /// as soon as its last reader is done. Their cache entries go at once.
        /// </summary>
        /// <param name="deleted">Extents whose deletion is committed.</param>
        internal void FinishInBackground(IReadOnlyList<Extent> deleted)
        {
            Dictionary<string, List<Extent>> byContainer = new Dictionary<string, List<Extent>>(StringComparer.Ordinal);
            foreach (Extent extent in deleted)
            {
                _Cache.Get(extent.ContainerId)?.Remove(extent.Key);
                if (!byContainer.TryGetValue(extent.ContainerId, out List<Extent>? rows))
                {
                    rows = new List<Extent>();
                    byContainer[extent.ContainerId] = rows;
                }
                rows.Add(extent);
            }
            foreach (KeyValuePair<string, List<Extent>> kv in byContainer) Sweeper.Start(kv.Key, kv.Value);
        }

        /// <summary>
        /// Destroy a deleted extent in the background, once nobody reads it any more.
        /// </summary>
        /// <param name="extent">Extent whose deletion is committed.</param>
        internal void FinishLater(Extent extent)
        {
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await FinishTombstonedAsync(extent, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _Logging?.Debug(_Header + "destroying extent " + extent.Id + " is left to the janitor: " + ex.Message);
                    }
                });
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run this service's jobs on a controller's job host, and register their kinds with it.
        /// </summary>
        /// <param name="jobs">Job host.</param>
        /// <exception cref="ArgumentNullException"><paramref name="jobs"/> is null.</exception>
        public void UseJobs(JobHostService jobs)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            lock (_JobsLock) Attach(jobs);
        }

        /// <summary>
        /// Delete an object by container name and key. Blocks until in-flight reads finish before destroying
        /// the payload.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if an object was deleted; false if it did not exist.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<bool> DeleteAsync(string containerName, string key, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.delete", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container? container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false);
                if (container == null) throw new ContainerNotFoundException(containerName);

                return await DeleteCoreAsync(container.Id, container.Name, key, true, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("delete", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Delete an object by container name and key (a delete without a version ID) and report what S3 reports for
        /// it. In an unversioned container this is <see cref="DeleteAsync(string, string, CancellationToken)"/>: the
        /// current object is removed and the result names version <c>"null"</c>. In a versioned container (D2) the
        /// delete always adds a delete marker, as S3 <c>DeleteObject</c> does (even when the key has no current
        /// object): the current version, string or structured (D10), becomes a noncurrent version, and the result
        /// names the marker (<see cref="ObjectDeleteResult.DeleteMarkerCreated"/>,
        /// <see cref="ObjectDeleteResult.DeleteMarkerVersionId"/>).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The delete result. Never null.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public Task<ObjectDeleteResult> DeleteWithResultAsync(string containerName, string key, CancellationToken token = default)
        {
            return DeleteWithResultAsync(containerName, key, null, token);
        }

        /// <summary>
        /// <see cref="DeleteWithResultAsync(string, string, CancellationToken)"/> with a compare-and-delete condition
        /// (S3_IMPROVEMENTS_PLAN.md S13.3, S3 <c>DeleteObject</c> with <c>If-Match</c>), from
        /// <see cref="ObjectWriteService.ResolveConditionAsync"/>: the delete happens only if the key's current object is
        /// still the one the condition was evaluated against, checked under the key lock; otherwise nothing changes (no
        /// delete marker either) and <see cref="ConditionalWriteConflictException"/> is thrown.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="condition">Condition, or null for an unconditional delete.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The delete result. Never null.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ConditionalWriteConflictException">The key changed after the condition was evaluated.</exception>
        public async Task<ObjectDeleteResult> DeleteWithResultAsync(string containerName, string key, ObjectWriteCondition? condition, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.delete", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container? container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false);
                if (container == null) throw new ContainerNotFoundException(containerName);

                // Versioned (D2): a delete without a version ID creates a delete marker and the current string
                // version becomes noncurrent.
                if (container.IsVersioned)
                {
                    ExtentCurrentDeleteResult current = await DeleteCurrentCoreAsync(container.Id, container.Name, key, true, true, token, condition).ConfigureAwait(false);
                    ObjectDeleteResult versioned = new ObjectDeleteResult();
                    if (current.Marker != null)
                    {
                        versioned.Deleted = true;
                        versioned.VersionId = current.Marker.VersionId;
                        versioned.IsDeleteMarker = true;
                        versioned.DeleteMarkerCreated = true;
                        versioned.DeleteMarkerVersionId = current.Marker.VersionId;
                    }
                    else if (current.Found)
                    {
                        versioned.Deleted = true;
                        versioned.VersionId = Constants.NullVersionId;
                    }
                    return versioned;
                }

                ExtentCurrentDeleteResult unversioned = await DeleteCurrentCoreAsync(container.Id, container.Name, key, true, false, token, condition).ConfigureAwait(false);
                return ObjectDeleteResult.Unversioned(unversioned.Found);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("delete", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Permanently delete one version or delete marker of a key by version ID. In an unversioned container the
        /// only version is the current object, <c>"null"</c>: deleting it is
        /// <see cref="DeleteAsync(string, string, CancellationToken)"/>, and any other version ID finds nothing. In a
        /// versioned container the version's row is removed for good (its file is reclaimed after in-flight reads of it
        /// drain; a backup that references it keeps it retained) and, when it was the latest version or the latest
        /// delete marker, the next newest version becomes current again
        /// (<see cref="ObjectDeleteResult.PromotedVersionId"/>; a marker stays a marker).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, or <c>"null"</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The delete result; <see cref="ObjectDeleteResult.Deleted"/> is false when the key has no version
        /// with that ID. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="versionId"/> is null or empty.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ObjectDeleteResult> DeleteVersionAsync(string containerName, string key, string versionId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(versionId)) throw new ArgumentNullException(nameof(versionId));

            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.delete_version", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container? container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false);
                if (container == null) throw new ContainerNotFoundException(containerName);

                // Versioned: permanent deletion, reclaiming the removed row's file (drain, then ExtentReclaimer) unless it
                // is a delete marker, and evicting the key from the cache when the current version changed.
                if (container.IsVersioned) return await DeleteVersionCoreAsync(container, key, versionId, token).ConfigureAwait(false);

                if (!String.Equals(versionId, Constants.NullVersionId, StringComparison.Ordinal)) return new ObjectDeleteResult();

                bool deleted = await DeleteCoreAsync(container.Id, container.Name, key, true, token).ConfigureAwait(false);
                return ObjectDeleteResult.Unversioned(deleted);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("delete_version", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Delete an object by container identifier and key.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if an object was deleted; false if it did not exist or had already expired.</returns>
        public Task<bool> DeleteByContainerIdAsync(string containerId, string key, CancellationToken token = default)
        {
            return DeleteCoreAsync(containerId, null, key, true, token);
        }

        /// <summary>
        /// Reclaim an extent the expiry sweeper has already tombstoned, without waiting: if no read lease is
        /// outstanding the file and row are destroyed now; otherwise the extent is left in the Deleting state
        /// for the janitor, which drains and destroys it later. Safe to call concurrently from several nodes.
        /// </summary>
        /// <param name="extent">The tombstoned extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if the extent was destroyed now; false if it was deferred to the janitor.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="extent"/> is null.</exception>
        public async Task<bool> TryFinishTombstonedAsync(Extent extent, CancellationToken token = default)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));
            _Cache.Get(extent.ContainerId)?.Remove(extent.Key);

            if (_Cluster.DeleteCoordinationMode == DeleteCoordinationModeEnum.Local)
            {
                string lockKey = LockKey(extent.ContainerId, extent.Key);
                if (!_LocalLocks.TryEnterWrite(lockKey)) return false;
                try
                {
                    await DestroyAndPurgeAsync(extent, token).ConfigureAwait(false);
                    return true;
                }
                finally
                {
                    _LocalLocks.ExitWrite(lockKey);
                }
            }

            long active = await _Db.ReadLeases.CountActiveForExtentAsync(extent.Id, token).ConfigureAwait(false);
            if (active > 0) return false;
            await DestroyAndPurgeAsync(extent, token).ConfigureAwait(false);
            return true;
        }

        /// <summary>
        /// Finish destroying an already-tombstoned extent (used after an atomic replace and by the janitor).
        /// </summary>
        /// <param name="extent">The tombstoned extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="extent"/> is null.</exception>
        public async Task FinishTombstonedAsync(Extent extent, CancellationToken token = default)
        {
            if (extent == null) throw new ArgumentNullException(nameof(extent));

            if (_Cluster.DeleteCoordinationMode == DeleteCoordinationModeEnum.Local)
            {
                string lockKey = LockKey(extent.ContainerId, extent.Key);
                await _LocalLocks.EnterWriteAsync(lockKey, token).ConfigureAwait(false);
                try
                {
                    await DestroyAndPurgeAsync(extent, token).ConfigureAwait(false);
                }
                finally
                {
                    _LocalLocks.ExitWrite(lockKey);
                }
                return;
            }

            bool drained = await DrainAsync(extent.Id, token).ConfigureAwait(false);
            if (drained) await DestroyAndPurgeAsync(extent, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Free every object of a container that was unlinked while open (F26), whatever handles remain: they become stale.
        /// A container whose only objects are unlinked counts as empty, so its delete calls this too.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of objects freed.</returns>
        public async Task<int> FreeUnlinkedAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            Database.Interfaces.IDeferredDeleteMethods? deferred = _Db.DeferredDeletes;
            int freed = 0;
            while (deferred != null)
            {
                token.ThrowIfCancellationRequested();
                DeferredDeleteReap reap = await deferred.ReapAsync(DateTimeOffset.UtcNow, _UnlinkedBatch, containerId, null, true, token).ConfigureAwait(false);
                long bytes = 0;
                foreach (Extent tomb in reap.Tombstoned)
                {
                    await FinishTombstonedAsync(tomb, token).ConfigureAwait(false);
                    bytes += tomb.SizeBytes;
                }
                if (reap.Tombstoned.Count == 0) break;
                freed += reap.Tombstoned.Count;
                FileDataTelemetry.RecordDeferredFreed(_ReasonContainer, reap.Tombstoned.Count, bytes);
            }
            return freed;
        }

        /// <summary>
        /// Delete every object in a container.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of objects deleted.</returns>
        public Task<int> BulkDeleteContainerAsync(string containerId, CancellationToken token = default)
        {
            return BulkDeleteContainerAsync(containerId, null, token);
        }

        /// <summary>
        /// Delete every object in a container.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="progress">Told how many objects and versions were deleted since it was last called, or null. What it throws
        /// ends the delete.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of objects deleted.</returns>
        public async Task<int> BulkDeleteContainerAsync(string containerId, Func<long, Task>? progress, CancellationToken token)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.bulk_delete", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));

                // Clear the whole container cache up front; per-key deletes below also evict individually.
                _Cache.Get(containerId)?.Clear();
                Container? owner = await _Db.Containers.ReadByIdAsync(containerId, token).ConfigureAwait(false);
                string containerName = owner?.Name ?? String.Empty;

                int deleted = 0;
                HashSet<string> missed = new HashSet<string>(StringComparer.Ordinal);
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    EnumerationQuery query = new EnumerationQuery { MaxResults = 100 };
                    // Include expired-but-unswept rows: they still hold storage and reference the container.
                    EnumerationResult<Extent> page = await _Db.Extents.EnumerateAsync(containerId, query, true, token).ConfigureAwait(false);
                    if (page.Objects.Count == 0) break;

                    // A page of rows that could not be deleted before would come back forever: stop with a warning instead.
                    if (page.Objects.TrueForAll(e => missed.Contains(e.Id)))
                    {
                        _Logging?.Warn(_Header + "bulk delete of container " + containerId + " left " + page.Objects.Count + " extent(s) it could not delete");
                        break;
                    }

                    int before = deleted;
                    foreach (Extent extent in page.Objects)
                    {
                        // After the container is gone (D37) its rows have no names, so they are reached by identifier.
                        bool found = owner != null
                            ? await DeleteCoreAsync(containerId, containerName, extent.Key, false, token).ConfigureAwait(false)
                            : await DeleteOrphanAsync(extent.Id, token).ConfigureAwait(false);
                        if (found) deleted++;
                        else missed.Add(extent.Id);
                    }
                    if (progress != null) await progress(owner != null && owner.VersioningState != ContainerVersioningStateEnum.Unversioned ? 0 : deleted - before).ConfigureAwait(false);
                }

                // F26: objects unlinked while open go with their container, whatever handles remain (they become stale).
                await FreeUnlinkedAsync(containerId, token).ConfigureAwait(false);

                // A versioned container's deletes above left noncurrent versions and delete markers; they go too.
                await PurgeVersionsAsync(containerId, progress, token).ConfigureAwait(false);
                // What FLUSHDB deleted may still be there.
                await Sweeper.SweepAsync(containerId, _LongestWait, token).ConfigureAwait(false);
                return deleted;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("bulk_delete", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Destroy the deleted extents of all containers that a stopped controller left, and wait for the last readers of some.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents finished one by one, after the sweep.</returns>
        internal async Task<long> FinishLeftAsync(CancellationToken token)
        {
            await Sweeper.SweepAsync(null, _LongestWait, token).ConfigureAwait(false);
            return await FinishReadAsync(token).ConfigureAwait(false);
        }

        // Rows that somebody reads are left out of a sweep.
        private async Task<long> FinishReadAsync(CancellationToken token)
        {
            long finished = 0;
            foreach (Extent extent in await _Db.Extents.ListDeletingAsync(_ReadBatchSize, token).ConfigureAwait(false))
            {
                try
                {
                    await FinishTombstonedAsync(extent, token).ConfigureAwait(false);
                    finished++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Debug(_Header + "could not finish extent " + extent.Id + ": " + ex.Message);
                }
            }
            return finished;
        }

        /// <summary>
        /// Free the extents that only a deleted backup or snapshot kept. Without the list (the controller that deleted it died), they
        /// are found by their state: retained extents nothing references, and tombstones. Every extent is checked again under its
        /// row lock, so freeing twice frees once.
        /// </summary>
        /// <param name="containerId">The container it covered, or null for all.</param>
        /// <param name="released">The extents, or null to find them.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extents freed.</returns>
        internal async Task<int> FreeReleasedAsync(string? containerId, IReadOnlyList<Extent>? released, CancellationToken token)
        {
            if (released != null) return released.Count == 0 ? 0 : await _Reclaimer.ReclaimManyAsync(released, token).ConfigureAwait(false);
            if (_Db.Backups == null) return 0;
            int freed = 0;
            while (true)
            {
                IReadOnlyList<Extent> found = await _Db.Backups.ReleaseUnreferencedRetainedAsync(_ReleaseBatchSize, token).ConfigureAwait(false);
                if (found.Count == 0) break;
                freed += await _Reclaimer.ReclaimManyAsync(found, token).ConfigureAwait(false);
            }
            await Sweeper.SweepAsync(containerId, _LongestWait, token).ConfigureAwait(false);
            return freed;
        }

        #endregion

        #region Private-Methods

        private void Attach(JobHostService jobs)
        {
            _Jobs = jobs;
            jobs.RegisterOnce(Sweeper.Handler);
        }

        private async Task<bool> DeleteOrphanAsync(string extentId, CancellationToken token)
        {
            Extent? tomb = await _Db.Extents.MarkOrphanDeletingAsync(extentId, token).ConfigureAwait(false);
            if (tomb == null) return false;
            await ReclaimTombstoneAsync(tomb, token).ConfigureAwait(false);
            return true;
        }

        private async Task<bool> DeleteCoreAsync(string containerId, string? containerName, string key, bool liveOnly, CancellationToken token)
        {
            ExtentCurrentDeleteResult result = await DeleteCurrentCoreAsync(containerId, containerName, key, liveOnly, false, token).ConfigureAwait(false);
            return result.Found;
        }

        private async Task<ExtentCurrentDeleteResult> DeleteCurrentCoreAsync(string containerId, string? containerName, string key, bool liveOnly, bool alwaysMarker, CancellationToken token, ObjectWriteCondition? condition = null)
        {
            ExtentCurrentDeleteResult result = await DeleteTombstoneAsync(containerId, key, liveOnly, alwaysMarker, token, condition).ConfigureAwait(false);
            if (result.Deferred) FileDataTelemetry.RecordDeferred();
            if ((result.Found || result.Marker != null) && _Events != null && _Events.Active)
            {
                string name = containerName ?? (await _Db.Containers.ReadByIdAsync(containerId, token).ConfigureAwait(false))?.Name ?? String.Empty;
                _Events.Publish(ObjectEventTypeEnum.Deleted, containerId, name, key, null, null, null, ObjectIdOf(result));
            }
            return result;
        }

        private static long ObjectIdOf(ExtentCurrentDeleteResult result)
        {
            if (result.Noncurrent != null) return result.Noncurrent.ObjectId;
            if (result.Reclaimed.Count > 0) return result.Reclaimed[0].ObjectId;
            return result.Marker?.ObjectId ?? 0;
        }

        private async Task<ExtentCurrentDeleteResult> DeleteTombstoneAsync(string containerId, string key, bool liveOnly, bool alwaysMarker, CancellationToken token, ObjectWriteCondition? condition)
        {
            // Delete from cache first (D-goal): drop the entry before tombstoning so a same-node read cannot
            // serve a soon-to-be-destroyed payload. Other nodes self-heal via the D1 coherence check.
            _Cache.Get(containerId)?.Remove(key);

            // Tombstone first so a read that starts now finds nothing, then wait for the reads already in flight
            // before destroying the payload. In a versioned container (D2) a current string becomes a noncurrent
            // version instead and keeps its file; only rows the delete replaced outright are reclaimed here.
            ExtentCurrentDeleteResult result;
            await using (CachingChange? changing = await _Db.ChangingAsync(containerId, key, token).ConfigureAwait(false))
            {
                result = condition == null
                    ? await _Db.Extents.DeleteCurrentAsync(containerId, key, liveOnly, alwaysMarker, token).ConfigureAwait(false)
                    : await _Db.Extents.DeleteCurrentAsync(containerId, key, liveOnly, alwaysMarker, condition, token).ConfigureAwait(false);
            }
            foreach (Extent tomb in result.Reclaimed) await ReclaimTombstoneAsync(tomb, token).ConfigureAwait(false);
            return result;
        }

        /// <summary>
        /// Free a row another operation tombstoned (an atomic rename with replace, archive/FILE_PROTOCOLS_PLAN.md FP3.12): waits for the reads
        /// in flight, then destroys the payload and purges the row, as a delete does.
        /// </summary>
        /// <param name="tomb">The tombstoned row (state <c>Deleting</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task ReclaimAsync(Extent tomb, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(tomb);
            _Cache.Get(tomb.ContainerId)?.Remove(tomb.Key);
            return ReclaimTombstoneAsync(tomb, token);
        }

        private async Task ReclaimTombstoneAsync(Extent tomb, CancellationToken token)
        {
            if (_Cluster.DeleteCoordinationMode == DeleteCoordinationModeEnum.Local)
            {
                // The local lock stands in for read leases: in-flight reads hold the key's read lock.
                string lockKey = LockKey(tomb.ContainerId, tomb.Key);
                await _LocalLocks.EnterWriteAsync(lockKey, token).ConfigureAwait(false);
                try
                {
                    await DestroyAndPurgeAsync(tomb, token).ConfigureAwait(false);
                    return;
                }
                finally
                {
                    _LocalLocks.ExitWrite(lockKey);
                }
            }

            bool drained = await DrainAsync(tomb.Id, token).ConfigureAwait(false);
            if (drained) await DestroyAndPurgeAsync(tomb, token).ConfigureAwait(false);
            else _Logging?.Warn(_Header + "extent " + tomb.Id + " did not drain within the timeout; the janitor will finish it");
        }

        private async Task<ObjectDeleteResult> DeleteVersionCoreAsync(Container container, string key, string versionId, CancellationToken token)
        {
            _Cache.Get(container.Id)?.Remove(key);
            ExtentVersionDeleteResult removed;
            await using (CachingChange? changing = await _Db.ChangingAsync(container.Id, key, token).ConfigureAwait(false))
            {
                removed = await _Db.Extents.DeleteVersionAsync(container.Id, key, versionId, token).ConfigureAwait(false);
            }
            ObjectDeleteResult result = new ObjectDeleteResult();
            if (!removed.Found || removed.Removed == null) return result;

            Extent row = removed.Removed;
            result.Deleted = true;
            PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.VersionDeletedPermanently, 1, container.VersioningState);
            result.VersionId = row.VersionId;
            result.IsDeleteMarker = row.IsDeleteMarker;
            result.PromotedVersionId = removed.Promoted?.VersionId;
            if (!row.IsDeleteMarker && row.State == ExtentStateEnum.Deleting) await ReclaimTombstoneAsync(row, token).ConfigureAwait(false);

            if (_Events != null && _Events.Active)
            {
                // Keyspace notifications (V3): removing the current version publishes del; promoting an older version
                // publishes set; removing a noncurrent version or a marker that was not latest publishes nothing.
                if (removed.WasLatest && !row.IsDeleteMarker && removed.Promoted == null)
                    _Events.Publish(ObjectEventTypeEnum.Deleted, container.Id, container.Name, key, row.Id, row.SizeBytes, null, row.ObjectId);
                if (removed.Promoted != null)
                {
                    _Events.Publish(new ObjectEvent
                    {
                        EventType = ObjectEventTypeEnum.Written,
                        ContainerId = container.Id,
                        ContainerName = container.Name,
                        Key = key,
                        ExtentId = removed.Promoted.Id,
                        ObjectId = removed.Promoted.ObjectId > 0 ? removed.Promoted.ObjectId : null,
                        SizeBytes = removed.Promoted.SizeBytes,
                        // The promoted version's type, so a structured value wakes blocked readers (BLPOP, XREAD).
                        ValueType = removed.Promoted.ValueType,
                        ExpiresUtc = removed.Promoted.ExpiresUtc,
                        Version = removed.Promoted.Version,
                        Command = "set",
                        Created = true,
                        TimestampUtc = DateTime.UtcNow
                    });
                }
            }

            return result;
        }

        /// <summary>
        /// Remove every noncurrent version and delete marker of a container (container deletion), reclaiming their
        /// files in batches.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="progress">Told how many were removed since it was last called, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of versions and markers removed.</returns>
        internal async Task<int> PurgeVersionsAsync(string containerId, Func<long, Task>? progress, CancellationToken token)
        {
            int removed = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                IReadOnlyList<Extent> batch = await _Db.Extents.PurgeVersionsAsync(containerId, 500, token).ConfigureAwait(false);
                if (batch.Count == 0) break;
                foreach (Extent row in batch)
                {
                    removed++;
                    if (row.State == ExtentStateEnum.Deleting) await ReclaimTombstoneAsync(row, token).ConfigureAwait(false);
                }
                if (progress != null) await progress(batch.Count).ConfigureAwait(false);
            }

            return removed;
        }

        private async Task<bool> DrainAsync(string extentId, CancellationToken token)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            TimeSpan timeout = TimeSpan.FromSeconds(_Cluster.DeleteDrainTimeoutSeconds);

            while (true)
            {
                token.ThrowIfCancellationRequested();
                long active = await _Db.ReadLeases.CountActiveForExtentAsync(extentId, token).ConfigureAwait(false);
                if (active == 0) return true;
                if (stopwatch.Elapsed >= timeout) return false;
                await Task.Delay(_Cluster.DeleteDrainPollMs, token).ConfigureAwait(false);
            }
        }

        private async Task DestroyAndPurgeAsync(Extent extent, CancellationToken token)
        {
            // Every destroy goes through the reclaimer (D37): under the row lock, an extent a backup or a restored
            // object references becomes Retained and keeps its file; otherwise its files and row go together. A
            // structured value's member rows cascade with its row, and its current snapshot is released and
            // reclaimed in turn.
            await _Reclaimer.ReclaimAsync(extent, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The local lock of a key.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <returns>Name of the lock.</returns>
        internal static string LockKey(string containerId, string key)
        {
            return containerId + "\n" + key;
        }

        #endregion
    }
}
