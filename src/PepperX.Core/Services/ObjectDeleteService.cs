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
        private readonly ExtentReclaimer _Reclaimer;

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
            _LocalLocks = localLocks ?? throw new ArgumentNullException(nameof(localLocks));
            _Cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _Logging = logging;
            _Reclaimer = new ExtentReclaimer(db, storage, logging);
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

        #region Public-Methods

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
        /// delete leaves a delete marker; that path lands with V3 and is not supported before it.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The delete result. Never null.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="NotSupportedException">The container is versioned (until V3).</exception>
        public async Task<ObjectDeleteResult> DeleteWithResultAsync(string containerName, string key, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.delete", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container? container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false);
                if (container == null) throw new ContainerNotFoundException(containerName);

                // V3: in a versioned container a delete without a version ID creates a delete marker (D2) and the
                // current string version becomes noncurrent.
                if (container.IsVersioned) throw new NotSupportedException("Deleting from a versioned container is not supported yet (S3_VERSIONING_PLAN.md V3).");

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
                PepperXTelemetry.RecordObject("delete", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Permanently delete one version or delete marker of a key by version ID. In an unversioned container the
        /// only version is the current object, <c>"null"</c>: deleting it is
        /// <see cref="DeleteAsync(string, string, CancellationToken)"/>, and any other version ID finds nothing. In a
        /// versioned container the version's row is removed and, when it was the latest, the next newest version is
        /// promoted; that path lands with V3 and is not supported before it.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, or <c>"null"</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The delete result; <see cref="ObjectDeleteResult.Deleted"/> is false when the key has no version
        /// with that ID. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="versionId"/> is null or empty.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="NotSupportedException">The container is versioned (until V3).</exception>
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

                // V3: permanent deletion through IExtentMethods.DeleteVersionAsync, reclaiming the removed row's file
                // (drain, then ExtentReclaimer) unless it is a delete marker, and evicting the key from the cache
                // when the current version changed.
                if (container.IsVersioned) throw new NotSupportedException("Deleting a version from a versioned container is not supported yet (S3_VERSIONING_PLAN.md V3).");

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
                _LocalLocks.EnterWrite(lockKey);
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
        /// Delete every object in a container.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of objects deleted.</returns>
        public async Task<int> BulkDeleteContainerAsync(string containerId, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.bulk_delete", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));

                // Clear the whole container cache up front; per-key deletes below also evict individually.
                _Cache.Get(containerId)?.Clear();
                string containerName = (await _Db.Containers.ReadByIdAsync(containerId, token).ConfigureAwait(false))?.Name ?? String.Empty;

                int deleted = 0;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    EnumerationQuery query = new EnumerationQuery { MaxResults = 100 };
                    // Include expired-but-unswept rows: they still hold storage and reference the container.
                    EnumerationResult<Extent> page = await _Db.Extents.EnumerateAsync(containerId, query, true, token).ConfigureAwait(false);
                    if (page.Objects.Count == 0) break;

                    foreach (Extent extent in page.Objects)
                    {
                        if (await DeleteCoreAsync(containerId, containerName, extent.Key, false, token).ConfigureAwait(false)) deleted++;
                    }
                }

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

        #endregion

        #region Private-Methods

        private async Task<bool> DeleteCoreAsync(string containerId, string? containerName, string key, bool liveOnly, CancellationToken token)
        {
            bool deleted = await DeleteTombstoneAsync(containerId, key, liveOnly, token).ConfigureAwait(false);
            if (deleted && _Events != null && _Events.Active)
            {
                string name = containerName ?? (await _Db.Containers.ReadByIdAsync(containerId, token).ConfigureAwait(false))?.Name ?? String.Empty;
                _Events.Publish(ObjectEventTypeEnum.Deleted, containerId, name, key, null, null, null);
            }
            return deleted;
        }

        private async Task<bool> DeleteTombstoneAsync(string containerId, string key, bool liveOnly, CancellationToken token)
        {
            // Delete from cache first (D-goal): drop the entry before tombstoning so a same-node read cannot
            // serve a soon-to-be-destroyed payload. Other nodes self-heal via the D1 coherence check.
            _Cache.Get(containerId)?.Remove(key);

            if (_Cluster.DeleteCoordinationMode == DeleteCoordinationModeEnum.Local)
            {
                // Tombstone first so a read that starts now finds nothing, then wait for the reads already in flight
                // (they hold the key's read lock) before destroying the payload. This is the Cluster-mode order with
                // the local lock standing in for read leases.
                Extent? tomb = await _Db.Extents.MarkDeletingAsync(containerId, key, liveOnly, token).ConfigureAwait(false);
                if (tomb == null) return false;

                string lockKey = LockKey(containerId, key);
                _LocalLocks.EnterWrite(lockKey);
                try
                {
                    await DestroyAndPurgeAsync(tomb, token).ConfigureAwait(false);
                    return true;
                }
                finally
                {
                    _LocalLocks.ExitWrite(lockKey);
                }
            }

            Extent? tombstoned = await _Db.Extents.MarkDeletingAsync(containerId, key, liveOnly, token).ConfigureAwait(false);
            if (tombstoned == null) return false;

            bool drained = await DrainAsync(tombstoned.Id, token).ConfigureAwait(false);
            if (drained) await DestroyAndPurgeAsync(tombstoned, token).ConfigureAwait(false);
            else _Logging?.Warn(_Header + "extent " + tombstoned.Id + " did not drain within the timeout; the janitor will finish it");
            return true;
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

        private static string LockKey(string containerId, string key)
        {
            return containerId + "\n" + key;
        }

        #endregion
    }
}
